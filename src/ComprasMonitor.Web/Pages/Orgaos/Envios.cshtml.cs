using System.Text;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Orgaos;

/// <summary>
/// Acompanhamento do envio dos órgãos coletados ao destino integrado (LicitaCore ou ARP Mailer):
/// o que foi coletado e quando, se foi enviado e quando, e por que não foi. Mesma regra de
/// visibilidade da lista de órgãos: empresa cliente (com assinatura espelhada do BillingCore) vê
/// só os órgãos já planejados para ela; os demais aparecem apenas como contagem. Entregas têm query
/// filter da empresa logada.
/// </summary>
public class EnviosModel(ComprasMonitorDbContext db) : PageModel
{
    private const int TamanhoPagina = 50;
    private const int LimiteCsv = 20_000;

    [BindProperty(SupportsGet = true)] public string? Busca { get; set; }
    [BindProperty(SupportsGet = true)] public EstadoEnvio? Situacao { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? De { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? Ate { get; set; }
    [BindProperty(SupportsGet = true, Name = "p")] public int Pagina { get; set; } = 1;

    public record Linha(Guid Id, string Cnpj, string Nome, string? Uf, string? Municipio,
        DateTimeOffset PrimeiraColetaEm, DateTimeOffset UltimaColetaEm, int ContatosUteis,
        string? Destino, EstadoEnvio Estado, string? Motivo, DateTimeOffset? EntregueEm,
        long? ContaRemota, int Tentativas, DateTimeOffset? ProximaTentativaEm);

    public record Contagem(int Coletados, int Entregues, int NaFila, int Falhas, int Revisao, int NaoEnviados, int SemContato, int AguardandoAvaliacao);

    public List<Linha> Linhas { get; set; } = [];
    public int Total { get; set; }
    public int TotalPaginas => Math.Max(1, (int)Math.Ceiling(Total / (double)TamanhoPagina));
    public bool VisaoCliente { get; set; }
    public Contagem Resumo { get; set; } = new(0, 0, 0, 0, 0, 0, 0, 0);

    public async Task OnGetAsync(CancellationToken ct)
    {
        VisaoCliente = await db.AssinaturasEmpresas.AnyAsync(ct);
        Resumo = await ContarAsync(ct);
        var q = Filtrar();
        Total = await q.CountAsync(ct);
        Pagina = Math.Clamp(Pagina, 1, TotalPaginas);
        Linhas = await MontarAsync(q.Skip((Pagina - 1) * TamanhoPagina).Take(TamanhoPagina), ct);
    }

    [TempData] public string? Aviso { get; set; }

    /// <summary>
    /// Devolve à fila os envios com falha da empresa logada (tentativas zeradas). Por que existe: falha
    /// não transitória (ex.: 422) esgota as tentativas na hora e só voltava a ser enviada se o órgão fosse
    /// coletado de novo; depois de corrigida a causa, a operação precisa reenviar sem esperar.
    /// </summary>
    public async Task<IActionResult> OnPostTentarDeNovoAsync(CancellationToken ct)
    {
        var qtd = await db.EntregasOrgaos.Where(e => e.Situacao == SituacaoEntrega.Falha)
            .ExecuteUpdateAsync(u => u
                .SetProperty(e => e.Situacao, SituacaoEntrega.Pendente)
                .SetProperty(e => e.Tentativas, 0)
                .SetProperty(e => e.ProximaTentativaEm, (DateTimeOffset?)null), ct);
        Aviso = qtd == 0 ? "Nenhum envio com falha para tentar de novo."
            : $"{qtd} envio(s) com falha voltaram para a fila e serão enviados na próxima rodada.";
        return RedirectToPage(new { situacao = EstadoEnvio.NaFila.ToString() });
    }

    /// <summary>Exporta a lista filtrada inteira em CSV (separador ";" para abrir direto no Excel em pt-BR).</summary>
    public async Task<IActionResult> OnGetCsvAsync(CancellationToken ct)
    {
        VisaoCliente = await db.AssinaturasEmpresas.AnyAsync(ct);
        var linhas = await MontarAsync(Filtrar().Take(LimiteCsv), ct);
        static string Q(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        static string D(DateTimeOffset? d) => d is { } v ? BrasiliaTime.Format(v) : "";
        var sb = new StringBuilder();
        sb.AppendLine("Órgão;CNPJ;UF;Município;Primeira coleta;Última coleta;Contatos;Destino;Situação;Enviado em;Conta no destino;Tentativas;Próxima tentativa;Motivo");
        foreach (var l in linhas)
            sb.AppendLine(string.Join(';', Q(l.Nome), Q(Cnpj.Formatar(l.Cnpj)), Q(l.Uf), Q(l.Municipio), D(l.PrimeiraColetaEm), D(l.UltimaColetaEm),
                l.ContatosUteis.ToString(), Q(l.Destino), Q(SituacaoEnvio.Rotulo(l.Estado)), D(l.EntregueEm), l.ContaRemota?.ToString() ?? "",
                l.Tentativas.ToString(), D(l.ProximaTentativaEm), Q(l.Motivo)));
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv", $"envios-orgaos-{DateTime.UtcNow:yyyyMMdd}.csv");
    }

    private IQueryable<OrgaoColetado> Filtrar()
    {
        var entregas = db.EntregasOrgaos;
        var q = db.OrgaosColetados.AsNoTracking().AsQueryable();
        if (VisaoCliente) q = q.Where(o => entregas.Any(e => e.OrgaoId == o.Id));
        if (!string.IsNullOrWhiteSpace(Busca))
        {
            var termo = Busca.Trim();
            var digitos = new string(termo.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
            q = q.Where(o => EF.Functions.ILike(o.Nome, "%" + termo + "%") || (digitos.Length >= 4 && o.Cnpj.Contains(digitos)));
        }
        if (De is { } de)
        {
            var inicio = BrasiliaTime.ToUtc(de.ToDateTime(TimeOnly.MinValue));
            q = q.Where(o => o.UltimaColetaEm >= inicio);
        }
        if (Ate is { } ate)
        {
            var fim = BrasiliaTime.ToUtc(ate.AddDays(1).ToDateTime(TimeOnly.MinValue));
            q = q.Where(o => o.UltimaColetaEm < fim);
        }
        q = Situacao switch
        {
            EstadoEnvio.Entregue => q.Where(o => entregas.Any(e => e.OrgaoId == o.Id && e.Situacao == SituacaoEntrega.Entregue)),
            EstadoEnvio.NaFila => q.Where(o => entregas.Any(e => e.OrgaoId == o.Id && e.Situacao == SituacaoEntrega.Pendente)),
            EstadoEnvio.Falha => q.Where(o => entregas.Any(e => e.OrgaoId == o.Id && e.Situacao == SituacaoEntrega.Falha)),
            EstadoEnvio.Revisao => q.Where(o => entregas.Any(e => e.OrgaoId == o.Id && e.Situacao == SituacaoEntrega.Revisao)),
            EstadoEnvio.NaoEnviado => q.Where(o => !entregas.Any(e => e.OrgaoId == o.Id)),
            _ => q
        };
        return q.OrderByDescending(o => o.UltimaColetaEm).ThenBy(o => o.Nome);
    }

    private async Task<List<Linha>> MontarAsync(IQueryable<OrgaoColetado> q, CancellationToken ct)
    {
        var orgaos = await q.Select(o => new
        {
            o.Id, o.Cnpj, o.Nome, o.Uf, o.Municipio, o.PrimeiraColetaEm, o.UltimaColetaEm,
            Uteis = o.Contatos.Count(c => c.Tipo == TipoContatoOrgao.Email || c.Tipo == TipoContatoOrgao.Telefone || c.Tipo == TipoContatoOrgao.Responsavel)
        }).ToListAsync(ct);
        var ids = orgaos.Select(o => o.Id).ToList();
        // LicitaCore primeiro: é o destino preferido quando a empresa tem os dois (DestinosEntrega).
        var entregas = (await db.EntregasOrgaos.AsNoTracking().Where(e => ids.Contains(e.OrgaoId)).ToListAsync(ct))
            .GroupBy(e => e.OrgaoId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.Sistema == DestinosEntrega.LicitaCore).First());
        return orgaos.Select(o =>
        {
            var e = entregas.GetValueOrDefault(o.Id);
            var (estado, motivo) = SituacaoEnvio.Avaliar(e, o.UltimaColetaEm, o.Uteis > 0, VisaoCliente);
            return new Linha(o.Id, o.Cnpj, o.Nome, o.Uf, o.Municipio, o.PrimeiraColetaEm, o.UltimaColetaEm, o.Uteis,
                e is null ? null : NomeDestino(e.Sistema), estado, motivo, e?.EntregueEm, e?.RemotoId, e?.Tentativas ?? 0,
                e?.ProximaTentativaEm);
        }).ToList();
    }

    private async Task<Contagem> ContarAsync(CancellationToken ct)
    {
        var porSituacao = await db.EntregasOrgaos.GroupBy(e => e.Situacao).Select(g => new { g.Key, Qtd = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Qtd, ct);
        var entregas = db.EntregasOrgaos;
        var comContato = db.OrgaosColetados.Where(o => o.Contatos.Any(c =>
            c.Tipo == TipoContatoOrgao.Email || c.Tipo == TipoContatoOrgao.Telefone || c.Tipo == TipoContatoOrgao.Responsavel));
        var semContato = await db.OrgaosColetados.CountAsync(o => !o.Contatos.Any(c =>
            c.Tipo == TipoContatoOrgao.Email || c.Tipo == TipoContatoOrgao.Telefone || c.Tipo == TipoContatoOrgao.Responsavel), ct);
        // Com contato e sem linha de entrega da empresa: ainda não planejados (o cliente vê só a contagem).
        var aguardando = await comContato.CountAsync(o => !entregas.Any(e => e.OrgaoId == o.Id), ct);
        var coletados = VisaoCliente ? await db.OrgaosColetados.CountAsync(o => entregas.Any(e => e.OrgaoId == o.Id), ct)
            : await db.OrgaosColetados.CountAsync(ct);
        var naoEnviados = VisaoCliente ? 0 : await db.OrgaosColetados.CountAsync(o => !entregas.Any(e => e.OrgaoId == o.Id), ct);
        return new Contagem(coletados, porSituacao.GetValueOrDefault(SituacaoEntrega.Entregue), porSituacao.GetValueOrDefault(SituacaoEntrega.Pendente),
            porSituacao.GetValueOrDefault(SituacaoEntrega.Falha), porSituacao.GetValueOrDefault(SituacaoEntrega.Revisao),
            naoEnviados, semContato, aguardando);
    }

    public static string NomeDestino(string sistema) => sistema == DestinosEntrega.LicitaCore ? "LicitaCore" : "ARP Mailer";

    public Dictionary<string, string> Rota(int pagina, EstadoEnvio? situacao) => new()
    {
        ["busca"] = Busca ?? "", ["situacao"] = situacao?.ToString() ?? "", ["de"] = De?.ToString("yyyy-MM-dd") ?? "",
        ["ate"] = Ate?.ToString("yyyy-MM-dd") ?? "", ["p"] = pagina.ToString()
    };
}

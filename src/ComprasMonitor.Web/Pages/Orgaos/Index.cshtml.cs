using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Orgaos;

/// <summary>
/// Cadastro de órgãos consolidado dos editais (<see cref="OrgaoColetado"/>): o que já foi
/// coletado, deduplicado por CNPJ, com a contagem de e-mails, telefones e responsáveis. É dado
/// global (como as oportunidades). Empresa cliente vinda do BillingCore (tem AssinaturaEmpresa)
/// vê só os órgãos entregues ao destino dela (LicitaCore/ARP Mailer); a operação da plataforma,
/// sem assinatura espelhada, vê o cadastro inteiro.
/// </summary>
public class IndexModel(ComprasMonitorDbContext db) : PageModel
{
    private const int TamanhoPagina = 50;

    [BindProperty(SupportsGet = true)] public string? Busca { get; set; }
    [BindProperty(SupportsGet = true)] public string? Uf { get; set; }
    [BindProperty(SupportsGet = true)] public EsferaAdministrativa? Esfera { get; set; }
    [BindProperty(SupportsGet = true)] public NaturezaJuridica? Natureza { get; set; }
    [BindProperty(SupportsGet = true)] public bool SoComContato { get; set; }
    [BindProperty(SupportsGet = true, Name = "p")] public int Pagina { get; set; } = 1;

    public record Linha(Guid Id, string Cnpj, string Nome, string? Uf, string? Municipio, EsferaAdministrativa Esfera,
        NaturezaJuridica Natureza, int QtdEditais, int Emails, int Telefones, int Responsaveis, DateTimeOffset UltimaColetaEm);

    public List<Linha> Linhas { get; set; } = [];
    public int Total { get; set; }
    public int TotalPaginas => Math.Max(1, (int)Math.Ceiling(Total / (double)TamanhoPagina));
    public (int Orgaos, int Emails, int Telefones, int Responsaveis) Resumo { get; set; }
    public List<string> Ufs { get; set; } = [];
    public bool VisaoCliente { get; set; }
    public Dictionary<SituacaoEntrega, int> Entregas { get; set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var q = db.OrgaosColetados.AsNoTracking().AsQueryable();
        // Os dois DbSets abaixo têm query filter da empresa logada.
        VisaoCliente = await db.AssinaturasEmpresas.AnyAsync(ct);
        if (VisaoCliente)
        {
            q = q.Where(o => db.EntregasOrgaos.Any(e => e.OrgaoId == o.Id));
            Entregas = await db.EntregasOrgaos.GroupBy(e => e.Situacao).Select(g => new { g.Key, Qtd = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Qtd, ct);
        }
        if (!string.IsNullOrWhiteSpace(Busca))
        {
            var termo = Busca.Trim();
            var digitos = new string(termo.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
            q = q.Where(o => EF.Functions.ILike(o.Nome, "%" + termo + "%") || (digitos.Length >= 4 && o.Cnpj.Contains(digitos))
                || o.Contatos.Any(c => (c.Tipo == TipoContatoOrgao.Email || c.Tipo == TipoContatoOrgao.Responsavel) && EF.Functions.ILike(c.Valor, "%" + termo + "%")));
        }
        if (!string.IsNullOrWhiteSpace(Uf)) q = q.Where(o => o.Uf == Uf);
        if (Esfera is { } e) q = q.Where(o => o.Esfera == e);
        if (Natureza is { } n) q = q.Where(o => o.Natureza == n);
        if (SoComContato) q = q.Where(o => o.Contatos.Any(c => c.Tipo == TipoContatoOrgao.Email || c.Tipo == TipoContatoOrgao.Telefone));

        Total = await q.CountAsync(ct);
        Pagina = Math.Clamp(Pagina, 1, TotalPaginas);
        Linhas = await q.OrderByDescending(o => o.UltimaColetaEm).ThenBy(o => o.Nome)
            .Skip((Pagina - 1) * TamanhoPagina).Take(TamanhoPagina)
            .Select(o => new Linha(o.Id, o.Cnpj, o.Nome, o.Uf, o.Municipio, o.Esfera, o.Natureza, o.QtdEditais,
                o.Contatos.Count(c => c.Tipo == TipoContatoOrgao.Email),
                o.Contatos.Count(c => c.Tipo == TipoContatoOrgao.Telefone),
                o.Contatos.Count(c => c.Tipo == TipoContatoOrgao.Responsavel),
                o.UltimaColetaEm))
            .ToListAsync(ct);

        var contatos = db.ContatosOrgaos.AsNoTracking();
        if (VisaoCliente) contatos = contatos.Where(c => db.EntregasOrgaos.Any(e => e.OrgaoId == c.OrgaoId));
        var porTipo = await contatos.GroupBy(c => c.Tipo)
            .Select(g => new { g.Key, Qtd = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Qtd, ct);
        Resumo = (VisaoCliente ? await db.EntregasOrgaos.CountAsync(ct) : await db.OrgaosColetados.CountAsync(ct), porTipo.GetValueOrDefault(TipoContatoOrgao.Email),
            porTipo.GetValueOrDefault(TipoContatoOrgao.Telefone), porTipo.GetValueOrDefault(TipoContatoOrgao.Responsavel));
        Ufs = await db.OrgaosColetados.AsNoTracking().Where(o => o.Uf != null).Select(o => o.Uf!).Distinct().OrderBy(u => u).ToListAsync(ct);
    }
}

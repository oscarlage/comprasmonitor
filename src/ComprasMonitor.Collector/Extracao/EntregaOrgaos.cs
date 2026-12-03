using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ComprasMonitor.Collector.Extracao;

/// <summary>Um destino de entrega: o tenant de outro produto do mesmo cliente.</summary>
public sealed record DestinoEntrega(Guid CompanyId, string Sistema, string LocalTenantId);

/// <summary>
/// Destinos vêm do espelho do BillingCore (<see cref="AssinaturaEmpresa"/>): empresa com
/// assinatura ativa (ou em atraso, dentro da carência) entrega ao LicitaCore do cliente; sem
/// LicitaCore, ao ARP Mailer. Com os dois, só ao LicitaCore — o ARP Mailer usa a lista de
/// contatos dele, e o mesmo dado não chega duas vezes ao mesmo cliente.
/// </summary>
public static class DestinosEntrega
{
    public const string LicitaCore = "licitacore";
    public const string ArpMailer = "arpmailer";
    private static readonly string[] StatusAtivos = ["active", "overdue"];

    public static async Task<List<DestinoEntrega>> AtivosAsync(ComprasMonitorDbContext dbGlobal, CancellationToken ct)
    {
        // Varredura de leitura com Guid.Empty: caminho autorizado de IgnoreQueryFilters.
        var assinaturas = await dbGlobal.AssinaturasEmpresas.IgnoreQueryFilters().AsNoTracking()
            .Where(a => StatusAtivos.Contains(a.Status))
            .ToListAsync(ct);
        return assinaturas.Select(Escolher).OfType<DestinoEntrega>().ToList();
    }

    /// <summary>Assinatura que ainda dá direito à entrega (ativa ou em atraso, dentro da carência).</summary>
    public static bool Ativa(AssinaturaEmpresa a) => StatusAtivos.Contains(a.Status);

    public static DestinoEntrega? Escolher(AssinaturaEmpresa a)
    {
        List<JsonNode?> vinculados;
        try { vinculados = JsonNode.Parse(a.ProdutosVinculadosJson) is JsonArray arr ? [.. arr] : []; }
        catch (JsonException) { return null; }

        string? Tenant(string sistema) => vinculados
            .Where(v => v?["sistema"]?.GetValue<string>() == sistema)
            .Select(v => v?["local_tenant_id"]?.ToString())
            .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));

        if (Tenant(LicitaCore) is { } lc) return new(a.CompanyId, LicitaCore, lc);
        if (Tenant(ArpMailer) is { } arp) return new(a.CompanyId, ArpMailer, arp);
        return null;
    }
}

/// <summary>
/// Payload v2 do LicitaCore: um órgão do cadastro consolidado (não um edital), com o tenant de
/// destino e a origem de cada dado. Sem carimbo de tempo no corpo: o hash do conteúdo decide se
/// há o que reenviar e gera a chave de idempotência.
/// </summary>
public static class PayloadOrgao
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    // Limites do contrato v2 no LicitaCore (ComprasMonitorOrgaoController). Antes eram ignorados aqui e o
    // órgão inteiro voltava com HTTP 422 (ex.: Comando da Marinha, 200 contatos), esgotando as tentativas.
    // Só cortam quando passam do limite e preservam a ordem por chave: órgão dentro dos limites gera o
    // mesmo JSON (e o mesmo hash) de antes, sem reenvio.
    public const int MaxTelefones = 50, MaxSites = 20, MaxContatos = 500, MaxUnidades = 30;
    private static readonly System.Text.RegularExpressions.Regex TelefoneValido = new(@"^55\d{10,11}$");
    private static readonly System.Text.RegularExpressions.Regex SiteValido = new(@"^[a-z0-9.\-]+$");
    private static readonly System.Text.RegularExpressions.Regex EmailValido = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$");

    /// <summary>Os <paramref name="max"/> mais confiáveis (depois mais citados), devolvidos na ordem original por chave.</summary>
    private static List<ContatoOrgao> Melhores(IEnumerable<ContatoOrgao> ordenados, int max)
    {
        var lista = ordenados.ToList();
        if (lista.Count <= max) return lista;
        var escolhidos = lista.OrderByDescending(c => c.ConfiancaMaxima).ThenByDescending(c => c.QtdEditais)
            .ThenBy(c => c.Chave, StringComparer.Ordinal).Take(max).ToHashSet();
        return lista.Where(escolhidos.Contains).ToList();
    }

    private static string? Cortar(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    public static (string Json, string Hash) Montar(OrgaoColetado o, DestinoEntrega destino)
    {
        object? Origem(ContatoOrgao c) => c.Origens.OrderByDescending(x => x.ColetadoEm).ThenBy(x => x.Id).Select(x => new
        {
            Documento = x.DocumentoNome, Url = x.DocumentoUrl, x.Pagina, x.Trecho, x.Confianca, x.Metodo,
            ColetadoEm = x.ColetadoEm.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"), OportunidadeId = x.OportunidadeId,
        }).FirstOrDefault();

        IEnumerable<ContatoOrgao> De(TipoContatoOrgao t) => o.Contatos.Where(c => c.Tipo == t).OrderBy(c => c.Chave, StringComparer.Ordinal);

        var payload = new
        {
            Versao = 2,
            Origem = new { Sistema = "comprasmonitor", OrgaoId = o.Id, QtdEditais = o.QtdEditais },
            Destino = new { destino.Sistema, TenantId = destino.LocalTenantId },
            Orgao = new
            {
                o.Cnpj, Nome = Cortar(o.Nome, 500),
                Esfera = PayloadLicitaCore.Codigo(o.Esfera),
                NaturezaJuridica = PayloadLicitaCore.Codigo(o.Natureza),
                Regime = PayloadLicitaCore.Codigo(o.Regime),
                Uf = o.Uf is { Length: 2 } ? o.Uf : null, Municipio = Cortar(o.Municipio, 120),
                Sites = Melhores(De(TipoContatoOrgao.Site).Where(c => c.Valor.Length <= 200 && SiteValido.IsMatch(c.Valor)), MaxSites)
                    .Select(c => c.Valor).ToList(),
                Telefones = Melhores(De(TipoContatoOrgao.Telefone).Where(c => TelefoneValido.IsMatch(c.Chave)), MaxTelefones)
                    .Select(c => new { Numero = c.Chave, Origem = Origem(c) }).ToList(),
                // Um só: o de maior confiança, desempate pelo mais citado entre os editais.
                Endereco = o.Contatos.Where(c => c.Tipo == TipoContatoOrgao.Endereco)
                    .OrderByDescending(c => c.ConfiancaMaxima).ThenByDescending(c => c.QtdEditais).ThenBy(c => c.Chave, StringComparer.Ordinal)
                    .Select(c => new { Logradouro = Cortar(c.Valor, 255)!, Cep = Cep(c.Valor), Origem = Origem(c) }).FirstOrDefault(),
            },
            Unidades = De(TipoContatoOrgao.Unidade).Select(c => new { Nome = Cortar(c.Valor, 255)!, Origem = Origem(c) }).Take(MaxUnidades).ToList(),
            Contatos = Contatos(De(TipoContatoOrgao.Email).Where(c => c.Chave.Length <= 255 && EmailValido.IsMatch(c.Chave)).ToList(),
                    De(TipoContatoOrgao.Responsavel).ToList())
                .Select(c => c.Tipo == TipoContatoOrgao.Email
                    ? (object)new { Nome = (string?)null, Email = c.Chave, Cargo = (string?)null, Origem = Origem(c) }
                    : new { Nome = Cortar(c.Valor, 255), Email = (string?)null, Cargo = Cortar(c.Papel, 150), Origem = Origem(c) })
                .ToList(),
        };
        var json = JsonSerializer.Serialize(payload, Json);
        return (json, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json))));
    }

    /// <summary>E-mails primeiro, depois responsáveis, no máximo <see cref="MaxContatos"/> no total; os e-mails têm prioridade.</summary>
    private static IEnumerable<ContatoOrgao> Contatos(List<ContatoOrgao> emails, List<ContatoOrgao> responsaveis)
    {
        if (emails.Count + responsaveis.Count <= MaxContatos) return emails.Concat(responsaveis);
        var e = Melhores(emails, MaxContatos);
        return e.Concat(Melhores(responsaveis, MaxContatos - e.Count));
    }

    /// <summary>CEP citado no endereço (8 dígitos), ou nulo.</summary>
    public static string? Cep(string endereco) =>
        System.Text.RegularExpressions.Regex.Match(endereco, @"(?<!\d)(\d{2})\.?(\d{3})-?(\d{3})(?!\d)") is { Success: true } m
            && System.Text.RegularExpressions.Regex.IsMatch(endereco, @"(?i)cep")
            ? m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value
            : null;

    public static string ChaveIdempotencia(DestinoEntrega d, Guid orgaoId, string hash) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{d.Sistema}:{d.LocalTenantId}:{orgaoId:N}:{hash}")));
}

/// <summary>
/// Entrega do cadastro de órgãos a cada destino: <see cref="PlanejarAsync"/> compara o conteúdo
/// atual de cada órgão com o último entregue (só os que mudaram desde a última avaliação) e marca
/// Pendente; <see cref="EnviarAsync"/> envia com retentativa exponencial. Um contexto por empresa
/// (a entrega é dado da empresa cliente); falha de um destino não para os outros.
/// </summary>
public sealed class EntregaOrgaos(ILogger logger, int maxTentativas = EntregaOrgaos.MaxTentativasPadrao)
{
    /// <summary>Tentativas automáticas antes de a falha exigir ação manual; a tela de envios usa o mesmo número.</summary>
    public const int MaxTentativasPadrao = 6;

    public async Task<int> PlanejarAsync(ComprasMonitorDbContext db, DestinoEntrega d, int limite, DateTimeOffset agora, CancellationToken ct)
    {
        var orgaos = await db.OrgaosColetados
            .Where(o => !db.EntregasOrgaos.Any(e => e.Sistema == d.Sistema && e.LocalTenantId == d.LocalTenantId
                && e.OrgaoId == o.Id && e.AvaliadaEm >= o.UltimaColetaEm))
            .Where(o => o.Contatos.Any(c => c.Tipo == TipoContatoOrgao.Email || c.Tipo == TipoContatoOrgao.Telefone || c.Tipo == TipoContatoOrgao.Responsavel))
            .OrderBy(o => o.UltimaColetaEm)
            .Take(limite)
            .Include(o => o.Contatos).ThenInclude(c => c.Origens)
            .AsSplitQuery()
            .ToListAsync(ct);

        var ids = orgaos.Select(o => o.Id).ToList();
        var existentes = await db.EntregasOrgaos
            .Where(e => e.Sistema == d.Sistema && e.LocalTenantId == d.LocalTenantId && ids.Contains(e.OrgaoId))
            .ToDictionaryAsync(e => e.OrgaoId, ct);

        var pendentes = 0;
        foreach (var o in orgaos)
        {
            var (_, hash) = PayloadOrgao.Montar(o, d);
            if (!existentes.TryGetValue(o.Id, out var e))
            {
                e = new EntregaOrgao { Id = Guid.NewGuid(), CompanyId = d.CompanyId, Sistema = d.Sistema, LocalTenantId = d.LocalTenantId, OrgaoId = o.Id };
                db.EntregasOrgaos.Add(e);
            }
            e.AvaliadaEm = agora;
            if (e.HashEnviado == hash) continue;
            e.Situacao = SituacaoEntrega.Pendente;
            e.Tentativas = 0;
            e.ProximaTentativaEm = null;
            pendentes++;
        }
        await db.SaveChangesAsync(ct);
        return pendentes;
    }

    public async Task<int> EnviarAsync(ComprasMonitorDbContext db, DestinoEntrega d, LicitaCoreClient client, int limite, DateTimeOffset agora, CancellationToken ct)
    {
        var fila = await db.EntregasOrgaos
            .Where(e => e.Sistema == d.Sistema && e.LocalTenantId == d.LocalTenantId
                && (e.Situacao == SituacaoEntrega.Pendente || e.Situacao == SituacaoEntrega.Falha)
                && e.Tentativas < maxTentativas
                && (e.ProximaTentativaEm == null || e.ProximaTentativaEm <= agora))
            .OrderBy(e => e.ProximaTentativaEm)
            .Take(limite)
            .ToListAsync(ct);

        var entregues = 0;
        foreach (var e in fila)
        {
            if (ct.IsCancellationRequested) break;
            var o = await db.OrgaosColetados.Include(x => x.Contatos).ThenInclude(c => c.Origens).AsSplitQuery()
                .FirstAsync(x => x.Id == e.OrgaoId, ct);
            var (json, hash) = PayloadOrgao.Montar(o, d);
            e.Tentativas++;
            try
            {
                var resposta = await client.EnviarAsync(json, PayloadOrgao.ChaveIdempotencia(d, o.Id, hash), agora, ct);
                e.RemotoId = resposta.AccountId ?? e.RemotoId;
                e.HashEnviado = hash;
                e.EntregueEm = agora;
                e.ProximaTentativaEm = null;
                e.Situacao = resposta.Status == "revisao" ? SituacaoEntrega.Revisao : SituacaoEntrega.Entregue;
                e.Erro = resposta.Status == "revisao" ? Limitar(resposta.Corpo, 2000) : null;
                entregues++;
            }
            catch (LicitaCoreException ex)
            {
                e.Erro = Limitar(ex.Message, 2000);
                if (ex.Status == HttpStatusCode.Conflict)
                {
                    e.Situacao = SituacaoEntrega.Revisao;
                    e.ProximaTentativaEm = null;
                }
                else
                {
                    e.Situacao = SituacaoEntrega.Falha;
                    if (!ex.Transitoria) e.Tentativas = maxTentativas;
                    e.ProximaTentativaEm = ex.Transitoria && e.Tentativas < maxTentativas
                        ? agora + TimeSpan.FromMinutes(10 * Math.Pow(2, e.Tentativas - 1))
                        : null;
                }
                logger.LogWarning("Entrega do órgão {OrgaoId} a {Sistema}/{Tenant} falhou: {Erro}", o.Id, d.Sistema, d.LocalTenantId, ex.Message);
            }
            await db.SaveChangesAsync(ct);
        }
        return entregues;
    }

    private static string Limitar(string s, int max) => s.Length <= max ? s : s[..max];
}

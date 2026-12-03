using System.Globalization;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using Microsoft.Extensions.Caching.Memory;

namespace ComprasMonitor.Collector.Opportunities.Pncp;

/// <summary>
/// Coleta do PNCP (contratações com recebimento de propostas aberto) para o motor de
/// oportunidades. A API não pesquisa por texto, então a descoberta varre todas as páginas do
/// período (até <see cref="MaxPages"/>) e classifica localmente. Diferente dos murais das
/// federações, o PNCP é nacional — dezenas de milhares de editais —, por isso só entram as
/// contratações em que alguma palavra-chave já bate na listagem (objeto/título); gravar o universo
/// inteiro encheria a aba Conectores de oportunidades com score 0. Itens só são lidos para as
/// candidatas (EnrichDetailAsync), então uma palavra que apareça apenas nos itens não é descoberta.
/// </summary>
public sealed class PncpConnector(HttpClient http) : IOpportunityConnector
{
    /// <summary>50 registros por página → até 30.000 contratações por ciclo (em 02/10/2026 a janela
    /// de 30 dias tinha 24.339 em 487 páginas, ~0,7s cada).</summary>
    public const int MaxPages = 600;

    /// <summary>Janela de encerramento das propostas a partir de hoje.</summary>
    public const int DiasAFrente = 30;

    private static readonly TimeSpan BrasiliaOffset = TimeSpan.FromHours(-3);

    private readonly PncpClient _client = new(http, new MemoryCache(new MemoryCacheOptions()));

    /// <summary>Para testes: pausa e esperas da varredura (ver PncpClient.ScanPageDelay).</summary>
    public PncpConnector(HttpClient http, TimeSpan scanPageDelay, TimeSpan[] scanRetryDelays) : this(http) =>
        _client = new PncpClient(http, new MemoryCache(new MemoryCacheOptions())) { ScanPageDelay = scanPageDelay, ScanRetryDelays = scanRetryDelays };

    public ConnectorInfo Info { get; } = new(
        PortalIds.Pncp, ConnectorIds.PncpApi, "PNCP - Contratações abertas",
        new ConnectorCapabilities(ProcessDiscovery: true, Items: true));

    public ConnectorMode Mode => ConnectorMode.LocalFilter;

    public async Task<IReadOnlyList<NormalizedOpportunity>> DiscoverAsync(
        IReadOnlyList<EffectiveKeyword> keywords, CancellationToken cancellationToken)
    {
        var scan = await _client.ScanAsync(Janela(), MaxPages, cancellationToken);
        return scan.Data
            .Select(Normalizar)
            .Where(o => RelevanceEngine.Score(o, keywords).Hits.Count > 0)
            .ToList();
    }

    public async Task<NormalizedOpportunity> EnrichDetailAsync(NormalizedOpportunity opportunity, CancellationToken cancellationToken)
    {
        var itens = await _client.GetItensAsync(opportunity.ExternalId, cancellationToken);
        return opportunity with
        {
            Items = itens
                .Where(i => !string.IsNullOrWhiteSpace(i.Descricao))
                .DistinctBy(i => i.NumeroItem)
                .Select(i => new NormalizedItem(i.NumeroItem, i.Descricao!.Trim(), i.Quantidade, i.UnidadeMedida))
                .ToList()
        };
    }

    public async Task<ConnectorHealthResult> HealthCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var page = await _client.SearchAsync(Janela(), cancellationToken);
            return page.TotalRegistros > 0
                ? new ConnectorHealthResult(true, $"{page.TotalRegistros} contratação(ões) abertas no período", page.Data.Count)
                : new ConnectorHealthResult(false, "PNCP não retornou contratações abertas no período", 0);
        }
        catch (Exception ex)
        {
            return new ConnectorHealthResult(false, ex.Message, null);
        }
    }

    private static PncpSearch Janela()
    {
        var hoje = DateTimeOffset.UtcNow.ToOffset(BrasiliaOffset).Date;
        return new PncpSearch
        {
            DataInicial = hoje.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DataFinal = hoje.AddDays(DiasAFrente).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        };
    }

    public static NormalizedOpportunity Normalizar(PncpCompra compra) => new()
    {
        Portal = PortalIds.Pncp,
        Connector = ConnectorIds.PncpApi,
        SourceType = OpportunitySourceType.Processo,
        ExternalId = compra.NumeroControlePNCP,
        ProcessNumber = $"{compra.NumeroCompra}/{compra.AnoCompra}",
        Title = $"{compra.ModalidadeNome} {compra.NumeroCompra}/{compra.AnoCompra}",
        Object = compra.ObjetoCompra,
        BuyerEntity = compra.OrgaoEntidade.RazaoSocial,
        BuyerUnit = compra.UnidadeOrgao is { } u
            ? string.Join(" · ", new[] { u.NomeUnidade, $"{u.MunicipioNome}/{u.UfSigla}".Trim('/') }.Where(x => !string.IsNullOrWhiteSpace(x)))
            : null,
        Modality = compra.ModalidadeNome,
        Sphere = compra.OrgaoEntidade.Esfera,
        Uf = string.IsNullOrWhiteSpace(compra.UnidadeOrgao?.UfSigla) ? null : compra.UnidadeOrgao.UfSigla.Trim().ToUpperInvariant(),
        City = string.IsNullOrWhiteSpace(compra.UnidadeOrgao?.MunicipioNome) ? null : compra.UnidadeOrgao.MunicipioNome.Trim(),
        ProposalStartAt = Data(compra.DataAberturaProposta),
        ProposalEndAt = Data(compra.DataEncerramentoProposta),
        SourceUrl = compra.PortalUrl,
        DetailUrl = compra.PortalUrl,
        DiscoveryMethod = "LOCAL_FILTER"
    };

    /// <summary>O PNCP publica datas sem offset, no horário de Brasília.</summary>
    private static DateTimeOffset? Data(string? valor) =>
        DateTime.TryParse(valor, CultureInfo.InvariantCulture, DateTimeStyles.None, out var data)
            ? new DateTimeOffset(DateTime.SpecifyKind(data, DateTimeKind.Unspecified), BrasiliaOffset).ToUniversalTime()
            : null;
}

namespace ComprasMonitor.Domain.Connectors;

/// <summary>
/// Como o conector combina pesquisa remota (quando o portal aceita filtro por objeto) e análise
/// local do que foi coletado. Ver spec "três modos de utilização das palavras" — a pesquisa
/// remota é sempre uma otimização, nunca a única fonte de descoberta.
/// </summary>
public enum ConnectorMode
{
    RemoteSearch,
    LocalFilter,
    Hybrid
}

public sealed record ConnectorHealthResult(bool Healthy, string? Message, int? RecordsScanned);

/// <summary>
/// Conector de descoberta/coleta de oportunidades de um portal. Deliberadamente separado de
/// <see cref="IPortalConnector"/> (que continua mínimo e usado pelos 3 conectores existentes) —
/// esta interface é para os conectores novos (FIEMG/FIEB) que de fato implementam descoberta.
/// O conector só coleta e normaliza; deduplicação, hash, score e persistência são do núcleo
/// (OpportunitySyncService/RelevanceEngine/ChangeDetector no ComprasMonitor.Collector).
/// </summary>
public interface IOpportunityConnector
{
    ConnectorInfo Info { get; }
    ConnectorMode Mode { get; }

    /// <summary>Lista o que está disponível no portal agora (sem detalhe). As palavras com
    /// SearchRemote=true podem ser usadas para otimizar a consulta quando o portal suportar,
    /// mas o conector nunca deve depender só delas para achar oportunidades novas.</summary>
    Task<IReadOnlyList<NormalizedOpportunity>> DiscoverAsync(
        IReadOnlyList<EffectiveKeyword> keywords, CancellationToken cancellationToken);

    /// <summary>Busca o detalhe (itens, documentos, campos adicionais) de uma oportunidade já
    /// descoberta. Chamado só para candidatas (score preliminar >= limiar ou palavra genérica),
    /// nunca para todo o universo coletado. Idempotente.</summary>
    Task<NormalizedOpportunity> EnrichDetailAsync(
        NormalizedOpportunity opportunity, CancellationToken cancellationToken);

    /// <summary>Diagnóstico rápido: o portal está acessível e retornando o formato esperado?
    /// Usado pelo painel de saúde e pelo botão "Testar".</summary>
    Task<ConnectorHealthResult> HealthCheckAsync(CancellationToken cancellationToken);
}

using ComprasMonitor.Domain.Connectors;

namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Identidade externa de um <see cref="Process"/> em um portal específico. Um processo pode
/// ter uma fonte por portal (hoje: comprasgov via extensão, pncp via importação) — ver
/// docs/ARQUITETURA_CONECTORES.md. Coexiste, por ora, com os campos legados ComprasGovId/Pncp*
/// em Process; esses continuam sendo a fonte de verdade para os fluxos que já funcionam
/// (ex.: resolução de Process pelo ComprasGovId no endpoint de ingestão), e ProcessSource é
/// mantido em escrita dupla, ainda não lido por eles.
/// </summary>
public sealed class ProcessSource
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    /// <summary>Denormalizado de Process.CompanyId apenas para viabilizar o índice único
    /// (CompanyId, Portal, ExternalProcessId); nunca setado fora do upsert.</summary>
    public Guid CompanyId { get; set; }

    /// <summary>Código do portal — ver <see cref="PortalIds"/>. String livre por convenção do
    /// projeto (mesmo padrão de DomainValue/EndpointDefinition), nunca enum rígido.</summary>
    public string Portal { get; set; } = null!;

    /// <summary>Código do conector que mantém esta fonte — ver <see cref="ConnectorIds"/>.</summary>
    public string Connector { get; set; } = null!;

    public string ExternalProcessId { get; set; } = null!;
    public string? ExternalUrl { get; set; }
    public string? StatusPortal { get; set; }
    public DateTimeOffset? LastSyncAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

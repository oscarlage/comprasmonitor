namespace ComprasMonitor.Domain.Connectors;

/// <summary>
/// O que um conector sabe fazer. Nenhum campo é obrigatório — o resto do sistema precisa
/// funcionar com capabilities indisponíveis sem gerar erro. Só o necessário para o que está
/// implementado hoje; os demais métodos do documento de arquitetura multiportal (discovery,
/// sync, mensagens, propostas, ...) são trabalho futuro e não têm capability aqui até terem
/// implementação real — ver docs/ARQUITETURA_CONECTORES.md.
/// </summary>
public sealed record ConnectorCapabilities(
    bool ProcessDiscovery = false,
    bool AuthenticatedSession = false,
    bool Messages = false,
    bool Participants = false,
    bool Proposals = false,
    bool Items = false,
    bool Results = false);

public sealed record ConnectorInfo(string Portal, string ConnectorId, string DisplayName, ConnectorCapabilities Capabilities);

/// <summary>
/// Implementação técnica de acesso a um portal. Um mesmo <see cref="ConnectorInfo.Portal"/>
/// pode ter mais de um conector (ex.: comprasgov tem Open Data e Browser).
/// </summary>
public interface IPortalConnector
{
    ConnectorInfo Info { get; }

    /// <summary>Monta a URL de abertura do processo no portal a partir do id externo. Nunca
    /// hardcoded fora do conector correspondente.</summary>
    string GetProcessUrl(string externalProcessId);
}

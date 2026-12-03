namespace ComprasMonitor.Web.Pages.Shared;

/// <summary>Portal a exibir e, quando o processo já tem identidade externa naquele portal, o
/// link para abri-lo. Url nulo renderiza um badge apagado em vez de um link.</summary>
public sealed record PortalBadgeViewModel(string Portal, string? Url);

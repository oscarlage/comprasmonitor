namespace ComprasMonitor.Web.Pages.Shared;

/// <summary>Modelo do partial _EmptyState — estado vazio padronizado (ícone + título + descrição + ação opcional).</summary>
public sealed record EmptyStateModel(
    string Icon,
    string Title,
    string? Description = null,
    string? ActionText = null,
    string? ActionPage = null,
    Dictionary<string, string>? ActionRouteValues = null);

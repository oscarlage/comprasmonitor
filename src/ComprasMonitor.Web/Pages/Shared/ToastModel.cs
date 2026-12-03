namespace ComprasMonitor.Web.Pages.Shared;

/// <summary>Modelo do partial _Toast — apresenta uma mensagem de status já existente (TempData/StatusMessage) como toast.</summary>
public sealed record ToastModel(string? Message, bool IsError);

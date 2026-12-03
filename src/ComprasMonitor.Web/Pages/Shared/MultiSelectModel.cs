namespace ComprasMonitor.Web.Pages.Shared;

/// <summary>Seletor múltiplo (_MultiSelect): dropdown com caixas de seleção, enviado como o
/// parâmetro <see cref="Name"/> repetido (ex.: uf=SP&amp;uf=RJ). Nenhuma marcada = todas.</summary>
/// <param name="Limpa">Nome de outro seletor cujas marcações são desfeitas quando este muda
/// (ex.: trocar as UFs limpa as cidades).</param>
public sealed record MultiSelectModel(
    string Name,
    string Todas,
    IReadOnlyList<(string Value, string Label)> Opcoes,
    IReadOnlyCollection<string> Selecionadas,
    string? Vazio = null,
    string? Limpa = null);

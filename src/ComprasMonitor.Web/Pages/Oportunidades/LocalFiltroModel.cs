namespace ComprasMonitor.Web.Pages.Oportunidades;

/// <summary>Seletores de UF e cidade (_LocalFiltro): opções = valores presentes na lista atual
/// (cidades já restritas à UF escolhida).</summary>
public sealed record LocalFiltroModel(string? Uf, string? Cidade, IReadOnlyList<string> Ufs, IReadOnlyList<string> Cidades);

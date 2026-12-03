namespace ComprasMonitor.Web.Pages.Oportunidades;

/// <summary>Seletores de UFs e cidades (_LocalFiltro): opções = valores presentes na lista atual
/// (cidades já restritas às UFs escolhidas).</summary>
public sealed record LocalFiltroModel(IReadOnlyCollection<string> Uf, IReadOnlyCollection<string> Cidade, IReadOnlyList<string> Ufs, IReadOnlyList<string> Cidades);

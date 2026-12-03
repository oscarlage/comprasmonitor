namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Códigos de modalidade do identificador Compras.gov (posições 7–8 do ComprasGovId) com nome
/// confirmado contra a API oficial em 24/09/2026 (campo <c>modalidadeNome</c> de
/// 1_consultarContratacoes_PNCP_14133). Outros códigos testados (1, 2, 4, 8–14, 20, 22, 33,
/// 44) não tiveram ocorrência — ficam para a opção "Outro código" em vez de nome inventado.
/// </summary>
public static class ModalidadesCompra
{
    public sealed record Modalidade(int Codigo, string Nome);

    public static readonly IReadOnlyList<Modalidade> Conhecidas =
    [
        new(5, "Pregão Eletrônico"),
        new(3, "Concorrência Eletrônica"),
        new(6, "Dispensa"),
        new(7, "Inexigibilidade"),
    ];
}

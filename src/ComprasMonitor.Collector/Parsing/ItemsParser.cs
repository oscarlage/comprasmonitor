using System.Text.Json;

namespace ComprasMonitor.Collector.Parsing;

/// <summary>Item ou grupo bruto extraído da listagem/detalhamento (ver COMPRASGOV_API_MAPEADA.md §5.1).</summary>
public sealed record ParsedItem(
    int Numero,
    string Tipo,
    string Identificador,
    string? GrupoIdentificadorPai,
    string? Descricao,
    string? DescricaoDetalhada,
    int? QtdeItensDoGrupo,
    string? TipoItemCatalogo,
    string? Situacao,
    string? Fase,
    bool Homologado,
    string? SituacaoEnvioResultado,
    bool JulgHabEncerrada,
    int? NumeroSessaoJulgHab,
    bool PossuiDiligenciaFinalizada,
    bool PossuiOrcamentoSigiloso,
    bool ExigenciaConteudoNacional,
    bool ParticipacaoExclusivaMeEpp,
    string? TipoTratamentoDiferenciadoMeEpp,
    bool UtilizaMargemPreferencia,
    bool PriorizarAbertura,
    bool DisputaPorValorUnitario,
    int? QuantidadeSolicitada,
    string? UnidadeFornecimento,
    decimal? ValorEstimado,
    decimal? ValorEstimadoUnitario,
    decimal? ValorEstimadoTotal,
    string? TipoVariacaoMinimaEntreLances,
    decimal? VariacaoMinimaEntreLances,
    string? ResolucaoMargemPreferencia,
    int? QtdeAceita,
    int? QtdeAdjudicada);

/// <summary>
/// A estrutura exata de aninhamento da listagem de itens (§4.1) é HIPÓTESE — o formato
/// confirmado é apenas o conjunto de campos por item/grupo (§5.1). Este parser percorre
/// o JSON recursivamente à procura de objetos com "numero"+"tipo", em vez de assumir uma
/// forma fixa, e usa a profundidade de aninhamento para inferir o grupo pai de um item "S".
/// </summary>
public static class ItemsParser
{
    private static readonly string[] NestedArrayKeys = ["itens", "itensGrupo", "itensDoGrupo", "children", "grupos"];

    public static IReadOnlyList<ParsedItem> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var results = new List<ParsedItem>();
        Walk(document.RootElement, currentGroupIdentificador: null, results);
        return results;
    }

    /// <summary>Mescla os campos adicionais do detalhamento (§4.2) sobre um item já conhecido.</summary>
    public static ParsedItem MergeDetalhamento(ParsedItem item, string detalhamentoJson)
    {
        using var document = JsonDocument.Parse(detalhamentoJson);
        var root = document.RootElement;

        return item with
        {
            DescricaoDetalhada = root.GetString("descricaoDetalhada") ?? item.DescricaoDetalhada,
            UnidadeFornecimento = root.GetString("unidadeFornecimento") ?? item.UnidadeFornecimento,
            TipoVariacaoMinimaEntreLances = root.GetString("tipoVariacaoMinimaEntreLances") ?? item.TipoVariacaoMinimaEntreLances,
            VariacaoMinimaEntreLances = root.GetDecimal("variacaoMinimaEntreLances") ?? item.VariacaoMinimaEntreLances,
        };
    }

    private static void Walk(JsonElement element, string? currentGroupIdentificador, List<ParsedItem> results)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                    Walk(child, currentGroupIdentificador, results);
                break;

            case JsonValueKind.Object:
                string? groupForChildren = currentGroupIdentificador;

                if (element.GetInt("numero") is { } numero && element.GetString("tipo") is { } tipo)
                {
                    var identificador = element.GetString("identificador") ?? numero.ToString();
                    var parsed = new ParsedItem(
                        Numero: numero,
                        Tipo: tipo,
                        Identificador: identificador,
                        GrupoIdentificadorPai: tipo == "S" ? currentGroupIdentificador : null,
                        Descricao: element.GetString("descricao"),
                        DescricaoDetalhada: null,
                        QtdeItensDoGrupo: element.GetInt("qtdeItensDoGrupo"),
                        TipoItemCatalogo: element.GetString("tipoItemCatalogo"),
                        Situacao: element.GetString("situacao"),
                        Fase: element.GetString("fase"),
                        Homologado: element.GetBool("homologado"),
                        SituacaoEnvioResultado: element.GetString("situacaoEnvioResultado"),
                        JulgHabEncerrada: element.GetBool("julgHabEncerrada"),
                        NumeroSessaoJulgHab: element.GetInt("numeroSessaoJulgHab"),
                        PossuiDiligenciaFinalizada: element.GetBool("possuiDiligenciaFinalizada"),
                        PossuiOrcamentoSigiloso: element.GetBool("possuiOrcamentoSigiloso"),
                        ExigenciaConteudoNacional: element.GetBool("exigenciaConteudoNacional"),
                        ParticipacaoExclusivaMeEpp: element.GetBool("participacaoExclusivaMeEppOuEquiparadas"),
                        TipoTratamentoDiferenciadoMeEpp: element.GetString("tipoTratamentoDiferenciadoMeEpp"),
                        UtilizaMargemPreferencia: element.GetBool("utilizaMargemPreferencia"),
                        PriorizarAbertura: element.GetBool("priorizarAbertura"),
                        DisputaPorValorUnitario: element.GetBool("disputaPorValorUnitario"),
                        QuantidadeSolicitada: element.GetInt("quantidadeSolicitada"),
                        UnidadeFornecimento: null,
                        ValorEstimado: element.GetDecimal("valorEstimado"),
                        ValorEstimadoUnitario: element.GetDecimal("valorEstimadoUnitario"),
                        ValorEstimadoTotal: element.GetDecimal("valorEstimadoTotal"),
                        TipoVariacaoMinimaEntreLances: null,
                        VariacaoMinimaEntreLances: null,
                        ResolucaoMargemPreferencia: element.GetString("resolucaoMargemPreferencia"),
                        QtdeAceita: element.GetInt("qtdeAceitaSrp"),
                        QtdeAdjudicada: element.GetInt("qtdeAdjudicadaSrp"));

                    results.Add(parsed);

                    if (tipo == "G")
                        groupForChildren = identificador;
                }

                foreach (var property in element.EnumerateObject())
                {
                    if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                        Walk(property.Value, groupForChildren, results);
                }
                break;
        }
    }
}

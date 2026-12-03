using System.Text.Json;

namespace ComprasMonitor.Collector.Parsing;

/// <summary>
/// "Informações adicionais da compra" — GET .../compras/{id}/responsavel-operacao-compra
/// (fora de /public/, mas observado retornando 200 sem cookie de sessão, igual às demais
/// rotas). Endpoint novo, mapeado em 15/09/2026 só pela tela renderizada no navegador — o
/// JSON bruto ainda não foi inspecionado diretamente, então os nomes de campo abaixo são
/// HIPÓTESE (várias chaves candidatas tentadas via GetStringAny; nunca lança se nenhuma
/// bater). Ajustar assim que uma captura real com o JSON bruto for revisada.
/// </summary>
public sealed record ParsedResponsavelOperacao(
    string? TipoObjeto,
    string? PeriodoPropostaInicioTexto,
    string? PeriodoPropostaFimTexto,
    string? DataPrevistaAberturaSessaoTexto,
    string? ResponsavelNome,
    string? UfUasg,
    string? NumeroControlePncp);

public static class ResponsavelOperacaoParser
{
    public static ParsedResponsavelOperacao Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        return new ParsedResponsavelOperacao(
            TipoObjeto: root.GetStringAny("tipoObjeto", "tipoObjetoNome", "descricaoTipoObjeto"),
            PeriodoPropostaInicioTexto: root.GetStringAny("dataInicioProposta", "dataAberturaPropostaTexto", "dataInicioEntregaProposta"),
            PeriodoPropostaFimTexto: root.GetStringAny("dataFimProposta", "dataEncerramentoPropostaTexto", "dataFimEntregaProposta"),
            DataPrevistaAberturaSessaoTexto: root.GetStringAny("dataPrevistaAberturaSessaoPublica", "dataAberturaSessaoPublica", "dataSessaoPublica"),
            ResponsavelNome: root.GetStringAny("responsavelDesignado", "nomeResponsavel", "responsavelOperacao"),
            UfUasg: root.GetStringAny("ufUasg", "uf", "siglaUf"),
            NumeroControlePncp: root.GetStringAny("idContratacaoPncp", "numeroControlePNCP", "numeroControlePncp"));
    }
}

using System.Text.Json;

namespace ComprasMonitor.Collector.Parsing;

/// <summary>Proposta de um participante para um item/grupo (ver COMPRASGOV_API_MAPEADA.md §5.2).</summary>
public sealed record ParsedProposal(
    string ParticipanteIdentificacao,
    string ParticipanteNome,
    string? ParticipanteTipo,
    string? ParticipanteUf,
    int? QuantidadeOfertada,
    string? MarcaFabricante,
    string? ModeloVersao,
    decimal? ValorInicialInformado,
    decimal? ValorInicialUnitario,
    decimal? ValorInicialTotal,
    decimal? ValorFinalInformado,
    decimal? ValorFinalUnitario,
    decimal? ValorFinalTotal,
    decimal? ValorNegociadoInformado,
    decimal? ValorNegociadoUnitario,
    decimal? ValorNegociadoTotal,
    string? Situacao,
    int? Classificacao,
    string? MotivoDesclassificacao,
    bool EmpatadoComoMelhorClassificado,
    string? SituacaoFaseFechada,
    string? SituacaoUltimaSolicitacaoAnexos,
    string? SituacaoUltimaDiligencia,
    bool DeclaracaoMeEpp,
    bool DeclaracaoProgramasIntegridade,
    string? DeclaracaoEquidadeGenero,
    bool DeclaracaoConteudoNacional);

/// <summary>
/// A resposta é o objeto do item/grupo com o array `propostasItem[]` (§4.3) — todos os
/// participantes numa única chamada, sem precisar iterar CNPJ por CNPJ.
/// </summary>
public static class PropostasParser
{
    public static IReadOnlyList<ParsedProposal> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var propostas = root.ValueKind == JsonValueKind.Array
            ? root.EnumerateArray()
            : root.GetArray("propostasItem");

        var results = new List<ParsedProposal>();
        foreach (var p in propostas)
        {
            var participante = p.GetObject("participante");
            var valorInicial = p.GetObject("valores")?.GetObject("valorPropostaInicial");
            var valorFinal = p.GetObject("valores")?.GetObject("valorPropostaInicialOuLances");
            var valorNegociado = p.GetObject("valores")?.GetObject("valorNegociado");
            var calculadoInicial = valorInicial?.GetObject("valorCalculado");
            var calculadoFinal = valorFinal?.GetObject("valorCalculado");
            var calculadoNegociado = valorNegociado?.GetObject("valorCalculado");

            if (participante is not { } part || part.GetString("identificacao") is not { } identificacao)
                continue;

            results.Add(new ParsedProposal(
                ParticipanteIdentificacao: identificacao,
                ParticipanteNome: part.GetString("nome") ?? identificacao,
                ParticipanteTipo: part.GetString("tipo"),
                ParticipanteUf: part.GetObject("endereco")?.GetString("uf"),
                QuantidadeOfertada: p.GetInt("quantidadeOfertada"),
                MarcaFabricante: p.GetString("marcaFabricante"),
                ModeloVersao: p.GetString("modeloVersao"),
                ValorInicialInformado: valorInicial?.GetDecimal("valorInformado"),
                ValorInicialUnitario: calculadoInicial?.GetDecimal("valorUnitario"),
                ValorInicialTotal: calculadoInicial?.GetDecimal("valorTotal"),
                ValorFinalInformado: valorFinal?.GetDecimal("valorInformado"),
                ValorFinalUnitario: calculadoFinal?.GetDecimal("valorUnitario"),
                ValorFinalTotal: calculadoFinal?.GetDecimal("valorTotal"),
                ValorNegociadoInformado: valorNegociado?.GetDecimal("valorInformado"),
                ValorNegociadoUnitario: calculadoNegociado?.GetDecimal("valorUnitario"),
                ValorNegociadoTotal: calculadoNegociado?.GetDecimal("valorTotal"),
                Situacao: p.GetString("situacao"),
                Classificacao: p.GetInt("classificacao"),
                MotivoDesclassificacao: p.GetString("motivoDesclassificacao"),
                EmpatadoComoMelhorClassificado: p.GetBool("empatadoComoMelhorClassificado"),
                SituacaoFaseFechada: p.GetString("situacaoNaFaseFechadaModoAbertoFechado"),
                SituacaoUltimaSolicitacaoAnexos: p.GetString("situacaoUltimaSolicitacaoAnexos"),
                SituacaoUltimaDiligencia: p.GetString("situacaoUltimaDiligencia"),
                DeclaracaoMeEpp: p.GetBool("declaracaoMeEpp"),
                DeclaracaoProgramasIntegridade: p.GetBool("declaracaoProgramasIntegridade"),
                DeclaracaoEquidadeGenero: p.GetString("declaracaoEquidadeGenero"),
                DeclaracaoConteudoNacional: p.GetBool("declaracaoConteudoNacional")));
        }

        return results;
    }
}

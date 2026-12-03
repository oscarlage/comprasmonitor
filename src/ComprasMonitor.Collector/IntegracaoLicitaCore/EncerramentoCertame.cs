using System.Globalization;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

public sealed record ItemResultado(string Numero, string? Fornecedor, decimal? ValorUnitario, decimal? ValorTotal, string? Situacao);

public sealed record ResultadoEncerramento(string Situacao, DateTimeOffset? EncerradoEm, IReadOnlyList<ItemResultado> Itens, string Hash);

/// <summary>
/// Detecta o encerramento do CERTAME no portal (não da Oportunidade, decisão O9): só vira a novidade "Certame
/// encerrado", grava <c>CertameEncerradoEm</c> (base do teto de dias) e nunca encerra o acompanhamento.
/// Só entra sinal confirmado (K1): na API oficial do Compras.gov o certame está encerrado quando TODO item tem
/// resultado publicado. Os códigos de situação final (<c>SituacaoCompraItem</c>), a situação da compra no PNCP e os
/// status da FIEB ainda não foram confirmados contra respostas reais — por isso esses portais não detectam
/// encerramento e o teto conta da sessão. A situação enviada é sempre "encerrado": "homologado" etc. só quando o
/// código for confirmado.
/// </summary>
public static class EncerramentoCertame
{
    public const int MaxItens = 500;

    public static ResultadoEncerramento? Avaliar(IReadOnlyCollection<ItemOficial> itens)
    {
        if (itens.Count == 0 || itens.Any(i => !i.TemResultado))
            return null;

        var resultado = itens
            .OrderBy(i => i.NumeroItemCompra ?? i.NumeroItemPncp ?? int.MaxValue).ThenBy(i => i.IdCompraItem, StringComparer.Ordinal)
            .Take(MaxItens)
            .Select(i => new ItemResultado(
                (i.NumeroItemCompra ?? i.NumeroItemPncp)?.ToString(CultureInfo.InvariantCulture) ?? i.IdCompraItem,
                i.FornecedorNome, i.ValorUnitarioResultado, i.ValorTotalResultado, i.SituacaoCompraItemNome))
            .ToList();

        var texto = string.Join('\n', resultado.Select(r =>
            string.Join('|', r.Numero, r.Fornecedor, r.ValorUnitario?.ToString(CultureInfo.InvariantCulture),
                r.ValorTotal?.ToString(CultureInfo.InvariantCulture), r.Situacao)));
        return new ResultadoEncerramento("encerrado", itens.Max(i => i.DataResultado), resultado, PayloadCertame.Sha256Hex("encerrado\n" + texto));
    }
}

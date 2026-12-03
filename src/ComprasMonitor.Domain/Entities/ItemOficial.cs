namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Item e resultado consultados na API oficial de dados abertos do Compras.gov.br
/// (dadosabertos.compras.gov.br, módulo 07 - Contratações/PNCP 14133/2021). Deliberadamente
/// SEPARADO de <see cref="ProcessItem"/>: a numeração de item dessa API (PNCP) não tem
/// correspondência confirmada com a numeração usada pelo sistema cnetmobile (capturada pela
/// extensão) — grupos lá são negativos, aqui `NumeroGrupo` é um campo próprio. Tentar casar
/// os dois por número arriscaria misturar itens diferentes sob a mesma linha.
///
/// Cobre só itens e resultado final (fornecedor vencedor, valor homologado) — NÃO cobre
/// propostas de todos os participantes durante a disputa nem mensagens/chat, que a API
/// oficial não expõe; essas continuam exclusivas da extensão.
/// </summary>
public sealed class ItemOficial
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    /// <summary>Chave natural da API (idCompraItem) — única por processo.</summary>
    public required string IdCompraItem { get; set; }

    public int? NumeroItemCompra { get; set; }
    public int? NumeroItemPncp { get; set; }
    public int? NumeroGrupo { get; set; }

    public string? DescricaoResumida { get; set; }
    public string? DescricaoDetalhada { get; set; }

    /// <summary>Código bruto do portal. Nunca enum.</summary>
    public string? SituacaoCompraItem { get; set; }
    public string? SituacaoCompraItemNome { get; set; }

    public decimal? Quantidade { get; set; }
    public decimal? ValorUnitarioEstimado { get; set; }
    public decimal? ValorTotalEstimado { get; set; }

    public bool TemResultado { get; set; }
    public string? FornecedorCodigo { get; set; }
    public string? FornecedorNome { get; set; }
    public decimal? QuantidadeResultado { get; set; }
    public decimal? ValorUnitarioResultado { get; set; }
    public decimal? ValorTotalResultado { get; set; }
    public DateTimeOffset? DataResultado { get; set; }

    public DateTimeOffset? DataAtualizacaoPncp { get; set; }
    public DateTimeOffset ConsultadoEm { get; set; }
}

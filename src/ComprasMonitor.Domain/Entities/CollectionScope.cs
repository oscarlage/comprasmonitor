namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Abrangência da coleta de oportunidades — restringe o que os conectores gravam por localidade
/// (regiões, UFs, cidades) e esfera. Uma por empresa, como as palavras-chave; a linha com
/// CompanyId nulo é o modelo copiado para empresas novas. Listas vazias = sem restrição naquela
/// dimensão. Aplicada em OpportunitySyncService logo depois da descoberta (ver
/// CollectionScopeFilter / AbrangenciaColeta).
/// </summary>
public sealed class CollectionScope
{
    public Guid Id { get; set; }

    /// <summary>Nulo = modelo inicial (não usado na coleta).</summary>
    public Guid? CompanyId { get; set; }

    /// <summary>Nomes de RegioesBrasil (Norte, Nordeste, Centro-Oeste, Sudeste, Sul).</summary>
    public string[] Regioes { get; set; } = [];

    /// <summary>Siglas de UF.</summary>
    public string[] Ufs { get; set; } = [];

    /// <summary>Cidades no formato "Nome/UF" (o nome sozinho é ambíguo entre estados).</summary>
    public string[] Cidades { get; set; } = [];

    /// <summary>Nomes de <see cref="OpportunitySphere"/>.</summary>
    public string[] Esferas { get; set; } = [];

    /// <summary>Com esferas restritas, mantém as oportunidades sem esfera informada (murais das
    /// federações, SENAI/SESI — não são órgãos públicos).</summary>
    public bool IncluirSemEsfera { get; set; } = true;

    /// <summary>Com localidade restrita, mantém as oportunidades sem UF informada.</summary>
    public bool IncluirSemLocal { get; set; } = true;

    public DateTimeOffset UpdatedAt { get; set; }
}

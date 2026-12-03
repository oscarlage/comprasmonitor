namespace ComprasMonitor.Domain.Entities;

public sealed class Company
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string Document { get; set; }

    /// <summary>Nomes fantasia/variações pelas quais a empresa pode ser citada no chat do
    /// certame, além da razão social (Name) e do CNPJ (Document) — ver MencaoDetector.</summary>
    public string[] Aliases { get; set; } = [];

    /// <summary>Slug da ficha da empresa no plugin licitacoes do Cowork (ex.: "seger", "lmr").
    /// Vazio = a empresa não envia processos para análise (ver ProcessAnalysis).</summary>
    public string? CoworkSlug { get; set; }

    /// <summary>Preenchido nas empresas de demonstração: aponta a empresa real cujos processos
    /// selecionados foram copiados (snapshot) para cá. Empresas demo não são sincronizadas
    /// pelos serviços de fundo. Ver TrialDemo.</summary>
    public Guid? DemoOfCompanyId { get; set; }

    public ICollection<User> Users { get; set; } = new List<User>();
    public ICollection<Process> Processes { get; set; } = new List<Process>();
}

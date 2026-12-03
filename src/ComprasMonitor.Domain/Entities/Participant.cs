namespace ComprasMonitor.Domain.Entities;

public sealed class Participant
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    /// <summary>CNPJ/CPF sem formatação.</summary>
    public required string Identificacao { get; set; }
    public required string Nome { get; set; }

    /// <summary>Código bruto: "J" observado.</summary>
    public string? Tipo { get; set; }
    public string? Uf { get; set; }

    public ICollection<Proposal> Proposals { get; set; } = new List<Proposal>();
}

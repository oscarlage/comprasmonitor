namespace ComprasMonitor.Domain.Entities;

public enum AssignmentRole
{
    Vendedor,
    Gerente,
    Observador
}

/// <summary>
/// Quem responde por um processo. Um processo tem no máximo um vendedor "principal"
/// (ver índice filtrado em ComprasMonitorDbContext) — é para quem vai o alerta crítico
/// antes de qualquer escalonamento.
/// </summary>
public sealed class ProcessAssignment
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    public Guid UserId { get; set; }
    public User? User { get; set; }

    public AssignmentRole Papel { get; set; }
    public bool Principal { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

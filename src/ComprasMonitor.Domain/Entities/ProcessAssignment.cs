namespace ComprasMonitor.Domain.Entities;

public enum AssignmentRole
{
    Vendedor,
    Gerente,
    Observador
}

/// <summary>
/// Quem responde por um processo. Um processo pode ter mais de um responsável
/// (vários vendedores, por exemplo) — todos recebem o alerta conforme o papel. Só é
/// elegível um usuário já cadastrado no sistema com e-mail e ao menos um telefone
/// (ver User.Telefones); essa checagem é feita na tela de atribuição, não no banco.
/// </summary>
public sealed class ProcessAssignment
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    public Guid UserId { get; set; }
    public User? User { get; set; }

    public AssignmentRole Papel { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

namespace ComprasMonitor.Domain.Entities;

public enum UserRole
{
    Admin,
    Member
}

public sealed class User
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }

    public required string Name { get; set; }
    public required string Email { get; set; }
    public required string PasswordHash { get; set; }
    public UserRole Role { get; set; } = UserRole.Member;
    public bool Active { get; set; } = true;

    /// <summary>
    /// Telefones de contato (E.164), independentes dos canais de notificação
    /// verificados (ver NotificationChannel). Usados para exigir cadastro completo
    /// (e-mail + telefone) antes de tornar o usuário elegível como responsável de
    /// um processo — ver ProcessAssignment.
    /// </summary>
    public string[] Telefones { get; set; } = [];
}

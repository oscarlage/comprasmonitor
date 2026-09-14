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
}

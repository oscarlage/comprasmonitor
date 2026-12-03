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

    /// <summary>
    /// Gerente comercial: responsável por todos os vendedores da empresa, recebe todo
    /// alerta crítico/alto e é quem recebe o alerta de um processo sem responsável
    /// atribuído (ver módulo de alertas). Independente de <see cref="Role"/> — não é
    /// uma permissão de sistema, é uma designação de negócio; mais de um usuário pode
    /// ser gerente comercial.
    /// </summary>
    public bool GerenteComercial { get; set; }

    /// <summary>Convite de demonstração (trial): acesso somente leitura à empresa demo,
    /// válido até este instante. Nulo para usuários comuns. Ver TrialDemo.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>Identidade no AuthCore (claim <c>sub</c>), gravada no primeiro login por lá.
    /// Depois disso o vínculo é por ela, não mais pelo e-mail.</summary>
    public string? AuthcoreIdentityId { get; set; }
}

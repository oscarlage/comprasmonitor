namespace ComprasMonitor.Domain.Entities;

public enum AlertSeverity
{
    Baixo,
    Medio,
    Alto,
    Critico
}

/// <summary>
/// O que alertar e para quem, por empresa. `Evento` é uma string livre (catálogo em
/// evolução — ver DefaultAlertRules), nunca um enum fixo: novos eventos devem poder
/// ser adicionados sem migração de schema.
/// </summary>
public sealed class AlertRule
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }

    public required string Evento { get; set; }
    public AlertSeverity Severidade { get; set; }

    public bool NotificarVendedor { get; set; }
    public bool NotificarGerente { get; set; }

    /// <summary>Tipos de canal (ex.: "telegram", "email") aceitos para este evento.</summary>
    public string[] Canais { get; set; } = [];

    public bool IgnoraSilencio { get; set; }
    public bool Ativo { get; set; } = true;
}

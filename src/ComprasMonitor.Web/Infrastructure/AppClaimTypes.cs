namespace ComprasMonitor.Web.Infrastructure;

public static class AppClaimTypes
{
    public const string CompanyId = "company_id";
    /// <summary>Presente só em sessões de convite trial: instante (ISO 8601) de expiração.</summary>
    public const string TrialExpiresAt = "trial_expires_at";
}

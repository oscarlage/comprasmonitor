using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// O que toda empresa nova recebe junto com o primeiro administrador: canal "Sistema" verificado e
/// o catálogo padrão de regras de alerta. Usado pelo cadastro público e pelo provisionamento do
/// BillingCore — as duas portas de entrada criam a mesma empresa.
/// </summary>
public static class EmpresaInicial
{
    public static void Adicionar(ComprasMonitorDbContext db, Company company, User admin)
    {
        db.Companies.Add(company);
        db.Users.Add(admin);

        db.NotificationChannels.Add(new NotificationChannel
        {
            Id = Guid.NewGuid(),
            UserId = admin.Id,
            Tipo = NotificationChannelType.Sistema,
            Endereco = "",
            Verificado = true,
            Ativo = true,
            CreatedAt = DateTimeOffset.UtcNow,
        });

        foreach (var rule in DefaultAlertRules.Catalog)
        {
            db.AlertRules.Add(new AlertRule
            {
                Id = Guid.NewGuid(),
                CompanyId = company.Id,
                Evento = rule.Evento,
                Severidade = rule.Severidade,
                NotificarVendedor = rule.NotificarVendedor,
                NotificarGerente = rule.NotificarGerente,
                Canais = rule.Canais,
                IgnoraSilencio = rule.IgnoraSilencio,
            });
        }
    }
}

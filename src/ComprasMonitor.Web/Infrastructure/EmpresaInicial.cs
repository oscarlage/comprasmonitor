using Microsoft.EntityFrameworkCore;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// O que toda empresa nova recebe junto com o primeiro administrador: canal "Sistema" verificado e
/// o catálogo padrão de regras de alerta, e a cópia do modelo de coleta (palavras-chave e
/// abrangência com CompanyId nulo) para a empresa já começar coletando. Usado pelo cadastro público e pelo provisionamento do
/// BillingCore — as duas portas de entrada criam a mesma empresa.
/// </summary>
public static class EmpresaInicial
{
    public static async Task AdicionarAsync(ComprasMonitorDbContext db, Company company, User admin, CancellationToken ct = default)
    {
        Adicionar(db, company, admin);
        await CopiarModeloColetaAsync(db, company.Id, ct);
    }

    /// <summary>Copia as linhas do modelo (CompanyId nulo) para a empresa. Leitura do modelo com
    /// IgnoreQueryFilters; o que é gravado leva o CompanyId da empresa nova.</summary>
    public static async Task CopiarModeloColetaAsync(ComprasMonitorDbContext db, Guid companyId, CancellationToken ct = default)
    {
        var agora = DateTimeOffset.UtcNow;
        var palavras = await db.ConnectorKeywords.IgnoreQueryFilters().AsNoTracking()
            .Include(k => k.Aliases).Where(k => k.CompanyId == null).ToListAsync(ct);
        foreach (var k in palavras)
        {
            var copia = new ConnectorKeyword
            {
                Id = Guid.NewGuid(), CompanyId = companyId, ConnectorId = k.ConnectorId, Keyword = k.Keyword,
                NormalizedKeyword = k.NormalizedKeyword, Active = k.Active, KeywordType = k.KeywordType, MatchType = k.MatchType,
                Weight = k.Weight, SearchRemote = k.SearchRemote, ClassifyLocal = k.ClassifyLocal, ScopeObject = k.ScopeObject,
                ScopeTitle = k.ScopeTitle, ScopeDescription = k.ScopeDescription, ScopeItems = k.ScopeItems,
                ScopeDocuments = k.ScopeDocuments, ContextoConfirma = k.ContextoConfirma, ContextoDescarta = k.ContextoDescarta,
                ExigeContexto = k.ExigeContexto, CreatedAt = agora, UpdatedAt = agora,
            };
            foreach (var a in k.Aliases)
                copia.Aliases.Add(new ConnectorKeywordAlias { Id = Guid.NewGuid(), Alias = a.Alias, NormalizedAlias = a.NormalizedAlias, Active = a.Active });
            db.ConnectorKeywords.Add(copia);
        }

        var modelo = await db.CollectionScopes.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(s => s.CompanyId == null, ct);
        if (modelo is not null)
        {
            db.CollectionScopes.Add(new CollectionScope
            {
                Id = Guid.NewGuid(), CompanyId = companyId, Regioes = modelo.Regioes, Ufs = modelo.Ufs, Cidades = modelo.Cidades,
                Esferas = modelo.Esferas, IncluirSemEsfera = modelo.IncluirSemEsfera, IncluirSemLocal = modelo.IncluirSemLocal, UpdatedAt = agora,
            });
        }
    }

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

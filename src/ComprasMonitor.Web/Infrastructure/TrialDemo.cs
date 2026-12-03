using System.Security.Cryptography;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Convites de demonstração (trial): cada empresa real tem uma empresa demo associada
/// (<see cref="Company.DemoOfCompanyId"/>) com uma cópia estática (snapshot) dos processos
/// escolhidos pelo admin. Os convidados entram nessa empresa demo, somente leitura, por
/// <see cref="Duracao"/> — nunca veem a empresa real. A empresa demo não é sincronizada
/// pelos serviços de fundo; o snapshot só muda quando o admin o atualiza.
/// </summary>
public static class TrialDemo
{
    public static readonly TimeSpan Duracao = TimeSpan.FromHours(24);
    public const string EmailDomain = "demo.comprasmonitor";

    /// <summary>Áreas de configuração escondidas e bloqueadas para convidados.</summary>
    public static readonly string[] AreasBloqueadas = ["/Usuarios", "/Conectores", "/Empresa"];

    public static async Task<Company> GarantirEmpresaDemoAsync(ComprasMonitorDbContext db, Company origem, CancellationToken ct)
    {
        var demo = await db.Companies.FirstOrDefaultAsync(c => c.DemoOfCompanyId == origem.Id, ct);
        if (demo is not null)
            return demo;

        demo = new Company
        {
            Id = Guid.NewGuid(),
            Name = "Empresa Demonstração",
            Document = $"DEMO-{origem.Id:N}",
            DemoOfCompanyId = origem.Id,
        };
        db.Companies.Add(demo);
        await db.SaveChangesAsync(ct);
        return demo;
    }

    /// <summary>Gera um usuário convidado com senha aleatória. Devolve o usuário e a senha em
    /// claro — exibida uma única vez ao admin, nunca persistida.</summary>
    public static async Task<(User User, string Senha)> CriarConviteAsync(ComprasMonitorDbContext db, Company demo, string? nome, CancellationToken ct)
    {
        var codigo = RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 6);
        var senha = RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789", 10);
        var user = new User
        {
            Id = Guid.NewGuid(),
            CompanyId = demo.Id,
            Name = string.IsNullOrWhiteSpace(nome) ? $"Convidado {codigo}" : nome.Trim(),
            Email = $"trial-{codigo}@{EmailDomain}",
            PasswordHash = string.Empty,
            Role = UserRole.Member,
            Active = true,
            ExpiresAt = DateTimeOffset.UtcNow.Add(Duracao),
        };
        user.PasswordHash = new PasswordHasher<User>().HashPassword(user, senha);
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return (user, senha);
    }

    /// <summary>Remove os convidados expirados (de qualquer empresa demo).</summary>
    public static Task<int> RemoverExpiradosAsync(ComprasMonitorDbContext db, CancellationToken ct)
    {
        var agora = DateTimeOffset.UtcNow;
        return db.Users.IgnoreQueryFilters()
            .Where(u => u.ExpiresAt != null && u.ExpiresAt < agora)
            .ExecuteDeleteAsync(ct);
    }

    /// <summary>Substitui o conteúdo da empresa demo por uma cópia dos processos indicados
    /// (lidos de <paramref name="db"/>, escopado na empresa real) com itens, participantes,
    /// propostas, mensagens, informativos, documentos, agenda e histórico de coletas.</summary>
    public static async Task AtualizarSnapshotAsync(ComprasMonitorDbContext db, Guid origemCompanyId, Guid demoId, IReadOnlyCollection<Guid> processIds, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LimparAsync(db, demoId, ct);

        var ids = processIds.ToList();
        var linhas = new List<object>();
        linhas.AddRange(await db.Processes.AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(ct));
        linhas.AddRange(await db.ProcessSources.AsNoTracking().Where(x => ids.Contains(x.ProcessId)).ToListAsync(ct));
        linhas.AddRange(await db.ProcessItems.AsNoTracking().Where(x => ids.Contains(x.ProcessId)).ToListAsync(ct));
        linhas.AddRange(await db.Participants.AsNoTracking().Where(x => ids.Contains(x.ProcessId)).ToListAsync(ct));
        linhas.AddRange(await db.Proposals.AsNoTracking().Where(x => ids.Contains(x.ProcessId)).ToListAsync(ct));
        linhas.AddRange(await db.ProposalHistories.AsNoTracking().Where(x => ids.Contains(x.Proposal!.ProcessId)).ToListAsync(ct));
        linhas.AddRange(await db.Messages.AsNoTracking().Where(x => ids.Contains(x.ProcessId)).ToListAsync(ct));
        linhas.AddRange(await db.AgendaEventos.AsNoTracking().Where(x => ids.Contains(x.ProcessId)).ToListAsync(ct));
        linhas.AddRange(await db.Informativos.AsNoTracking().Where(x => ids.Contains(x.ProcessId)).ToListAsync(ct));
        linhas.AddRange(await db.ProcessDocuments.AsNoTracking().Where(x => ids.Contains(x.ProcessId)).ToListAsync(ct));
        linhas.AddRange(await db.ItensOficiais.AsNoTracking().Where(x => ids.Contains(x.ProcessId)).ToListAsync(ct));
        linhas.AddRange(await db.SyncRuns.AsNoTracking().Where(x => ids.Contains(x.ProcessId)).ToListAsync(ct));

        // Fase 1: novo Id para cada linha. Fase 2: reaponta as FKs pelo mapa (a empresa real
        // vira a demo); FK para algo fora da cópia (usuário, requisição bruta) vira nula.
        var mapa = new Dictionary<Guid, Guid> { [origemCompanyId] = demoId };
        foreach (var linha in linhas)
        {
            var pk = db.Model.FindEntityType(linha.GetType())!.FindPrimaryKey()!.Properties.Single().PropertyInfo!;
            var novo = Guid.NewGuid();
            mapa[(Guid)pk.GetValue(linha)!] = novo;
            pk.SetValue(linha, novo);
        }
        var novosIds = mapa.Values.ToHashSet();
        foreach (var linha in linhas)
        {
            // Colunas Guid que referenciam a cópia sem FK mapeada (ex.: ProcessSource.CompanyId).
            foreach (var prop in db.Model.FindEntityType(linha.GetType())!.GetProperties().Where(p => !p.IsPrimaryKey()))
            {
                if (prop.PropertyInfo?.GetValue(linha) is Guid valor && mapa.TryGetValue(valor, out var novo))
                    prop.PropertyInfo.SetValue(linha, novo);
            }
            foreach (var fk in db.Model.FindEntityType(linha.GetType())!.GetForeignKeys())
            {
                foreach (var prop in fk.Properties)
                {
                    var info = prop.PropertyInfo!;
                    if (info.GetValue(linha) is not Guid valor)
                        continue;
                    if (novosIds.Contains(valor))
                        continue;
                    if (prop.IsNullable)
                        info.SetValue(linha, null);
                    else
                        throw new InvalidOperationException($"{linha.GetType().Name}.{prop.Name} aponta para fora da cópia.");
                }
            }
        }

        db.AddRange(linhas);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static async Task LimparAsync(ComprasMonitorDbContext db, Guid demoId, CancellationToken ct)
    {
        await db.AlertDeliveries.IgnoreQueryFilters().Where(x => x.Alert!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.Alerts.IgnoreQueryFilters().Where(x => x.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.ProcessAssignments.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.ProposalHistories.IgnoreQueryFilters().Where(x => x.Proposal!.Process!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.Proposals.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.AgendaEventos.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.SubstituidoPorId, (Guid?)null), ct);
        await db.AgendaEventos.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.Messages.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.Informativos.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.ProcessDocuments.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.ItensOficiais.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.SyncRuns.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.ApiRequests.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.Participants.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.ProcessItems.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ParentItemId, (Guid?)null), ct);
        await db.ProcessItems.IgnoreQueryFilters().Where(x => x.Process!.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.ProcessSources.IgnoreQueryFilters().Where(x => x.CompanyId == demoId).ExecuteDeleteAsync(ct);
        await db.Processes.IgnoreQueryFilters().Where(x => x.CompanyId == demoId).ExecuteDeleteAsync(ct);
    }
}

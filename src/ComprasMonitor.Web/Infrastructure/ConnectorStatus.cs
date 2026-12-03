using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Status agregado do Browser Connector para a empresa atual — ver docs/ARQUITETURA_CONECTORES.md.
/// Deliberadamente não inclui "sessão Compras.gov válida/expirada" nem CNPJ conectado: hoje não
/// há sinal confiável para isso (capturas fora do escopo mapeado nunca são persistidas), e
/// fingir esse dado violaria a regra de nunca reportar capability sem suporte real.
/// </summary>
public sealed record ConnectorStatusViewModel(
    bool BrowserConnectorOnline,
    DateTimeOffset? UltimaComunicacao,
    DateTimeOffset? UltimaSincronizacaoComSucesso,
    int ChavesAtivas);

public static class ConnectorStatus
{
    /// <summary>Folga sobre o ciclo de 30 min do alarme de badge da extensão
    /// (browser-extension/background.js) — acima disso, consideramos o connector offline.</summary>
    private static readonly TimeSpan OnlineThreshold = TimeSpan.FromMinutes(35);

    public static async Task<ConnectorStatusViewModel> ForCompanyAsync(ComprasMonitorDbContext db, CancellationToken cancellationToken = default)
    {
        // Max() sobre DateTimeOffset não traduz em todo provider (ex.: SQLite, usado nos
        // testes) — materializa a lista (pequena, por tenant) e agrega em memória.
        var horariosChavesAtivas = await db.ApiKeys.Where(k => k.RevokedAt == null)
            .Select(k => k.LastUsedAt).ToListAsync(cancellationToken);
        var chavesAtivas = horariosChavesAtivas.Count;
        var ultimaComunicacao = horariosChavesAtivas.Count == 0 ? null : horariosChavesAtivas.Max();

        var horariosSync = await db.Processes.Where(p => p.LastSyncAt != null)
            .Select(p => p.LastSyncAt).ToListAsync(cancellationToken);
        var ultimaSincronizacao = horariosSync.Count == 0 ? null : horariosSync.Max();

        var online = ultimaComunicacao is { } t && DateTimeOffset.UtcNow - t < OnlineThreshold;
        return new ConnectorStatusViewModel(online, ultimaComunicacao, ultimaSincronizacao, chavesAtivas);
    }
}

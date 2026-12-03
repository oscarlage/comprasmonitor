using System.Collections.Concurrent;
using System.Threading.Channels;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Integracao3ip;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure.Integracao3ip;

/// <summary>
/// Fila em memória dos incidentes automáticos. Mesma falha (trace hash) entra no máximo uma vez
/// por hora; fila cheia descarta a mais antiga — incidente nunca pode segurar a aplicação.
/// </summary>
public sealed class IncidentesSupportCore
{
    private static readonly TimeSpan JanelaDuplicado = TimeSpan.FromHours(1);
    private readonly Channel<SupportCore.Incidente> _fila = Channel.CreateBounded<SupportCore.Incidente>(
        new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly ConcurrentDictionary<string, DateTimeOffset> _vistos = new();

    public void Registrar(SupportCore.Incidente incidente)
    {
        var hash = SupportCore.TraceHash(incidente);
        var agora = DateTimeOffset.UtcNow;
        if (_vistos.TryGetValue(hash, out var visto) && agora - visto < JanelaDuplicado) return;
        _vistos[hash] = agora;
        if (_vistos.Count > 2000)
            foreach (var antigo in _vistos.Where(kv => agora - kv.Value > JanelaDuplicado).Select(kv => kv.Key).ToList())
                _vistos.TryRemove(antigo, out _);
        _fila.Writer.TryWrite(incidente);
    }

    public ChannelReader<SupportCore.Incidente> Leitor => _fila.Reader;
}

/// <summary>
/// Todo log de nível Error com exceção vira incidente — cobre requisições e os serviços em segundo
/// plano (conectores, extração, entregas) sem espalhar chamadas pelo código. Ignora o próprio envio
/// ao SupportCore (evita laço) e os logs internos do EF/ASP.NET, que repetem o erro já registrado
/// pela aplicação.
/// </summary>
public sealed class SupportCoreLoggerProvider(IncidentesSupportCore incidentes, IHttpContextAccessor http) : ILoggerProvider
{
    private static readonly string[] Ignorados =
        ["Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore.Server", "Microsoft.AspNetCore.Hosting", "System.Net.Http.HttpClient", typeof(SupportCoreBackgroundService).FullName!];

    private IncidentesSupportCore Incidentes { get; } = incidentes;
    private IHttpContextAccessor Http { get; } = http;

    public ILogger CreateLogger(string categoria) => new Logger(categoria, this);
    public void Dispose() { }

    private sealed class Logger(string categoria, SupportCoreLoggerProvider p) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Error && !Ignorados.Any(i => categoria.StartsWith(i, StringComparison.Ordinal));

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is null || !IsEnabled(level) || exception is OperationCanceledException) return;
            var ctx = p.Http.HttpContext;
            var tenant = ctx?.User.FindFirst(AppClaimTypes.CompanyId)?.Value;
            p.Incidentes.Registrar(new SupportCore.Incidente(
                categoria[(categoria.LastIndexOf('.') + 1)..],
                (exception is AggregateException { InnerException: { } inner } ? inner : exception).GetType().FullName ?? "Exception",
                SupportCore.PrimeiroFrame(exception),
                ctx?.Request.Path.Value is { } rota ? rota[..Math.Min(rota.Length, 255)] : null,
                ctx?.Request.Method,
                ctx is null ? null : 500,
                tenant));
        }
    }
}

/// <summary>
/// Envia ao SupportCore os incidentes da fila e reenvia os chamados de usuário pendentes. Sem a
/// seção "supportcore" do pacote do BillingCore não envia nada (incidentes são descartados,
/// chamados ficam pendentes).
/// </summary>
public sealed class SupportCoreBackgroundService(
    IncidentesSupportCore incidentes, IConfiguration config, IDataProtectionProvider dataProtection,
    IHttpClientFactory httpFactory, IHostEnvironment env, ILogger<SupportCoreBackgroundService> logger) : BackgroundService
{
    public const string HttpClientName = "supportcore";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var conn = config.GetConnectionString("ComprasMonitor")!;
        var ambiente = env.IsProduction() ? "production" : env.IsStaging() ? "staging" : "development";
        var versao = typeof(SupportCoreBackgroundService).Assembly.GetName().Version?.ToString();
        var proximaVarredura = DateTimeOffset.MinValue;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var espera = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                espera.CancelAfter(TimeSpan.FromMinutes(1));
                SupportCore.Incidente? incidente = null;
                try
                {
                    if (await incidentes.Leitor.WaitToReadAsync(espera.Token)) incidentes.Leitor.TryRead(out incidente);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }

                var cfg = await ConfigAsync(conn, stoppingToken);
                if (incidente is not null && cfg is not null)
                    await SupportCore.EnviarAsync(httpFactory.CreateClient(HttpClientName), cfg,
                        SupportCore.PayloadIncidente(incidente, ambiente, versao, DateTimeOffset.UtcNow), stoppingToken);

                if (cfg is not null && DateTimeOffset.UtcNow >= proximaVarredura)
                {
                    proximaVarredura = DateTimeOffset.UtcNow.AddMinutes(5);
                    await ReenviarChamadosAsync(conn, cfg, ambiente, stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Warning, não Error: Error viraria incidente e o laço se alimentaria.
                logger.LogWarning("SupportCore: envio falhou ({Tipo}: {Mensagem})", ex.GetType().Name, ex.Message);
            }
        }
    }

    private ConfigSupportcore? _cfg;
    private DateTimeOffset _cfgLidaEm;

    private async Task<ConfigSupportcore?> ConfigAsync(string conn, CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow - _cfgLidaEm < TimeSpan.FromMinutes(5)) return _cfg;
        await using var db = ComprasMonitorDbContextFactory.Create(conn, Guid.Empty);
        _cfg = await new Integracao3ipService(db, dataProtection, null).LerAsync<ConfigSupportcore>("supportcore", ct);
        _cfgLidaEm = DateTimeOffset.UtcNow;
        return _cfg;
    }

    private async Task ReenviarChamadosAsync(string conn, ConfigSupportcore cfg, string ambiente, CancellationToken ct)
    {
        List<(Guid Id, Guid CompanyId)> pendentes;
        await using (var global = ComprasMonitorDbContextFactory.Create(conn, Guid.Empty))
            pendentes = (await global.ChamadosSuporte.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.Situacao != SituacaoChamado.Enviado && c.Tentativas < 10)
                .OrderBy(c => c.CriadoEm).Take(20).Select(c => new { c.Id, c.CompanyId }).ToListAsync(ct))
                .Select(x => (x.Id, x.CompanyId)).ToList();

        foreach (var (id, companyId) in pendentes)
        {
            await using var db = ComprasMonitorDbContextFactory.Create(conn, companyId);
            await SuporteChamados.EnviarAsync(db, httpFactory.CreateClient(HttpClientName), cfg, id, ambiente, DateTimeOffset.UtcNow, ct);
        }
    }
}

/// <summary>Montagem e envio de um chamado de usuário já gravado (usado pela tela e pelo reenvio).</summary>
public static class SuporteChamados
{
    public static async Task<bool> EnviarAsync(ComprasMonitorDbContext db, HttpClient http, ConfigSupportcore cfg, Guid chamadoId,
        string ambiente, DateTimeOffset agora, CancellationToken ct)
    {
        var c = await db.ChamadosSuporte.FirstAsync(x => x.Id == chamadoId, ct);
        var usuario = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == c.UsuarioId, ct);
        var empresa = await db.Companies.AsNoTracking().FirstOrDefaultAsync(e => e.Id == c.CompanyId, ct);
        var assinatura = await db.AssinaturasEmpresas.AsNoTracking().FirstOrDefaultAsync(ct);
        c.Tentativas++;
        try
        {
            c.TicketExterno = await SupportCore.EnviarAsync(http, cfg, SupportCore.PayloadChamado(new SupportCore.Chamado(
                c.Id, c.Categoria, c.Titulo, c.Descricao, assinatura?.GlobalTenantId ?? c.CompanyId.ToString(), empresa?.Name,
                c.UsuarioId, usuario?.Name ?? "", usuario?.Email ?? "", c.Pagina), ambiente, agora), ct) ?? c.TicketExterno;
            c.Situacao = SituacaoChamado.Enviado;
            c.Erro = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            c.Situacao = SituacaoChamado.Falha;
            c.Erro = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
        }
        await db.SaveChangesAsync(ct);
        return c.Situacao == SituacaoChamado.Enviado;
    }
}

using System.Security.Claims;
using ComprasMonitor.Collector;
using ComprasMonitor.Domain;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/Dashboard");
    options.Conventions.AuthorizeFolder("/Agenda");
    options.Conventions.AuthorizeFolder("/Processos");
    options.Conventions.AuthorizeFolder("/Oportunidades");
    options.Conventions.AuthorizeFolder("/Orgaos");
    options.Conventions.AuthorizeFolder("/Suporte");
    options.Conventions.AuthorizeFolder("/Empresa");
    options.Conventions.AuthorizeFolder("/Usuarios");
    options.Conventions.AuthorizeFolder("/Conectores");
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient<PncpClient>(http =>
{
    http.Timeout = TimeSpan.FromSeconds(25);
    http.MaxResponseContentBufferSize = 10 * 1024 * 1024;
    http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<PncpImportService>();
builder.Services.AddScoped<ICurrentCompanyAccessor, AuthenticatedCurrentCompanyAccessor>();
builder.Services.AddDbContext<ComprasMonitorDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("ComprasMonitor")));

builder.Services.AddScoped(_ =>
    new ComprasGovSyncService(builder.Configuration.GetConnectionString("ComprasMonitor")!));

// Rotina automática (segura: API pública oficial, sem captcha) de itens+resultado — ver
// ComprasApiSyncBackgroundService. Propostas em disputa e mensagens continuam exclusivas
// da extensão de navegador.
builder.Services.AddHostedService<ComprasApiSyncBackgroundService>();
builder.Services.AddHttpClient<ComprasApiClient>(http => http.Timeout = TimeSpan.FromSeconds(25));
builder.Services.AddScoped<ComprasApiSyncService>();

// Conectores de oportunidades FIEMG/FIEB (HTTP direto contra API/HTML públicos, sem
// autenticação nem browser — ver docs de investigação nos respectivos conectores).
builder.Services.AddHttpClient(ComprasMonitor.Collector.Opportunities.OpportunityConnectorRegistry.HttpClientName,
    ComprasMonitor.Collector.Opportunities.OpportunityConnectorRegistry.ConfigureHttpClient)
    // Portais que bloqueiam o IP do servidor saem por proxy (ver HostProxy); sem config, tudo direto.
    .ConfigurePrimaryHttpMessageHandler(() => ComprasMonitor.Collector.Opportunities.HostProxy.CreateHandler(
        builder.Configuration["ConnectorProxy:Url"], builder.Configuration["ConnectorProxy:Hosts"]))
    .AddHttpMessageHandler(() => new ComprasMonitor.Collector.Opportunities.RetentativaHandler());
builder.Services.AddScoped<ComprasMonitor.Collector.Opportunities.KeywordService>();
builder.Services.AddScoped<ComprasMonitor.Collector.Opportunities.OpportunitySyncService>();
builder.Services.AddHostedService<OpportunitySyncBackgroundService>();
builder.Services.AddSingleton<ResumoFortesFalhas>();
builder.Services.AddHostedService<ResumoFortesBackgroundService>();
builder.Services.AddScoped<ResumoFortes>();
// Processos adicionados a partir dos conectores (FIEB): página pública do portal, sem extensão.
builder.Services.AddScoped(sp => new ConnectorProcessSyncService(sp.GetRequiredService<IHttpClientFactory>()
    .CreateClient(ComprasMonitor.Collector.Opportunities.OpportunityConnectorRegistry.HttpClientName)));
builder.Services.AddHostedService<ConnectorProcessSyncBackgroundService>();
builder.Services.AddScoped<AtualizacaoProcesso>();
builder.Services.AddScoped<OportunidadeAdicionar>();
builder.Services.AddScoped<IOportunidadeAdicionar>(sp => sp.GetRequiredService<OportunidadeAdicionar>());

// Integração Cowork (análise técnica via Google Drive) — ver docs/integracao/cowork.md.
var coworkOptions = ComprasMonitor.Collector.Integracao.Cowork.CoworkOptions.From(builder.Configuration);
builder.Services.AddSingleton(coworkOptions);
builder.Services.AddSingleton<ComprasMonitor.Collector.Integracao.Cowork.DriveAuthState>();
builder.Services.AddSingleton<ComprasMonitor.Collector.Integracao.Cowork.IDriveClient, ComprasMonitor.Collector.Integracao.Cowork.GoogleDriveClient>();
builder.Services.AddScoped<ComprasMonitor.Collector.Integracao.Cowork.AnaliseService>();
builder.Services.AddHostedService<EnviarParaAnaliseBackgroundService>();
builder.Services.AddHostedService<SincronizarAnalisesBackgroundService>();

// Extrator de dados dos documentos das oportunidades + sincronização com o LicitaCore — ver
// docs/integracao/licitacore.md. Download só pelo handler com proteção de SSRF.
builder.Services.AddSingleton(ComprasMonitor.Collector.Extracao.ExtracaoOptions.From(builder.Configuration));
builder.Services.AddHttpClient(ComprasMonitor.Collector.Extracao.DownloadSeguro.HttpClientName, http =>
{
    // O limite efetivo é por documento (EXTRACAO_TIMEOUT_DOWNLOAD_SEGUNDOS, via CancellationToken).
    http.Timeout = TimeSpan.FromMinutes(10);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("ComprasMonitor-Extrator/1.0");
}).ConfigurePrimaryHttpMessageHandler(ComprasMonitor.Collector.Extracao.DownloadSeguro.CriarHandler);
builder.Services.AddHttpClient(ComprasMonitor.Collector.Extracao.LicitaCoreClient.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHostedService<ExtracaoBackgroundService>();

// Participar cria a Oportunidade no LicitaCore e acompanha o certame — ver docs/integracao/licitacore-certames.md.
// Desligado por padrão (LICITACORE_PROCESSOS_ATIVO): sem a variável, o Participar segue como antes.
builder.Services.AddSingleton(ComprasMonitor.Collector.IntegracaoLicitaCore.AcompanhamentoOptions.From(builder.Configuration));
builder.Services.AddScoped<OportunidadeParticipar>();
builder.Services.AddHostedService<AcompanhamentoLicitaCoreBackgroundService>();

// Notificações do app Android (PWA/TWA) por Web Push — ver PushEntregaBackgroundService.
builder.Services.AddHttpClient(PushEntregaBackgroundService.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHostedService<PushEntregaBackgroundService>();
// SupportCore: incidentes automáticos (todo log Error com exceção) e chamados de usuário.
builder.Services.AddSingleton<ComprasMonitor.Web.Infrastructure.Integracao3ip.IncidentesSupportCore>();
builder.Services.AddSingleton<ILoggerProvider, ComprasMonitor.Web.Infrastructure.Integracao3ip.SupportCoreLoggerProvider>();
builder.Services.AddHttpClient(ComprasMonitor.Web.Infrastructure.Integracao3ip.SupportCoreBackgroundService.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHostedService<ComprasMonitor.Web.Infrastructure.Integracao3ip.SupportCoreBackgroundService>();
builder.Services.AddHttpClient(ComprasMonitor.Web.Infrastructure.Integracao3ip.AuthCoreLogin.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(15));

// O X-Frame-Options: SAMEORIGIN do antiforgery bloquearia o LicitaCore; quem controla é o CSP de EmbedLicitaCore.
builder.Services.AddAntiforgery(o => o.SuppressXFrameOptionsHeader = true);

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/Login";
        // Convite trial: a sessão morre junto com o convite, mesmo com o cookie ainda no
        // navegador — e também se o admin revogar o convite antes do prazo.
        options.Events.OnValidatePrincipal = async ctx =>
        {
            var expira = ctx.Principal?.FindFirstValue(AppClaimTypes.TrialExpiresAt);
            if (expira is null)
                return;
            var userId = Guid.Parse(ctx.Principal!.FindFirstValue(ClaimTypes.NameIdentifier)!);
            var db = ctx.HttpContext.RequestServices.GetRequiredService<ComprasMonitorDbContext>();
            var ativo = DateTimeOffset.Parse(expira) > DateTimeOffset.UtcNow
                && await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Id == userId && u.Active && u.ExpiresAt > DateTimeOffset.UtcNow);
            if (!ativo)
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    });
builder.Services.AddAuthorization();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

// Abre dentro do LicitaCore (frame-ancestors); ver EmbedLicitaCore.
ComprasMonitor.Web.Infrastructure.EmbedLicitaCore.Usar(app);

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

// Convidados trial: somente leitura e fora das áreas de configuração (ver TrialDemo).
app.Use(async (ctx, next) =>
{
    if (ctx.User.HasClaim(c => c.Type == AppClaimTypes.TrialExpiresAt))
    {
        var path = ctx.Request.Path;
        if (TrialDemo.AreasBloqueadas.Any(a => path.StartsWithSegments(a)))
        {
            ctx.Response.Redirect("/Dashboard");
            return;
        }
        if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
            && !path.StartsWithSegments("/Account/Logout"))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsync("Acesso de demonstração: somente leitura.");
            return;
        }
    }
    await next();
});

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

app.MapGet("/health/db", async (ComprasMonitorDbContext db) =>
{
    var canConnect = await db.Database.CanConnectAsync();
    return canConnect ? Results.Ok(new { status = "ok" }) : Results.StatusCode(503);
});

// Protocolo 3ip-integracao/1: configuração e provisionamento vindos do BillingCore.
ComprasMonitor.Web.Infrastructure.Integracao3ip.Integracao3ipEndpoints.Map(app);
ComprasMonitor.Web.Infrastructure.Integracao3ip.AuthCoreLogin.Map(app);

// Alimentado pela extensão de navegador (browser-extension/) — captura passiva no
// navegador comum do usuário, alternativa ao coletor automatizado permanentemente
// bloqueado (ver COMPRASGOV_API_MAPEADA.md ADENDO 3). Usa a factory do Collector, não o
// ComprasMonitorDbContext injetado por DI (esse é escopado pelo cookie de sessão; aqui a
// empresa vem da chave de API, resolvida antes de existir qualquer CompanyId conhecida).
app.MapPost("/api/ingest/comprasgov", async (
    HttpRequest request, IngestRequest payload, IConfiguration config, ILoggerFactory loggers, CancellationToken cancellationToken) =>
{
    var connectionString = config.GetConnectionString("ComprasMonitor")!;
    var companyId = await ComprasGovIngestEndpoint.ResolveCompanyIdAsync(request, connectionString, cancellationToken);
    if (companyId is null)
        return Results.Unauthorized();

    await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId.Value);
    return await ComprasGovIngestEndpoint.HandleAsync(db, companyId.Value, payload, cancellationToken,
        loggers.CreateLogger("ComprasMonitor.IngestComprasGov"));
});

// Fila de certames cadastrados para o painel da extensão — o usuário escolhe, com um clique
// real, qual abrir em seguida. Nunca dispara navegação automática (ver ADENDO 3).
app.MapGet("/api/ingest/comprasgov/fila", async (
    HttpRequest request, IConfiguration config, CancellationToken cancellationToken) =>
{
    var connectionString = config.GetConnectionString("ComprasMonitor")!;
    var companyId = await ComprasGovIngestEndpoint.ResolveCompanyIdAsync(request, connectionString, cancellationToken);
    if (companyId is null)
        return Results.Unauthorized();

    await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId.Value);
    return await ComprasGovIngestEndpoint.HandleFilaAsync(db, cancellationToken);
});

// Cobertura de captura de um certame específico (chat/informativos/itens pendentes) — o
// painel da extensão usa isso pra mostrar exatamente o que falta abrir, ver popup.js.
app.MapGet("/api/ingest/comprasgov/cobertura/{comprasGovId}", async (
    string comprasGovId, HttpRequest request, IConfiguration config, CancellationToken cancellationToken) =>
{
    var connectionString = config.GetConnectionString("ComprasMonitor")!;
    var companyId = await ComprasGovIngestEndpoint.ResolveCompanyIdAsync(request, connectionString, cancellationToken);
    if (companyId is null)
        return Results.Unauthorized();

    await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId.Value);
    return await ComprasGovIngestEndpoint.HandleCoberturaAsync(db, comprasGovId, cancellationToken);
});

// Itens que a empresa indica como seus no certame — o "Próximo pendente" percorre só esses.
app.MapPut("/api/ingest/comprasgov/meus-itens/{comprasGovId}", async (
    string comprasGovId, HttpRequest request, MeusItensRequest payload, IConfiguration config, CancellationToken cancellationToken) =>
{
    var connectionString = config.GetConnectionString("ComprasMonitor")!;
    var companyId = await ComprasGovIngestEndpoint.ResolveCompanyIdAsync(request, connectionString, cancellationToken);
    if (companyId is null)
        return Results.Unauthorized();

    await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId.Value);
    return await ComprasGovIngestEndpoint.HandleMeusItensAsync(db, comprasGovId, payload, cancellationToken);
});

// Alimentado pelo "modo diagnóstico" (opt-in) da extensão de navegador — captura bruta de
// áreas do Compras.gov ainda não mapeadas (ex.: listagem de processos vinculados à empresa
// via login gov.br), sem exigir Process cadastrado. Ver DiagnosticCaptureEndpoint e
// docs/descoberta-processos-empresa.md.
app.MapPost("/api/ingest/comprasgov/diagnostico", async (
    HttpRequest request, DiagnosticIngestRequest payload, IConfiguration config, CancellationToken cancellationToken) =>
{
    var connectionString = config.GetConnectionString("ComprasMonitor")!;
    var companyId = await ComprasGovIngestEndpoint.ResolveCompanyIdAsync(request, connectionString, cancellationToken);
    if (companyId is null)
        return Results.Unauthorized();

    await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId.Value);
    return await DiagnosticCaptureEndpoint.HandleAsync(db, companyId.Value, payload, cancellationToken);
});

// Descoberta automática de processos vinculados à empresa via login gov.br — alimentado pela
// extensão a partir da listagem "/compras/participacoes" (mapeada em
// docs/descoberta-processos-empresa.md). Diferente dos dois endpoints acima, não exige
// Process cadastrado: cria um Process por entrada ainda não conhecida. Ver ParticipacoesEndpoint.
app.MapPost("/api/ingest/comprasgov/participacoes", async (
    HttpRequest request, ParticipacoesIngestRequest payload, IConfiguration config, PncpClient pncpClient, CancellationToken cancellationToken) =>
{
    var connectionString = config.GetConnectionString("ComprasMonitor")!;
    var companyId = await ComprasGovIngestEndpoint.ResolveCompanyIdAsync(request, connectionString, cancellationToken);
    if (companyId is null)
        return Results.Unauthorized();

    await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId.Value);
    return await ParticipacoesEndpoint.HandleAsync(db, companyId.Value, payload, pncpClient, cancellationToken);
});

// Alerta crítico em tempo real (polling) — sustentado pelo canal Sistema, autenticado por
// cookie (usuário logado no navegador). Ver AlertasEndpoint e _Layout.cshtml.
app.MapGet("/api/alertas/pendentes", async (ComprasMonitorDbContext db, ClaimsPrincipal user, CancellationToken cancellationToken) =>
{
    var userId = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    return await AlertasEndpoint.HandlePendentesAsync(db, userId, cancellationToken);
}).RequireAuthorization();

app.MapPost("/api/alertas/{deliveryId:guid}/reconhecer", async (Guid deliveryId, ComprasMonitorDbContext db, ClaimsPrincipal user, CancellationToken cancellationToken) =>
{
    var userId = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    return await AlertasEndpoint.HandleReconhecerAsync(db, userId, deliveryId, cancellationToken);
}).RequireAuthorization();

// App Android (PWA/TWA): chave pública VAPID para o navegador assinar a inscrição, inscrição do
// aparelho no canal Push e o vínculo APK↔domínio. Ver PushEndpoint e docs/android.md.
app.MapGet("/api/push/chave-publica", (IConfiguration config) =>
    WebPushOptions.From(config) is { } o ? Results.Ok(new { chave = o.PublicKey }) : Results.NotFound())
    .RequireAuthorization();

app.MapPost("/api/push/inscrever", async (PushEndpoint.InscricaoRequest req, ComprasMonitorDbContext db, ClaimsPrincipal user, CancellationToken cancellationToken) =>
{
    var userId = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    return await PushEndpoint.HandleInscreverAsync(db, userId, req, cancellationToken);
}).RequireAuthorization();

app.MapPost("/api/push/cancelar", async (PushEndpoint.InscricaoRequest req, ComprasMonitorDbContext db, ClaimsPrincipal user, CancellationToken cancellationToken) =>
{
    var userId = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    return await PushEndpoint.HandleCancelarAsync(db, userId, req, cancellationToken);
}).RequireAuthorization();

app.MapGet("/.well-known/assetlinks.json", (IConfiguration config) => PushEndpoint.AssetLinks(config));

app.Run();

using ComprasMonitor.Collector;
using ComprasMonitor.Domain;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/Processos");
    options.Conventions.AuthorizeFolder("/Oportunidades");
    options.Conventions.AuthorizeFolder("/Empresa");
    options.Conventions.AuthorizeFolder("/Usuarios");
});

builder.Services.AddHttpContextAccessor();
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

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/Login";
    });
builder.Services.AddAuthorization();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

app.MapGet("/health/db", async (ComprasMonitorDbContext db) =>
{
    var canConnect = await db.Database.CanConnectAsync();
    return canConnect ? Results.Ok(new { status = "ok" }) : Results.StatusCode(503);
});

// Alimentado pela extensão de navegador (browser-extension/) — captura passiva no
// navegador comum do usuário, alternativa ao coletor automatizado permanentemente
// bloqueado (ver COMPRASGOV_API_MAPEADA.md ADENDO 3). Usa a factory do Collector, não o
// ComprasMonitorDbContext injetado por DI (esse é escopado pelo cookie de sessão; aqui a
// empresa vem da chave de API, resolvida antes de existir qualquer CompanyId conhecida).
app.MapPost("/api/ingest/comprasgov", async (
    HttpRequest request, IngestRequest payload, IConfiguration config, CancellationToken cancellationToken) =>
{
    var apiKey = request.Headers["X-Api-Key"].FirstOrDefault();
    if (string.IsNullOrEmpty(apiKey) || !apiKey.StartsWith("cme_", StringComparison.Ordinal))
        return Results.Unauthorized();

    var connectionString = config.GetConnectionString("ComprasMonitor")!;
    var keyHash = ComprasGovIngestion.HashApiKey(apiKey);

    await using var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty);
    var key = await lookupDb.ApiKeys.IgnoreQueryFilters()
        .FirstOrDefaultAsync(k => k.KeyHash == keyHash && k.RevokedAt == null, cancellationToken);
    if (key is null)
        return Results.Unauthorized();

    key.LastUsedAt = DateTimeOffset.UtcNow;
    await lookupDb.SaveChangesAsync(cancellationToken);

    await using var db = ComprasMonitorDbContextFactory.Create(connectionString, key.CompanyId);
    return await ComprasGovIngestEndpoint.HandleAsync(db, key.CompanyId, payload, cancellationToken);
});

app.Run();

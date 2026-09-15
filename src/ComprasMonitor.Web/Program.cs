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
    options.Conventions.AuthorizeFolder("/Empresa");
    options.Conventions.AuthorizeFolder("/Usuarios");
});

builder.Services.AddHttpContextAccessor();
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

app.Run();

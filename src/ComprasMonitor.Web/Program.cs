using ComprasMonitor.Domain;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages();

builder.Services.AddScoped<ICurrentCompanyAccessor, NoAuthCurrentCompanyAccessor>();
builder.Services.AddDbContext<ComprasMonitorDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("ComprasMonitor")));

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

app.UseRouting();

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

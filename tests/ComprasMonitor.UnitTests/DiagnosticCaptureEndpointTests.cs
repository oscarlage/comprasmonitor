using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class DiagnosticCaptureEndpointTests
{
    private static async Task Seed(TestDbContextFactory factory)
    {
        factory.Db.Companies.Add(new Company { Id = factory.CompanyId, Name = "Teste", Document = "12345678000190" });
        await factory.Db.SaveChangesAsync();
    }

    private static DiagnosticCapturaRequest Capture(string path, string body = "{}", int status = 200) =>
        new(path, status, body, DateTimeOffset.UtcNow);

    [Fact]
    public async Task ValidCapture_StripsCaptchaToken_AndPersists()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var capture = Capture("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-web/seguro/participacoes?empresa=12345678000190&captcha=segredo");

        var result = await DiagnosticCaptureEndpoint.HandleAsync(f.Db, f.CompanyId, new([capture]), default);
        Assert.Equal(200, ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)result).StatusCode);

        var saved = await f.Db.DiagnosticCaptures.SingleAsync();
        Assert.DoesNotContain("captcha", saved.Url);
        Assert.DoesNotContain("segredo", saved.Url);
        Assert.Contains("empresa=12345678000190", saved.Url);
        Assert.Equal(f.CompanyId, saved.CompanyId);
    }

    [Fact]
    public async Task WrongHost_IsRejectedWithoutWrites()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var capture = Capture("https://evil.example.com/comprasnet-web/seguro/participacoes");

        var result = await DiagnosticCaptureEndpoint.HandleAsync(f.Db, f.CompanyId, new([capture]), default);
        Assert.Equal(400, ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)result).StatusCode);
        Assert.Empty(await f.Db.DiagnosticCaptures.ToListAsync());
    }

    [Fact]
    public async Task EmptyBatch_IsRejected()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var result = await DiagnosticCaptureEndpoint.HandleAsync(f.Db, f.CompanyId, new([]), default);
        Assert.Equal(400, ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)result).StatusCode);
    }

    /// <summary>Ferramenta de mapeamento temporária, não storage permanente — capturas
    /// excedentes ao limite são descartadas (mais antigas primeiro).</summary>
    [Fact]
    public async Task ExceedingLimit_DropsOldestCapturas()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);

        for (var i = 0; i < DiagnosticCaptureEndpoint.MaxCapturasPorEmpresa + 5; i++)
        {
            var capture = Capture($"https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-web/seguro/participacoes?i={i}");
            await DiagnosticCaptureEndpoint.HandleAsync(f.Db, f.CompanyId, new([capture]), default);
        }

        var total = await f.Db.DiagnosticCaptures.CountAsync();
        Assert.Equal(DiagnosticCaptureEndpoint.MaxCapturasPorEmpresa, total);
        Assert.False(await f.Db.DiagnosticCaptures.AnyAsync(x => x.Url.Contains("i=0")));
    }
}

using ComprasMonitor.Collector.Opportunities.Fieac;

namespace ComprasMonitor.UnitTests;

public class FieacConnectorTests
{
    [Fact]
    public void Parse_ListagemReal_ExtraiEditaisEIgnoraTemplate()
    {
        var rows = FieacListParser.Parse(StubHttpHandler.ReadFixture("fieac_editais_p1.html", System.Text.Encoding.Latin1));

        // 15 blocos article na página: 14 editais + 1 template Handlebars.
        Assert.Equal(14, rows.Count);
        Assert.Equal(rows.Count, rows.Select(r => r.ExternalId).Distinct().Count());

        var primeiro = rows[0];
        Assert.Equal("018/2026", primeiro.Number);
        Assert.Equal("RCA Disputa Aberta", primeiro.Modality);
        Assert.Equal("SENAI-DR/AC", primeiro.Entity);
        Assert.Equal("Aguardando Abertura", primeiro.Status);
        Assert.StartsWith("Contratação de empresa de Engenharia", primeiro.Object);
        // 23/09/2026 08:30 em Rio Branco (UTC-5) = 13:30 UTC.
        Assert.Equal(new DateTimeOffset(2026, 9, 23, 13, 30, 0, TimeSpan.Zero), primeiro.OpeningAt);
        Assert.Contains(primeiro.Documents, d => d.Name.Contains("EDITAL") && d.Url.StartsWith("https://transparencia.fieac.org/admin/SISTEMA/editais/uploads/"));
        Assert.All(primeiro.Documents, d => Assert.DoesNotContain(" ", d.Url));

        // Mesmo número em entidades diferentes são editais distintos.
        Assert.Contains(rows, r => r.Number == "008/2026" && r.Entity == "SESI-DR/AC");
        Assert.Contains(rows, r => r.Number == "008/2026" && r.Entity == "SENAI-DR/AC");
        Assert.Contains(rows, r => r.Status == "Em finalização");
    }

    [Fact]
    public async Task DiscoverAsync_LePrimeirasPaginas()
    {
        var html = StubHttpHandler.ReadFixture("fieac_editais_p1.html", System.Text.Encoding.Latin1);
        var handler = new StubHttpHandler(request => StubHttpHandler.Html(
            request.RequestUri!.Query.EndsWith("pagina=1") ? html : "<html></html>", System.Text.Encoding.Latin1));
        using var http = new HttpClient(handler);

        var opportunities = await new FieacConnector(http).DiscoverAsync([], CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count); // página 2 vazia encerra
        Assert.Equal(14, opportunities.Count);
        Assert.All(opportunities, o => Assert.Equal("fieac.editais", o.Connector));
    }
}

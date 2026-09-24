using ComprasMonitor.Collector.Opportunities.Fieb;

namespace ComprasMonitor.UnitTests;

public class FiebParserTests
{
    private static string ReadFixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void Processos_ParseiaLinhasReaisDaListagem()
    {
        var html = ReadFixture("fieb_processos.html");
        var rows = FiebListParser.Parse(html);

        Assert.NotEmpty(rows);

        var primeiro = rows.First(r => r.ExternalId == "PRC260000922");
        Assert.Equal("/processos/PRC260000922", primeiro.DetailPath);
        Assert.Equal("PRC260000922", primeiro.Number);
        Assert.Equal("Sem Disputa", primeiro.Modality);
        Assert.Equal("Em recebimento", primeiro.Status);
        Assert.Contains("banner", primeiro.Object, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(primeiro.StartAt);
        Assert.NotNull(primeiro.EndAt);
        Assert.True(primeiro.EndAt > primeiro.StartAt);
        // Npgsql só aceita "timestamp with time zone" com offset 0 — bug real encontrado em
        // produção (FIEB gravava com offset -03:00 e o INSERT falhava contra Postgres real,
        // nunca detectado pelos testes com SQLite, que aceita qualquer offset).
        Assert.Equal(TimeSpan.Zero, primeiro.StartAt!.Value.Offset);
        Assert.Equal(TimeSpan.Zero, primeiro.EndAt!.Value.Offset);
    }

    [Fact]
    public void Processos_TodasAsLinhasTemExternalIdEObjeto()
    {
        var html = ReadFixture("fieb_processos.html");
        var rows = FiebListParser.Parse(html);

        Assert.All(rows, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.ExternalId));
            Assert.StartsWith("PRC", r.ExternalId);
        });
    }

    [Fact]
    public void Cotacoes_ParseiaLinhasReaisDaListagem()
    {
        var html = ReadFixture("fieb_cotacoes.html");
        var rows = FiebListParser.Parse(html);

        Assert.NotEmpty(rows);

        var primeira = rows.First(r => r.ExternalId == "COT260000048");
        Assert.Equal("/cotacao/COT260000048", primeira.DetailPath);
        Assert.Equal("COT260000048", primeira.Number);
        Assert.Equal("EmParecerTecnico", primeira.Status);
        Assert.False(string.IsNullOrWhiteSpace(primeira.Object));
    }

    [Fact]
    public void Detalhe_ParseiaDadosGeraisItensEDocumentos()
    {
        var html = ReadFixture("fieb_detalhe_processo.html");
        var detalhe = FiebDetailParser.Parse(html, "https://sca.fieb.org.br/processos/PRC260000922");

        Assert.Equal("Sem Disputa", detalhe.Modality);
        Assert.Equal("SENAI", detalhe.BuyerEntity);
        Assert.Contains("SENAI FEIRA", detalhe.BuyerUnit);
        Assert.Contains("material e serviço", detalhe.ProcessType, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(detalhe.ProposalStartAt);
        Assert.NotNull(detalhe.ProposalEndAt);
        Assert.Equal(TimeSpan.Zero, detalhe.ProposalStartAt!.Value.Offset);
        Assert.Equal(TimeSpan.Zero, detalhe.ProposalEndAt!.Value.Offset);

        Assert.Single(detalhe.Items);
        var item = detalhe.Items[0];
        Assert.Contains("BANNER", item.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(22m, item.Quantity);
        Assert.Equal("Unidade (un)", item.Unit);

        Assert.Equal(4, detalhe.Documents.Count);
        Assert.All(detalhe.Documents, d =>
        {
            Assert.StartsWith("https://sca.fieb.org.br/processos/PRC260000922", d.Url);
            Assert.Contains("handler=DownloadAnexo", d.Url);
            Assert.False(string.IsNullOrWhiteSpace(d.Name));
        });
        Assert.Contains(detalhe.Documents, d => d.Name.Contains("TERMO DE REFER", StringComparison.OrdinalIgnoreCase));
    }
}

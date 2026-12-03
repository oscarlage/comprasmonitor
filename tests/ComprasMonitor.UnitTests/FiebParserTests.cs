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

    /// <summary>Critério por lote: os itens ficam num acordeão de lotes, não na tabela
    /// "table-itens" — antes desse layout ser tratado, o detalhe voltava sem nenhum item.</summary>
    [Fact]
    public void Detalhe_PorLote_ParseiaLotesCardsEDatas()
    {
        var html = ReadFixture("fieb_detalhe_lotes.html");
        var detalhe = FiebDetailParser.Parse(html, "https://sca.fieb.org.br/processos/PRC260000891");

        Assert.Equal("Com Disputa", detalhe.Modality);
        Assert.Equal("Com Disputa PRC260000891", detalhe.NumeroEdital);
        Assert.Equal("Por Lote", detalhe.Criterio);
        Assert.Equal(122743m, detalhe.ValorEstimado);
        Assert.Equal("24/09/2026 17:00", detalhe.ProposalStartTexto);
        Assert.Equal("02/10/2026 14:00", detalhe.ProposalEndTexto);
        Assert.StartsWith("Processo de seleção com disputa", detalhe.Objeto);
        Assert.Equal("SESI ITAPAGIPE", detalhe.BuyerUnit);

        var lote = Assert.Single(detalhe.Lotes);
        Assert.Equal("LOT00001", lote.Codigo);
        Assert.Equal("VALOR GLOBAL", lote.Descricao);
        Assert.Equal(["23888", "23889"], lote.Itens.Select(i => i.Codigo));
        Assert.Equal("ACCESS POINT INDOOR RUCKUS R650 COM FONTE POE+ AT", lote.Itens[0].Descricao);
        Assert.Equal(14m, lote.Itens[0].Quantidade);
        Assert.Equal("Unidade (un)", lote.Itens[0].Unidade);
        Assert.Empty(detalhe.ItensAvulsos);
        Assert.Equal(2, detalhe.Items.Count); // oportunidades recebem os itens dos lotes achatados

        Assert.Empty(detalhe.Esclarecimentos);
        Assert.Equal(3, detalhe.Documentos.Count);
        Assert.Equal("Datasheet Ruckus R650", detalhe.Documentos[0].Nome);
        Assert.Equal("https://sca.fieb.org.br/processos/PRC260000891?id=11378&handler=DownloadAnexo", detalhe.Documentos[0].Url);
        Assert.Equal("PDF • 2.5 MB", detalhe.Documentos[0].Info);
    }

    [Fact]
    public void Detalhe_ParseiaMuralDeEsclarecimentosComResposta()
    {
        var html = ReadFixture("fieb_detalhe_esclarecimentos.html");
        var detalhe = FiebDetailParser.Parse(html, "https://sca.fieb.org.br/processos/PRC260000609");

        Assert.Equal(2, detalhe.Esclarecimentos.Count);
        var primeiro = detalhe.Esclarecimentos[0];
        Assert.StartsWith("Prezados, boa tarde!\nPor gentileza, solicitamos a prorrogação", primeiro.Pergunta);
        Assert.Equal("11/09/2026 18:06", primeiro.DataHoraTexto);
        Assert.Equal(new DateTime(2026, 9, 11, 18, 6, 0), primeiro.DataHora);
        Assert.Equal("Resposta da solicitação nos anexos conforme CIRCULAR 02/2026.", primeiro.Resposta);
    }

    [Fact]
    public void Detalhe_PorItem_ItensSemLote()
    {
        var detalhe = FiebDetailParser.Parse(ReadFixture("fieb_detalhe_processo.html"), "https://sca.fieb.org.br/processos/PRC260000922");

        Assert.Empty(detalhe.Lotes);
        var item = Assert.Single(detalhe.ItensAvulsos);
        Assert.False(string.IsNullOrWhiteSpace(item.Codigo));
        Assert.Equal(22m, item.Quantidade);
    }
}

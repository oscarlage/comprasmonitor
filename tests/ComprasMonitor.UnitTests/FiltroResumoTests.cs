using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using ComprasMonitor.Web.Pages.Empresa;

namespace ComprasMonitor.UnitTests;

public class FiltroResumoTests
{
    private static Opportunity Op(string portal, string externalId, string? orgao, string? unidade = null, string? uf = "MG") => new()
    {
        Id = Guid.NewGuid(), Portal = portal, Connector = portal, ExternalId = externalId, BuyerEntity = orgao, BuyerUnit = unidade, Uf = uf
    };

    private static FiltroResumo Filtro(string[]? ufs = null, string[]? orgaos = null, FiltroResumo.Palavra[]? palavras = null) =>
        new(ufs ?? [], orgaos ?? [], palavras ?? []);

    [Fact]
    public void SemFiltro_AtendeTudo()
    {
        var f = Filtro();
        Assert.True(f.Vazio);
        Assert.Null(f.Descricao());
        Assert.True(f.Atende(Op("fieb", "1", null, uf: null), []));
    }

    [Fact]
    public void Uf_OuDentroDoTipo_SemUfNaoPassa()
    {
        var f = Filtro(ufs: ["mg", "ES "]);
        Assert.True(f.Atende(Op("pncp", "1", "X", uf: "MG"), []));
        Assert.True(f.Atende(Op("pncp", "1", "X", uf: "es"), []));
        Assert.False(f.Atende(Op("pncp", "1", "X", uf: "SP"), []));
        Assert.False(f.Atende(Op("pncp", "1", "X", uf: null), []));
    }

    [Fact]
    public void Orgao_PorCnpj_BateNoNumeroDeControleDoPncp()
    {
        var f = Filtro(orgaos: ["18.715.383/0001-40"]);
        Assert.True(f.Atende(Op("pncp", "18715383000140-1-000123/2026", "MUNICIPIO DE BELO HORIZONTE"), []));
        Assert.False(f.Atende(Op("pncp", "11111111000111-1-000123/2026", "MUNICIPIO DE BELO HORIZONTE"), []));
        // Fora do PNCP não há CNPJ: só o CNPJ não acha o órgão pelo nome.
        Assert.False(f.Atende(Op("paradigma", "5501", "Município de Belo Horizonte"), []));
    }

    [Fact]
    public void Orgao_CnpjENome_AchaNoPncpPeloNumeroENosOutrosPeloNome()
    {
        var f = Filtro(orgaos: ["18715383000140 — Município de Belo Horizonte"]);
        Assert.True(f.Atende(Op("pncp", "18715383000140-1-000123/2026", "Outro nome no PNCP"), []));
        Assert.True(f.Atende(Op("paradigma", "5501", "MUNICIPIO DE  BELO HORIZONTE"), []));
        Assert.False(f.Atende(Op("paradigma", "5502", "Município de Contagem"), []));
    }

    [Fact]
    public void Orgao_PorParteDoNome_SemAcentoNemCaixa_TambemNaUnidade()
    {
        var f = Filtro(orgaos: ["sesi"]);
        Assert.True(f.Atende(Op("fiemg", "1", "FIEMG", unidade: "SESI - Regional Norte"), []));
        Assert.True(f.Atende(Op("fieb", "2", "Sesi Bahia"), []));
        Assert.False(f.Atende(Op("fieb", "3", "SENAI Bahia"), []));

        var acento = Filtro(orgaos: ["Secretaria de Saúde"]);
        Assert.True(acento.Atende(Op("pncp", "x", "SECRETARIA DE SAUDE DO ESTADO"), []));
    }

    [Fact]
    public void Palavra_PorIdOuPorTexto()
    {
        var wifi = new FiltroResumo.Palavra(Guid.NewGuid(), "Wi-Fi", ["wi-fi", "wifi", "wireless"]);
        var f = Filtro(palavras: [wifi]);
        var o = Op("pncp", "1", "X");
        Assert.True(f.Atende(o, [new FiltroResumo.Hit(o.Id, wifi.Id, "qualquer")]));
        Assert.True(f.Atende(o, [new FiltroResumo.Hit(o.Id, null, "wireless")]));
        Assert.False(f.Atende(o, [new FiltroResumo.Hit(o.Id, Guid.NewGuid(), "switch")]));
        Assert.False(f.Atende(o, []));
    }

    [Fact]
    public void TiposCombinamComE()
    {
        var sw = new FiltroResumo.Palavra(Guid.NewGuid(), "Switch", ["switch"]);
        var f = Filtro(ufs: ["MG"], orgaos: ["prefeitura"], palavras: [sw]);
        var ok = Op("pncp", "1", "Prefeitura de Uberlândia", uf: "MG");
        Assert.True(f.Atende(ok, [new FiltroResumo.Hit(ok.Id, sw.Id, "switch")]));
        Assert.False(f.Atende(ok, []));
        var outraUf = Op("pncp", "2", "Prefeitura de Vitória", uf: "ES");
        Assert.False(f.Atende(outraUf, [new FiltroResumo.Hit(outraUf.Id, sw.Id, "switch")]));
        Assert.Equal("UF: MG · órgãos: prefeitura · palavras-chave: Switch", f.Descricao());
    }

    [Theory]
    [InlineData("pncp", "18715383000140-1-000123/2026", "18715383000140")]
    [InlineData("pncp", "abc", null)]
    [InlineData("paradigma", "18715383000140-1-000123/2026", null)]
    public void CnpjPncp(string portal, string externalId, string? esperado) =>
        Assert.Equal(esperado, ResumoDestinatarioModel.CnpjPncp(portal, externalId));
}

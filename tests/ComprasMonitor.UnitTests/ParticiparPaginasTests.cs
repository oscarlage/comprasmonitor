using System.Security.Claims;
using ComprasMonitor.Collector.Integracao.Cowork;
using ComprasMonitor.Collector.IntegracaoLicitaCore;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Pages.Oportunidades;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using ComprasMonitor.Collector;
using ComprasMonitor.Web.Infrastructure;

namespace ComprasMonitor.UnitTests;

/// <summary>Páginas de Oportunidades com a integração ligada: resultado do Participar, Desfazer e coluna de situação em Decididas.</summary>
public class ParticiparPaginasTests
{
    private sealed class TempDataVazio : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    /// <summary>Url.Page(...) sem roteamento: devolve um caminho fixo; os testes olham o tipo do resultado e o TempData.</summary>
    private sealed class UrlFalso(ActionContext contexto) : IUrlHelper
    {
        public ActionContext ActionContext => contexto;
        public string? Action(UrlActionContext actionContext) => "/pagina";
        public string? Content(string? contentPath) => contentPath;
        public bool IsLocalUrl(string? url) => true;
        public string? RouteUrl(UrlRouteContext routeContext) => "/pagina";
        public string? Link(string? routeName, object? values) => "/pagina";
    }

    internal static void Preparar(PageModel page, Guid userId)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "teste")),
        };
        var contexto = new ActionContext(http, new RouteData(), new PageActionDescriptor());
        page.PageContext = new PageContext(contexto);
        page.Url = new UrlFalso(contexto);
        page.TempData = new TempDataDictionary(http, new TempDataVazio());
    }

    internal static FortesModel Fortes(ParticiparLicitaCoreTests.Cenario c, bool ativo = true)
    {
        var opcoes = ativo ? AcompanhamentoOptions.Desligado with { Ativo = true } : AcompanhamentoOptions.Desligado;
        var page = new FortesModel(
            c.F.Db, new FixedCurrentCompanyAccessor(c.CompanyId), new ParticiparLicitaCoreTests.AdicionadorFalso(c.F.Db), null!, new CoworkOptions(false, null, null, null, null, TimeSpan.Zero),
            ParticiparLicitaCoreTests.ExtracaoDeTeste(), c.Participar, opcoes);
        Preparar(page, c.UserId);
        return page;
    }

    [Fact]
    public async Task Participar_ComFlagLigada_CriaNoLicitaCore_ERedirecionaParaEnvios()
    {
        using var c = ParticiparLicitaCoreTests.Montar();
        var page = Fortes(c);
        var resultado = await page.OnPostParticiparAsync(c.OppId, null, default);

        var redirect = Assert.IsType<RedirectToPageResult>(resultado);
        Assert.Equal("/Oportunidades/Envios", redirect.PageName);
        Assert.Contains("criada no LicitaCore", (string)page.TempData["Ok"]!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Participar_SemCnpj_AvisaQueAguardaOCnpj_ENaoEnvia()
    {
        using var c = ParticiparLicitaCoreTests.Montar(externalId: "sem-cnpj");
        var page = Fortes(c);
        var resultado = await page.OnPostParticiparAsync(c.OppId, null, default);

        Assert.Equal("/Oportunidades/Envios", Assert.IsType<RedirectToPageResult>(resultado).PageName);
        Assert.Contains("CNPJ do órgão", (string)page.TempData["Ok"]!);
        Assert.Empty(c.Http.Requests);
    }

    [Fact]
    public async Task Participar_Bloqueado_VoltaParaALista_ComErro_ESemProcesso()
    {
        using var c = ParticiparLicitaCoreTests.Montar(comLicitaCore: false);
        var page = Fortes(c);
        var resultado = await page.OnPostParticiparAsync(c.OppId, null, default);

        Assert.IsType<RedirectResult>(resultado);
        Assert.Equal(OportunidadeParticipar.MensagemSemLicitaCore, (string)page.TempData["Erro"]!);
        Assert.Empty(c.F.Db.Processes);
    }

    [Fact]
    public async Task Decididas_MostraASituacaoDoEnvio()
    {
        using var c = ParticiparLicitaCoreTests.Montar(externalId: "sem-cnpj-2");
        await Fortes(c).OnPostParticiparAsync(c.OppId, null, default);

        var page = Fortes(c);
        page.Decididas = true;
        await page.OnGetAsync(default);

        Assert.True(page.Integra);
        Assert.Equal(1, page.AguardandoCnpj);
        Assert.Equal(SituacaoEnvioCriacao.RequerCnpj, page.Acompanhamentos[c.OppId].EnvioCriacao);
    }

    [Fact]
    public async Task Desfazer_DepoisDeCriadaNoLicitaCore_EhBloqueado_EADecisaoFica()
    {
        using var c = ParticiparLicitaCoreTests.Montar();
        await Fortes(c).OnPostParticiparAsync(c.OppId, null, default);
        var decisao = await c.F.Db.OpportunityDecisions.AsNoTracking().SingleAsync();

        var page = Fortes(c);
        await page.OnPostDesfazerAsync(decisao.Id, default);

        Assert.Contains("já foi criada no LicitaCore", (string)page.TempData["Erro"]!);
        Assert.Equal(1, await c.F.Db.OpportunityDecisions.CountAsync());
    }

    [Fact]
    public async Task Desfazer_AntesDeCriar_RemoveADecisao_EDevolveAOportunidadeAFila()
    {
        using var c = ParticiparLicitaCoreTests.Montar(externalId: "sem-cnpj-3");
        await Fortes(c).OnPostParticiparAsync(c.OppId, null, default);
        var decisao = await c.F.Db.OpportunityDecisions.AsNoTracking().SingleAsync();

        var page = Fortes(c);
        await page.OnPostDesfazerAsync(decisao.Id, default);

        Assert.Equal(0, await c.F.Db.OpportunityDecisions.CountAsync());
        Assert.Equal(SituacaoEnvioCriacao.Cancelado, (await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync()).EnvioCriacao);
    }

    [Fact]
    public async Task Envios_InformarCnpj_EnviaEMostraResultado()
    {
        using var c = ParticiparLicitaCoreTests.Montar(externalId: "sem-cnpj-4");
        await Fortes(c).OnPostParticiparAsync(c.OppId, null, default);
        var acomp = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync();

        var envios = new EnviosModel(c.F.Db, c.Participar, AcompanhamentoOptions.Desligado with { Ativo = true });
        Preparar(envios, c.UserId);
        await envios.OnPostInformarCnpjAsync(acomp.Id, "11.222.333/0001-81", default);
        Assert.Contains("criada no LicitaCore", (string)envios.TempData["Ok"]!);

        envios.Situacao = null;
        await envios.OnGetAsync(default);
        var linha = Assert.Single(envios.Linhas);
        Assert.Equal(SituacaoEnvioCriacao.Entregue, linha.Situacao);
        Assert.Equal(1, envios.Contagens[SituacaoEnvioCriacao.Entregue]);
    }
}

using System.Net;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComprasMonitor.UnitTests;

/// <summary>Entrega do cadastro de órgãos aos destinos vindos do BillingCore (LicitaCore/ARP Mailer).</summary>
public class EntregaOrgaosTests
{
    private static readonly DateTimeOffset Agora = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    private static AssinaturaEmpresa Assinatura(string vinculados) =>
        new() { CompanyId = Guid.NewGuid(), GlobalTenantId = "g", Status = "active", ProdutosVinculadosJson = vinculados };

    [Fact]
    public void Destino_PreferenciaLicitaCore_DepoisArpMailer()
    {
        var ambos = DestinosEntrega.Escolher(Assinatura("""[{"sistema":"arpmailer","local_tenant_id":"7"},{"sistema":"licitacore","local_tenant_id":"12"}]"""));
        Assert.Equal(("licitacore", "12"), (ambos!.Sistema, ambos.LocalTenantId));
        var soArp = DestinosEntrega.Escolher(Assinatura("""[{"sistema":"arpmailer","local_tenant_id":"7"}]"""));
        Assert.Equal("arpmailer", soArp!.Sistema);
        Assert.Null(DestinosEntrega.Escolher(Assinatura("[]")));
    }

    private static (OrgaoColetado Orgao, ContatoOrgao Email) Orgao(DateTimeOffset coleta)
    {
        var orgao = new OrgaoColetado
        {
            Id = Guid.NewGuid(), Cnpj = "76970326000103", Nome = "MUNICIPIO DE COLORADO", Uf = "PR", Municipio = "Colorado",
            Esfera = EsferaAdministrativa.Municipal, Natureza = NaturezaJuridica.AdministracaoDireta, QtdEditais = 1,
            PrimeiraColetaEm = coleta, UltimaColetaEm = coleta,
        };
        var email = new ContatoOrgao
        {
            Id = Guid.NewGuid(), OrgaoId = orgao.Id, Tipo = TipoContatoOrgao.Email, Chave = "licitacao@colorado.pr.gov.br",
            Valor = "licitacao@colorado.pr.gov.br", ConfiancaMaxima = 90, QtdEditais = 1, PrimeiraVezEm = coleta, UltimaVezEm = coleta,
        };
        email.Origens.Add(new OrigemContatoOrgao
        {
            Id = Guid.NewGuid(), ContatoId = email.Id, ExtracaoId = Guid.NewGuid(), OportunidadeId = Guid.NewGuid(),
            DocumentoNome = "Edital", Pagina = 3, Confianca = 90, Metodo = "regex-contexto-v1", ColetadoEm = coleta,
        });
        orgao.Contatos.Add(email);
        return (orgao, email);
    }

    [Fact]
    public async Task Planeja_Envia_NaoReenviaSemMudanca_EReenviaQuandoMuda()
    {
        var companyId = Guid.NewGuid();
        using var f = new TestDbContextFactory(companyId);
        var (orgao, email) = Orgao(Agora.AddHours(-1));
        f.Db.OrgaosColetados.Add(orgao);
        await f.Db.SaveChangesAsync();
        var destino = new DestinoEntrega(companyId, DestinosEntrega.LicitaCore, "12");

        var corpos = new List<JsonNode>();
        var client = new LicitaCoreClient(new HttpClient(new StubHttpHandler(req =>
        {
            corpos.Add(JsonNode.Parse(req.Content!.ReadAsStringAsync().Result)!);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"status":"ok","account":{"id":55}}""") };
        })), "https://licitacore.test", "token", "segredo");
        var entrega = new EntregaOrgaos(NullLogger.Instance);

        Assert.Equal(1, await entrega.PlanejarAsync(f.Db, destino, 100, Agora, default));
        Assert.Equal(1, await entrega.EnviarAsync(f.Db, destino, client, 100, Agora, default));
        var payload = Assert.Single(corpos);
        Assert.Equal(2, payload["versao"]!.GetValue<int>());
        Assert.Equal("12", payload["destino"]!["tenant_id"]!.GetValue<string>());
        Assert.Equal("licitacao@colorado.pr.gov.br", payload["contatos"]![0]!["email"]!.GetValue<string>());
        Assert.Equal(3, payload["contatos"]![0]!["origem"]!["pagina"]!.GetValue<int>());
        var e = await f.Db.EntregasOrgaos.SingleAsync();
        Assert.Equal((SituacaoEntrega.Entregue, 55L), (e.Situacao, e.RemotoId!.Value));

        // Sem coleta nova: nada a avaliar nem reenviar.
        Assert.Equal(0, await entrega.PlanejarAsync(f.Db, destino, 100, Agora.AddMinutes(5), default));
        Assert.Equal(0, await entrega.EnviarAsync(f.Db, destino, client, 100, Agora.AddMinutes(5), default));

        // Coleta nova sem mudança de conteúdo: reavalia, mas o hash é o mesmo.
        orgao.UltimaColetaEm = Agora.AddMinutes(10);
        await f.Db.SaveChangesAsync();
        Assert.Equal(0, await entrega.PlanejarAsync(f.Db, destino, 100, Agora.AddMinutes(11), default));

        // Contato novo: reenvia o órgão.
        f.Db.ContatosOrgaos.Add(new ContatoOrgao
        {
            Id = Guid.NewGuid(), OrgaoId = orgao.Id, Tipo = TipoContatoOrgao.Telefone, Chave = "554433211213", Valor = "554433211213",
            ConfiancaMaxima = 60, QtdEditais = 1, PrimeiraVezEm = Agora, UltimaVezEm = Agora,
        });
        orgao.UltimaColetaEm = Agora.AddMinutes(20);
        await f.Db.SaveChangesAsync();
        Assert.Equal(1, await entrega.PlanejarAsync(f.Db, destino, 100, Agora.AddMinutes(21), default));
        Assert.Equal(1, await entrega.EnviarAsync(f.Db, destino, client, 100, Agora.AddMinutes(21), default));
        Assert.Equal("554433211213", corpos[1]["orgao"]!["telefones"]![0]!["numero"]!.GetValue<string>());
    }

    [Fact]
    public async Task ArpMailer_MesmoContratoNaRotaDele_ComDestinoArp()
    {
        var companyId = Guid.NewGuid();
        using var f = new TestDbContextFactory(companyId);
        f.Db.OrgaosColetados.Add(Orgao(Agora.AddHours(-1)).Orgao);
        await f.Db.SaveChangesAsync();
        var destino = new DestinoEntrega(companyId, DestinosEntrega.ArpMailer, "7");

        HttpRequestMessage? pedido = null;
        JsonNode? corpo = null;
        var client = new LicitaCoreClient(new HttpClient(new StubHttpHandler(req =>
        {
            pedido = req;
            corpo = JsonNode.Parse(req.Content!.ReadAsStringAsync().Result);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"status":"ok","account":{"id":31}}""") };
        })), "https://arp.test", "token", "segredo", LicitaCoreClient.RotaArpMailer);
        var entrega = new EntregaOrgaos(NullLogger.Instance);

        Assert.Equal(1, await entrega.PlanejarAsync(f.Db, destino, 100, Agora, default));
        Assert.Equal(1, await entrega.EnviarAsync(f.Db, destino, client, 100, Agora, default));
        Assert.Equal("https://arp.test/v1/integracao/comprasmonitor/orgaos", pedido!.RequestUri!.ToString());
        Assert.StartsWith("sha256=", pedido.Headers.GetValues("X-Signature").Single());
        Assert.Equal(("arpmailer", "7"), (corpo!["destino"]!["sistema"]!.GetValue<string>(), corpo["destino"]!["tenant_id"]!.GetValue<string>()));
        Assert.Equal(31L, (await f.Db.EntregasOrgaos.SingleAsync()).RemotoId);
    }

    [Fact]
    public async Task Conflito_VaiParaRevisao_ETransitoriaReagenda()
    {
        var companyId = Guid.NewGuid();
        using var f = new TestDbContextFactory(companyId);
        f.Db.OrgaosColetados.Add(Orgao(Agora.AddHours(-1)).Orgao);
        await f.Db.SaveChangesAsync();
        var destino = new DestinoEntrega(companyId, DestinosEntrega.LicitaCore, "12");
        var entrega = new EntregaOrgaos(NullLogger.Instance);
        await entrega.PlanejarAsync(f.Db, destino, 100, Agora, default);

        var status = HttpStatusCode.ServiceUnavailable;
        var client = new LicitaCoreClient(new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(status)
            { Content = new StringContent("""{"error":{"code":"CNPJ_CONFLICT"}}""") })), "https://licitacore.test", "t", "s");

        await entrega.EnviarAsync(f.Db, destino, client, 100, Agora, default);
        var e = await f.Db.EntregasOrgaos.SingleAsync();
        Assert.Equal(SituacaoEntrega.Falha, e.Situacao);
        Assert.Equal(Agora.AddMinutes(10), e.ProximaTentativaEm);

        status = HttpStatusCode.Conflict;
        await entrega.EnviarAsync(f.Db, destino, client, 100, Agora.AddMinutes(11), default);
        Assert.Equal(SituacaoEntrega.Revisao, (await f.Db.EntregasOrgaos.SingleAsync()).Situacao);
    }
}

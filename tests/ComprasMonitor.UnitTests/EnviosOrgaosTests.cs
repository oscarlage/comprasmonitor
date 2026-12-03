using System.Text;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Pages.Orgaos;
using Microsoft.AspNetCore.Mvc;

namespace ComprasMonitor.UnitTests;

/// <summary>Tela de envio dos órgãos ao destino integrado: situação, motivo e isolamento por empresa.</summary>
public class EnviosOrgaosTests
{
    private static readonly DateTimeOffset Agora = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static EntregaOrgao Entrega(SituacaoEntrega s, int tentativas = 0, string? erro = null, DateTimeOffset? avaliada = null) => new()
    {
        Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), Sistema = DestinosEntrega.LicitaCore, LocalTenantId = "12", OrgaoId = Guid.NewGuid(),
        Situacao = s, Tentativas = tentativas, Erro = erro, AvaliadaEm = avaliada ?? Agora,
        EntregueEm = s is SituacaoEntrega.Entregue or SituacaoEntrega.Revisao ? Agora : null,
    };

    [Fact]
    public void Avaliar_SemLinhaDeEntrega_ExplicaOMotivo()
    {
        Assert.Contains("Sem e-mail, telefone ou responsável", SituacaoEnvio.Avaliar(null, Agora, temContatoUtil: false, temDestino: true).Motivo);
        Assert.Contains("não tem LicitaCore nem ARP Mailer", SituacaoEnvio.Avaliar(null, Agora, temContatoUtil: true, temDestino: false).Motivo);
        var (estado, motivo) = SituacaoEnvio.Avaliar(null, Agora, temContatoUtil: true, temDestino: true);
        Assert.Equal(EstadoEnvio.NaoEnviado, estado);
        Assert.Contains("próxima rodada", motivo);
    }

    [Fact]
    public void Avaliar_ComLinhaDeEntrega_SegueASituacaoGravada()
    {
        Assert.Equal((EstadoEnvio.Entregue, (string?)null), SituacaoEnvio.Avaliar(Entrega(SituacaoEntrega.Entregue), Agora, true, true));
        // Recoletado depois da última avaliação: continua entregue, com aviso de que há dado novo a caminho.
        var recoletado = SituacaoEnvio.Avaliar(Entrega(SituacaoEntrega.Entregue, avaliada: Agora.AddHours(-1)), Agora, true, true);
        Assert.Equal(EstadoEnvio.Entregue, recoletado.Estado);
        Assert.Contains("edital novo", recoletado.Motivo);
        Assert.Equal(EstadoEnvio.NaFila, SituacaoEnvio.Avaliar(Entrega(SituacaoEntrega.Pendente), Agora, true, true).Estado);
        var revisao = SituacaoEnvio.Avaliar(Entrega(SituacaoEntrega.Revisao, erro: "CNPJ em 2 contas"), Agora, true, true);
        Assert.Equal(EstadoEnvio.Revisao, revisao.Estado);
        Assert.Contains("CNPJ em 2 contas", revisao.Motivo);
    }

    [Fact]
    public void Avaliar_Falha_DistingueRetentativaDeTentativasEsgotadas()
    {
        var retentar = SituacaoEnvio.Avaliar(Entrega(SituacaoEntrega.Falha, tentativas: 2, erro: "HTTP 503"), Agora, true, true);
        Assert.Contains("será tentado de novo", retentar.Motivo);
        var esgotada = SituacaoEnvio.Avaliar(Entrega(SituacaoEntrega.Falha, tentativas: EntregaOrgaos.MaxTentativasPadrao, erro: "HTTP 401"), Agora, true, true);
        Assert.Equal(EstadoEnvio.Falha, esgotada.Estado);
        Assert.Contains("tentativas automáticas acabaram: HTTP 401", esgotada.Motivo);
    }

    [Fact]
    public void ContatoEnviado_SoQuandoEntregueDepoisDeVistoOContato()
    {
        var contato = new ContatoOrgao { UltimaVezEm = Agora.AddHours(-1) };
        Assert.True(SituacaoEnvio.ContatoEnviado(contato, Entrega(SituacaoEntrega.Entregue)));
        Assert.False(SituacaoEnvio.ContatoEnviado(new ContatoOrgao { UltimaVezEm = Agora.AddHours(1) }, Entrega(SituacaoEntrega.Entregue)));
        Assert.False(SituacaoEnvio.ContatoEnviado(contato, Entrega(SituacaoEntrega.Pendente)));
        Assert.False(SituacaoEnvio.ContatoEnviado(contato, null));
    }

    private static OrgaoColetado Orgao(string cnpj, string nome, bool comContato, DateTimeOffset coleta)
    {
        var o = new OrgaoColetado
        {
            Id = Guid.NewGuid(), Cnpj = cnpj, Nome = nome, Uf = "PR", Esfera = EsferaAdministrativa.Municipal,
            Natureza = NaturezaJuridica.AdministracaoDireta, QtdEditais = 1, PrimeiraColetaEm = coleta.AddDays(-3), UltimaColetaEm = coleta,
        };
        if (comContato)
            o.Contatos.Add(new ContatoOrgao
            {
                Id = Guid.NewGuid(), OrgaoId = o.Id, Tipo = TipoContatoOrgao.Email, Chave = "licitacao@" + cnpj + ".gov.br",
                Valor = "licitacao@" + cnpj + ".gov.br", ConfiancaMaxima = 90, QtdEditais = 1, PrimeiraVezEm = coleta, UltimaVezEm = coleta,
            });
        return o;
    }

    private static EntregaOrgao EntregaDe(Guid companyId, Guid orgaoId, SituacaoEntrega s, int tentativas = 0, string? erro = null) => new()
    {
        Id = Guid.NewGuid(), CompanyId = companyId, Sistema = DestinosEntrega.LicitaCore, LocalTenantId = "12", OrgaoId = orgaoId,
        Situacao = s, Tentativas = tentativas, Erro = erro, AvaliadaEm = Agora, EntregueEm = s == SituacaoEntrega.Entregue ? Agora : null, RemotoId = 77,
    };

    private sealed record Cenario(TestDbContextFactory F, OrgaoColetado Entregue, OrgaoColetado ComFalha, OrgaoColetado Aguardando, OrgaoColetado SemContato) : IDisposable
    {
        public void Dispose() => F.Dispose();
    }

    /// <summary>Empresa A (cliente, com assinatura): um órgão entregue, um com falha esgotada, um ainda não planejado e um sem contato.
    /// A empresa B tem entrega do órgão que A ainda não recebeu.</summary>
    private static async Task<Cenario> MontarAsync(bool clienteComAssinatura)
    {
        var a = Guid.NewGuid();
        var f = new TestDbContextFactory(a);
        f.Db.Companies.Add(new Company { Id = a, Name = "Seger", Document = "12345678000195" });
        if (clienteComAssinatura)
            f.Db.AssinaturasEmpresas.Add(new AssinaturaEmpresa { CompanyId = a, GlobalTenantId = "g1", Status = "active" });
        var entregue = Orgao("11111111000111", "MUNICIPIO A", true, Agora.AddHours(-5));
        var falha = Orgao("22222222000122", "MUNICIPIO B", true, Agora.AddHours(-4));
        var aguardando = Orgao("33333333000133", "MUNICIPIO C", true, Agora.AddHours(-3));
        var semContato = Orgao("44444444000144", "MUNICIPIO D", false, Agora.AddHours(-2));
        f.Db.OrgaosColetados.AddRange(entregue, falha, aguardando, semContato);
        if (clienteComAssinatura)
            f.Db.EntregasOrgaos.AddRange(
                EntregaDe(a, entregue.Id, SituacaoEntrega.Entregue),
                EntregaDe(a, falha.Id, SituacaoEntrega.Falha, EntregaOrgaos.MaxTentativasPadrao, "HTTP 401 assinatura inválida"));
        await f.Db.SaveChangesAsync();

        var b = Guid.NewGuid();
        await using (var outra = f.NovoContexto(b))
        {
            outra.Companies.Add(new Company { Id = b, Name = "Outra", Document = "98765432000110" });
            outra.EntregasOrgaos.Add(EntregaDe(b, aguardando.Id, SituacaoEntrega.Entregue));
            await outra.SaveChangesAsync();
        }
        return new Cenario(f, entregue, falha, aguardando, semContato);
    }

    [Fact]
    public async Task Cliente_VeSoOsOrgaosDele_ComSituacaoEMotivo()
    {
        using var c = await MontarAsync(clienteComAssinatura: true);
        var page = new EnviosModel(c.F.Db);
        await page.OnGetAsync(default);

        Assert.True(page.VisaoCliente);
        Assert.Equal([c.ComFalha.Id, c.Entregue.Id], page.Linhas.Select(l => l.Id));
        var entregue = page.Linhas.Single(l => l.Id == c.Entregue.Id);
        Assert.Equal((EstadoEnvio.Entregue, "LicitaCore", 77L, (DateTimeOffset?)Agora), (entregue.Estado, entregue.Destino, entregue.ContaRemota!.Value, entregue.EntregueEm));
        var falha = page.Linhas.Single(l => l.Id == c.ComFalha.Id);
        Assert.Equal(EstadoEnvio.Falha, falha.Estado);
        Assert.Contains("tentativas automáticas acabaram: HTTP 401 assinatura inválida", falha.Motivo);

        // A entrega da empresa B não conta para A: o órgão C aparece só como "aguardando avaliação".
        Assert.Equal(new EnviosModel.Contagem(Coletados: 2, Entregues: 1, NaFila: 0, Falhas: 1, Revisao: 0, NaoEnviados: 0, SemContato: 1, AguardandoAvaliacao: 1),
            page.Resumo);
    }

    [Fact]
    public async Task Cliente_FiltraPorSituacaoEExportaCsv()
    {
        using var c = await MontarAsync(clienteComAssinatura: true);
        var page = new EnviosModel(c.F.Db) { Situacao = EstadoEnvio.Falha };
        await page.OnGetAsync(default);
        Assert.Equal(c.ComFalha.Id, Assert.Single(page.Linhas).Id);

        var csv = Assert.IsType<FileContentResult>(await new EnviosModel(c.F.Db) { Situacao = EstadoEnvio.Falha }.OnGetCsvAsync(default));
        var texto = Encoding.UTF8.GetString(csv.FileContents).TrimStart('﻿');
        var linhas = texto.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length > 1
            ? texto.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            : texto.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, linhas.Length);
        Assert.StartsWith("Órgão;CNPJ;", linhas[0]);
        Assert.Contains("MUNICIPIO B", linhas[1]);
        Assert.Contains("Falha", linhas[1]);
    }

    [Fact]
    public async Task Operacao_SemAssinatura_VeTudoComoNaoEnviado_ComOMotivo()
    {
        using var c = await MontarAsync(clienteComAssinatura: false);
        var page = new EnviosModel(c.F.Db);
        await page.OnGetAsync(default);

        Assert.False(page.VisaoCliente);
        Assert.Equal(4, page.Linhas.Count);
        Assert.All(page.Linhas, l => Assert.Equal(EstadoEnvio.NaoEnviado, l.Estado));
        Assert.Contains("Sem e-mail, telefone ou responsável", page.Linhas.Single(l => l.Id == c.SemContato.Id).Motivo);
        Assert.Contains("não tem LicitaCore nem ARP Mailer", page.Linhas.Single(l => l.Id == c.Aguardando.Id).Motivo);
        Assert.Equal((4, 4, 1), (page.Resumo.Coletados, page.Resumo.NaoEnviados, page.Resumo.SemContato));
    }
}

using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using UglyToad.PdfPig.Writer;

namespace ComprasMonitor.UnitTests;

/// <summary>
/// Extrator de dados de editais. Os casos de órgão municipal (14.133) e de sociedade de economia
/// mista (13.303) usam documentos reais do PNCP (Fixtures/Extracao, baixados em 30/10/2026:
/// Município de Colorado/PR 2025/107 em DOCX e Banco do Nordeste 2025/84 em PDF, este extraído do
/// ZIP publicado). Cenários sem documento real disponível (Sistema S, fornecedor, digitalizado,
/// corrompido) usam textos montados nos mesmos padrões dos reais.
/// </summary>
public class ExtracaoTests : IDisposable
{
    private static readonly DateTimeOffset Agora = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
    private readonly string _pastaTemp = Path.Combine(Path.GetTempPath(), "cm-extracao-testes-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_pastaTemp)) Directory.Delete(_pastaTemp, true);
    }

    // ---------- Documentos reais ----------

    private static ResultadoExtracao ExtrairFixture(string arquivo, ContextoOportunidade ctx)
    {
        using var fs = File.OpenRead(StubHttpHandler.FixturePath("Extracao/" + arquivo));
        var lidos = LeitorDocumentos.Ler(fs, arquivo, "https://pncp.gov.br/x", Limites);
        Assert.All(lidos, l => Assert.Equal(SituacaoDocumento.Lido, l.Situacao));
        return ExtratorDados.Extrair(ctx, lidos.Select(l => l.Texto!).ToList(), Agora);
    }

    private static readonly LimitesLeitura Limites = new(50_000_000, 100_000_000, 400);

    private static readonly ContextoOportunidade Colorado =
        new("76970326000103", "MUNICIPIO DE COLORADO", OpportunitySphere.Municipal, ConnectorIds.PncpApi, "137/2025");

    [Fact] // cenários 1, 6 e 8
    public void EditalMunicipal_ExtraiEmailTelefoneUnidadesERegime14133()
    {
        var r = ExtrairFixture("edital-colorado-2025-107.docx", Colorado);

        var email = Assert.Single(r.DoOrgao(TipoDado.Email));
        Assert.Equal("licitacao@colorado.pr.gov.br", email.ValorNormalizado);
        Assert.Contains("licitacao@colorado.pr.gov.br", email.Trecho);
        Assert.Equal("554433211213", Assert.Single(r.DoOrgao(TipoDado.Telefone)).ValorNormalizado);
        Assert.Equal("colorado.pr.gov.br", Assert.Single(r.DoOrgao(TipoDado.Site)).ValorNormalizado);

        var unidades = r.DoOrgao(TipoDado.Unidade).Where(u => u.Confianca >= PayloadLicitaCore.ConfiancaMinima).Select(u => u.ValorNormalizado).ToList();
        Assert.Contains("fundo municipal de saude", unidades);
        Assert.Contains("secretaria municipal de saude", unidades);
        // O CNPJ do Fundo Municipal de Saúde, no preâmbulo, é do lado do órgão (não de fornecedor).
        Assert.Contains(r.DoOrgao(TipoDado.Cnpj), c => c.ValorNormalizado == "08788720000175");

        var prefeita = Assert.Single(r.DoOrgao(TipoDado.Responsavel), d => d.ValorNormalizado == "Rosimeire Chiquim");
        Assert.Equal("Prefeita", prefeita.Papel);

        Assert.Equal(NaturezaJuridica.AdministracaoDireta, r.Natureza);
        Assert.Equal(EsferaAdministrativa.Municipal, r.Esfera);
        Assert.Equal(RegimeJuridico.Lei14133, r.RegimeDeclarado);
        Assert.Equal(SituacaoRegime.Confirmado, r.SituacaoRegime);
        Assert.Equal(ValidacaoDado.Valido, Assert.Single(r.Dados, d => d.Tipo == TipoDado.NumeroProcesso).Validacao);
    }

    [Fact] // cenário 5 (real): a plataforma BNC aparece com e-mail e telefone — são de terceiro
    public void EditalMunicipal_ContatosDaPlataformaDePregaoSaoDeTerceiro()
    {
        var r = ExtrairFixture("edital-colorado-2025-107.docx", Colorado);

        Assert.Equal(VinculoDado.Terceiro, Assert.Single(r.Dados, d => d.ValorNormalizado == "contato@bnc.org.br").Vinculo);
        Assert.Equal(VinculoDado.Terceiro, Assert.Single(r.Dados, d => d.ValorNormalizado == "554230264550").Vinculo);
        // Placeholder do modelo de ata não vira responsável.
        Assert.DoesNotContain(r.Dados, d => d.Tipo == TipoDado.Responsavel && d.ValorNormalizado.Contains("Representante"));
    }

    [Fact] // cenário 7
    public void EmpresaEstatal_LeiDe13303Confirmada()
    {
        var r = ExtrairFixture("edital-bnb-2025-84.pdf",
            new("07237373000120", "BANCO DO NORDESTE DO BRASIL S.A.", OpportunitySphere.Federal, ConnectorIds.PncpApi, null));

        Assert.Equal(NaturezaJuridica.SociedadeEconomiaMista, r.Natureza);
        Assert.Equal(RegimeJuridico.Lei13303, r.RegimeDeclarado);
        Assert.Equal(RegimeJuridico.Lei13303, r.RegimeEsperado);
        Assert.Equal(SituacaoRegime.Confirmado, r.SituacaoRegime);
        Assert.Contains(r.DoOrgao(TipoDado.Email), e => e.ValorNormalizado == "licitacoes@bnb.gov.br" && e.Pagina == 8);
        // Sites .gov.br citados para certidões (TCU, IBAMA) não são do órgão.
        Assert.Equal("bnb.gov.br", Assert.Single(r.DoOrgao(TipoDado.Site)).ValorNormalizado);
    }

    [Fact] // real: "com sede na Avenida juntamente…" incompleto; o endereço vem depois, com erro de digitação
    public void Colorado_EnderecoDaSede_ComoEscritoNoPreambulo()
    {
        var r = ExtrairFixture("edital-colorado-2025-107.docx", Colorado);
        var endereco = Assert.Single(r.DoOrgao(TipoDado.Endereco));
        Assert.Equal("AnevidaBrasil nº 1250, Centro, Colorado, Estado do Paraná", endereco.ValorNormalizado);
        Assert.Equal(70, endereco.Confianca);
    }

    // ---------- Textos montados ----------

    [Fact]
    public void Endereco_SoNoPreambulo_ComNumero_ECep()
    {
        var r = Extrair("PREFEITURA MUNICIPAL DE ITU, com sede na Rua Barão de Itaim, nº 105, Centro, CEP 13300-160, Itu/SP, torna público que realizará licitação.\n"
            + "O Município, com sede na Avenida juntamente com o Fundo Municipal.\n"
            + new string('x', 4200) + "\nEntrega na sede da contratante, situada na Rua das Flores, 99.");
        var endereco = Assert.Single(r.DoOrgao(TipoDado.Endereco));
        Assert.Equal("Rua Barão de Itaim, nº 105, Centro, CEP 13300-160, Itu/SP", endereco.ValorNormalizado);
        Assert.Equal(80, endereco.Confianca);
        Assert.Equal("13300160", PayloadOrgao.Cep(endereco.ValorNormalizado));
        Assert.Null(PayloadOrgao.Cep("AnevidaBrasil nº 1250, Centro"));

        var licitante = Extrair("A licitante vencedora, com sede na Rua Sete, nº 10, Curitiba, assinará o contrato.");
        Assert.Empty(licitante.DoOrgao(TipoDado.Endereco));
    }

    private static ResultadoExtracao Extrair(string texto, ContextoOportunidade? ctx = null, string nome = "Edital.pdf") =>
        ExtratorDados.Extrair(ctx ?? new(null, null, null, null, null),
            [new TextoDocumento(nome, "https://exemplo.gov.br/doc", [new PaginaTexto(1, texto)])], Agora);

    [Fact] // cenário 2
    public void TermoDeReferencia_EmailsTelefonesEResponsaveis()
    {
        var r = Extrair("""
            TERMO DE REFERÊNCIA
            A Secretaria de Estado de Saúde de Minas Gerais, por meio da Diretoria de Compras.
            Fiscal do contrato: Maria Aparecida dos Santos, e-mail compras.saude@saude.mg.gov.br, telefone (31) 3916-0123.
            Gestor do contrato - Carlos Eduardo Lima
            Dúvidas sobre a especificação pelo e-mail suporte.ti@saude.mg.gov.br ou pelo WhatsApp (31) 99876-5432.
            """, new(null, "SECRETARIA DE ESTADO DE SAUDE", OpportunitySphere.Estadual, null, null), "Termo de Referência.pdf");

        Assert.Equal(2, r.DoOrgao(TipoDado.Email).Count());
        Assert.Equal(["553139160123", "5531998765432"],
            r.DoOrgao(TipoDado.Telefone).Select(t => t.ValorNormalizado).Order().ToList());
        var fiscal = Assert.Single(r.DoOrgao(TipoDado.Responsavel), d => d.ValorNormalizado == "Maria Aparecida dos Santos");
        Assert.Equal("Fiscal do contrato", fiscal.Papel);
        Assert.Contains(r.DoOrgao(TipoDado.Responsavel), d => d.ValorNormalizado == "Carlos Eduardo Lima" && d.Papel == "Gestor do contrato");
        Assert.All(r.Dados, d => Assert.Equal(1, d.Pagina));
    }

    [Fact] // produção: PDF com NUL no texto derrubava a gravação; título de documento lido como pessoa
    public void TextoComNul_ETituloDeDocumentoNaoViraResponsavel()
    {
        Assert.Equal("a b", new PaginaTexto(1, "a\0b").Texto);

        var r = Extrair("""
            Fiscal do contrato: Termo de Referência
            Gestor do contrato - Estudo Técnico Preliminar
            """);

        Assert.DoesNotContain(r.Dados, d => d.Tipo == TipoDado.Responsavel);
    }

    [Fact] // cenários 3 e 4
    public void DocumentoSoComDadosInstitucionais_SemContatos()
    {
        var r = Extrair("""
            EDITAL DE PREGÃO ELETRÔNICO Nº 12/2026
            O MUNICÍPIO DE ITAÚNA, inscrito no CNPJ sob nº 18.315.226/0001-47, por intermédio da Secretaria Municipal de Educação,
            torna público que realizará licitação regida pela Lei nº 14.133, de 1º de abril de 2021.
            """, new(null, "MUNICIPIO DE ITAUNA", OpportunitySphere.Municipal, "outro.portal", null));

        Assert.Empty(r.DoOrgao(TipoDado.Email));
        Assert.Empty(r.DoOrgao(TipoDado.Telefone));
        Assert.Empty(r.DoOrgao(TipoDado.Responsavel));
        // Sem identificador oficial (não é PNCP), o CNPJ do preâmbulo com DV válido é usado.
        Assert.Equal("18315226000147", r.OrgaoCnpj);
        Assert.Contains(r.DoOrgao(TipoDado.Unidade), u => u.ValorNormalizado == "secretaria municipal de educacao" && u.Confianca >= 50);
        Assert.Equal(SituacaoRegime.Confirmado, r.SituacaoRegime);
        Assert.Equal("12/2026", Assert.Single(r.Dados, d => d.Tipo == TipoDado.NumeroEdital).ValorNormalizado);
    }

    [Fact] // cenário 5
    public void ContatosDeFornecedorEFabricante_NaoSaoAssociadosAoOrgao()
    {
        var r = Extrair("""
            ANEXO II – MODELO DE PROPOSTA
            Razão social da licitante: _______ CNPJ: _______
            Referência de mercado: fabricante Ruckus, contato do fabricante vendas@fabricante-redes.com.br, telefone (11) 4004-1234.
            A CONTRATADA deverá manter o e-mail atendimento@empresa.com.br ativo. Inscrita no CNPJ 11.222.333/0001-81.
            Esclarecimentos com o pregoeiro pelo e-mail pregao@itauna.mg.gov.br.
            """, new("18315226000147", "MUNICIPIO DE ITAUNA", OpportunitySphere.Municipal, ConnectorIds.PncpApi, null));

        Assert.Equal("pregao@itauna.mg.gov.br", Assert.Single(r.DoOrgao(TipoDado.Email)).ValorNormalizado);
        Assert.Equal(VinculoDado.Terceiro, Assert.Single(r.Dados, d => d.ValorNormalizado == "vendas@fabricante-redes.com.br").Vinculo);
        Assert.Equal(VinculoDado.Terceiro, Assert.Single(r.Dados, d => d.ValorNormalizado == "atendimento@empresa.com.br").Vinculo);
        Assert.Equal(VinculoDado.Terceiro, Assert.Single(r.Dados, d => d.ValorNormalizado == "551140041234").Vinculo);
        Assert.Equal(VinculoDado.Terceiro, Assert.Single(r.Dados, d => d.ValorNormalizado == "11222333000181").Vinculo);
    }

    [Fact] // cenário 9
    public void SistemaS_RegulamentoProprioConfirmado()
    {
        var r = Extrair("""
            SERVIÇO NACIONAL DE APRENDIZAGEM INDUSTRIAL – SENAI – DEPARTAMENTO REGIONAL DA BAHIA
            AVISO DE LICITAÇÃO – PREGÃO ELETRÔNICO Nº 45/2026
            A licitação será regida pelo Regulamento de Licitações e Contratos do SESI/SENAI, aprovado pela Resolução nº 516/2011,
            aplicando-se subsidiariamente a Lei nº 14.133/2021 e a Lei Complementar nº 123/2006 quanto ao tratamento de ME e EPP.
            Informações: licitacao@fieb.org.br
            """, new(null, "SENAI DR/BA", null, ConnectorIds.FiebProcessos, null));

        Assert.Equal(NaturezaJuridica.ServicoSocialAutonomo, r.Natureza);
        Assert.Equal(EsferaAdministrativa.NaoAplicavel, r.Esfera);
        Assert.Equal(RegimeJuridico.RegulamentoProprio, r.RegimeDeclarado);
        Assert.Equal(SituacaoRegime.Confirmado, r.SituacaoRegime);
        Assert.Contains("SESI/SENAI", r.Regulamento);
        Assert.Equal("licitacao@fieb.org.br", Assert.Single(r.DoOrgao(TipoDado.Email)).ValorNormalizado);
    }

    [Fact] // cenário 10
    public void VariasLeisCitadas_SoAFundamentacaoContaComoDeclarada()
    {
        var r = Extrair("""
            PREFEITURA MUNICIPAL DE BETIM — EDITAL Nº 3/2026
            Este pregão é regido pela Lei Federal nº 14.133/2021.
            """ + new string(' ', 4500) + """
            Contratos anteriores, firmados sob a Lei 8.666/93, permanecem válidos. O valor de referência é R$ 13.303,00.
            Empresas estatais seguem a Lei 13.303/2016, que não se aplica a este certame.
            """, new(null, "PREFEITURA MUNICIPAL DE BETIM", OpportunitySphere.Municipal, null, null));

        Assert.Equal(RegimeJuridico.Lei14133, r.RegimeDeclarado);
        Assert.Equal(SituacaoRegime.Confirmado, r.SituacaoRegime);
    }

    [Fact] // cenário 10 (divergência): declarado ≠ esperado vira revisão, sem correção
    public void RegimeDeclaradoDivergenteDoEsperado_MarcaDivergente()
    {
        var r = Extrair("A presente licitação, regida pela Lei nº 13.303/2016, ...",
            new(null, "MUNICIPIO DE CONTAGEM", OpportunitySphere.Municipal, null, null));

        Assert.Equal(RegimeJuridico.Lei13303, r.RegimeDeclarado);
        Assert.Equal(RegimeJuridico.Lei14133, r.RegimeEsperado);
        Assert.Equal(SituacaoRegime.Divergente, r.SituacaoRegime);
    }

    // ---------- Validadores ----------

    [Theory]
    [InlineData("76.970.326/0001-03", true)]
    [InlineData("76970326000104", false)]
    [InlineData("12.ABC.345/01DE-35", true)]   // exemplo oficial da Receita (CNPJ alfanumérico)
    [InlineData("12.ABC.345/01DE-36", false)]
    [InlineData("11.111.111/1111-11", false)]
    [InlineData("123", false)]
    public void Cnpj_ValidaDigitos(string cnpj, bool valido) => Assert.Equal(valido, Cnpj.Valido(cnpj));

    [Theory]
    [InlineData(31, "3916-0123", "553139160123")]
    [InlineData(11, "98765-4321", "5511987654321")]
    [InlineData(20, "3916-0123", null)]   // DDD inexistente
    [InlineData(31, "1916-0123", null)]   // fixo não começa com 1
    public void Telefone_Normaliza(int ddd, string numero, string? esperado) => Assert.Equal(esperado, TelefoneBr.Normalizar(ddd, numero));

    // ---------- Leitura de formatos ----------

    [Fact] // cenário 11
    public void PdfDigitalizado_SemTexto()
    {
        var builder = new PdfDocumentBuilder();
        var pagina = builder.AddPage(595, 842);
        pagina.DrawRectangle(new UglyToad.PdfPig.Core.PdfPoint(50, 50), 400, 600);
        var lidos = Ler(builder.Build(), "digitalizado.pdf");
        Assert.Equal(SituacaoDocumento.SemTexto, Assert.Single(lidos).Situacao);
    }

    [Fact] // cenário 12
    public void DocumentoCorrompido_Falha()
    {
        var pdf = Assert.Single(Ler(Encoding.ASCII.GetBytes("%PDF-1.7\nlixo sem estrutura"), "edital.pdf"));
        Assert.Equal(SituacaoDocumento.Falha, pdf.Situacao);

        var docx = Docx("Edital com texto suficiente para ser lido pelo extrator de dados do edital.");
        var truncado = Ler(docx[..(docx.Length / 2)], "edital.docx");
        Assert.All(truncado, d => Assert.Equal(SituacaoDocumento.Falha, d.Situacao));
    }

    [Fact]
    public void Doc97_NaoSuportado()
    {
        var bytes = new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0 };
        var lido = Assert.Single(Ler(bytes, "edital.doc"));
        Assert.Equal(SituacaoDocumento.NaoSuportado, lido.Situacao);
        Assert.Equal("doc", lido.Formato);
    }

    [Fact]
    public void ZipAninhado_LeDocxDentroDeZipDentroDeZip_EIgnoraPathTraversal()
    {
        var interno = Zip(("../../etc/edital.docx", Docx("O pregoeiro atende pelo e-mail pregao@betim.mg.gov.br durante o expediente.")));
        var externo = Zip(("pasta/anexos.zip", interno), ("planilha.xlsx", Encoding.ASCII.GetBytes("nao e zip")));
        var lidos = Ler(externo, "edital.zip");

        var docx = Assert.Single(lidos, l => l.Situacao == SituacaoDocumento.Lido);
        Assert.Equal("docx", docx.Formato);
        Assert.EndsWith("edital.docx", docx.Nome);
        Assert.DoesNotContain("..", docx.Nome);
        Assert.True(docx.DentroDeZip);
    }

    [Fact]
    public void ZipBomb_Recusado()
    {
        var bomba = Zip(("grande.txt", new byte[20_000_000]));
        var lido = Assert.Single(Ler(bomba, "bomba.zip"));
        Assert.Equal(SituacaoDocumento.Falha, lido.Situacao);
        Assert.Contains("ZIP bomb", lido.Erro);
    }

    // ---------- Segurança do download ----------

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.5", false)]
    [InlineData("192.168.0.10", false)]
    [InlineData("169.254.169.254", false)]   // metadados de nuvem
    [InlineData("100.64.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("200.152.38.155", true)]
    public void Ssrf_SoEnderecosPublicos(string ip, bool permitido) =>
        Assert.Equal(permitido, DownloadSeguro.EnderecoPermitido(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("http://pncp.gov.br/a")]
    [InlineData("https://127.0.0.1/a")]
    [InlineData("https://[::1]/a")]
    [InlineData("https://localhost/a")]
    [InlineData("https://user:senha@pncp.gov.br/a")]
    [InlineData("file:///etc/passwd")]
    public void Ssrf_UrlRecusada(string url) => Assert.Throws<DownloadException>(() => DownloadSeguro.ValidarUrl(url));

    [Fact]
    public async Task Ssrf_RedirecionamentoParaHttpOuRedeInternaRecusado()
    {
        foreach (var destino in new[] { "http://pncp.gov.br/x", "https://169.254.169.254/latest/meta-data" })
        {
            var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri(destino) } });
            var download = new DownloadSeguro(new HttpClient(handler), 1_000_000);
            var ex = await Assert.ThrowsAsync<DownloadException>(() => download.BaixarAsync("https://pncp.gov.br/a", Path.GetTempFileName() + ".x", default));
            Assert.False(ex.Transitoria);
        }
    }

    [Fact]
    public async Task Download_AcimaDoLimiteEInterrompido()
    {
        Directory.CreateDirectory(_pastaTemp);
        var handler = new StubHttpHandler(_ => Bytes(new byte[5000]));
        var download = new DownloadSeguro(new HttpClient(handler), 1000);
        var ex = await Assert.ThrowsAsync<DownloadException>(() => download.BaixarAsync("https://pncp.gov.br/a", Path.Combine(_pastaTemp, "a.bin"), default));
        Assert.Contains("limite", ex.Message);
    }

    // ---------- Serviço: fila, situações, limpeza, concorrência ----------

    private sealed class FontesFixas(params FonteDocumento[] fontes) : IFontesDocumentos
    {
        public Task<IReadOnlyList<FonteDocumento>> ListarAsync(Opportunity oportunidade, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FonteDocumento>>(fontes);
    }

    private ExtracaoOptions Opcoes(bool licitaCore = true) => new(
        Ativa: true, Concorrencia: 1, TamanhoMaximoBytes: 50_000_000, DescompactadoMaximoBytes: 100_000_000,
        MaxArquivosPorEdital: 8, MaxPaginasPdf: 400, TimeoutDownload: TimeSpan.FromSeconds(30), TimeoutLeitura: TimeSpan.FromSeconds(30),
        MaxTentativas: 3, LoteEnfileiramento: 100, PastaTemporaria: _pastaTemp,
        LicitaCoreUrl: licitaCore ? "https://licitacore.test" : null, LicitaCoreToken: "token", LicitaCoreSegredo: "segredo");

    private static Opportunity NovaOportunidade(int score = 10) => new()
    {
        Id = Guid.NewGuid(), Portal = "pncp", Connector = ConnectorIds.PncpApi, ExternalId = "76970326000103-1-000107/2025",
        SourceType = OpportunitySourceType.Processo, BuyerEntity = "MUNICIPIO DE COLORADO", Sphere = OpportunitySphere.Municipal,
        ProcessNumber = "137/2025", RelevanceScore = score, CapturedAt = Agora, FirstSeenAt = Agora, LastSeenAt = Agora, UpdatedAt = Agora
    };

    private async Task<ExtracaoEdital> ProcessarAsync(TestDbContextFactory f, Opportunity opp, Func<HttpRequestMessage, HttpResponseMessage> responder,
        params FonteDocumento[] fontes)
    {
        await ExtracaoService.SolicitarAsync(f.Db, opp.Id, Agora, default);
        var ext = await f.Db.ExtracoesEditais.SingleAsync(e => e.OpportunityId == opp.Id);
        Assert.True(await ExtracaoService.ReservarAsync(f.Db, ext.Id, Agora, default));
        var download = new DownloadSeguro(new HttpClient(new StubHttpHandler(responder)), 50_000_000);
        await new ExtracaoService(f.Db, new FontesFixas(fontes), download, Opcoes(), NullLogger.Instance).ProcessarAsync(ext.Id, Agora, default);
        f.Db.ChangeTracker.Clear();
        return await f.Db.ExtracoesEditais.SingleAsync(e => e.Id == ext.Id);
    }

    private static readonly FonteDocumento EditalColorado = new("Edital_30.2025", "https://pncp.gov.br/pncp-api/v1/orgaos/76970326000103/compras/2025/107/arquivos/1");
    private static readonly FonteDocumento AnexoQuebrado = new("Anexo II", "https://pncp.gov.br/pncp-api/v1/orgaos/76970326000103/compras/2025/107/arquivos/2");

    private static HttpResponseMessage RespostaColorado(HttpRequestMessage r) =>
        r.RequestUri!.AbsolutePath.EndsWith("/1") ? Bytes(File.ReadAllBytes(StubHttpHandler.FixturePath("Extracao/edital-colorado-2025-107.docx")), "Edital_30.2025.docx")
            : new HttpResponseMessage(HttpStatusCode.NotFound);

    [Fact] // fluxo completo + cenário 19 (pasta temporária vazia ao fim)
    public async Task Processar_EditalReal_GravaDadosEPayloadSemGuardarDocumento()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        var opp = NovaOportunidade();
        f.Db.Opportunities.Add(opp);
        await f.Db.SaveChangesAsync();

        var ext = await ProcessarAsync(f, opp, RespostaColorado, EditalColorado);

        Assert.Equal(SituacaoExtracao.DadosEncontrados, ext.Situacao);
        Assert.Equal(1, ext.QtdEmails);
        Assert.Equal("76970326000103", ext.OrgaoCnpj);
        Assert.Equal(SituacaoSincronizacao.Pendente, ext.Sincronizacao);
        var payload = JsonNode.Parse(ext.PayloadSincronizacao!)!;
        Assert.Equal("76970326000103", payload["orgao"]!["cnpj"]!.GetValue<string>());
        Assert.Equal("administracao_direta", payload["orgao"]!["natureza_juridica"]!.GetValue<string>());
        Assert.Equal("lei_14133", payload["licitacao"]!["regime_declarado"]!.GetValue<string>());
        Assert.DoesNotContain(payload["contatos"]!.AsArray(), c => c!["email"]?.GetValue<string>() == "contato@bnc.org.br");

        var doc = Assert.Single(await f.Db.DocumentosExtracao.ToListAsync());
        Assert.Equal("docx", doc.Formato);
        Assert.Equal(64, doc.Sha256!.Length);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_pastaTemp));
    }

    [Fact]
    public async Task Consolidacao_DoisEditaisDoMesmoCnpj_UmOrgaoEContatosSemDuplicar()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        var opp1 = NovaOportunidade();
        var opp2 = NovaOportunidade();
        opp2.ExternalId = "76970326000103-1-000108/2025";
        f.Db.Opportunities.AddRange(opp1, opp2);
        await f.Db.SaveChangesAsync();
        var ext1 = await ProcessarAsync(f, opp1, RespostaColorado, EditalColorado);
        var ext2 = await ProcessarAsync(f, opp2, RespostaColorado, EditalColorado);

        Assert.Equal(2, await ConsolidacaoOrgaos.ConsolidarPendentesAsync(f.Db, 10, Agora, NullLogger.Instance, default));
        // Segunda passada não tem pendente; reprocessar um edital não conta de novo.
        Assert.Equal(0, await ConsolidacaoOrgaos.ConsolidarPendentesAsync(f.Db, 10, Agora, NullLogger.Instance, default));
        await f.Db.ExtracoesEditais.Where(e => e.Id == ext1.Id).ExecuteUpdateAsync(u => u.SetProperty(e => e.ConsolidadaEm, (DateTimeOffset?)null));
        f.Db.ChangeTracker.Clear();
        Assert.Equal(1, await ConsolidacaoOrgaos.ConsolidarPendentesAsync(f.Db, 10, Agora, NullLogger.Instance, default));

        f.Db.ChangeTracker.Clear();
        var orgao = await f.Db.OrgaosColetados.Include(o => o.Contatos).ThenInclude(c => c.Origens).SingleAsync();
        Assert.Equal("76970326000103", orgao.Cnpj);
        Assert.Equal(2, orgao.QtdEditais);
        Assert.Equal(NaturezaJuridica.AdministracaoDireta, orgao.Natureza);
        var email = Assert.Single(orgao.Contatos, c => c.Tipo == TipoContatoOrgao.Email);
        Assert.Equal("licitacao@colorado.pr.gov.br", email.Chave);
        Assert.Equal(2, email.QtdEditais);
        Assert.Equal(new[] { ext1.Id, ext2.Id }.Order(), email.Origens.Select(o => o.ExtracaoId).Order());
        Assert.All(orgao.Contatos, c => Assert.Equal(c.Origens.Count, c.QtdEditais));
        Assert.Equal(orgao.Contatos.Count, orgao.Contatos.Select(c => (c.Tipo, c.Chave)).Distinct().Count());
    }

    [Fact] // cenário 3: documento lido sem nenhum dado ≠ falha
    public async Task EditalSemDados_NenhumDadoAdicional()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        var opp = NovaOportunidade();
        opp.Connector = "outro.portal";
        f.Db.Opportunities.Add(opp);
        await f.Db.SaveChangesAsync();

        var ext = await ProcessarAsync(f, opp, _ => Bytes(Docx("Este documento descreve apenas o objeto da contratação, sem qualquer contato ou identificação.")),
            new FonteDocumento("Edital", "https://portal.exemplo.com.br/edital"));

        Assert.Equal(SituacaoExtracao.NenhumDadoAdicional, ext.Situacao);
        Assert.Equal(1, ext.DocumentosLidos);
        Assert.Equal(SituacaoSincronizacao.NaoAplicavel, ext.Sincronizacao); // sem CNPJ confiável
    }

    [Fact] // cenário 13 (permanente) e 19
    public async Task DownloadIndisponivel404_FalhaSemRetentativa_EPastaLimpa()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        var opp = NovaOportunidade();
        f.Db.Opportunities.Add(opp);
        await f.Db.SaveChangesAsync();

        var ext = await ProcessarAsync(f, opp, _ => new HttpResponseMessage(HttpStatusCode.NotFound), EditalColorado);

        Assert.Equal(SituacaoExtracao.Falha, ext.Situacao);
        Assert.Contains("HTTP 404", ext.Erro);
        Assert.Null(ext.ProximaTentativaEm);
        Assert.Equal(SituacaoDocumento.Falha, Assert.Single(await f.Db.DocumentosExtracao.ToListAsync()).Situacao);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_pastaTemp));
    }

    [Fact] // cenário 13 (transitório): volta para a fila com backoff
    public async Task DownloadIndisponivel503_ReagendaComBackoff()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        var opp = NovaOportunidade();
        f.Db.Opportunities.Add(opp);
        await f.Db.SaveChangesAsync();

        var ext = await ProcessarAsync(f, opp, _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable), EditalColorado);

        Assert.Equal(SituacaoExtracao.Pendente, ext.Situacao);
        Assert.Equal(Agora.AddMinutes(15), ext.ProximaTentativaEm);
        Assert.Empty(await ExtracaoService.ProximasAsync(f.Db, 10, Agora, default));
        Assert.Single(await ExtracaoService.ProximasAsync(f.Db, 10, Agora.AddMinutes(16), default));
    }

    [Fact] // cenário 18
    public async Task UmDocumentoLidoOutroComFalha_Parcial()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        var opp = NovaOportunidade();
        f.Db.Opportunities.Add(opp);
        await f.Db.SaveChangesAsync();

        var ext = await ProcessarAsync(f, opp, RespostaColorado, EditalColorado, AnexoQuebrado);

        Assert.Equal(SituacaoExtracao.Parcial, ext.Situacao);
        Assert.Equal(1, ext.DocumentosLidos);
        Assert.Equal(1, ext.DocumentosComFalha);
        Assert.Contains("Anexo II", ext.Erro);
        Assert.Equal(1, ext.QtdEmails); // os dados do que foi lido são mantidos
    }

    [Fact] // cenário 17
    public async Task Reprocessamento_SubstituiResultadoSemDuplicar()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        var opp = NovaOportunidade();
        f.Db.Opportunities.Add(opp);
        await f.Db.SaveChangesAsync();

        await ProcessarAsync(f, opp, RespostaColorado, EditalColorado);
        var antes = await f.Db.DadosExtraidos.CountAsync();
        var ext = await ProcessarAsync(f, opp, RespostaColorado, EditalColorado);

        Assert.Equal(antes, await f.Db.DadosExtraidos.CountAsync());
        Assert.Single(await f.Db.DocumentosExtracao.ToListAsync());
        Assert.Single(await f.Db.ExtracoesEditais.ToListAsync());
        Assert.Equal(SituacaoExtracao.DadosEncontrados, ext.Situacao);
    }

    [Fact] // cenário 20
    public async Task DoisWorkers_SoUmReservaOMesmoEdital()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        var opp = NovaOportunidade();
        f.Db.Opportunities.Add(opp);
        await f.Db.SaveChangesAsync();
        Assert.Equal(1, await ExtracaoService.EnfileirarAsync(f.Db, 100, Agora, default));
        Assert.Equal(0, await ExtracaoService.EnfileirarAsync(f.Db, 100, Agora, default));
        var id = (await f.Db.ExtracoesEditais.SingleAsync()).Id;

        Assert.True(await ExtracaoService.ReservarAsync(f.Db, id, Agora, default));
        Assert.False(await ExtracaoService.ReservarAsync(f.Db, id, Agora, default));
        Assert.Empty(await ExtracaoService.ProximasAsync(f.Db, 10, Agora, default));
        // Reserva vencida (worker morreu): volta a ser elegível.
        Assert.True(await ExtracaoService.ReservarAsync(f.Db, id, Agora + ExtracaoService.DuracaoReserva + TimeSpan.FromMinutes(1), default));
    }

    [Fact]
    public async Task Enfileirar_FortesPrimeiro()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        var fraca = NovaOportunidade(score: 5);
        var forte = NovaOportunidade(score: 90);
        forte.ExternalId = "x";
        f.Db.Opportunities.AddRange(fraca, forte);
        await f.Db.SaveChangesAsync();
        await ExtracaoService.EnfileirarAsync(f.Db, 100, Agora, default);

        var ordem = await ExtracaoService.ProximasAsync(f.Db, 10, Agora, default);
        Assert.Equal(forte.Id, (await f.Db.ExtracoesEditais.SingleAsync(e => e.Id == ordem[0])).OpportunityId);
    }

    [Fact] // cenário 19: órfãos de processo interrompido
    public void LimparOrfaos_RemoveSoPastasAntigas()
    {
        var velha = PastaTemporaria.Criar(_pastaTemp);
        File.WriteAllText(velha.NovoArquivo(), "edital");
        Directory.SetCreationTimeUtc(velha.Caminho, DateTime.UtcNow.AddHours(-3));
        using var nova = PastaTemporaria.Criar(_pastaTemp);

        Assert.Equal(1, PastaTemporaria.LimparOrfaos(_pastaTemp, TimeSpan.FromHours(2)));
        Assert.False(Directory.Exists(velha.Caminho));
        Assert.True(Directory.Exists(nova.Caminho));
    }

    // ---------- LicitaCore ----------

    private static async Task<(TestDbContextFactory F, ExtracaoEdital Ext)> ExtracaoPendenteAsync()
    {
        var f = new TestDbContextFactory(Guid.Empty);
        var opp = NovaOportunidade();
        f.Db.Opportunities.Add(opp);
        var ext = new ExtracaoEdital
        {
            Id = Guid.NewGuid(), OpportunityId = opp.Id, CriadaEm = Agora, Situacao = SituacaoExtracao.DadosEncontrados,
            Sincronizacao = SituacaoSincronizacao.Pendente, PayloadSincronizacao = """{"versao":1,"orgao":{"cnpj":"76970326000103"}}"""
        };
        f.Db.ExtracoesEditais.Add(ext);
        await f.Db.SaveChangesAsync();
        return (f, ext);
    }

    private static SincronizacaoLicitaCore Sincronizador(TestDbContextFactory f, StubHttpHandler handler) =>
        new(f.Db, new LicitaCoreClient(new HttpClient(handler), "https://licitacore.test", "token", "segredo"), 3, NullLogger.Instance);

    [Fact] // cenário 15 (lado Compras Monitor): conta existente devolvida → sincronizado
    public async Task Sincronizar_AssinaRequisicaoEGuardaContaDevolvida()
    {
        var (f, ext) = await ExtracaoPendenteAsync();
        using var _ = f;
        string? corpo = null;
        var handler = new StubHttpHandler(r =>
        {
            corpo = r.Content!.ReadAsStringAsync().Result;
            return StubHttpHandler.Json("""{"status":"ok","account":{"id":42,"created":false},"contacts":[]}""");
        });

        Assert.Equal(1, await Sincronizador(f, handler).SincronizarPendentesAsync(Agora, 10, default));

        var req = Assert.Single(handler.Requests);
        Assert.Equal("https://licitacore.test/api/v1/integrations/comprasmonitor/orgaos", req.RequestUri!.ToString());
        Assert.Equal("token", req.Headers.Authorization!.Parameter);
        var ts = req.Headers.GetValues("X-Timestamp").Single();
        var nonce = req.Headers.GetValues("X-Nonce").Single();
        var chave = req.Headers.GetValues("Idempotency-Key").Single();
        Assert.Equal(PayloadLicitaCore.ChaveIdempotencia(ext.Id, corpo!), chave);
        var esperada = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes("segredo"), Encoding.UTF8.GetBytes($"{ts}\n{nonce}\n{chave}\n{corpo}")));
        Assert.Equal(esperada, req.Headers.GetValues("X-Signature").Single());

        f.Db.ChangeTracker.Clear();
        var salva = await f.Db.ExtracoesEditais.SingleAsync();
        Assert.Equal(SituacaoSincronizacao.Sincronizado, salva.Sincronizacao);
        Assert.Equal(42, salva.LicitaCoreAccountId);
        Assert.Null(salva.PayloadSincronizacao);
    }

    [Fact] // cenário 14
    public async Task LicitaCoreIndisponivel_GuardaPayloadERetentaComMesmaChave()
    {
        var (f, ext) = await ExtracaoPendenteAsync();
        using var _ = f;
        var handler = new StubHttpHandler(_ => throw new HttpRequestException("connection refused"));

        Assert.Equal(0, await Sincronizador(f, handler).SincronizarPendentesAsync(Agora, 10, default));

        f.Db.ChangeTracker.Clear();
        var salva = await f.Db.ExtracoesEditais.SingleAsync();
        Assert.Equal(SituacaoSincronizacao.Falha, salva.Sincronizacao);
        Assert.NotNull(salva.PayloadSincronizacao);
        Assert.Equal(Agora.AddMinutes(10), salva.ProximaSincronizacaoEm);

        var ok = new StubHttpHandler(_ => StubHttpHandler.Json("""{"status":"ok","account":{"id":7}}"""));
        f.Db.ChangeTracker.Clear();
        Assert.Equal(1, await Sincronizador(f, ok).SincronizarPendentesAsync(Agora.AddMinutes(11), 10, default));
        Assert.Equal(PayloadLicitaCore.ChaveIdempotencia(ext.Id, salva.PayloadSincronizacao!),
            ok.Requests.Single().Headers.GetValues("Idempotency-Key").Single());
    }

    [Fact] // cenário 16
    public async Task CnpjConflitanteNoLicitaCore_MarcaRevisao()
    {
        var (f, _) = await ExtracaoPendenteAsync();
        using var __ = f;
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent("""{"success":false,"error":{"code":"CNPJ_CONFLICT","message":"CNPJ em mais de uma conta."}}""", Encoding.UTF8, "application/json")
        });

        await Sincronizador(f, handler).SincronizarPendentesAsync(Agora, 10, default);

        f.Db.ChangeTracker.Clear();
        var salva = await f.Db.ExtracoesEditais.SingleAsync();
        Assert.Equal(SituacaoSincronizacao.Revisao, salva.Sincronizacao);
        Assert.Contains("CNPJ_CONFLICT", salva.ErroSincronizacao);
        Assert.Empty(await ExtracaoServiceSemPendencias(f));
    }

    private static Task<List<ExtracaoEdital>> ExtracaoServiceSemPendencias(TestDbContextFactory f) =>
        f.Db.ExtracoesEditais.Where(e => e.Sincronizacao == SituacaoSincronizacao.Pendente || e.Sincronizacao == SituacaoSincronizacao.Falha).ToListAsync();

    // ---------- Helpers ----------

    private static List<DocumentoLido> Ler(byte[] bytes, string nome)
    {
        using var ms = new MemoryStream(bytes);
        return LeitorDocumentos.Ler(ms, nome, "https://pncp.gov.br/x", Limites);
    }

    private static HttpResponseMessage Bytes(byte[] conteudo, string? nome = null)
    {
        var resposta = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(conteudo) };
        resposta.Content.Headers.ContentType = new("application/octet-stream");
        if (nome is not null)
            resposta.Content.Headers.ContentDisposition = new("attachment") { FileName = nome };
        return resposta;
    }

    private static byte[] Docx(params string[] paragrafos)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new Document(new Body(paragrafos.Select(p => new Paragraph(new Run(new Text(p))))));
        }
        return ms.ToArray();
    }

    private static byte[] Zip(params (string Nome, byte[] Conteudo)[] entradas)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (nome, conteudo) in entradas)
            {
                using var s = zip.CreateEntry(nome, CompressionLevel.SmallestSize).Open();
                s.Write(conteudo);
            }
        }
        return ms.ToArray();
    }
}

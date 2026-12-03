using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector.Integracao.Cowork;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComprasMonitor.UnitTests;

public class CoworkEnvioTests
{
    private static Process ProcessoPncp(Guid companyId) => new()
    {
        Id = Guid.Parse("11111111-2222-3333-4444-555555555555"), CompanyId = companyId, Origin = ProcessOrigin.Pncp,
        PncpId = "25053117000164-1-000207/2026", Ano = 2026, PncpUnidadeCodigo = "925958", PncpUf = "TO",
        PncpNumeroCompra = "00052", PncpModalidadeNome = "Pregão - Eletrônico", OrgaoNome = "SECRETARIA DA SAUDE",
        PncpAberturaProposta = "2026-09-30T13:00:00", PncpEncerramentoProposta = "2026-10-22T08:30:00",
        PncpUrl = "https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-web/public/compras", PncpConsultadoEm = DateTimeOffset.UtcNow
    };

    [Fact]
    public void Chave_ProcessoPncp()
    {
        Assert.Equal("925958-PE-52-2026", ProcessoCowork.Chave(new(ProcessoPncp(Guid.NewGuid()), null)));
    }

    [Fact]
    public void Chave_ProcessoComprasGov_UsaUasgEModalidade()
    {
        var p = new Process { Uasg = 158123, ModalidadeCodigo = 6, Numero = 90012, Ano = 2026 };
        Assert.Equal("158123-DL-90012-2026", ProcessoCowork.Chave(new(p, null)));
    }

    [Fact]
    public void Chave_ProcessoDeConector_UsaPortalENumeroSemCaracteresEspeciais()
    {
        var p = new Process { Ano = 2026, Title = "x", Sources = [new ProcessSource { Portal = PortalIds.Fieb, Connector = "c", ExternalProcessId = "PE 012/2026-SESI" }] };
        Assert.Equal("fieb-SESI_SENAI-PE0122026SESI-2026", ProcessoCowork.Chave(new(p, PortalIds.Fieb)));
    }

    [Fact]
    public void Chave_SemDados_Null()
    {
        Assert.Null(ProcessoCowork.Chave(new(new Process { Ano = 2026, PncpId = "x" }, null)));
    }

    [Fact]
    public void ProcessoJson_IgualAFixture()
    {
        var json = ProcessoCowork.Json(new(ProcessoPncp(Guid.NewGuid()), null), "925958-PE-52-2026", MotivoEnvio.Participar, 1, "seger",
            [new("PREGAO_EDITAL_52_2026.pdf", "Edital", "2026-09-30", "abc", "https://pncp.gov.br/pncp-api/v1/orgaos/25053117000164/compras/2026/207/arquivos/1")],
            new DateTimeOffset(2026, 10, 5, 20, 40, 0, TimeSpan.Zero));
        var esperado = JsonNode.Parse(StubHttpHandler.ReadFixture("cowork_processo_925958-PE-52-2026.json"));
        Assert.True(JsonNode.DeepEquals(esperado, JsonNode.Parse(json)), json);
    }

    [Fact]
    public void TipoEData_DoInfoPncp()
    {
        Assert.Equal(("Edital", "2026-09-30"), EnvioAnaliseService.TipoEData("Edital • publicado em 30/09/2026"));
        Assert.Equal((null, null), EnvioAnaliseService.TipoEData(null));
    }

    private static TestDbContextFactory Banco(string? slug = "seger")
    {
        var f = new TestDbContextFactory(Guid.NewGuid());
        f.Db.Companies.Add(new Company { Id = f.CompanyId, Name = "Teste", Document = "1", CoworkSlug = slug });
        var p = ProcessoPncp(f.CompanyId);
        p.Documents.Add(new ProcessDocument { Id = Guid.NewGuid(), Nome = "Edital", Url = "https://pncp.test/1", Info = "Edital • publicado em 30/09/2026", FirstSeenAt = DateTimeOffset.UtcNow });
        p.Documents.Add(new ProcessDocument { Id = Guid.NewGuid(), Nome = "Aviso", Url = "https://pncp.test/2", FirstSeenAt = DateTimeOffset.UtcNow.AddSeconds(1) });
        f.Db.Processes.Add(p);
        f.Db.SaveChanges();
        return f;
    }

    [Fact]
    public async Task Participar_DuasVezes_NaoDuplica_EEmpresaSemSlugNaoEnvia()
    {
        using var f = Banco();
        var service = new AnaliseService(f.Db);
        var id = f.Db.Processes.Single().Id;
        Assert.True(await service.MarcarParaAnaliseAsync(id, MotivoEnvio.Participar, default));
        var analise = f.Db.ProcessAnalyses.Single();
        analise.Status = AnaliseStatus.AguardandoAnalise;
        f.Db.SaveChanges();
        Assert.False(await service.MarcarParaAnaliseAsync(id, MotivoEnvio.Participar, default));
        Assert.Equal(AnaliseStatus.AguardandoAnalise, f.Db.ProcessAnalyses.Single().Status);

        using var semSlug = Banco(slug: null);
        Assert.False(await new AnaliseService(semSlug.Db).MarcarParaAnaliseAsync(semSlug.Db.Processes.Single().Id, MotivoEnvio.Participar, default));
        Assert.Empty(semSlug.Db.ProcessAnalyses);
    }

    [Fact]
    public async Task Envio_SobeArquivos_ProcessoJsonPorUltimo_EReexecucaoNaoReenvia()
    {
        using var f = Banco();
        var id = f.Db.Processes.Single().Id;
        await new AnaliseService(f.Db).MarcarParaAnaliseAsync(id, MotivoEnvio.Participar, default);
        var drive = new FakeDrive();
        var http = new HttpClient(new StubHttpHandler(r =>
        {
            var resposta = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(r.RequestUri!.ToString())) };
            resposta.Content.Headers.ContentType = new("application/pdf");
            if (r.RequestUri!.AbsolutePath == "/1")
                resposta.Content.Headers.ContentDisposition = new("attachment") { FileName = "\"EDITAL_52.pdf\"" };
            return resposta;
        }));
        var opcoes = new CoworkOptions(true, "a", "b", "c", "raiz", TimeSpan.FromMinutes(10));
        var envio = new EnvioAnaliseService(f.Db, drive, http, opcoes, NullLogger.Instance);

        await envio.EnviarAsync(id, default);

        Assert.Equal(["EDITAL_52.pdf", "Aviso.pdf", "processo.json"], drive.Uploads.Select(u => u.Nome));
        Assert.All(drive.Uploads, u => Assert.Equal("01_Entrada/925958-PE-52-2026", u.Pasta));
        var analise = f.Db.ProcessAnalyses.Single();
        Assert.Equal(AnaliseStatus.AguardandoAnalise, analise.Status);
        Assert.Equal("925958-PE-52-2026", analise.ChaveCertame);
        var json = JsonNode.Parse(drive.Uploads[^1].Conteudo)!;
        Assert.Equal(2, json["arquivos"]!.AsArray().Count);
        Assert.Equal("Edital", json["arquivos"]![0]!["tipo_pncp"]!.GetValue<string>());

        // Segundo Participar/execução: nada novo para subir.
        analise.Status = AnaliseStatus.AguardandoEnvio;
        analise.MotivoEnvio = MotivoEnvio.Participar;
        f.Db.SaveChanges();
        drive.Uploads.Clear();
        await envio.EnviarAsync(id, default);
        Assert.Equal(["processo.json"], drive.Uploads.Select(u => u.Nome));
        Assert.Equal(2, f.Db.ProcessDriveFiles.Count());
    }

    [Fact]
    public async Task DocumentoNovo_DepoisDoEnvio_VaiParaDocs2SoComONovo()
    {
        using var f = Banco();
        var id = f.Db.Processes.Single().Id;
        var service = new AnaliseService(f.Db);
        // Antes do primeiro envio: não cria versão (o envio pendente já leva tudo).
        await service.MarcarParaAnaliseAsync(id, MotivoEnvio.Participar, default);
        Assert.False(await service.DocumentosNovosAsync(id, default));

        var drive = new FakeDrive();
        var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) }));
        var envio = new EnvioAnaliseService(f.Db, drive, http, new CoworkOptions(true, "a", "b", "c", "raiz", TimeSpan.Zero), NullLogger.Instance);
        await envio.EnviarAsync(id, default);

        f.Db.ProcessDocuments.Add(new ProcessDocument { Id = Guid.NewGuid(), ProcessId = id, Nome = "Errata.pdf", Url = "https://pncp.test/3", FirstSeenAt = DateTimeOffset.UtcNow.AddMinutes(1) });
        f.Db.SaveChanges();
        Assert.True(await service.DocumentosNovosAsync(id, default));
        drive.Uploads.Clear();
        await envio.EnviarAsync(id, default);

        Assert.Equal(["Errata.pdf", "processo.json"], drive.Uploads.Select(u => u.Nome));
        Assert.All(drive.Uploads, u => Assert.Equal("01_Entrada/925958-PE-52-2026__docs2", u.Pasta));
        var json = JsonNode.Parse(drive.Uploads[^1].Conteudo)!;
        Assert.Equal("atualizacao_documentos", json["motivo"]!.GetValue<string>());
        Assert.Equal(2, json["versao_documentos"]!.GetValue<int>());
        Assert.Single(json["arquivos"]!.AsArray());
    }

    [Fact]
    public async Task Envio_FalhaNoDownload_MarcaErro()
    {
        using var f = Banco();
        var id = f.Db.Processes.Single().Id;
        await new AnaliseService(f.Db).MarcarParaAnaliseAsync(id, MotivoEnvio.Participar, default);
        var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var envio = new EnvioAnaliseService(f.Db, new FakeDrive(), http, new CoworkOptions(true, "a", "b", "c", "raiz", TimeSpan.Zero), NullLogger.Instance);

        await envio.EnviarAsync(id, default);

        var analise = await f.Db.ProcessAnalyses.SingleAsync();
        Assert.Equal(AnaliseStatus.Erro, analise.Status);
        Assert.Contains("404", analise.AnaliseErro);
    }

    /// <summary>Drive em memória: pastas pelo caminho ("01_Entrada/chave"), ids = caminho.</summary>
    internal sealed class FakeDrive : IDriveClient
    {
        public List<(string Pasta, string Nome, string Conteudo)> Uploads { get; } = [];
        public Dictionary<string, byte[]> Arquivos { get; } = [];

        private static string Caminho(string parent, string name) => parent == "raiz" ? name : $"{parent}/{name}";

        public Task<string> EnsureFolderAsync(string parentId, string name, CancellationToken ct) => Task.FromResult(Caminho(parentId, name));
        public Task<DriveItem?> FindChildAsync(string parentId, string name, CancellationToken ct) =>
            Task.FromResult(Arquivos.ContainsKey(Caminho(parentId, name)) ? Item(Caminho(parentId, name), name) : null);
        public Task<DriveItem> UploadAsync(string parentId, string name, Stream content, string mimeType, CancellationToken ct)
        {
            using var ms = new MemoryStream();
            content.CopyTo(ms);
            Arquivos[Caminho(parentId, name)] = ms.ToArray();
            Uploads.Add((parentId, name, Encoding.UTF8.GetString(ms.ToArray())));
            return Task.FromResult(Item(Caminho(parentId, name), name)!);
        }
        public Task<byte[]> DownloadAsync(string fileId, CancellationToken ct) => Task.FromResult(Arquivos[fileId]);
        public Task<IReadOnlyList<DriveItem>> ListChildrenAsync(string folderId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DriveItem>>(Arquivos.Keys
                .Where(k => k.StartsWith(folderId + "/")).Select(k => k[(folderId.Length + 1)..].Split('/')[0]).Distinct()
                .Select(n => Item(Caminho(folderId, n), n)!).ToList());
        public Task<DriveItem?> GetAsync(string fileId, CancellationToken ct) => Task.FromResult(Item(fileId, fileId.Split('/')[^1]));
        public Task<DriveChangesPage> GetChangesAsync(string pageToken, CancellationToken ct) => Task.FromResult(new DriveChangesPage([], null, pageToken));
        public Task<string> GetStartPageTokenAsync(CancellationToken ct) => Task.FromResult("1");
        public Task<string?> WebViewLinkAsync(string fileId, CancellationToken ct) => Task.FromResult<string?>($"https://drive.test/{fileId}");

        private static DriveItem? Item(string id, string name) =>
            new(id, name, name.Contains('.') ? "application/octet-stream" : "application/vnd.google-apps.folder",
                [id.Contains('/') ? id[..id.LastIndexOf('/')] : "raiz"], $"https://drive.test/{id}", DateTimeOffset.UtcNow);
    }
}

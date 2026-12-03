using ComprasMonitor.Collector.Connectors;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ComprasMonitor.Collector;

public sealed class PncpImportService(ComprasMonitorDbContext db, ICurrentCompanyAccessor company, PncpClient client)
{
    public async Task<Guid> ImportAsync(string pncpId, CancellationToken ct = default)
    {
        // Busca novamente na fonte: o formulário envia apenas a identidade, nunca metadados confiáveis.
        var compra = await client.GetCompraAsync(pncpId, ct);
        var existing = await db.Processes.FirstOrDefaultAsync(p => p.PncpId == compra.NumeroControlePNCP, ct);
        if (existing is not null) return existing.Id;
        var process = new Process
        {
            Id = Guid.NewGuid(), CompanyId = company.CompanyId, PncpId = compra.NumeroControlePNCP,
            Ano = compra.AnoCompra, Origin = ProcessOrigin.Pncp,
            Title = $"{compra.ModalidadeNome} {compra.NumeroCompra}/{compra.AnoCompra}",
            Object = compra.ObjetoCompra, OrgaoNome = compra.OrgaoEntidade.RazaoSocial,
            PncpUnidadeCodigo = compra.UnidadeOrgao.CodigoUnidade, PncpUf = compra.UnidadeOrgao.UfSigla,
            PncpNumeroCompra = compra.NumeroCompra, PncpModalidadeNome = compra.ModalidadeNome,
            PncpAberturaProposta = compra.DataAberturaProposta, PncpEncerramentoProposta = compra.DataEncerramentoProposta,
            PncpConsultadoEm = DateTimeOffset.UtcNow, PncpUrl = compra.PortalUrl,
            MonitoringStatus = MonitoringStatus.Interesse, MonitoringEnabled = true
        };
        db.Processes.Add(process);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Processes_CompanyId_PncpId" })
        {
            db.Entry(process).State = EntityState.Detached;
            return await db.Processes.Where(p => p.PncpId == compra.NumeroControlePNCP).Select(p => p.Id).SingleAsync(ct);
        }

        await ProcessSourceUpsert.EnsureAsync(
            db, process.Id, company.CompanyId, PortalIds.Pncp, ConnectorIds.PncpApi,
            process.PncpId, process.PncpUrl, process.PncpConsultadoEm, ct);
        await db.SaveChangesAsync(ct);
        await TentarSincronizarArquivosAsync(process.Id, ct);
        return process.Id;
    }

    /// <summary>Arquivos são complemento: se o PNCP falhar aqui, o ciclo de 30min tenta de novo.</summary>
    private async Task TentarSincronizarArquivosAsync(Guid processId, CancellationToken ct)
    {
        try { await SincronizarArquivosAsync(processId, ct); }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or IOException
            || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// Registra os links dos arquivos publicados no PNCP como <see cref="ProcessDocument"/>
    /// (nome, tipo/data em Info). Casamento pela URL; arquivo que some continua registrado.
    /// Retorna quantos são novos. Não baixa nada — o usuário baixa direto do PNCP.
    /// </summary>
    public async Task<int> SincronizarArquivosAsync(Guid processId, CancellationToken ct = default)
    {
        var process = await db.Processes.AsNoTracking().FirstOrDefaultAsync(p => p.Id == processId, ct);
        if (process?.PncpId is null) return 0;

        var arquivos = await client.GetArquivosAsync(process.PncpId, ct);
        var existentes = await db.ProcessDocuments.Where(d => d.ProcessId == processId).ToListAsync(ct);
        var agora = DateTimeOffset.UtcNow;
        var novos = 0;
        foreach (var arquivo in arquivos.DistinctBy(a => a.Url))
        {
            var info = string.Join(" • ", new[] { arquivo.TipoDocumentoNome, PublicadoEm(arquivo.DataPublicacaoPncp) }
                .Where(x => !string.IsNullOrWhiteSpace(x)));
            var doc = existentes.FirstOrDefault(d => d.Url == arquivo.Url);
            if (doc is null)
            {
                db.ProcessDocuments.Add(new ProcessDocument
                {
                    Id = Guid.NewGuid(), ProcessId = processId, Nome = arquivo.Titulo?.Trim() is { Length: > 0 } t ? t : "Arquivo",
                    Url = arquivo.Url!, Info = info.Length == 0 ? null : info, FirstSeenAt = agora, LastSeenAt = agora
                });
                novos++;
            }
            else
            {
                doc.LastSeenAt = agora;
                doc.Info = info.Length == 0 ? doc.Info : info;
            }
        }
        await db.SaveChangesAsync(ct);
        return novos;
    }

    private static string? PublicadoEm(string? valor) =>
        DateTime.TryParse(valor, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? $"publicado em {d:dd/MM/yyyy}" : null;

    /// <summary>
    /// Cria o processo PNCP só com o que a coleta já tem (oportunidade do conector PNCP), sem
    /// consultar o PNCP — usado quando a consulta falha na hora do "Participar". Fica com
    /// <see cref="Process.PncpConsultadoEm"/> nulo, e o ciclo em segundo plano completa depois
    /// (ver <see cref="CompletarAsync"/>). Idempotente pelo PncpId.
    /// </summary>
    public async Task<Guid> CriarComDadosDaColetaAsync(Opportunity opp, CancellationToken ct = default)
    {
        var pncpId = PncpClient.ParseIdOrUrl(opp.ExternalId);
        var existing = await db.Processes.Where(p => p.PncpId == pncpId).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        if (existing is { } id) return id;

        static string? Fonte(DateTimeOffset? d) => d?.ToOffset(TimeSpan.FromHours(-3)).ToString("yyyy-MM-dd'T'HH:mm:ss");
        var process = new Process
        {
            Id = Guid.NewGuid(), CompanyId = company.CompanyId, PncpId = pncpId,
            Ano = PncpClient.Identity(pncpId).Ano, Origin = ProcessOrigin.Pncp,
            Title = opp.Title ?? opp.ProcessNumber ?? pncpId,
            Object = opp.Object, OrgaoNome = opp.BuyerEntity,
            PncpModalidadeNome = opp.Modality,
            PncpAberturaProposta = Fonte(opp.ProposalStartAt), PncpEncerramentoProposta = Fonte(opp.ProposalEndAt),
            PncpUrl = opp.DetailUrl ?? opp.SourceUrl,
            MonitoringStatus = MonitoringStatus.Interesse, MonitoringEnabled = true
        };
        db.Processes.Add(process);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Processes_CompanyId_PncpId" })
        {
            db.Entry(process).State = EntityState.Detached;
            return await db.Processes.Where(p => p.PncpId == pncpId).Select(p => p.Id).SingleAsync(ct);
        }

        await ProcessSourceUpsert.EnsureAsync(
            db, process.Id, company.CompanyId, PortalIds.Pncp, ConnectorIds.PncpApi,
            process.PncpId, process.PncpUrl, null, ct);
        await db.SaveChangesAsync(ct);
        return process.Id;
    }

    /// <summary>
    /// Completa um processo vinculado ao PNCP que ainda não foi consultado (criado com os dados
    /// da coleta, ou vinculado pelo Compras.gov só com o número): preenche os metadados PNCP e só
    /// os campos gerais ainda vazios — nunca sobrescreve título, objeto ou órgão.
    /// </summary>
    public async Task CompletarAsync(Guid processId, CancellationToken ct = default)
    {
        var process = await db.Processes.FirstOrDefaultAsync(p => p.Id == processId, ct)
            ?? throw new InvalidOperationException("Processo não encontrado.");
        if (process.PncpId is null) return;

        var compra = await client.GetCompraAsync(process.PncpId, ct);
        process.PncpUnidadeCodigo = compra.UnidadeOrgao.CodigoUnidade;
        process.PncpUf = compra.UnidadeOrgao.UfSigla;
        process.PncpNumeroCompra = compra.NumeroCompra;
        process.PncpModalidadeNome = compra.ModalidadeNome;
        process.PncpAberturaProposta = compra.DataAberturaProposta;
        process.PncpEncerramentoProposta = compra.DataEncerramentoProposta;
        process.PncpConsultadoEm = DateTimeOffset.UtcNow;
        process.PncpUrl = compra.PortalUrl;
        process.Object ??= compra.ObjetoCompra;
        process.OrgaoNome ??= compra.OrgaoEntidade.RazaoSocial;

        await ProcessSourceUpsert.EnsureAsync(
            db, process.Id, process.CompanyId, PortalIds.Pncp, ConnectorIds.PncpApi,
            process.PncpId, process.PncpUrl, process.PncpConsultadoEm, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Vincula um processo já cadastrado (tipicamente via Compras.gov) a uma contratação do
    /// PNCP, para os casos em que a extensão ainda não capturou a página que traz o
    /// NumeroControlePNCP automaticamente (ver ComprasGovIngestion.IngestResponsavelOperacaoAsync).
    /// Aceita id canônico ou link público — ver PncpClient.ParseIdOrUrl. Nunca sobrescreve um
    /// vínculo já existente.
    /// </summary>
    public async Task LinkExistingAsync(Guid processId, string pncpIdOuLink, CancellationToken ct = default)
    {
        var process = await db.Processes.FirstOrDefaultAsync(p => p.Id == processId, ct)
            ?? throw new InvalidOperationException("Processo não encontrado.");
        if (process.PncpId is not null)
            throw new InvalidOperationException("Este processo já está vinculado ao PNCP.");

        var pncpId = PncpClient.ParseIdOrUrl(pncpIdOuLink);
        var duplicado = await db.Processes.AnyAsync(p => p.PncpId == pncpId && p.Id != processId, ct);
        if (duplicado)
            throw new InvalidOperationException("Já existe outro processo desta empresa vinculado a essa contratação do PNCP.");

        var compra = await client.GetCompraAsync(pncpId, ct);

        process.PncpId = compra.NumeroControlePNCP;
        process.PncpUnidadeCodigo = compra.UnidadeOrgao.CodigoUnidade;
        process.PncpUf = compra.UnidadeOrgao.UfSigla;
        process.PncpNumeroCompra = compra.NumeroCompra;
        process.PncpModalidadeNome = compra.ModalidadeNome;
        process.PncpAberturaProposta = compra.DataAberturaProposta;
        process.PncpEncerramentoProposta = compra.DataEncerramentoProposta;
        process.PncpConsultadoEm = DateTimeOffset.UtcNow;
        process.PncpUrl = compra.PortalUrl;
        process.OrgaoNome ??= compra.OrgaoEntidade.RazaoSocial;

        await ProcessSourceUpsert.EnsureAsync(
            db, process.Id, company.CompanyId, PortalIds.Pncp, ConnectorIds.PncpApi,
            process.PncpId, process.PncpUrl, process.PncpConsultadoEm, ct);
        await db.SaveChangesAsync(ct);
    }
}

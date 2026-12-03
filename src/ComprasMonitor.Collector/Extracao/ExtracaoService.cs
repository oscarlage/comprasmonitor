using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ComprasMonitor.Collector.Extracao;

/// <summary>
/// Fila e execução da extração de dados dos documentos das oportunidades. A fila é a própria
/// tabela ExtracoesEditais (sem broker): <see cref="EnfileirarAsync"/> cria uma linha Pendente por
/// oportunidade coletada, <see cref="ReservarAsync"/> pega uma com UPDATE condicional (só um worker
/// consegue — o mesmo edital nunca é processado em paralelo) e uma reserva vencida (processo morreu
/// no meio) volta a ser elegível. Documentos ficam só na <see cref="PastaTemporaria"/> durante a
/// leitura e são apagados ao fim de cada extração, com ou sem sucesso.
/// </summary>
public sealed class ExtracaoService(
    ComprasMonitorDbContext db, IFontesDocumentos fontes, DownloadSeguro download, ExtracaoOptions opcoes, ILogger logger)
{
    public static readonly TimeSpan DuracaoReserva = TimeSpan.FromMinutes(20);

    private static readonly SituacaoExtracao[] Elegiveis = [SituacaoExtracao.Pendente, SituacaoExtracao.ReprocessamentoNecessario];

    /// <summary>Cria a linha Pendente das oportunidades que ainda não têm — todas as coletadas, as
    /// fortes (maior RelevanceScore) primeiro. Retorna quantas entraram.</summary>
    public static async Task<int> EnfileirarAsync(ComprasMonitorDbContext db, int limite, DateTimeOffset agora, CancellationToken ct)
    {
        var novas = await db.Opportunities
            .Where(o => !db.ExtracoesEditais.Any(e => e.OpportunityId == o.Id))
            .OrderByDescending(o => o.RelevanceScore).ThenByDescending(o => o.FirstSeenAt)
            .Select(o => new { o.Id, o.RelevanceScore })
            .Take(limite)
            .ToListAsync(ct);
        foreach (var o in novas)
            db.ExtracoesEditais.Add(new ExtracaoEdital { Id = Guid.NewGuid(), OpportunityId = o.Id, Prioridade = o.RelevanceScore, CriadaEm = agora });
        await db.SaveChangesAsync(ct);
        return novas.Count;
    }

    /// <summary>Pedido manual (tela): cria ou volta para a fila com prioridade máxima.</summary>
    public static async Task<bool> SolicitarAsync(ComprasMonitorDbContext db, Guid opportunityId, DateTimeOffset agora, CancellationToken ct)
    {
        var ext = await db.ExtracoesEditais.FirstOrDefaultAsync(e => e.OpportunityId == opportunityId, ct);
        if (ext is null)
        {
            if (!await db.Opportunities.AnyAsync(o => o.Id == opportunityId, ct)) return false;
            db.ExtracoesEditais.Add(new ExtracaoEdital
            {
                Id = Guid.NewGuid(), OpportunityId = opportunityId, Prioridade = int.MaxValue, CriadaEm = agora
            });
        }
        else if (ext.Situacao != SituacaoExtracao.EmProcessamento || ext.ReservadaAte < agora)
        {
            ext.Situacao = SituacaoExtracao.ReprocessamentoNecessario;
            ext.Prioridade = int.MaxValue;
            ext.Tentativas = 0;
            ext.ProximaTentativaEm = null;
            ext.ReservadaAte = null;
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    public static async Task<List<Guid>> ProximasAsync(ComprasMonitorDbContext db, int quantidade, DateTimeOffset agora, CancellationToken ct) =>
        await db.ExtracoesEditais
            .Where(e => (Elegiveis.Contains(e.Situacao) && (e.ProximaTentativaEm == null || e.ProximaTentativaEm <= agora))
                || (e.Situacao == SituacaoExtracao.EmProcessamento && e.ReservadaAte < agora))
            .OrderByDescending(e => e.Prioridade).ThenBy(e => e.CriadaEm)
            .Select(e => e.Id)
            .Take(quantidade)
            .ToListAsync(ct);

    /// <summary>UPDATE condicional: retorna false se outro worker já pegou.</summary>
    public static async Task<bool> ReservarAsync(ComprasMonitorDbContext db, Guid id, DateTimeOffset agora, CancellationToken ct)
    {
        var ate = agora + DuracaoReserva;
        var linhas = await db.ExtracoesEditais
            .Where(e => e.Id == id
                && ((Elegiveis.Contains(e.Situacao) && (e.ProximaTentativaEm == null || e.ProximaTentativaEm <= agora))
                    || (e.Situacao == SituacaoExtracao.EmProcessamento && e.ReservadaAte < agora)))
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Situacao, SituacaoExtracao.EmProcessamento)
                .SetProperty(e => e.ReservadaAte, ate)
                .SetProperty(e => e.IniciadaEm, agora)
                .SetProperty(e => e.Tentativas, e => e.Tentativas + 1), ct);
        return linhas == 1;
    }

    /// <summary>Processa uma extração já reservada. Nunca lança (exceto cancelamento): o erro
    /// fica registrado na própria extração.</summary>
    public async Task ProcessarAsync(Guid extracaoId, DateTimeOffset agora, CancellationToken ct)
    {
        var ext = await db.ExtracoesEditais
            .Include(e => e.Opportunity!).ThenInclude(o => o.Documents)
            .FirstAsync(e => e.Id == extracaoId, ct);
        // A reserva foi um UPDATE direto no banco: se a entidade já estava rastreada neste
        // contexto, os valores em memória (situação, tentativas) estão velhos.
        await db.Entry(ext).ReloadAsync(ct);
        var opp = ext.Opportunity!;

        var lidos = new List<DocumentoLido>();
        var houveTransitoria = false;
        try
        {
            IReadOnlyList<FonteDocumento> lista;
            try
            {
                lista = await fontes.ListarAsync(opp, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Lista do PNCP indisponível: nada foi lido, é transitório.
                houveTransitoria = true;
                lista = opp.Documents.Select(d => new FonteDocumento(d.Name, d.Url)).ToList();
                logger.LogWarning(ex, "Falha ao listar documentos da oportunidade {OpportunityId}", opp.Id);
            }

            using (var pasta = PastaTemporaria.Criar(opcoes.PastaTemporaria))
            {
                foreach (var fonte in lista.Take(opcoes.MaxArquivosPorEdital))
                {
                    ct.ThrowIfCancellationRequested();
                    var (docs, transitoria) = await BaixarELerAsync(fonte, pasta, ct);
                    lidos.AddRange(docs);
                    houveTransitoria |= transitoria;
                }
            }

            await GravarResultadoAsync(ext, opp, lidos, houveTransitoria, agora, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Falha na extração {ExtracaoId} (oportunidade {OpportunityId})", ext.Id, opp.Id);
            db.ChangeTracker.Clear();
            var falha = await db.ExtracoesEditais.FirstAsync(e => e.Id == extracaoId, ct);
            AgendarOuFalhar(falha, transitoria: true, Resumo(ex.Message), agora);
            falha.ReservadaAte = null;
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task<(List<DocumentoLido> Docs, bool Transitoria)> BaixarELerAsync(FonteDocumento fonte, PastaTemporaria pasta, CancellationToken ct)
    {
        var arquivo = pasta.NovoArquivo();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(opcoes.TimeoutDownload);
            ArquivoBaixado baixado;
            try
            {
                baixado = await download.BaixarAsync(fonte.Url, arquivo, cts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new DownloadException("Tempo de download esgotado.", transitoria: true);
            }

            var nome = string.IsNullOrWhiteSpace(baixado.NomeServidor) || baixado.NomeServidor == fonte.Nome
                ? fonte.Nome : $"{fonte.Nome} ({baixado.NomeServidor})";
            var limites = new LimitesLeitura(opcoes.TamanhoMaximoBytes, opcoes.DescompactadoMaximoBytes, opcoes.MaxPaginasPdf);
            var leitura = Task.Run(() =>
            {
                using var fs = new FileStream(arquivo, FileMode.Open, FileAccess.Read, FileShare.Read);
                return LeitorDocumentos.Ler(fs, nome, fonte.Url, limites);
            }, ct);
            try
            {
                return (await leitura.WaitAsync(opcoes.TimeoutLeitura, ct), false);
            }
            catch (TimeoutException)
            {
                return ([Falha(fonte, $"Tempo de leitura esgotado ({opcoes.TimeoutLeitura.TotalSeconds:0}s).")], false);
            }
        }
        catch (DownloadException ex)
        {
            return ([Falha(fonte, ex.Message)], ex.Transitoria);
        }
        finally
        {
            try { File.Delete(arquivo); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static DocumentoLido Falha(FonteDocumento fonte, string erro) =>
        new(fonte.Nome, fonte.Url, null, SituacaoDocumento.Falha, null, null, 0, null, erro, false);

    private async Task GravarResultadoAsync(ExtracaoEdital ext, Opportunity opp, List<DocumentoLido> lidos, bool houveTransitoria,
        DateTimeOffset agora, CancellationToken ct)
    {
        // Mesmo conteúdo (ex.: o edital avulso e o mesmo PDF dentro do ZIP) é lido uma vez só.
        var vistos = new HashSet<string>();
        var documentos = lidos.Select(d =>
            d.Situacao == SituacaoDocumento.Lido && d.Sha256 is not null && !vistos.Add(d.Sha256)
                ? d with { Situacao = SituacaoDocumento.Repetido, Texto = null }
                : d).ToList();

        var ctx = new ContextoOportunidade(OrgaoCnpj(opp), opp.BuyerEntity, opp.Sphere, opp.Connector, opp.ProcessNumber);
        var textos = documentos.Where(d => d.Texto is not null).Select(d => d.Texto!).ToList();
        var resultado = ExtratorDados.Extrair(ctx, textos, agora);

        // Reprocessamento substitui o resultado anterior (o histórico por valor fica em cada extração).
        await db.DadosExtraidos.Where(d => d.ExtracaoId == ext.Id).ExecuteDeleteAsync(ct);
        await db.DocumentosExtracao.Where(d => d.ExtracaoId == ext.Id).ExecuteDeleteAsync(ct);

        foreach (var d in resultado.Dados)
        {
            d.ExtracaoId = ext.Id;
            db.DadosExtraidos.Add(d);
        }
        foreach (var d in documentos)
            db.DocumentosExtracao.Add(new DocumentoExtracao
            {
                Id = Guid.NewGuid(), ExtracaoId = ext.Id, Nome = Limitar(d.Nome, 300), Url = Limitar(d.Url, 1000),
                Formato = d.Formato, Sha256 = d.Sha256, Bytes = d.Bytes, Paginas = d.Paginas, Situacao = d.Situacao,
                Erro = d.Erro is null ? null : Limitar(d.Erro, 1000), ProcessadoEm = agora
            });
        AtualizarDocumentosOportunidade(opp, documentos);

        var qtdLidos = documentos.Count(d => d.Situacao is SituacaoDocumento.Lido or SituacaoDocumento.Repetido);
        var qtdProblemas = documentos.Count(d => d.Situacao is SituacaoDocumento.Falha or SituacaoDocumento.SemTexto
            || d.Situacao == SituacaoDocumento.NaoSuportado && !d.DentroDeZip);
        ext.DocumentosLidos = qtdLidos;
        ext.DocumentosComFalha = qtdProblemas;
        ext.QtdEmails = resultado.DoOrgao(TipoDado.Email).Count();
        ext.QtdTelefones = resultado.DoOrgao(TipoDado.Telefone).Count();
        ext.QtdResponsaveis = resultado.DoOrgao(TipoDado.Responsavel).Count();
        ext.QtdOrganizacoes = resultado.DoOrgao(TipoDado.Cnpj).Count() + resultado.DoOrgao(TipoDado.Unidade).Count();
        ext.OrgaoCnpj = resultado.OrgaoCnpj;
        ext.Esfera = resultado.Esfera;
        ext.Natureza = resultado.Natureza;
        ext.RegimeDeclarado = resultado.RegimeDeclarado;
        ext.RegimeEsperado = resultado.RegimeEsperado;
        ext.SituacaoRegime = resultado.SituacaoRegime;
        ext.Regulamento = resultado.Regulamento;
        ext.ReservadaAte = null;
        ext.ConcluidaEm = agora;
        ext.ConsolidadaEm = null; // resultado novo: entra de novo no cadastro de órgãos
        ext.Erro = null;

        var temDados = ext.QtdEmails + ext.QtdTelefones + ext.QtdResponsaveis + ext.QtdOrganizacoes > 0;
        if (qtdLidos == 0 && (qtdProblemas > 0 || houveTransitoria))
        {
            AgendarOuFalhar(ext, houveTransitoria, Resumo(string.Join(" | ", documentos.Where(d => d.Erro is not null).Select(d => $"{d.Nome}: {d.Erro}").Take(5))
                is { Length: > 0 } msg ? msg : "Lista de documentos indisponível."), agora);
            ext.Sincronizacao = SituacaoSincronizacao.NaoAplicavel;
        }
        else
        {
            ext.Situacao = documentos.Count == 0 ? SituacaoExtracao.NenhumDadoAdicional
                : qtdProblemas > 0 ? SituacaoExtracao.Parcial
                : temDados ? SituacaoExtracao.DadosEncontrados
                : SituacaoExtracao.NenhumDadoAdicional;
            if (documentos.Count == 0) ext.Erro = "Nenhum documento publicado acessível.";
            else if (qtdProblemas > 0)
                ext.Erro = Resumo(string.Join(" | ", documentos.Where(d => d.Situacao is SituacaoDocumento.Falha or SituacaoDocumento.SemTexto or SituacaoDocumento.NaoSuportado)
                    .Select(d => $"{d.Nome}: {d.Erro}").Take(5)));
            ext.ProximaTentativaEm = null;
            PrepararSincronizacao(ext, opp, resultado, agora);
        }
        await db.SaveChangesAsync(ct);
    }

    private void PrepararSincronizacao(ExtracaoEdital ext, Opportunity opp, ResultadoExtracao resultado, DateTimeOffset agora)
    {
        // Só vai ao LicitaCore com CNPJ válido do órgão: sem identificador confiável não se cria
        // nem se associa organização.
        if (!opcoes.LicitaCoreConfigurado || resultado.OrgaoCnpj is null)
        {
            ext.Sincronizacao = SituacaoSincronizacao.NaoAplicavel;
            ext.PayloadSincronizacao = null;
            ext.ErroSincronizacao = resultado.OrgaoCnpj is null ? "Sem CNPJ confiável do órgão." : null;
            return;
        }
        // Reenvio após reprocessamento é seguro: o endpoint do LicitaCore é idempotente por CNPJ/e-mail.
        ext.PayloadSincronizacao = PayloadLicitaCore.Montar(ext, opp, resultado);
        ext.Sincronizacao = SituacaoSincronizacao.Pendente;
        ext.TentativasSincronizacao = 0;
        ext.ProximaSincronizacaoEm = agora;
        ext.ErroSincronizacao = null;
    }

    private void AgendarOuFalhar(ExtracaoEdital ext, bool transitoria, string erro, DateTimeOffset agora)
    {
        ext.Erro = erro;
        if (transitoria && ext.Tentativas < opcoes.MaxTentativas)
        {
            // Backoff exponencial: 15 min, 30 min, 1 h, 2 h...
            ext.Situacao = SituacaoExtracao.Pendente;
            ext.ProximaTentativaEm = agora + TimeSpan.FromMinutes(15 * Math.Pow(2, Math.Max(0, ext.Tentativas - 1)));
        }
        else
        {
            ext.Situacao = SituacaoExtracao.Falha;
            ext.ProximaTentativaEm = null;
        }
    }

    private static void AtualizarDocumentosOportunidade(Opportunity opp, List<DocumentoLido> documentos)
    {
        foreach (var od in opp.Documents)
        {
            var lido = documentos.FirstOrDefault(d => d.Url == od.Url && !d.DentroDeZip);
            if (lido is null) continue;
            od.FileHash = lido.Sha256;
            od.DownloadStatus = lido.Situacao == SituacaoDocumento.Falha && lido.Sha256 is null
                ? DocumentDownloadStatus.Failed : DocumentDownloadStatus.Downloaded;
        }
    }

    /// <summary>CNPJ do órgão vindo de identificador oficial: no PNCP é parte do número de controle.</summary>
    public static string? OrgaoCnpj(Opportunity opp)
    {
        if (opp.Connector != ConnectorIds.PncpApi) return null;
        try { return PncpClient.Identity(opp.ExternalId).Cnpj; }
        catch (Exception) { return null; }
    }

    private static string Resumo(string s) => Limitar(s.ReplaceLineEndings(" "), 2000);

    private static string Limitar(string s, int max) => s.Length <= max ? s : s[..max];
}

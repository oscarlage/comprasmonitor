using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Integracao.Cowork;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>O que uma fonte respondeu no "Atualizar dados". <see cref="Falhou"/> = não foi possível consultar.</summary>
public sealed record FonteAtualizada(string Fonte, string Mensagem, bool Falhou = false);

/// <summary>
/// "Atualizar dados" do detalhe do processo: consulta na hora, sem esperar os ciclos automáticos,
/// todas as fontes públicas que o servidor pode ler (API oficial do Compras.gov, PNCP e portal de
/// origem). Propostas e mensagens do Compras.gov ficam de fora: só chegam pela extensão, porque o
/// portal exige captcha do acesso automatizado. A falha de uma fonte não impede as demais.
/// </summary>
public sealed class AtualizacaoProcesso(
    ComprasMonitorDbContext db, ComprasApiSyncService oficial, PncpImportService pncp, ConnectorProcessSyncService conector,
    CoworkOptions cowork, ILogger<AtualizacaoProcesso> logger)
{
    /// <summary>Abaixo dos 60 s em que o nginx desiste da resposta (padrão do proxy_read_timeout):
    /// a página precisa voltar dizendo o que falhou.</summary>
    private static readonly TimeSpan Limite = TimeSpan.FromSeconds(50);

    /// <summary>Nulo quando o processo não existe na empresa; vazio quando não tem fonte consultável.</summary>
    public async Task<IReadOnlyList<FonteAtualizada>?> ExecutarAsync(Guid processId, CancellationToken ct = default)
    {
        var processo = await db.Processes.AsNoTracking().Include(p => p.Sources).FirstOrDefaultAsync(p => p.Id == processId, ct);
        if (processo is null) return null;

        using var prazo = CancellationTokenSource.CreateLinkedTokenSource(ct);
        prazo.CancelAfter(Limite);
        var fontes = new List<FonteAtualizada>();
        var documentosNovos = 0;

        if (processo.ComprasGovId is not null)
            await ConsultarAsync("API oficial do Compras.gov", async t =>
                await oficial.SyncAsync(db, processId, t) is { } itens ? $"{itens} item(ns)." : ComprasApiSyncService.NaoEncontradaMensagem);

        if (processo.PncpId is not null)
            await ConsultarAsync("PNCP", async t =>
            {
                await pncp.CompletarAsync(processId, t);
                var novos = await pncp.SincronizarArquivosAsync(processId, t);
                documentosNovos += novos;
                return $"datas conferidas, {novos} arquivo(s) novo(s).";
            });

        if (processo.Sources.Any(s => ConnectorProcessSyncService.Suporta(s.Portal, s.Connector)))
            await ConsultarAsync("Portal de origem", async t =>
            {
                var r = (await conector.SyncAsync(db, processId, ct: t))!;
                documentosNovos += r.DocumentosNovos;
                return $"{r.Itens} item(ns), {r.EsclarecimentosNovos} esclarecimento(s) novo(s), {r.DocumentosNovos} documento(s) novo(s).";
            });

        if (processo.Sources.Any(s => ConnectorProcessSyncService.AtualizaPelaColeta(s.Portal, s.Connector)))
            await ConsultarAsync("Portal de origem", async t =>
            {
                var r = (await conector.AtualizarPelaColetaAsync(db, processId, t))!;
                documentosNovos += r.DocumentosNovos;
                return (r.ColetadoEm is { } quando
                        ? $"o processo não está mais na listagem do portal; valem os dados da última coleta, de {BrasiliaTime.Format(quando)}"
                        : "datas e situação conferidas")
                    + (r.Status is null ? "" : $", situação: {r.Status}") + $", {r.DocumentosNovos} documento(s) novo(s).";
            });

        // Mesma regra do ciclo automático, que não veria mais esses documentos como novos.
        if (documentosNovos > 0 && cowork.Ativa)
            await new AnaliseService(db).DocumentosNovosAsync(processId, ct);
        return fontes;

        async Task ConsultarAsync(string fonte, Func<CancellationToken, Task<string>> consultar)
        {
            try
            {
                fontes.Add(new(fonte, await consultar(prazo.Token)));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Atualizar dados: falha em {Fonte} no processo {ProcessId}", fonte, processId);
                fontes.Add(new(fonte, "não respondeu agora. Tente de novo em alguns minutos.", Falhou: true));
            }
            // Alteração pela metade de uma fonte não pode ser gravada junto com a próxima.
            db.ChangeTracker.Clear();
        }
    }
}

using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

public sealed record ResumoCiclo(int CriacoesEntregues, int NovidadesDetectadas, int NovidadesEntregues, int Liberados);

/// <summary>
/// Um ciclo do acompanhamento de UMA empresa (o contexto já é da empresa): libera CNPJ resolvido pela extração,
/// envia as criações pendentes, detecta novidades e envia as novidades. Cada acompanhamento tem o próprio
/// try/catch: um com problema não derruba os demais.
/// </summary>
public sealed class CicloAcompanhamento(AcompanhamentoOptions options, ILogger logger)
{
    public const int LimiteCriacoes = 50, LimiteNovidades = 200, LimiteDeteccao = 500;

    public async Task<ResumoCiclo> ExecutarAsync(ComprasMonitorDbContext db, ClientesLicitaCore clientes, DateTimeOffset agora, CancellationToken ct)
    {
        var envio = new EnvioCertames(options, logger);
        var detector = new DetectorNovidades(options, logger);

        var liberados = await LiberarPelaExtracaoAsync(db, agora, ct);
        var criacoes = await envio.EnviarCriacoesAsync(db, clientes.Criacao, LimiteCriacoes, agora, ct);
        db.ChangeTracker.Clear();

        var detectadas = 0;
        var ids = await db.AcompanhamentosLicitaCore.AsNoTracking()
            .Where(a => a.Estado == EstadoAcompanhamento.Ativo && a.EnvioCriacao == SituacaoEnvioCriacao.Entregue)
            .OrderBy(a => a.CriadoEm).Take(LimiteDeteccao).Select(a => a.Id).ToListAsync(ct);
        foreach (var id in ids)
        {
            if (ct.IsCancellationRequested)
                break;
            try
            {
                var acomp = await db.AcompanhamentosLicitaCore.FirstAsync(a => a.Id == id, ct);
                detectadas += await detector.DetectarAsync(db, acomp, agora, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Detecção de novidades do acompanhamento {AcompanhamentoId} falhou", id);
            }
            db.ChangeTracker.Clear();
        }

        var novidades = await envio.EnviarNovidadesAsync(db, clientes.Novidades, LimiteNovidades, agora, ct);
        return new ResumoCiclo(criacoes, detectadas, novidades, liberados);
    }

    /// <summary>
    /// "Requer CNPJ" com extração pedida há menos que a espera configurada: tenta resolver de novo (a extração pode ter
    /// concluído). Passada a espera, só o usuário destrava; em nenhum caso envia sem CNPJ (O7).
    /// </summary>
    private async Task<int> LiberarPelaExtracaoAsync(ComprasMonitorDbContext db, DateTimeOffset agora, CancellationToken ct)
    {
        var desde = agora.AddMinutes(-options.EsperaExtracaoMinutos);
        var aguardando = await db.AcompanhamentosLicitaCore
            .Where(a => a.Estado == EstadoAcompanhamento.Ativo && a.EnvioCriacao == SituacaoEnvioCriacao.RequerCnpj
                && a.ExtracaoSolicitadaEm != null && a.ExtracaoSolicitadaEm > desde)
            .OrderBy(a => a.CriadoEm).Take(LimiteCriacoes).ToListAsync(ct);

        var liberados = 0;
        foreach (var a in aguardando)
        {
            try
            {
                var contexto = await MontagemCertame.CarregarContextoAsync(db, a.ProcessId, a.OpportunityId, ct);
                if (contexto is null)
                    continue;
                var entrada = new EntradaOrgao(a.Id, contexto.Fontes.FirstOrDefault()?.Portal, contexto.Fontes.FirstOrDefault()?.ExternalProcessId,
                    contexto.Processo.PncpId, contexto.Oportunidade?.Id ?? a.OpportunityId, a.OrgaoChave);
                var resolvidos = await ResolucaoCnpjOrgao.ResolverAsync(db, [entrada], ct);
                if (!resolvidos.TryGetValue(a.Id, out var cnpj))
                    continue;
                a.OrgaoCnpj = cnpj.Cnpj;
                a.OrgaoCnpjFonte = cnpj.Fonte;
                a.EnvioCriacao = SituacaoEnvioCriacao.Pendente;
                a.AtualizadoEm = agora;
                await db.SaveChangesAsync(ct);
                liberados++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Resolução do CNPJ do acompanhamento {AcompanhamentoId} falhou", a.Id);
            }
        }
        return liberados;
    }
}

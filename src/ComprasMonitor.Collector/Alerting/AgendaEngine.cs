using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector.Alerting;

/// <summary>
/// Motor de eventos de agenda: hoje só reconhece reabertura de sessão (ver
/// SessaoEventoExtractor). Roda só sobre mensagens novas daquela sincronização, nunca a base
/// inteira — mesmo padrão de <see cref="AlertEngine"/>, chamado no mesmo ponto
/// (ComprasGovIngestion.IngestChatPageAsync).
/// </summary>
public static class AgendaEngine
{
    public static async Task EvaluateNovasMensagensAsync(
        ComprasMonitorDbContext db, Guid processId, IReadOnlyList<Message> novasMensagens, CancellationToken cancellationToken = default)
    {
        if (novasMensagens.Count == 0)
            return;

        foreach (var mensagem in novasMensagens.OrderBy(m => m.DataHoraPortal))
        {
            var extraido = SessaoEventoExtractor.ExtractReaberturaSessao(mensagem.Texto, mensagem.DataHoraPortal);
            if (extraido is null)
                continue;

            // Normalmente existe no máximo 1 evento Agendado por (processo, tipo); ordena em
            // memória para não depender de ORDER BY sobre DateTimeOffset (não suportado em
            // todo provider, ex. SQLite usado nos testes).
            var atual = (await db.AgendaEventos
                .Where(e => e.ProcessId == processId && e.Tipo == AgendaEventoTipos.SessionReopening && e.Status == AgendaEventoStatus.Agendado)
                .ToListAsync(cancellationToken))
                .OrderByDescending(e => e.CreatedAt)
                .FirstOrDefault();

            if (atual is not null && atual.DataHoraEvento == extraido.DataHoraEvento)
                continue; // reconfirmação do mesmo horário — não duplica

            var novo = new AgendaEvento
            {
                Id = Guid.NewGuid(),
                ProcessId = processId,
                Tipo = AgendaEventoTipos.SessionReopening,
                DataHoraEvento = extraido.DataHoraEvento,
                TrechoOriginal = extraido.TrechoOriginal,
                OrigemMensagemId = mensagem.Id,
                Status = AgendaEventoStatus.Agendado,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.AgendaEventos.Add(novo);

            if (atual is not null)
            {
                atual.Status = AgendaEventoStatus.Reagendado;
                atual.SubstituidoPorId = novo.Id;
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

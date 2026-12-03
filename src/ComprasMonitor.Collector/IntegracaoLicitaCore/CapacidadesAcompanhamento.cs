using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

/// <summary>
/// O que o acompanhamento de um processo realmente cobre (R10): o LicitaCore mostra "este portal informa: ..." e
/// "não informa: resultado". Só entra aqui o que o detector (<see cref="DetectorNovidades"/>) consegue entregar
/// para as fontes do processo — capacidade nova exige teste novo.
/// </summary>
public static class CapacidadesAcompanhamento
{
    public static string[] Para(Process processo, IReadOnlyCollection<ProcessSource> fontes, bool temItensOficiais, bool analiseConcluida)
    {
        var capacidades = new List<string> { "datas" };

        // FIEB (SCA): página pública com lotes/itens, mural de esclarecimentos e documentos. Resultado e
        // vencedor só existem na área autenticada do fornecedor, por isso "resultado" não entra.
        if (fontes.Any(f => ConnectorProcessSyncService.Suporta(f.Portal, f.Connector)))
            capacidades.AddRange(["itens", "esclarecimentos", "documentos"]);

        // Compras.gov: informativos e mensagens chegam pela extensão; o chat gera convocação/menção por alerta.
        if (!string.IsNullOrEmpty(processo.ComprasGovId) || fontes.Any(f => f.Portal == PortalIds.ComprasGov))
            capacidades.AddRange(["itens", "esclarecimentos", "avisos", "mensagens_dirigidas"]);

        // Itens e resultado da API oficial de dados abertos: só quando já foram lidos para este processo.
        if (temItensOficiais)
            capacidades.AddRange(["itens", "resultado"]);

        if (analiseConcluida)
            capacidades.Add("analise_tecnica");

        return capacidades.Distinct().ToArray();
    }
}

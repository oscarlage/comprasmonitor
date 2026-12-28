namespace ComprasMonitor.Domain.Entities;

public enum ProcessOrigin
{
    Manual,
    Pncp,
    Agente,
    /// <summary>Adicionado a partir de uma oportunidade dos conectores (FIEMG, FIEB,
    /// Paradigma...) — sem identificador Compras.gov; vínculo em <see cref="Process.Sources"/>.</summary>
    Conector
}

public enum MonitoringStatus
{
    Interesse,
    Participando,
    Disputa,
    Julgamento,
    Recurso,
    Encerrado
}

/// <summary>
/// Um certame monitorado. Identificador derivado por <see cref="ComprasGovIdentifier"/>
/// ou informado manualmente (a instrução exige aceitar ambos, sem validação bloqueante).
/// </summary>
public sealed class Process
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }

    public int Uasg { get; set; }
    public int ModalidadeCodigo { get; set; }
    public int Numero { get; set; }
    public int Ano { get; set; }

    /// <summary>17 dígitos: UASG(6) + modalidade(2) + numero(5) + ano(4).</summary>
    public string? ComprasGovId { get; set; }

    public string? PncpId { get; set; }
    public string? PncpUnidadeCodigo { get; set; }
    public string? PncpUf { get; set; }
    public string? PncpNumeroCompra { get; set; }
    public string? PncpModalidadeNome { get; set; }
    // Datas sem offset são mantidas como publicadas pela fonte, sem inferir UTC.
    public string? PncpAberturaProposta { get; set; }
    public string? PncpEncerramentoProposta { get; set; }
    public DateTimeOffset? PncpConsultadoEm { get; set; }
    public string? PncpUrl { get; set; }

    public string? Title { get; set; }
    public string? Object { get; set; }
    public string? OrgaoNome { get; set; }

    // "Informações adicionais da compra" (responsavel-operacao-compra) — nomes de campo do
    // JSON ainda são HIPÓTESE, ver ResponsavelOperacaoParser. Datas mantidas como texto cru
    // da fonte, sem inferir fuso (mesmo padrão dos campos Pncp* acima).
    public string? TipoObjeto { get; set; }
    public string? PeriodoPropostaInicioTexto { get; set; }
    public string? PeriodoPropostaFimTexto { get; set; }
    public string? DataPrevistaAberturaSessaoTexto { get; set; }
    public string? ResponsavelOperacaoNome { get; set; }

    /// <summary>Data do certame informada pelo usuário na lista de processos (UTC). Tem precedência
    /// sobre as datas das fontes e fica em campo próprio porque a sincronização regrava aquelas.
    /// Nula = vale a data do portal.</summary>
    public DateTimeOffset? DataCertameManual { get; set; }

    /// <summary>Código bruto do modo de disputa observado no portal. Nunca enum.</summary>
    public string? ModoDisputa { get; set; }

    /// <summary>Código bruto do critério de julgamento observado no portal. Nunca enum.</summary>
    public string? CriterioJulgamento { get; set; }

    /// <summary>Valor estimado total divulgado pelo portal de origem (hoje só a FIEB, que o
    /// exibe arredondado ao real). Nos processos Compras.gov o estimado fica nos itens.</summary>
    public decimal? ValorEstimadoTotal { get; set; }

    public ProcessOrigin Origin { get; set; } = ProcessOrigin.Manual;
    public MonitoringStatus MonitoringStatus { get; set; } = MonitoringStatus.Interesse;
    public bool MonitoringEnabled { get; set; } = true;

    /// <summary>Palavras-chave/concorrentes a monitorar neste processo (menção em
    /// mensagens/informativos dispara o evento "palavra_chave_processo" — ver KeywordDetector).</summary>
    public string[] MonitoredKeywords { get; set; } = [];

    /// <summary>Itens que a empresa indicou como seus, no formato de <see cref="SelecaoItens"/>
    /// ("1-10, 15"). Nulo = não indicou. Orienta o "Próximo pendente" da extensão e é a
    /// base dos favoritos da página do processo e do relatório.</summary>
    public string? MeusItens { get; set; }

    public DateTimeOffset? LastSyncAt { get; set; }
    public DateTimeOffset? LastMessageAt { get; set; }

    public ICollection<ProcessItem> Items { get; set; } = new List<ProcessItem>();
    public ICollection<Participant> Participants { get; set; } = new List<Participant>();
    public ICollection<Message> Messages { get; set; } = new List<Message>();
    public ICollection<Informativo> Informativos { get; set; } = new List<Informativo>();
    public ICollection<ProcessDocument> Documents { get; set; } = new List<ProcessDocument>();

    /// <summary>Identidades externas deste processo por portal — ver ProcessSource e
    /// docs/ARQUITETURA_CONECTORES.md. Coexiste, por ora, com ComprasGovId/Pncp* acima.</summary>
    public ICollection<ProcessSource> Sources { get; set; } = new List<ProcessSource>();
}

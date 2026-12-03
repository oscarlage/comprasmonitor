namespace ComprasMonitor.Domain.Entities;

public enum OrigemAcompanhamento
{
    Participar,
    Migracao
}

/// <summary>Situação do envio que cria a Oportunidade no LicitaCore.</summary>
public enum SituacaoEnvioCriacao
{
    /// <summary>Sem CNPJ válido do órgão: nunca é enviado até alguém informar (decisão O7).</summary>
    RequerCnpj,
    Pendente,
    Entregue,
    Falha,
    /// <summary>O LicitaCore recusou por ambiguidade (CNPJ em mais de uma conta): exige revisão humana.</summary>
    Revisao,
    Cancelado
}

public enum EstadoAcompanhamento
{
    Ativo,
    Encerrado
}

public enum SituacaoNovidade
{
    Pendente,
    Entregue,
    Falha,
    Descartada
}

/// <summary>
/// Vínculo 1:1 entre um <see cref="Process"/> (o acompanhamento do certame, sem tela própria) e a
/// Oportunidade criada no LicitaCore. Também é a fila de criação: o envio é idempotente (a chave de
/// origem no LicitaCore é o <see cref="ProcessId"/>) e nunca acontece sem o CNPJ do órgão.
/// O encerramento do certame no portal NÃO encerra o acompanhamento — só o 410 do LicitaCore,
/// o teto de dias ou o Desfazer encerram (ver docs/integracao/licitacore-certames.md).
/// </summary>
public sealed class AcompanhamentoLicitaCore
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    /// <summary>Oportunidade do conector que originou o processo, quando houver (informativo).</summary>
    public Guid? OpportunityId { get; set; }

    /// <summary>Tenant do LicitaCore no momento da criação (vem de <see cref="AssinaturaEmpresa"/>).</summary>
    public string LocalTenantId { get; set; } = null!;
    public OrigemAcompanhamento Origem { get; set; }

    public Guid? SolicitadoPorUserId { get; set; }
    /// <summary>Snapshot de quem clicou: as retentativas usam o mesmo responsável.</summary>
    public string? ResponsavelEmail { get; set; }
    public string? ResponsavelIdentidade { get; set; }
    public string? ResponsavelNome { get; set; }
    /// <summary>solicitante | vendedor_processo | nenhum (o gerente comercial é resolvido no LicitaCore).</summary>
    public string ResponsavelOrigem { get; set; } = "solicitante";

    /// <summary>Chave estável do órgão, para reaproveitar o CNPJ informado pela empresa.</summary>
    public string OrgaoChave { get; set; } = null!;
    public string? OrgaoCnpj { get; set; }
    /// <summary>pncp | informado | extracao | orgao_coletado.</summary>
    public string? OrgaoCnpjFonte { get; set; }
    public DateTimeOffset? ExtracaoSolicitadaEm { get; set; }

    public SituacaoEnvioCriacao EnvioCriacao { get; set; } = SituacaoEnvioCriacao.Pendente;
    public int Tentativas { get; set; }
    public DateTimeOffset? ProximaTentativaEm { get; set; }
    /// <summary>Reserva de envio: enquanto no futuro, nenhum outro envio da criação começa.</summary>
    public DateTimeOffset? EnviandoAte { get; set; }
    public DateTimeOffset? PrimeiraFalhaTransitoriaEm { get; set; }
    public string? Erro { get; set; }

    public long? RemotoOpportunityId { get; set; }
    public string? RemotoPublicId { get; set; }
    public string? RemotoUrl { get; set; }
    public DateTimeOffset? CriadaRemotamenteEm { get; set; }
    public string? Avisos { get; set; }

    public EstadoAcompanhamento Estado { get; set; } = EstadoAcompanhamento.Ativo;
    /// <summary>prazo | oportunidade_excluida | oportunidade_encerrada | desfeito. Nunca "certame encerrado".</summary>
    public string? MotivoEncerramento { get; set; }
    public DateTimeOffset? EncerradoEm { get; set; }
    /// <summary>Quando o encerramento do certame no portal foi entregue; base do teto de dias.</summary>
    public DateTimeOffset? CertameEncerradoEm { get; set; }

    /// <summary>Última data enviada por campo (JSON campo → ISO UTC), para detectar mudança.</summary>
    public string DatasEnviadasJson { get; set; } = "{}";
    public DateTimeOffset? UltimoEstadoEnviadoEm { get; set; }

    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset AtualizadoEm { get; set; }

    public ICollection<NovidadeLicitaCore> Novidades { get; set; } = new List<NovidadeLicitaCore>();
}

/// <summary>Fila de novidades do acompanhamento (esclarecimento, documento, data, ...) com retentativa.</summary>
public sealed class NovidadeLicitaCore
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    public Guid AcompanhamentoId { get; set; }
    public AcompanhamentoLicitaCore? Acompanhamento { get; set; }

    public string Tipo { get; set; } = null!;
    /// <summary>Identidade estável da fonte (ex.: informativo:{Id}); com o tipo, é única por acompanhamento.</summary>
    public string ChaveOrigem { get; set; } = null!;
    /// <summary>sha256(ProcessId:Tipo:ChaveOrigem): identidade estável no LicitaCore entre revisões.</summary>
    public string EventoId { get; set; } = null!;
    public int Revisao { get; set; } = 1;
    /// <summary>Hash do conteúdo-fonte; mudou, é uma revisão nova do mesmo evento.</summary>
    public string HashConteudo { get; set; } = null!;
    /// <summary>Corpo congelado da revisão atual. Pode conter texto de esclarecimento: nunca vai para log.</summary>
    public string PayloadJson { get; set; } = null!;
    public bool Importada { get; set; }
    public DateTimeOffset? OcorridaEm { get; set; }

    public SituacaoNovidade Situacao { get; set; } = SituacaoNovidade.Pendente;
    public int Tentativas { get; set; }
    public DateTimeOffset? ProximaTentativaEm { get; set; }
    public DateTimeOffset? PrimeiraFalhaTransitoriaEm { get; set; }
    public string? Erro { get; set; }
    public long? RemotoEventoId { get; set; }

    public DateTimeOffset CriadaEm { get; set; }
    public DateTimeOffset? EntregueEm { get; set; }
}

/// <summary>
/// CNPJ que a empresa informou para um órgão. Fica por empresa (nunca no cadastro global de órgãos):
/// um valor digitado por um usuário não pode influenciar contas de outras empresas.
/// </summary>
public sealed class CnpjOrgaoInformado
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public string OrgaoChave { get; set; } = null!;
    public string OrgaoNome { get; set; } = null!;
    public string Cnpj { get; set; } = null!;
    public Guid? InformadoPorUserId { get; set; }
    public DateTimeOffset InformadoEm { get; set; }
    public DateTimeOffset AtualizadoEm { get; set; }
}

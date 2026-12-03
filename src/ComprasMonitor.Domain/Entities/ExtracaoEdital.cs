namespace ComprasMonitor.Domain.Entities;

public enum SituacaoExtracao
{
    Pendente,
    EmProcessamento,
    DadosEncontrados,
    NenhumDadoAdicional,
    /// <summary>Parte dos documentos foi lida e parte falhou (ou não é suportada).</summary>
    Parcial,
    /// <summary>Nenhum documento pôde ser lido — diferente de "lido e sem dados".</summary>
    Falha,
    ReprocessamentoNecessario
}

public enum SituacaoSincronizacao
{
    NaoAplicavel,
    Pendente,
    Sincronizado,
    Falha,
    /// <summary>LicitaCore recusou por ambiguidade (ex.: CNPJ em mais de uma conta) — exige revisão humana.</summary>
    Revisao
}

public enum RegimeJuridico
{
    NaoIdentificado,
    Lei14133,
    Lei13303,
    RegulamentoProprio,
    Outro
}

/// <summary>Como o regime declarado no edital se relaciona com o esperado pela natureza da entidade.</summary>
public enum SituacaoRegime
{
    NaoIdentificado,
    /// <summary>Só há o declarado; a natureza da entidade não permite esperar um regime.</summary>
    Declarado,
    /// <summary>Não há fundamentação expressa; só o esperado pela natureza da entidade.</summary>
    Sugerido,
    Confirmado,
    /// <summary>Declarado diverge do esperado — marcado para revisão, sem correção automática.</summary>
    Divergente
}

public enum NaturezaJuridica
{
    NaoIdentificada,
    AdministracaoDireta,
    Autarquia,
    FundacaoPublica,
    EmpresaPublica,
    SociedadeEconomiaMista,
    ServicoSocialAutonomo,
    ConsorcioPublico,
    Outra
}

public enum EsferaAdministrativa
{
    NaoIdentificada,
    Federal,
    Estadual,
    Distrital,
    Municipal,
    NaoAplicavel
}

/// <summary>
/// Estado da extração de dados institucionais dos documentos de uma oportunidade (edital, TR,
/// anexos). Global como a própria <see cref="Opportunity"/>. Os documentos nunca são guardados:
/// só os dados estruturados (<see cref="DadoExtraido"/>) e os metadados de origem
/// (<see cref="DocumentoExtracao"/>). <see cref="PayloadSincronizacao"/> guarda o resultado
/// estruturado enquanto a sincronização com o LicitaCore não for confirmada, para retentar sem
/// precisar baixar de novo.
/// </summary>
public sealed class ExtracaoEdital
{
    public Guid Id { get; set; }
    public Guid OpportunityId { get; set; }
    public Opportunity? Opportunity { get; set; }

    public SituacaoExtracao Situacao { get; set; } = SituacaoExtracao.Pendente;
    /// <summary>Maior = processa antes. Pedido manual e oportunidades fortes sobem na fila.</summary>
    public int Prioridade { get; set; }
    public int Tentativas { get; set; }
    public DateTimeOffset? ProximaTentativaEm { get; set; }
    /// <summary>Reserva do worker: enquanto no futuro, nenhum outro worker pega a extração.</summary>
    public DateTimeOffset? ReservadaAte { get; set; }
    public DateTimeOffset CriadaEm { get; set; }
    public DateTimeOffset? IniciadaEm { get; set; }
    public DateTimeOffset? ConcluidaEm { get; set; }
    /// <summary>Quando os dados entraram no cadastro de órgãos (<c>OrgaoColetado</c>); nulo = ainda não.</summary>
    public DateTimeOffset? ConsolidadaEm { get; set; }
    public string? Erro { get; set; }

    public int DocumentosLidos { get; set; }
    public int DocumentosComFalha { get; set; }
    public int QtdEmails { get; set; }
    public int QtdTelefones { get; set; }
    public int QtdResponsaveis { get; set; }
    public int QtdOrganizacoes { get; set; }

    public string? OrgaoCnpj { get; set; }
    public EsferaAdministrativa Esfera { get; set; }
    public NaturezaJuridica Natureza { get; set; }
    public RegimeJuridico RegimeDeclarado { get; set; }
    public RegimeJuridico RegimeEsperado { get; set; }
    public SituacaoRegime SituacaoRegime { get; set; }
    /// <summary>Nome do regulamento próprio (Sistema S), quando citado na fundamentação.</summary>
    public string? Regulamento { get; set; }

    public SituacaoSincronizacao Sincronizacao { get; set; } = SituacaoSincronizacao.NaoAplicavel;
    public int TentativasSincronizacao { get; set; }
    public DateTimeOffset? ProximaSincronizacaoEm { get; set; }
    public DateTimeOffset? SincronizadaEm { get; set; }
    public string? ErroSincronizacao { get; set; }
    public string? PayloadSincronizacao { get; set; }
    public long? LicitaCoreAccountId { get; set; }

    public ICollection<DadoExtraido> Dados { get; set; } = new List<DadoExtraido>();
    public ICollection<DocumentoExtracao> Documentos { get; set; } = new List<DocumentoExtracao>();
}

public enum TipoDado
{
    Cnpj,
    Email,
    Telefone,
    Responsavel,
    Unidade,
    Site,
    NumeroEdital,
    NumeroProcesso,
    Fundamentacao,
    /// <summary>Sede do órgão declarada no preâmbulo (logradouro, número, bairro, CEP como escritos).</summary>
    Endereco
}

/// <summary>A quem o dado pertence. Só <see cref="Orgao"/> vai para o LicitaCore.</summary>
public enum VinculoDado
{
    Indeterminado,
    Orgao,
    /// <summary>Fornecedor, fabricante, plataforma de pregão, contabilidade etc.</summary>
    Terceiro
}

public enum ValidacaoDado
{
    NaoVerificado,
    Valido,
    Invalido
}

/// <summary>Uma informação extraída com a proveniência exigida (documento, página, trecho, método).</summary>
public sealed class DadoExtraido
{
    public Guid Id { get; set; }
    public Guid ExtracaoId { get; set; }
    public ExtracaoEdital? Extracao { get; set; }

    public TipoDado Tipo { get; set; }
    public string ValorOriginal { get; set; } = null!;
    public string ValorNormalizado { get; set; } = null!;
    /// <summary>Cargo/papel quando o texto o declara (pregoeiro, fiscal...). Nunca inferido.</summary>
    public string? Papel { get; set; }
    public VinculoDado Vinculo { get; set; }
    public ValidacaoDado Validacao { get; set; }
    /// <summary>0–100.</summary>
    public int Confianca { get; set; }
    public string Metodo { get; set; } = null!;

    public string DocumentoNome { get; set; } = null!;
    public string? DocumentoUrl { get; set; }
    public int? Pagina { get; set; }
    public string? Trecho { get; set; }
    public DateTimeOffset ColetadoEm { get; set; }
}

public enum SituacaoDocumento
{
    Lido,
    /// <summary>Lido sem texto (PDF digitalizado sem OCR habilitado).</summary>
    SemTexto,
    NaoSuportado,
    /// <summary>Mesmo conteúdo (SHA-256) de outro documento desta extração.</summary>
    Repetido,
    Falha
}

/// <summary>Metadados de um documento lido (nunca o conteúdo).</summary>
public sealed class DocumentoExtracao
{
    public Guid Id { get; set; }
    public Guid ExtracaoId { get; set; }
    public ExtracaoEdital? Extracao { get; set; }

    public string Nome { get; set; } = null!;
    public string Url { get; set; } = null!;
    public string? Formato { get; set; }
    public string? Sha256 { get; set; }
    public long? Bytes { get; set; }
    public int? Paginas { get; set; }
    public SituacaoDocumento Situacao { get; set; }
    public string? Erro { get; set; }
    public DateTimeOffset ProcessadoEm { get; set; }
}

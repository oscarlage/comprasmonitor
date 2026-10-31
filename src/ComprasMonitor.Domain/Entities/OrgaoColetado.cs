namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Órgão público consolidado a partir dos editais lidos — um registro por CNPJ, global (sem
/// empresa), como as oportunidades. Não é base de clientes: é o que os documentos públicos dizem
/// do órgão, deduplicado, para ser entregue aos destinos integrados (LicitaCore, ARP Mailer) sem
/// repetir dado. Cada edital novo do mesmo CNPJ soma origens aos contatos já conhecidos.
/// </summary>
public sealed class OrgaoColetado
{
    public Guid Id { get; set; }
    /// <summary>14 caracteres, sem pontuação (numérico ou alfanumérico), com DV válido.</summary>
    public string Cnpj { get; set; } = null!;
    public string Nome { get; set; } = null!;
    public string? Uf { get; set; }
    public string? Municipio { get; set; }
    public EsferaAdministrativa Esfera { get; set; }
    public NaturezaJuridica Natureza { get; set; }
    /// <summary>Regime do edital mais recente com regime identificado.</summary>
    public RegimeJuridico Regime { get; set; }
    public int QtdEditais { get; set; }
    public DateTimeOffset PrimeiraColetaEm { get; set; }
    public DateTimeOffset UltimaColetaEm { get; set; }

    public ICollection<ContatoOrgao> Contatos { get; set; } = new List<ContatoOrgao>();
}

public enum TipoContatoOrgao
{
    Email,
    Telefone,
    Responsavel,
    Unidade,
    Site
}

/// <summary>
/// Contato único dentro do órgão. A deduplicação é pela <see cref="Chave"/>: e-mail em
/// minúsculas, telefone só com dígitos (DDI+DDD), nome/unidade normalizados pelo
/// KeywordNormalizer, domínio do site.
/// </summary>
public sealed class ContatoOrgao
{
    public Guid Id { get; set; }
    public Guid OrgaoId { get; set; }
    public OrgaoColetado? Orgao { get; set; }

    public TipoContatoOrgao Tipo { get; set; }
    public string Chave { get; set; } = null!;
    /// <summary>Como apareceu no documento de maior confiança.</summary>
    public string Valor { get; set; } = null!;
    public string? Papel { get; set; }
    public int ConfiancaMaxima { get; set; }
    public int QtdEditais { get; set; }
    public DateTimeOffset PrimeiraVezEm { get; set; }
    public DateTimeOffset UltimaVezEm { get; set; }

    public ICollection<OrigemContatoOrgao> Origens { get; set; } = new List<OrigemContatoOrgao>();
}

/// <summary>
/// Onde o contato apareceu — uma linha por edital. Sem chave estrangeira para a extração: a
/// retenção apaga oportunidades antigas e a proveniência precisa sobreviver a elas.
/// </summary>
public sealed class OrigemContatoOrgao
{
    public Guid Id { get; set; }
    public Guid ContatoId { get; set; }
    public ContatoOrgao? Contato { get; set; }

    public Guid ExtracaoId { get; set; }
    public Guid OportunidadeId { get; set; }
    public string DocumentoNome { get; set; } = null!;
    public string? DocumentoUrl { get; set; }
    public int? Pagina { get; set; }
    public string? Trecho { get; set; }
    public int Confianca { get; set; }
    public string Metodo { get; set; } = null!;
    public DateTimeOffset ColetadoEm { get; set; }
}

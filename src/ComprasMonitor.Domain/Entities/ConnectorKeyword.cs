namespace ComprasMonitor.Domain.Entities;

public enum KeywordType
{
    Include,
    Exclude,
    Generic,
    Brand,
    Technology,
    Product,
    Service
}

public enum KeywordMatchType
{
    Exact,
    Phrase,
    Word,
    Contains,
    Regex
}

/// <summary>
/// Palavra-chave configurável usada pelo motor de interesse comercial — nunca hardcoded em
/// código de conector. <see cref="ConnectorId"/> nulo = perfil global (aplicado a todos os
/// conectores); uma linha com o mesmo texto normalizado e ConnectorId específico sobrescreve o
/// peso/escopo da global só para aquele conector (ver KeywordService.GetEffectiveKeywordsAsync).
/// Pertence a uma empresa (<see cref="CompanyId"/>): cada tenant define o que quer coletar.
/// Linhas com CompanyId nulo são o modelo copiado para cada empresa nova (EmpresaInicial) e não
/// entram na coleta.
/// </summary>
public sealed class ConnectorKeyword
{
    public Guid Id { get; set; }

    /// <summary>Nulo = linha do modelo inicial (não usada na coleta).</summary>
    public Guid? CompanyId { get; set; }

    /// <summary>Nulo = global. Caso contrário, um dos valores de ConnectorIds.</summary>
    public string? ConnectorId { get; set; }

    public string Keyword { get; set; } = null!;
    public string NormalizedKeyword { get; set; } = null!;
    public bool Active { get; set; } = true;

    public KeywordType KeywordType { get; set; } = KeywordType.Include;
    public KeywordMatchType MatchType { get; set; } = KeywordMatchType.Word;
    public int Weight { get; set; }

    /// <summary>Se marcada, o conector deve usar esta palavra para otimizar a busca remota
    /// (quando o portal suportar pesquisa por objeto). Nunca a única fonte de descoberta.</summary>
    public bool SearchRemote { get; set; }

    /// <summary>Se marcada, o RelevanceEngine aplica esta palavra na análise local do que foi
    /// coletado (listagem + detalhe).</summary>
    public bool ClassifyLocal { get; set; } = true;

    public bool ScopeObject { get; set; } = true;
    public bool ScopeTitle { get; set; } = true;
    public bool ScopeDescription { get; set; } = true;
    public bool ScopeItems { get; set; } = true;
    public bool ScopeDocuments { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ICollection<ConnectorKeywordAlias> Aliases { get; set; } = new List<ConnectorKeywordAlias>();
}

/// <summary>Variação/sinônimo de uma <see cref="ConnectorKeyword"/> (ex.: "Wi-Fi" com aliases
/// "wifi", "wi fi", "wireless") — evita cadastro repetitivo.</summary>
public sealed class ConnectorKeywordAlias
{
    public Guid Id { get; set; }
    public Guid ConnectorKeywordId { get; set; }
    public ConnectorKeyword? ConnectorKeyword { get; set; }

    public string Alias { get; set; } = null!;
    public string NormalizedAlias { get; set; } = null!;
    public bool Active { get; set; } = true;
}

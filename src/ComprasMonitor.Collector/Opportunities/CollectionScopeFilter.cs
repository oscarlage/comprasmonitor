using Microsoft.EntityFrameworkCore;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities;

/// <summary>Regiões do IBGE e suas UFs.</summary>
public static class RegioesBrasil
{
    public static readonly IReadOnlyDictionary<string, string[]> Ufs = new Dictionary<string, string[]>
    {
        ["Norte"] = ["AC", "AP", "AM", "PA", "RO", "RR", "TO"],
        ["Nordeste"] = ["AL", "BA", "CE", "MA", "PB", "PE", "PI", "RN", "SE"],
        ["Centro-Oeste"] = ["DF", "GO", "MT", "MS"],
        ["Sudeste"] = ["ES", "MG", "RJ", "SP"],
        ["Sul"] = ["PR", "RS", "SC"],
    };

    public static readonly IReadOnlyList<string> TodasUfs = Ufs.Values.SelectMany(u => u).Order().ToList();
}

/// <summary>
/// Decide se uma oportunidade está dentro da <see cref="CollectionScope"/>. Localidade: passa se
/// a UF está entre as UFs escolhidas (diretamente ou via região) OU se a cidade/UF está entre as
/// cidades — "todo o PR + Campinas/SP" funciona. Comparação de cidade sem acento/caixa.
/// </summary>
public sealed class CollectionScopeFilter
{
    private readonly HashSet<string> _ufs;
    private readonly HashSet<string> _cidades;
    private readonly HashSet<OpportunitySphere> _esferas;
    private readonly bool _incluirSemEsfera;
    private readonly bool _incluirSemLocal;

    public CollectionScopeFilter(CollectionScope? scope)
    {
        scope ??= new CollectionScope();
        _ufs = scope.Ufs.Select(u => u.Trim().ToUpperInvariant())
            .Concat(scope.Regioes.SelectMany(r => RegioesBrasil.Ufs.GetValueOrDefault(r) ?? []))
            .ToHashSet();
        _cidades = scope.Cidades.Select(ChaveCidade).OfType<string>().ToHashSet();
        _esferas = scope.Esferas.Select(e => Enum.TryParse<OpportunitySphere>(e, out var v) ? v : (OpportunitySphere?)null)
            .OfType<OpportunitySphere>().ToHashSet();
        _incluirSemEsfera = scope.IncluirSemEsfera;
        _incluirSemLocal = scope.IncluirSemLocal;
    }

    public bool RestringeLocal => _ufs.Count > 0 || _cidades.Count > 0;
    public bool RestringeEsfera => _esferas.Count > 0;
    public bool Restringe => RestringeLocal || RestringeEsfera;

    public bool Permite(NormalizedOpportunity o) =>
        Permite(o.Uf ?? PortalIds.UfDoPortal.GetValueOrDefault(o.Portal), o.City, o.Sphere);

    public bool Permite(string? uf, string? cidade, OpportunitySphere? esfera)
    {
        if (RestringeEsfera && !(esfera is { } e ? _esferas.Contains(e) : _incluirSemEsfera))
            return false;

        if (!RestringeLocal)
            return true;
        if (string.IsNullOrWhiteSpace(uf))
            return _incluirSemLocal;

        uf = uf.Trim().ToUpperInvariant();
        return _ufs.Contains(uf) || (ChaveCidade($"{cidade}/{uf}") is { } chave && _cidades.Contains(chave));
    }

    /// <summary>Descrição curta da abrangência ("Regiões: Sul · UFs: SP · Esferas: Municipal");
    /// nula quando não restringe nada.</summary>
    public static string? Resumo(CollectionScope? scope)
    {
        if (scope is null || !new CollectionScopeFilter(scope).Restringe)
            return null;
        var partes = new List<string>();
        if (scope.Regioes.Length > 0) partes.Add($"Regiões: {string.Join(", ", scope.Regioes)}");
        if (scope.Ufs.Length > 0) partes.Add($"UFs: {string.Join(", ", scope.Ufs)}");
        if (scope.Cidades.Length > 0) partes.Add($"Cidades: {string.Join(", ", scope.Cidades)}");
        if (scope.Esferas.Length > 0)
            partes.Add($"Esferas: {string.Join(", ", scope.Esferas.Select(e => Enum.TryParse<OpportunitySphere>(e, out var v) ? OpportunityFilters.SphereLabel(v) : e))}");
        return string.Join(" · ", partes);
    }

    /// <summary>"São Paulo/sp" → "sao paulo/SP"; nulo quando não está no formato Nome/UF.</summary>
    public static string? ChaveCidade(string? cidadeUf)
    {
        var barra = cidadeUf?.LastIndexOf('/') ?? -1;
        if (barra <= 0)
            return null;
        var nome = KeywordNormalizer.Normalize(cidadeUf![..barra]);
        var uf = cidadeUf[(barra + 1)..].Trim().ToUpperInvariant();
        return nome.Length == 0 || uf.Length != 2 ? null : $"{nome}/{uf}";
    }
}

/// <summary>
/// Abrangência da coleta compartilhada: a oportunidade é gravada se estiver dentro da abrangência
/// de <b>alguma</b> empresa real. Empresa sem abrangência salva não restringe nada (é o mesmo que
/// a tela mostra para ela); sem nenhuma empresa, nada é restringido. O modelo (CompanyId nulo) e
/// as empresas de demonstração não contam.
/// </summary>
public sealed class AbrangenciaColeta(IReadOnlyList<CollectionScopeFilter> filtros)
{
    public bool Permite(NormalizedOpportunity o) => filtros.Count == 0 || filtros.Any(f => f.Permite(o));

    public static async Task<AbrangenciaColeta> CarregarAsync(ComprasMonitor.Persistence.ComprasMonitorDbContext db, CancellationToken ct)
    {
        // Varredura de leitura: caminho autorizado de IgnoreQueryFilters.
        var empresas = await db.Companies.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.DemoOfCompanyId == null).Select(c => c.Id).ToListAsync(ct);
        var scopes = await db.CollectionScopes.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.CompanyId != null).ToListAsync(ct);
        var porEmpresa = scopes.ToDictionary(s => s.CompanyId!.Value);
        return new(empresas.Select(id => new CollectionScopeFilter(porEmpresa.GetValueOrDefault(id))).ToList());
    }
}

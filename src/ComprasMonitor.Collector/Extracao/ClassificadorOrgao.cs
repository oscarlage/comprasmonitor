using System.Text.RegularExpressions;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Extracao;

/// <summary>
/// Classificações independentes do órgão (natureza jurídica, esfera) e da contratação (regime).
/// Tudo determinístico e conservador: na falta de evidência fica "não identificado" — não se
/// atribui natureza só por semelhança de nome genérico (ex.: "Companhia" sem S.A. nem menção
/// expressa não vira sociedade de economia mista).
/// </summary>
public static partial class ClassificadorOrgao
{
    public static NaturezaJuridica Natureza(string? nomeOrgao, string? preambulo, string? connectorId)
    {
        var nome = KeywordNormalizer.Normalize(nomeOrgao);
        var texto = KeywordNormalizer.Normalize(preambulo);

        // Os conectores fie*/senai*/sesi* leem portais de federações e entidades do Sistema S.
        if (SistemaS().IsMatch(nome) || connectorId is not null && ConectorSistemaS().IsMatch(connectorId))
            return NaturezaJuridica.ServicoSocialAutonomo;

        // Declaração expressa no preâmbulo vale mais que o nome.
        if (texto.Contains("sociedade de economia mista")) return NaturezaJuridica.SociedadeEconomiaMista;
        if (ExpressaEmpresaPublica().IsMatch(texto)) return NaturezaJuridica.EmpresaPublica;
        if (texto.Contains("consorcio publico")) return NaturezaJuridica.ConsorcioPublico;
        if (texto.Contains("fundacao publica")) return NaturezaJuridica.FundacaoPublica;
        if (ExpressaAutarquia().IsMatch(texto)) return NaturezaJuridica.Autarquia;

        if (string.IsNullOrEmpty(nome)) return NaturezaJuridica.NaoIdentificada;
        if (SemConhecidas().IsMatch(nome)) return NaturezaJuridica.SociedadeEconomiaMista;
        if (EpConhecidas().IsMatch(nome)) return NaturezaJuridica.EmpresaPublica;
        if (nome.Contains("consorcio")) return NaturezaJuridica.ConsorcioPublico;
        if (Autarquias().IsMatch(nome)) return NaturezaJuridica.Autarquia;
        if (nome.Contains("fundacao")) return NaturezaJuridica.FundacaoPublica;
        if (AdministracaoDireta().IsMatch(nome)) return NaturezaJuridica.AdministracaoDireta;
        return NaturezaJuridica.NaoIdentificada;
    }

    public static EsferaAdministrativa Esfera(OpportunitySphere? sphere, NaturezaJuridica natureza) =>
        natureza == NaturezaJuridica.ServicoSocialAutonomo ? EsferaAdministrativa.NaoAplicavel
        : sphere switch
        {
            OpportunitySphere.Federal => EsferaAdministrativa.Federal,
            OpportunitySphere.Estadual => EsferaAdministrativa.Estadual,
            OpportunitySphere.Distrital => EsferaAdministrativa.Distrital,
            OpportunitySphere.Municipal => EsferaAdministrativa.Municipal,
            _ => EsferaAdministrativa.NaoIdentificada
        };

    public static RegimeJuridico RegimeEsperado(NaturezaJuridica natureza) => natureza switch
    {
        NaturezaJuridica.AdministracaoDireta or NaturezaJuridica.Autarquia
            or NaturezaJuridica.FundacaoPublica or NaturezaJuridica.ConsorcioPublico => RegimeJuridico.Lei14133,
        NaturezaJuridica.EmpresaPublica or NaturezaJuridica.SociedadeEconomiaMista => RegimeJuridico.Lei13303,
        NaturezaJuridica.ServicoSocialAutonomo => RegimeJuridico.RegulamentoProprio,
        _ => RegimeJuridico.NaoIdentificado
    };

    public static SituacaoRegime Situacao(RegimeJuridico declarado, RegimeJuridico esperado) =>
        (declarado, esperado) switch
        {
            (RegimeJuridico.NaoIdentificado, RegimeJuridico.NaoIdentificado) => SituacaoRegime.NaoIdentificado,
            (RegimeJuridico.NaoIdentificado, _) => SituacaoRegime.Sugerido,
            (_, RegimeJuridico.NaoIdentificado) => SituacaoRegime.Declarado,
            _ when declarado == esperado => SituacaoRegime.Confirmado,
            _ => SituacaoRegime.Divergente
        };

    public sealed record Fundamentacao(RegimeJuridico Regime, double Peso, int Inicio, int Fim, string? Regulamento);

    /// <summary>
    /// Ocorrências de lei/regulamento com o peso de "fundamentação": a simples menção a uma lei
    /// (ex.: a 14.133 citada num edital do Sistema S para o tratamento de ME/EPP, ou a 8.666 em
    /// cláusula de transição) pesa pouco; peso alto só no preâmbulo ou após verbos de regência
    /// ("regido pela", "nos termos da", "com fundamento na"). "Subsidiariamente" rebaixa.
    /// </summary>
    public static List<Fundamentacao> Fundamentacoes(string texto, int tamanhoPreambulo)
    {
        var achados = new List<Fundamentacao>();
        foreach (Match m in Leis().Matches(texto))
        {
            var regime = m.Groups["l14133"].Success ? RegimeJuridico.Lei14133
                : m.Groups["l13303"].Success ? RegimeJuridico.Lei13303
                : m.Groups["rlc"].Success ? RegimeJuridico.RegulamentoProprio
                : RegimeJuridico.Outro;
            var antes = KeywordNormalizer.Normalize(texto[Math.Max(0, m.Index - 90)..m.Index]);
            var peso = 0.25;
            if (m.Index < tamanhoPreambulo) peso += 2;
            if (Regencia().IsMatch(antes)) peso += 2;
            if (antes.Contains("subsidiari") || antes.Contains("no que couber")) peso *= 0.25;
            string? regulamento = null;
            if (regime == RegimeJuridico.RegulamentoProprio)
            {
                regulamento = Regex.Replace(m.Value, @"\s+", " ").Trim();
                if (regulamento.Length > 300) regulamento = regulamento[..300];
            }
            achados.Add(new Fundamentacao(regime, peso, m.Index, m.Index + m.Length, regulamento));
        }
        return achados;
    }

    /// <summary>Regime declarado só quando um regime domina claramente (≥ 2 e 1,5× o segundo).</summary>
    public static (RegimeJuridico Regime, Fundamentacao? Principal) Declarado(IReadOnlyList<Fundamentacao> achados)
    {
        var ranking = achados.GroupBy(a => a.Regime)
            .Select(g => (Regime: g.Key, Peso: g.Sum(a => a.Peso), Principal: g.MaxBy(a => a.Peso)!))
            .OrderByDescending(r => r.Peso).ToList();
        if (ranking.Count == 0 || ranking[0].Peso < 2) return (RegimeJuridico.NaoIdentificado, null);
        if (ranking.Count > 1 && ranking[0].Peso < ranking[1].Peso * 1.5) return (RegimeJuridico.NaoIdentificado, null);
        return (ranking[0].Regime, ranking[0].Principal);
    }

    [GeneratedRegex(@"\b(sesi|senai|sesc|senac|sebrae|senar|sest|senat|sescoop|iel)\b|servico social d[ao]|servico nacional de aprendizagem|federacao das industrias")]
    private static partial Regex SistemaS();

    [GeneratedRegex(@"^(fie[a-z]{0,3}|firjan|senai[a-z]*|sesi[a-z]*)\.")]
    private static partial Regex ConectorSistemaS();

    [GeneratedRegex(@"\bempresa publica\b(?! de (direito|saude))")]
    private static partial Regex ExpressaEmpresaPublica();

    [GeneratedRegex(@"\bautarquia (federal|estadual|municipal|especial)\b")]
    private static partial Regex ExpressaAutarquia();

    [GeneratedRegex(@"banco do brasil|banco do nordeste|banco da amazonia|banrisul|banco de brasilia|petrobras|petroleo brasileiro|eletrobras|eletronuclear|\bsabesp\b|\bcopasa\b|\bcemig\b|\bsanepar\b|\bcopel\b|\bcasan\b|\bembasa\b|\bcorsan\b|\bcompesa\b|\bcagece\b|\bcaesb\b|\b(s\.a\.?|s/a)$")]
    private static partial Regex SemConhecidas();

    [GeneratedRegex(@"caixa economica federal|correios|empresa brasileira de correios|\bebserh\b|\bserpro\b|\bdataprev\b|\bembrapa\b|\bconab\b|\binfraero\b|\bcodevasf\b|\bemgepron\b|\bhemobras\b|empresa (municipal|estadual|publica|brasileira)")]
    private static partial Regex EpConhecidas();

    [GeneratedRegex(@"universidade federal|instituto federal|\bautarquia\b|agencia nacional|agencia reguladora|departamento (nacional|estadual) de|\bdetran\b|\bder\b|\bdnit\b|\bsaae\b|servico autonomo|conselho regional|conselho federal|instituto (nacional|brasileiro) d|instituto de previdencia|\bibama\b|\bincra\b|\binss\b|\bicmbio\b|universidade estadual")]
    private static partial Regex Autarquias();

    [GeneratedRegex(@"^municipio\b|prefeitura|camara (municipal|dos deputados|legislativa)|senado federal|assembleia legislativa|secretaria|ministerio|governo d[oae]|^estado d[oae]|tribunal|^fundo (municipal|estadual|nacional|de)|comando d[ao]|policia|defensoria|procuradoria|gabinete|controladoria|advocacia-geral|corpo de bombeiros|exercito|marinha|aeronautica")]
    private static partial Regex AdministracaoDireta();

    // Números isolados ("Lei 14.133" sem ano é o caso comum); valores ("R$ 13.303,00") excluídos
    // pelos lookarounds. O nome do regulamento próprio vai até 6 palavras capitalizadas.
    [GeneratedRegex(@"(?<![\d.,]|R\$\s?)(?:(?<l14133>14\.133|(?i:lei)\s*(?i:n[ºo°.]*)\s*14133)|(?<l13303>13\.303|(?i:lei)\s*(?i:n[ºo°.]*)\s*13303)|(?<outra>8\.666|10\.520|(?i:lei)\s*(?i:n[ºo°.]*)\s*(?:8666|10520)))(?![\d]|[.,]\d)|(?<rlc>(?i:regulamento\s+(?:de|das)\s+licita[cç](?:õ|o)es\s+e\s+contrata[cç](?:õ|o)es|regulamento\s+de\s+licita[cç](?:õ|o)es\s+e\s+contratos)(?:\s+(?i:d[oa]s?|para\s+[oa]s?)\s+\p{Lu}[\p{L}/\-]*(?:\s+(?:(?i:d[aeo]s?|e)\s+)?\p{Lu}[\p{L}/\-]*){0,5})?)")]
    private static partial Regex Leis();

    [GeneratedRegex(@"(regid|regulad|disciplinad|nos termos d|em conformidade com|de acordo com|com fundamento n|fundamentad|com base n|observad|sujeit|obedecid|conforme|na forma d|amparad|pela lei|segundo o)")]
    private static partial Regex Regencia();
}

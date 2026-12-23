using System.Text.RegularExpressions;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities;

public sealed record RelevanceHit(
    EffectiveKeyword Keyword,
    string MatchedTerm,
    KeywordHitSection Section,
    string? SourceReference);

public sealed record RelevanceResult(
    int Score,
    RelevanceLevel Level,
    IReadOnlyList<RelevanceHit> Hits,
    bool HasOnlyGenericHits);

/// <summary>
/// Motor central de interesse comercial. Não sabe nada de portal específico — recebe uma
/// oportunidade normalizada e a lista de palavras efetivas (globais + do conector, já
/// resolvidas por KeywordService) e devolve score 0-100 + rastro de onde cada termo bateu.
///
/// Termos EXCLUDE (ex.: "Nintendo Switch") anulam um match INCLUDE/PRODUCT/... só quando os dois
/// aparecem no mesmo trecho de texto (posições sobrepostas) — assim "Switch" ainda pontua num
/// objeto que fala de switch de rede, mas não num que fala de "Nintendo Switch".
///
/// Contexto da palavra (ConnectorKeyword.ContextoConfirma/ContextoDescarta/ExigeContexto): vale
/// para o trecho inteiro em que ela bateu (o objeto, a descrição ou um item), não só para a
/// vizinhança. Termo de confirmação no trecho → conta; senão, termo de descarte → não conta;
/// senão, conta, a menos que a palavra exija confirmação. Os termos de contexto casam como
/// palavra inteira, aceitando plural em "s"/"es" ("impressora" pega "impressoras").
/// </summary>
public static class RelevanceEngine
{
    private const int MaxScore = 100;

    public static RelevanceResult Score(NormalizedOpportunity opportunity, IReadOnlyList<EffectiveKeyword> keywords)
    {
        var fields = BuildScannedFields(opportunity);

        var excludeSpans = new Dictionary<string, List<(int Start, int End)>>();
        foreach (var keyword in keywords.Where(k => k.KeywordType == KeywordType.Exclude))
        {
            foreach (var field in fields)
            {
                foreach (var (_, start, end) in MatchesInField(field.NormalizedText, keyword))
                {
                    if (!excludeSpans.TryGetValue(field.NormalizedText, out var spans))
                        excludeSpans[field.NormalizedText] = spans = [];
                    spans.Add((start, end));
                }
            }
        }

        var hits = new List<RelevanceHit>();
        var scoredKeywordIds = new HashSet<Guid>();
        var hasProductiveHit = false;
        var hasGenericHit = false;
        var score = 0;

        foreach (var keyword in keywords.Where(k => k.KeywordType != KeywordType.Exclude && k.ClassifyLocal))
        {
            foreach (var field in fields)
            {
                if (!FieldInScope(field.Section, keyword))
                    continue;
                if (!ContextoPermite(field.NormalizedText, keyword))
                    continue;

                foreach (var (term, start, end) in MatchesInField(field.NormalizedText, keyword))
                {
                    if (excludeSpans.TryGetValue(field.NormalizedText, out var spans) &&
                        spans.Any(s => Overlaps(s, (start, end))))
                        continue;

                    hits.Add(new RelevanceHit(keyword, term, field.Section, field.Reference));

                    if (keyword.KeywordType == KeywordType.Generic)
                        hasGenericHit = true;
                    else
                        hasProductiveHit = true;

                    if (scoredKeywordIds.Add(keyword.Id))
                        score += keyword.Weight;
                }
            }
        }

        score = Math.Clamp(score, 0, MaxScore);
        var level = LevelFor(score);
        var onlyGeneric = hasGenericHit && !hasProductiveHit;

        return new RelevanceResult(score, level, hits, onlyGeneric);
    }

    private static RelevanceLevel LevelFor(int score) => score switch
    {
        >= 90 => RelevanceLevel.MuitoAlta,
        >= 70 => RelevanceLevel.Alta,
        >= 40 => RelevanceLevel.Analisar,
        _ => RelevanceLevel.Baixa
    };

    internal static bool ContextoPermite(string normalizedFieldText, EffectiveKeyword keyword)
    {
        if (keyword.ContextoConfirma.Count == 0 && keyword.ContextoDescarta.Count == 0 && !keyword.ExigeContexto)
            return true;
        if (keyword.ContextoConfirma.Any(t => ContemTermo(normalizedFieldText, t)))
            return true;
        if (keyword.ContextoDescarta.Any(t => ContemTermo(normalizedFieldText, t)))
            return false;
        return !keyword.ExigeContexto;
    }

    private static bool ContemTermo(string normalizedText, string normalizedTerm) =>
        Regex.IsMatch(normalizedText, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(normalizedTerm)}(?:e?s)?(?![\p{{L}}\p{{N}}])");

    private static bool Overlaps((int Start, int End) a, (int Start, int End) b) => a.Start < b.End && b.Start < a.End;

    private static bool FieldInScope(KeywordHitSection section, EffectiveKeyword keyword) => section switch
    {
        KeywordHitSection.Object => keyword.ScopeObject,
        KeywordHitSection.Description => keyword.ScopeDescription,
        KeywordHitSection.Item => keyword.ScopeItems,
        KeywordHitSection.Document or KeywordHitSection.DocumentTitle => keyword.ScopeDocuments,
        KeywordHitSection.Other => keyword.ScopeTitle,
        _ => true
    };

    private static IEnumerable<(string Term, int Start, int End)> MatchesInField(string normalizedFieldText, EffectiveKeyword keyword)
    {
        if (string.IsNullOrEmpty(normalizedFieldText))
            yield break;

        var terms = new List<string> { keyword.NormalizedKeyword };
        terms.AddRange(keyword.NormalizedAliases);

        foreach (var term in terms.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct())
        {
            foreach (var match in FindMatches(normalizedFieldText, term, keyword.MatchType))
                yield return (term, match.Index, match.Index + match.Length);
        }
    }

    private static IEnumerable<Match> FindMatches(string normalizedText, string normalizedTerm, KeywordMatchType matchType)
    {
        switch (matchType)
        {
            case KeywordMatchType.Exact:
                if (string.Equals(normalizedText, normalizedTerm, StringComparison.Ordinal))
                    yield return Regex.Match(normalizedText, Regex.Escape(normalizedTerm));
                break;

            case KeywordMatchType.Contains:
                foreach (Match m in Regex.Matches(normalizedText, Regex.Escape(normalizedTerm)))
                    yield return m;
                break;

            case KeywordMatchType.Word:
            case KeywordMatchType.Phrase:
                var pattern = $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(normalizedTerm)}(?![\p{{L}}\p{{N}}])";
                foreach (Match m in Regex.Matches(normalizedText, pattern))
                    yield return m;
                break;

            case KeywordMatchType.Regex:
                MatchCollection? regexMatches = null;
                try { regexMatches = Regex.Matches(normalizedText, normalizedTerm, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)); }
                catch (ArgumentException) { /* regex inválida: já deveria ter sido rejeitada ao salvar */ }
                catch (RegexMatchTimeoutException) { /* regex custosa demais: ignora silenciosamente */ }
                if (regexMatches is not null)
                    foreach (Match m in regexMatches)
                        yield return m;
                break;
        }
    }

    private sealed record ScannedField(string NormalizedText, KeywordHitSection Section, string? Reference);

    private static List<ScannedField> BuildScannedFields(NormalizedOpportunity opportunity)
    {
        var fields = new List<ScannedField>();

        if (!string.IsNullOrWhiteSpace(opportunity.Title))
            fields.Add(new ScannedField(KeywordNormalizer.Normalize(opportunity.Title), KeywordHitSection.Other, "Título"));

        if (!string.IsNullOrWhiteSpace(opportunity.Object))
            fields.Add(new ScannedField(KeywordNormalizer.Normalize(opportunity.Object), KeywordHitSection.Object, "Objeto"));

        if (!string.IsNullOrWhiteSpace(opportunity.Description))
            fields.Add(new ScannedField(KeywordNormalizer.Normalize(opportunity.Description), KeywordHitSection.Description, "Descrição"));

        foreach (var item in opportunity.Items)
            fields.Add(new ScannedField(KeywordNormalizer.Normalize(item.Description), KeywordHitSection.Item, $"Item {item.Number}"));

        foreach (var document in opportunity.Documents)
            fields.Add(new ScannedField(KeywordNormalizer.Normalize(document.Name), KeywordHitSection.DocumentTitle, document.Name));

        return fields;
    }
}

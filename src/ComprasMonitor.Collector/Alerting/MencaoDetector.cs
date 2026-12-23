using System.Text.RegularExpressions;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Alerting;

/// <summary>
/// Detecta menção à empresa (CNPJ, razão social ou alias) em texto livre do chat do
/// certame. Cada checagem já é de alta confiança por construção — nunca substring solta:
/// CNPJ compara dígito a dígito (sem misturar números não relacionados), nome/alias exigem
/// limite de palavra (evita "Comercial" bater dentro de "ComercialX").
/// </summary>
public static class MencaoDetector
{
    public static bool Detecta(string texto, Company company) => Trechos(texto, company).Count > 0;

    /// <summary>Onde a empresa é citada, em ordem e sem sobreposição — usado para destacar o trecho
    /// na tela com a mesma regra que dispara o alerta.</summary>
    public static IReadOnlyList<Range> Trechos(string texto, Company company)
    {
        var padroes = new List<string>();
        var digitosDocumento = new string(company.Document.Where(char.IsDigit).ToArray());
        if (digitosDocumento.Length == 14)
            // Aceita só a pontuação típica de CNPJ entre os dígitos, para não juntar números de
            // itens/telefones não relacionados.
            padroes.Add(string.Join(@"[.\-/]?", digitosDocumento.AsEnumerable()));

        foreach (var frase in company.Aliases.Prepend(company.Name))
        {
            if (!string.IsNullOrWhiteSpace(frase))
                padroes.Add($@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(frase.Trim())}(?![\p{{L}}\p{{N}}])");
        }

        var trechos = new List<Range>();
        foreach (var achado in padroes.SelectMany(p => Regex.Matches(texto, p, RegexOptions.IgnoreCase)).OrderBy(m => m.Index))
        {
            var fim = achado.Index + achado.Length;
            if (trechos.Count > 0 && achado.Index < trechos[^1].End.Value)
                trechos[^1] = trechos[^1].Start.Value..Math.Max(fim, trechos[^1].End.Value);
            else
                trechos.Add(achado.Index..fim);
        }
        return trechos;
    }
}

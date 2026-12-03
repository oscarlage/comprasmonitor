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
    public static bool Detecta(string texto, Company company)
    {
        var digitosDocumento = new string(company.Document.Where(char.IsDigit).ToArray());
        if (digitosDocumento.Length == 14)
        {
            // Remove só a pontuação típica de CNPJ do texto — nunca todos os dígitos do
            // texto inteiro, para não juntar números de itens/telefones não relacionados.
            var textoSemPontuacaoCnpj = Regex.Replace(texto, @"(?<=\d)[.\-/](?=\d)", "");
            if (textoSemPontuacaoCnpj.Contains(digitosDocumento, StringComparison.Ordinal))
                return true;
        }

        if (ContemFraseInteira(texto, company.Name))
            return true;

        foreach (var alias in company.Aliases)
        {
            if (!string.IsNullOrWhiteSpace(alias) && ContemFraseInteira(texto, alias))
                return true;
        }

        return false;
    }

    private static bool ContemFraseInteira(string texto, string frase)
    {
        var normalizada = frase.Trim();
        if (normalizada.Length == 0)
            return false;

        return Regex.IsMatch(texto, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(normalizada)}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase);
    }
}

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Web.Infrastructure;

public static class MessagePresentation
{
    public static string? EventLabel(Message message)
    {
        var text = string.Concat(message.Texto.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();
        if (text.Contains("desclassific"))
        {
            // Texto é evidência de apresentação, nunca altera a situação da proposta.
            var uncertain = Regex.IsMatch(text, @"\b(nao|nunca|pode|podera|poderao|sera|serao|caso|risco|pena)\s+(?:\w+\s+){0,3}desclassific\w*|\b(revertid\w*|anulad\w*|cancelad\w*)\b");
            var completed = Regex.IsMatch(text, @"\b(foi|foram|esta|estao|restou|restaram)\s+(?:\w+\s+){0,2}desclassificad[oa]s?\b|\bdesclassificamos\b|\bproposta\s+desclassificada\b");
            return completed && !uncertain ? "Desclassificação" : "Menção à desclassificação";
        }
        return message.Categoria == "8" ? "Convocação" : null;
    }
}

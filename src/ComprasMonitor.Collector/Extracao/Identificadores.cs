using System.Text.RegularExpressions;

namespace ComprasMonitor.Collector.Extracao;

/// <summary>
/// CNPJ numérico e alfanumérico. O alfanumérico (IN RFB 2.229/2024, emissão a partir de
/// julho/2026) mantém 14 posições: 12 letras maiúsculas/dígitos + 2 DV numéricos, calculados pelo
/// mesmo módulo 11 com o valor de cada caractere = código ASCII − 48 (dígitos continuam 0–9).
/// </summary>
public static partial class Cnpj
{
    private static readonly int[] Pesos1 = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
    private static readonly int[] Pesos2 = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];

    /// <summary>Remove pontuação e põe em maiúsculas; não valida.</summary>
    public static string Normalizar(string? valor) =>
        string.IsNullOrEmpty(valor) ? "" : NaoAlfanumerico().Replace(valor, "").ToUpperInvariant();

    public static bool Valido(string? valor)
    {
        var c = Normalizar(valor);
        if (c.Length != 14 || !char.IsAsciiDigit(c[12]) || !char.IsAsciiDigit(c[13]))
            return false;
        for (var i = 0; i < 12; i++)
            if (!char.IsAsciiDigit(c[i]) && !char.IsAsciiLetterUpper(c[i]))
                return false;
        if (c.All(ch => ch == c[0]))
            return false;
        return Digito(c, Pesos1) == c[12] - '0' && Digito(c, Pesos2) == c[13] - '0';
    }

    public static string Formatar(string cnpj) =>
        cnpj.Length == 14 ? $"{cnpj[..2]}.{cnpj[2..5]}.{cnpj[5..8]}/{cnpj[8..12]}-{cnpj[12..]}" : cnpj;

    private static int Digito(string c, int[] pesos)
    {
        var soma = 0;
        for (var i = 0; i < pesos.Length; i++)
            soma += (c[i] - '0') * pesos[i];
        var resto = soma % 11;
        return resto < 2 ? 0 : 11 - resto;
    }

    [GeneratedRegex("[^A-Za-z0-9]")]
    private static partial Regex NaoAlfanumerico();
}

public static class TelefoneBr
{
    /// <summary>DDDs em uso pela Anatel — descarta números de processo que parecem telefone.</summary>
    private static readonly HashSet<int> Ddds =
    [
        11, 12, 13, 14, 15, 16, 17, 18, 19, 21, 22, 24, 27, 28, 31, 32, 33, 34, 35, 37, 38,
        41, 42, 43, 44, 45, 46, 47, 48, 49, 51, 53, 54, 55, 61, 62, 63, 64, 65, 66, 67, 68, 69,
        71, 73, 74, 75, 77, 79, 81, 82, 83, 84, 85, 86, 87, 88, 89, 91, 92, 93, 94, 95, 96, 97, 98, 99
    ];

    public static bool DddValido(int ddd) => Ddds.Contains(ddd);

    /// <summary>Formato E.164 sem o "+": 55 + DDD + número (8 dígitos fixo, 9 celular iniciado em 9).</summary>
    public static string? Normalizar(int ddd, string numero)
    {
        if (!DddValido(ddd))
            return null;
        var digitos = new string(numero.Where(char.IsAsciiDigit).ToArray());
        var valido = digitos.Length == 8 && digitos[0] is >= '2' and <= '5'
            || digitos.Length == 9 && digitos[0] == '9';
        return valido ? $"55{ddd}{digitos}" : null;
    }

    public static string Formatar(string normalizado) =>
        normalizado.Length switch
        {
            12 => $"({normalizado[2..4]}) {normalizado[4..8]}-{normalizado[8..]}",
            13 => $"({normalizado[2..4]}) {normalizado[4..9]}-{normalizado[9..]}",
            _ => normalizado
        };
}

public static partial class EmailInstitucional
{
    /// <summary>Domínios de topo reservados a órgãos públicos no Registro.br.</summary>
    private static readonly string[] SufixosPublicos = [".gov.br", ".leg.br", ".jus.br", ".mp.br", ".mil.br", ".def.br", ".tc.br"];

    /// <summary>Sistema S usa .org.br/.com.br — identificado pela sigla no domínio.</summary>
    [GeneratedRegex(@"(^|[.\-])(sesi|senai|sesc|senac|sebrae|senar|sest|senat|sescoop|iel|fie[a-z]{0,3}|firjan|sistemafie[a-z]*)([.\-]|$)")]
    private static partial Regex DominioSistemaS();

    /// <summary>Plataformas de pregão e provedores — contato delas é de terceiro, nunca do órgão.</summary>
    private static readonly string[] Plataformas =
    [
        "bnc.org.br", "bll.org.br", "bllcompras.com", "licitanet.com.br", "portaldecompraspublicas.com.br",
        "licitacoes-e.com.br", "comprasbr.com.br", "bbmnet.com.br", "licitardigital.com.br", "compras.gov.br",
        "serpro.gov.br", "pncp.gov.br", "elicitacao.com.br", "ammlicita.org.br", "procergs.com.br"
    ];

    public static string Normalizar(string email) => email.Trim().TrimEnd('.', ',', ';', ')').ToLowerInvariant();

    public static string Dominio(string email) => email[(email.IndexOf('@') + 1)..];

    public static bool Publico(string dominio) => SufixosPublicos.Any(dominio.EndsWith);

    public static bool SistemaS(string dominio) => DominioSistemaS().IsMatch(dominio);

    public static bool Plataforma(string dominio) =>
        Plataformas.Any(p => dominio == p || dominio.EndsWith("." + p));
}

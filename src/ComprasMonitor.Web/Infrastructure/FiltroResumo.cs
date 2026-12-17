using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Filtro de um <see cref="ResumoDestinatario"/> sobre as oportunidades do resumo por e-mail.
/// E entre os tipos (UF, órgão, palavra-chave), OU dentro de cada um; tipo vazio não filtra.
/// Aplicado em memória sobre a lista já carregada uma vez por empresa — os destinatários são
/// poucos e a lista é a mesma para todos.
/// </summary>
public sealed class FiltroResumo
{
    /// <summary>Palavra-chave escolhida, resolvida para o que pode aparecer nos rastros
    /// (<see cref="OpportunityKeywordHit"/>): o id e as formas normalizadas da palavra e dos
    /// sinônimos. O texto cobre o rastro gravado antes de a palavra ser recriada (id novo) ou
    /// vindo de outra palavra com o mesmo texto.</summary>
    public sealed record Palavra(Guid Id, string Texto, IReadOnlyCollection<string> Normalizadas);

    /// <summary>Rastro de palavra-chave de uma oportunidade, só o que o filtro usa.</summary>
    public sealed record Hit(Guid OpportunityId, Guid? ConnectorKeywordId, string NormalizedKeyword);

    private readonly HashSet<string> _ufs;
    private readonly List<TermoOrgao> _orgaos;
    private readonly HashSet<Guid> _palavraIds;
    private readonly HashSet<string> _palavrasNormalizadas;

    public FiltroResumo(IEnumerable<string> ufs, IEnumerable<string> orgaos, IEnumerable<Palavra> palavras)
    {
        _ufs = ufs.Select(u => u.Trim().ToUpperInvariant()).Where(u => u.Length > 0).ToHashSet();
        _orgaos = orgaos.Select(TermoOrgao.Parse).OfType<TermoOrgao>().ToList();
        var lista = palavras.ToList();
        Palavras = lista;
        _palavraIds = lista.Select(p => p.Id).ToHashSet();
        _palavrasNormalizadas = lista.SelectMany(p => p.Normalizadas).Where(n => n.Length > 0).ToHashSet();
    }

    public IReadOnlyList<Palavra> Palavras { get; }
    public bool FiltraPalavras => _palavraIds.Count > 0;
    public bool Vazio => _ufs.Count == 0 && _orgaos.Count == 0 && !FiltraPalavras;

    public bool Atende(Opportunity o, IReadOnlyCollection<Hit> hits)
    {
        if (_ufs.Count > 0 && (o.Uf is null || !_ufs.Contains(o.Uf.Trim().ToUpperInvariant())))
            return false;
        if (_orgaos.Count > 0 && !_orgaos.Any(t => t.Atende(o)))
            return false;
        if (FiltraPalavras && !hits.Any(h =>
                (h.ConnectorKeywordId is { } id && _palavraIds.Contains(id)) || _palavrasNormalizadas.Contains(h.NormalizedKeyword)))
            return false;
        return true;
    }

    /// <summary>Resumo legível do filtro para o cabeçalho do e-mail e a tela. Nulo = recebe tudo.</summary>
    public string? Descricao()
    {
        if (Vazio)
            return null;
        var partes = new List<string>();
        if (_ufs.Count > 0)
            partes.Add($"UF: {string.Join(", ", _ufs.Order())}");
        if (_orgaos.Count > 0)
            partes.Add($"órgãos: {string.Join("; ", _orgaos.Select(t => t.Rotulo))}");
        if (FiltraPalavras)
            partes.Add($"palavras-chave: {string.Join(", ", Palavras.Select(p => p.Texto))}");
        return string.Join(" · ", partes);
    }

    /// <summary>
    /// Um termo de órgão. Formatos aceitos:
    /// <list type="bullet">
    /// <item>CNPJ (com ou sem pontuação): bate pelo número de controle do PNCP
    /// (<c>{cnpj}-1-{seq}/{ano}</c>), o único portal em que a oportunidade traz o CNPJ do órgão;</item>
    /// <item>"CNPJ — Nome" (gravado pela pesquisa de órgãos): o CNPJ como acima ou o nome como
    /// abaixo — assim o mesmo órgão é achado no PNCP e nos portais que só informam o nome;</item>
    /// <item>parte do nome: contido no órgão ou na unidade compradora, sem acento nem caixa.</item>
    /// </list>
    /// </summary>
    public sealed record TermoOrgao(string? Cnpj, string? Nome, string Rotulo)
    {
        public const string Separador = " — ";

        public static TermoOrgao? Parse(string? termo)
        {
            var texto = termo?.Trim();
            if (string.IsNullOrEmpty(texto))
                return null;

            var sep = texto.IndexOf(Separador, StringComparison.Ordinal);
            var cabeca = sep >= 0 ? texto[..sep] : texto;
            var resto = sep >= 0 ? texto[(sep + Separador.Length)..] : null;

            var digitos = new string(cabeca.Where(char.IsAsciiDigit).ToArray());
            var soCnpj = digitos.Length == 14 && cabeca.All(c => char.IsAsciiDigit(c) || c is '.' or '/' or '-' or ' ');
            if (!soCnpj)
                return new TermoOrgao(null, Normalizar(texto), texto);

            var nome = Normalizar(resto);
            return new TermoOrgao(digitos, nome.Length > 0 ? nome : null, texto);
        }

        public bool Atende(Opportunity o)
        {
            if (Cnpj is not null && o.ExternalId.StartsWith(Cnpj + "-", StringComparison.Ordinal))
                return true;
            return Nome is not null && (Normalizar(o.BuyerEntity).Contains(Nome, StringComparison.Ordinal)
                || Normalizar(o.BuyerUnit).Contains(Nome, StringComparison.Ordinal));
        }

        private static string Normalizar(string? s) =>
            string.Join(' ', KeywordNormalizer.Normalize(s).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

using System.Text.RegularExpressions;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Extracao;

/// <summary>Texto de uma página. O NUL (U+0000) é trocado por espaço: alguns PDFs o trazem no texto e
/// o PostgreSQL recusa o caractere em colunas de texto, o que derrubava a gravação da extração inteira.</summary>
public sealed record PaginaTexto(int? Pagina, string Texto)
{
    public string Texto { get; } = Texto.Replace('\0', ' ');
}

public sealed record TextoDocumento(string Nome, string Url, IReadOnlyList<PaginaTexto> Paginas);

/// <summary>O que o Compras Monitor já sabe da oportunidade — usado para conferir, nunca sobrescrito.</summary>
public sealed record ContextoOportunidade(
    string? OrgaoCnpj, string? OrgaoNome, OpportunitySphere? Esfera, string? ConnectorId, string? NumeroProcesso);

public sealed class ResultadoExtracao
{
    public List<DadoExtraido> Dados { get; } = [];
    public string? OrgaoCnpj { get; set; }
    public NaturezaJuridica Natureza { get; set; }
    public EsferaAdministrativa Esfera { get; set; }
    public RegimeJuridico RegimeDeclarado { get; set; }
    public RegimeJuridico RegimeEsperado { get; set; }
    public SituacaoRegime SituacaoRegime { get; set; }
    public string? Regulamento { get; set; }

    public IEnumerable<DadoExtraido> DoOrgao(TipoDado tipo) =>
        Dados.Where(d => d.Tipo == tipo && d.Vinculo == VinculoDado.Orgao && d.Validacao != ValidacaoDado.Invalido);
}

/// <summary>
/// Extração determinística (regex + contexto) de dados institucionais e de contato do texto dos
/// documentos. Calibrada contra editais reais (fixtures em tests/.../Fixtures/Extracao): o ponto
/// delicado é separar o contato do órgão do contato de terceiros que todo edital traz — a
/// plataforma de pregão (BNC, BLL, Licitanet...), o fabricante, o modelo de proposta da
/// licitante. Regras de vínculo, da mais forte para a mais fraca: domínio de plataforma →
/// terceiro; domínio público (.gov.br, .leg.br...) → órgão; CNPJ igual ao do órgão → órgão;
/// palavras de contexto na vizinhança. Sem evidência, fica <see cref="VinculoDado.Indeterminado"/>
/// e não é enviado ao LicitaCore.
/// </summary>
public static partial class ExtratorDados
{
    private const int TamanhoPreambulo = 4000;
    private const string Metodo = "regex-contexto-v1";

    public static ResultadoExtracao Extrair(ContextoOportunidade ctx, IReadOnlyList<TextoDocumento> documentos, DateTimeOffset agora)
    {
        var resultado = new ResultadoExtracao();
        var principal = documentos.FirstOrDefault(d => KeywordNormalizer.Normalize(d.Nome).Contains("edital")) ?? documentos.FirstOrDefault();
        var preambulo = principal is null ? "" : string.Join("\n", principal.Paginas.Select(p => p.Texto));
        if (preambulo.Length > TamanhoPreambulo) preambulo = preambulo[..TamanhoPreambulo];

        resultado.Natureza = ClassificadorOrgao.Natureza(ctx.OrgaoNome, preambulo, ctx.ConnectorId);
        resultado.Esfera = ClassificadorOrgao.Esfera(ctx.Esfera, resultado.Natureza);
        var nomeOrgao = KeywordNormalizer.Normalize(ctx.OrgaoNome).Replace(" ", "");

        var fundamentacoes = new List<(ClassificadorOrgao.Fundamentacao F, TextoDocumento Doc, PaginaTexto Pag)>();
        var brutos = new List<DadoExtraido>();
        var posicoes = new Dictionary<DadoExtraido, int>();

        foreach (var doc in documentos)
        {
            var deslocamento = 0;
            foreach (var pag in doc.Paginas)
            {
                var texto = pag.Texto;
                var preambuloRestante = doc == principal ? Math.Max(0, TamanhoPreambulo - deslocamento) : 0;
                DadoExtraido Novo(TipoDado tipo, string original, string normalizado, int inicio, int fim) => new()
                {
                    Id = Guid.NewGuid(),
                    Tipo = tipo,
                    ValorOriginal = Limitar(original.Trim(), 500),
                    ValorNormalizado = Limitar(normalizado, 500),
                    Metodo = Metodo,
                    DocumentoNome = Limitar(doc.Nome, 300),
                    DocumentoUrl = Limitar(doc.Url, 1000),
                    Pagina = pag.Pagina,
                    Trecho = Trecho(texto, inicio, fim),
                    ColetadoEm = agora
                };

                foreach (Match m in Sites().Matches(texto))
                {
                    var host = m.Groups["host"].Value.ToLowerInvariant();
                    if (EmailInstitucional.Plataforma(host)) continue;
                    if (!EmailInstitucional.Publico(host) && !(EmailInstitucional.SistemaS(host) && resultado.Natureza == NaturezaJuridica.ServicoSocialAutonomo))
                        continue;
                    // Vínculo decidido no fim (ResolverDominios): edital cita muito site de outro
                    // órgão (CGU, TCU, Receita) para certidões.
                    var d = Novo(TipoDado.Site, m.Value, host.StartsWith("www.") ? host[4..] : host, m.Index, m.Index + m.Length);
                    d.Validacao = ValidacaoDado.Valido;
                    brutos.Add(d);
                }

                var emails = new List<DadoExtraido>();
                foreach (Match m in Emails().Matches(texto))
                {
                    var email = EmailInstitucional.Normalizar(m.Value);
                    var d = Novo(TipoDado.Email, m.Value, email, m.Index, m.Index + m.Length);
                    (d.Vinculo, d.Confianca) = VinculoEmail(email, Antes(texto, m.Index, 150), Depois(texto, m.Index + m.Length, 80), resultado.Natureza, nomeOrgao);
                    d.Validacao = ValidacaoDado.Valido;
                    emails.Add(d);
                    brutos.Add(d);
                    posicoes[d] = m.Index;
                }

                foreach (Match m in Telefones().Matches(texto))
                {
                    if (!PalavraTelefone().IsMatch(Antes(texto, m.Index, 40))) continue;
                    var normalizado = TelefoneBr.Normalizar(int.Parse(m.Groups["ddd"].Value), m.Groups["num"].Value);
                    if (normalizado is null) continue;
                    var d = Novo(TipoDado.Telefone, m.Value, normalizado, m.Index, m.Index + m.Length);
                    (d.Vinculo, d.Confianca) = VinculoTelefone(texto, m.Index, m.Index + m.Length, emails, posicoes);
                    d.Validacao = ValidacaoDado.Valido;
                    brutos.Add(d);
                }

                foreach (Match m in Cnpjs().Matches(texto))
                {
                    var cnpj = Cnpj.Normalizar(m.Value);
                    var antes = Antes(texto, m.Index, 100);
                    // 14 dígitos sem pontuação só contam com "CNPJ" logo antes (evita números de controle).
                    if (!m.Value.Contains('/') && !antes.Contains("cnpj")) continue;
                    var d = Novo(TipoDado.Cnpj, m.Value, cnpj, m.Index, m.Index + m.Length);
                    d.Validacao = Cnpj.Valido(cnpj) ? ValidacaoDado.Valido : ValidacaoDado.Invalido;
                    if (d.Validacao == ValidacaoDado.Invalido) { d.Vinculo = VinculoDado.Indeterminado; d.Confianca = 0; }
                    else if (cnpj == ctx.OrgaoCnpj) { d.Vinculo = VinculoDado.Orgao; d.Confianca = 100; }
                    else if (MarcadorTerceiro().IsMatch(antes)) { d.Vinculo = VinculoDado.Terceiro; d.Confianca = 60; }
                    else if (m.Index < preambuloRestante && MarcadorEntidadePublica().IsMatch(antes)) { d.Vinculo = VinculoDado.Orgao; d.Confianca = 70; }
                    else { d.Vinculo = VinculoDado.Indeterminado; d.Confianca = 30; }
                    brutos.Add(d);
                }

                foreach (Match m in PapelNome().Matches(texto))
                {
                    var nome = NomeLimpo(m.Groups["nome"].Value);
                    if (nome is null) continue;
                    var d = Novo(TipoDado.Responsavel, m.Value, nome, m.Index, m.Index + m.Length);
                    d.Papel = Papel(m.Groups["papel"].Value);
                    d.Vinculo = VinculoDado.Orgao; d.Confianca = 75; d.Validacao = ValidacaoDado.NaoVerificado;
                    brutos.Add(d);
                }

                brutos.AddRange(Assinaturas(texto, Novo));

                foreach (Match m in Sedes().Matches(texto))
                {
                    if (m.Index >= preambuloRestante) break;
                    if (MarcadorTerceiro().IsMatch(Antes(texto, m.Index, 100))) continue;
                    var endereco = CortarEndereco(m.Groups["end"].Value);
                    if (endereco is null) continue;
                    // Lookahead: a captura não consome o texto, então uma âncora descartada ("com sede
                    // na Avenida juntamente…") não engole a seguinte ("situado na …").
                    var d = Novo(TipoDado.Endereco, m.Value + endereco, endereco, m.Index, m.Index + m.Length + endereco.Length);
                    d.Vinculo = VinculoDado.Orgao;
                    d.Confianca = m.Groups["ancora"].Value.Contains("sede", StringComparison.OrdinalIgnoreCase) ? 80 : 70;
                    d.Validacao = ValidacaoDado.NaoVerificado;
                    brutos.Add(d);
                }

                foreach (Match m in Unidades().Matches(texto))
                {
                    var nome = Regex.Replace(m.Value, @"\s+", " ").Trim();
                    var normalizado = KeywordNormalizer.Normalize(nome);
                    if (UnidadeExterna().IsMatch(normalizado) || UnidadeRepetida().IsMatch(normalizado)) continue;
                    var d = Novo(TipoDado.Unidade, nome, normalizado, m.Index, m.Index + m.Length);
                    // No preâmbulo é a unidade promotora/demandante; no corpo pode ser qualquer menção.
                    d.Vinculo = VinculoDado.Orgao; d.Confianca = m.Index < preambuloRestante ? 60 : 40; d.Validacao = ValidacaoDado.NaoVerificado;
                    brutos.Add(d);
                }

                foreach (var f in ClassificadorOrgao.Fundamentacoes(texto, preambuloRestante))
                    fundamentacoes.Add((f, doc, pag));

                if (deslocamento < TamanhoPreambulo)
                {
                    NumeroIdentificador(texto, NumeroEdital(), TipoDado.NumeroEdital, null, brutos, Novo);
                    NumeroIdentificador(texto, NumeroProcesso(), TipoDado.NumeroProcesso, ctx.NumeroProcesso, brutos, Novo);
                }
                deslocamento += texto.Length;
            }
        }

        ResolverDominios(brutos, nomeOrgao);

        // Um registro por valor (o de maior confiança) — as demais ocorrências são o mesmo dado.
        resultado.Dados.AddRange(brutos
            .GroupBy(d => (d.Tipo, d.ValorNormalizado))
            .Select(g => g.OrderByDescending(d => d.Confianca).First())
            .Take(500));

        resultado.OrgaoCnpj = ctx.OrgaoCnpj is not null && Cnpj.Valido(ctx.OrgaoCnpj)
            ? ctx.OrgaoCnpj
            : resultado.DoOrgao(TipoDado.Cnpj).Where(d => d.Confianca >= 70).OrderByDescending(d => d.Confianca).FirstOrDefault()?.ValorNormalizado;

        var (declarado, principalFund) = ClassificadorOrgao.Declarado(fundamentacoes.Select(x => x.F).ToList());
        resultado.RegimeDeclarado = declarado;
        resultado.RegimeEsperado = ClassificadorOrgao.RegimeEsperado(resultado.Natureza);
        resultado.SituacaoRegime = ClassificadorOrgao.Situacao(declarado, resultado.RegimeEsperado);
        if (principalFund is not null)
        {
            var origem = fundamentacoes.First(x => x.F == principalFund);
            resultado.Regulamento = principalFund.Regulamento;
            resultado.Dados.Add(new DadoExtraido
            {
                Id = Guid.NewGuid(),
                Tipo = TipoDado.Fundamentacao,
                ValorOriginal = Limitar(origem.Pag.Texto[principalFund.Inicio..principalFund.Fim], 500),
                ValorNormalizado = declarado.ToString(),
                Vinculo = VinculoDado.Orgao,
                Confianca = (int)Math.Min(95, principalFund.Peso * 20),
                Validacao = ValidacaoDado.NaoVerificado,
                Metodo = Metodo,
                DocumentoNome = Limitar(origem.Doc.Nome, 300),
                DocumentoUrl = Limitar(origem.Doc.Url, 1000),
                Pagina = origem.Pag.Pagina,
                Trecho = Trecho(origem.Pag.Texto, principalFund.Inicio, principalFund.Fim),
                ColetadoEm = agora
            });
        }
        return resultado;
    }

    private static (VinculoDado, int) VinculoEmail(string email, string antes, string depois, NaturezaJuridica natureza, string nomeOrgao)
    {
        var dominio = EmailInstitucional.Dominio(email);
        if (EmailInstitucional.Plataforma(dominio)) return (VinculoDado.Terceiro, 90);
        if (EmailInstitucional.Publico(dominio)) return (VinculoDado.Orgao, 90);
        if (EmailInstitucional.SistemaS(dominio))
            return natureza == NaturezaJuridica.ServicoSocialAutonomo ? (VinculoDado.Orgao, 85) : (VinculoDado.Indeterminado, 40);
        if (MarcadorTerceiro().IsMatch(antes) || PlataformaCitada().IsMatch(depois)) return (VinculoDado.Terceiro, 65);

        var rotulo = dominio.Split('.')[0];
        if (rotulo.Length >= 4 && nomeOrgao.Contains(rotulo)) return (VinculoDado.Orgao, 75);
        if (MarcadorOrgao().IsMatch(antes))
            return ProvedorGratuito().IsMatch(dominio) ? (VinculoDado.Orgao, 50) : (VinculoDado.Orgao, 55);
        return (VinculoDado.Indeterminado, 30);
    }

    /// <summary>
    /// E-mail .gov.br de outro órgão (ouvidoria da CGU, certidão do TCU) não é do contratante: fica
    /// como do órgão o domínio público que casa com o nome do órgão ou o mais frequente no edital.
    /// Sites só ficam se forem desse(s) domínio(s) ou casarem com o nome.
    /// </summary>
    private static void ResolverDominios(List<DadoExtraido> brutos, string nomeOrgao)
    {
        static string Dominio(DadoExtraido d) => EmailInstitucional.Dominio(d.ValorNormalizado);
        bool CasaNome(string host)
        {
            var rotulo = host.Split('.')[0];
            return rotulo.Length >= 4 && nomeOrgao.Contains(rotulo);
        }

        var publicos = brutos.Where(d => d.Tipo == TipoDado.Email && d.Vinculo == VinculoDado.Orgao && EmailInstitucional.Publico(Dominio(d))).ToList();
        var dominante = publicos.GroupBy(Dominio).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        foreach (var d in publicos)
        {
            var dom = Dominio(d);
            if (dom != dominante && !CasaNome(dom)) { d.Vinculo = VinculoDado.Indeterminado; d.Confianca = 40; }
        }

        var dominiosOrgao = brutos.Where(d => d.Tipo == TipoDado.Email && d.Vinculo == VinculoDado.Orgao).Select(Dominio).ToHashSet();
        brutos.RemoveAll(d =>
        {
            if (d.Tipo != TipoDado.Site) return false;
            var host = d.ValorNormalizado;
            if (dominiosOrgao.Any(e => e == host || host.EndsWith("." + e))) { d.Vinculo = VinculoDado.Orgao; d.Confianca = 85; return false; }
            if (CasaNome(host)) { d.Vinculo = VinculoDado.Orgao; d.Confianca = 70; return false; }
            return true;
        });
    }

    private static (VinculoDado, int) VinculoTelefone(string texto, int inicio, int fim, List<DadoExtraido> emails, Dictionary<DadoExtraido, int> posicoes)
    {
        // O e-mail mais próximo costuma estar na mesma frase de contato ("e-mail X, telefone Y").
        var proximo = emails
            .Select(e => (E: e, Dist: posicoes.TryGetValue(e, out var p) ? Math.Min(Math.Abs(p - inicio), Math.Abs(p - fim)) : int.MaxValue))
            .Where(x => x.Dist <= 100).OrderBy(x => x.Dist).FirstOrDefault();
        var antes = Antes(texto, inicio, 120);
        var depois = Depois(texto, fim, 80);
        if (PlataformaCitada().IsMatch(Antes(texto, inicio, 60)) || PlataformaCitada().IsMatch(depois))
            return proximo.E is { Vinculo: VinculoDado.Orgao } && proximo.Dist <= 40 ? (VinculoDado.Orgao, 70) : (VinculoDado.Terceiro, 70);
        if (proximo.E is not null && proximo.E.Vinculo != VinculoDado.Indeterminado)
            return (proximo.E.Vinculo, Math.Max(30, proximo.E.Confianca - 10));
        if (MarcadorTerceiro().IsMatch(antes)) return (VinculoDado.Terceiro, 60);
        if (MarcadorOrgao().IsMatch(antes)) return (VinculoDado.Orgao, 60);
        return (VinculoDado.Indeterminado, 30);
    }

    /// <summary>Bloco de assinatura: linha com nome seguida de linha com cargo; a linha de baixo diz
    /// se assina pela contratante (órgão) ou pela contratada (terceiro).</summary>
    private static IEnumerable<DadoExtraido> Assinaturas(string texto, Func<TipoDado, string, string, int, int, DadoExtraido> novo)
    {
        var linhas = texto.Split('\n');
        var pos = 0;
        var posicoes = new int[linhas.Length];
        for (var i = 0; i < linhas.Length; i++) { posicoes[i] = pos; pos += linhas[i].Length + 1; }

        for (var i = 0; i + 1 < linhas.Length; i++)
        {
            var linhaNome = linhas[i].Trim();
            var linhaCargo = linhas[i + 1].Trim();
            if (linhaNome.Length is < 5 or > 60 || linhaCargo.Length is < 4 or > 70) continue;
            var cargo = KeywordNormalizer.Normalize(linhaCargo);
            if (!CargoAssinatura().IsMatch(cargo)) continue;
            if (!NomeLinha().IsMatch(linhaNome)) continue;
            var nome = NomeLimpo(linhaNome);
            if (nome is null) continue;

            var abaixo = KeywordNormalizer.Normalize(string.Join(" ", linhas.Skip(i + 2).Take(3)));
            var terceiro = AbaixoTerceiro().IsMatch(abaixo) || AbaixoTerceiro().IsMatch(cargo);
            var d = novo(TipoDado.Responsavel, linhaNome + " / " + linhaCargo, nome, posicoes[i], posicoes[i + 1] + linhas[i + 1].Length);
            d.Papel = Limitar(Capitalizar(linhaCargo), 120);
            d.Vinculo = terceiro ? VinculoDado.Terceiro : VinculoDado.Orgao;
            d.Confianca = terceiro ? 60 : 70;
            d.Validacao = ValidacaoDado.NaoVerificado;
            yield return d;
        }
    }

    /// <summary>
    /// Endereço da sede só no preâmbulo ("com sede na", "situado na", "sediada à"): no corpo o
    /// edital fala da sede do licitante e de locais de entrega. O texto é mantido como escrito
    /// (editais reais trazem erros como "AnevidaBrasil"); corta no verbo seguinte ("torna
    /// público", "através") e exige um número — "com sede na Avenida juntamente com…" é descartado.
    /// </summary>
    internal static string? CortarEndereco(string bruto)
    {
        var fim = FimEndereco().Match(bruto);
        var texto = Regex.Replace(fim.Success ? bruto[..fim.Index] : bruto, @"\s+", " ").Trim().TrimEnd(',', '.', ';', '-', ' ');
        if (texto.Length < 10 || !texto.Any(char.IsAsciiDigit)) return null;
        return Limitar(texto, 250);
    }

    private static void NumeroIdentificador(string texto, Regex regex, TipoDado tipo, string? conhecido, List<DadoExtraido> destino,
        Func<TipoDado, string, string, int, int, DadoExtraido> novo)
    {
        if (destino.Any(d => d.Tipo == tipo)) return;
        var m = regex.Match(texto);
        if (!m.Success) return;
        var numero = m.Groups["num"].Value.Trim().TrimEnd('.', ',');
        var d = novo(tipo, m.Value, numero, m.Index, m.Index + m.Length);
        d.Vinculo = VinculoDado.Orgao;
        d.Confianca = 70;
        // Conferência com o que o portal informou: confirma, mas nunca sobrescreve a oportunidade.
        d.Validacao = conhecido is not null && Digitos(conhecido) == Digitos(numero) ? ValidacaoDado.Valido : ValidacaoDado.NaoVerificado;
        destino.Add(d);
    }

    private static string Digitos(string s) => new(s.Where(char.IsAsciiDigit).ToArray());

    private static string? NomeLimpo(string bruto)
    {
        var nome = Regex.Replace(bruto, @"\s+", " ").Trim().TrimEnd('.', ',', ';', '-');
        var normalizado = KeywordNormalizer.Normalize(nome);
        if (NomeProibido().IsMatch(normalizado)) return null;
        var palavras = nome.Split(' ');
        if (palavras.Length is < 2 or > 7 || palavras.Count(p => p.Length >= 2) < 2) return null;
        return Capitalizar(nome);
    }

    private static string Papel(string bruto)
    {
        var p = Regex.Replace(bruto, @"\s+", " ").Trim();
        return Limitar(char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant(), 120);
    }

    private static string Capitalizar(string s) =>
        string.Join(' ', s.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p is "de" or "da" or "do" or "das" or "dos" or "e" ? p : char.ToUpperInvariant(p[0]) + p[1..]));

    private static string Antes(string texto, int indice, int tamanho) =>
        KeywordNormalizer.Normalize(texto[Math.Max(0, indice - tamanho)..indice]);

    private static string Depois(string texto, int indice, int tamanho) =>
        KeywordNormalizer.Normalize(texto[indice..Math.Min(texto.Length, indice + tamanho)]);

    /// <summary>Trecho de contexto limitado ao necessário (≈ 1 linha antes e depois).</summary>
    private static string Trecho(string texto, int inicio, int fim)
    {
        var a = Math.Max(0, inicio - 120);
        var b = Math.Min(texto.Length, fim + 120);
        return Limitar(Regex.Replace(texto[a..b], @"\s+", " ").Trim(), 400);
    }

    private static string Limitar(string s, int max) => s.Length <= max ? s : s[..max];

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,}")]
    private static partial Regex Emails();

    [GeneratedRegex(@"(?<![\d/.,])(?:\+?55\s*)?\(?(?<ddd>[1-9]{2})\)?[\s.\-]*(?<num>(?:9\s?)?\d{4}[\s.\-]?\d{4})(?![\d/])")]
    private static partial Regex Telefones();

    [GeneratedRegex(@"(tel|fone|whatsapp|contato|ramal|fax|celular)")]
    private static partial Regex PalavraTelefone();

    [GeneratedRegex(@"(?<![\dA-Z])(?:[0-9A-Z]{2}\.[0-9A-Z]{3}\.[0-9A-Z]{3}/[0-9A-Z]{4}-\d{2}|\d{2}\.?\d{3}\.?\d{3}/?\d{4}-?\d{2})(?![\d])")]
    private static partial Regex Cnpjs();

    [GeneratedRegex(@"(?<![@\w.\-])(?:https?://)?(?<host>(?:www\.)?[A-Za-z0-9][A-Za-z0-9\-]*(?:\.[A-Za-z0-9\-]+)*\.(?:gov|leg|jus|mp|mil|org|com)\.br)\b(?!@)", RegexOptions.IgnoreCase)]
    private static partial Regex Sites();

    private const string Nome = @"\p{Lu}[\p{L}'´]+(?:[ \t]+(?:(?:d[aeo]s?|e|D[AEO]S?|E)[ \t]+)?\p{Lu}[\p{L}'´]+){1,5}";

    [GeneratedRegex(@"(?<papel>(?i:pregoeir[oa](?:\s+oficial)?|agente\s+de\s+contrata[çc][ãa]o|presidente\s+da\s+comiss[ãa]o(?:\s+[\p{Ll}]+){0,3}|fiscal\s+d[oe]\s+contrato|gestor[a]?\s+d[oe]\s+contrato|respons[áa]vel\s+t[ée]cnico|membro\s+da\s+comiss[ãa]o|equipe\s+de\s+apoio|ordenador[a]?\s+de\s+despesas?))\s*(?:\(a\))?\s*[:\-–]\s*(?<nome>" + Nome + ")")]
    private static partial Regex PapelNome();

    [GeneratedRegex(@"^(vice[\- ]?)?(prefeit|pregoeir|secretari|diretor|presidente|agente de contratac|fiscal|gestor|coordenador|gerente|superintendente|chefe|ordenador|responsavel tecnico|membro|assessor|procurador|reitor|comandante|governador|subsecretari)")]
    private static partial Regex CargoAssinatura();

    [GeneratedRegex(@"^\p{Lu}[\p{L}'´]+(?:[ \t]+\p{L}[\p{L}'´]*){1,6}$")]
    private static partial Regex NomeLinha();

    [GeneratedRegex(@"\b(nome|representante|razao social|assinatura|licitante|empresa|contratante|contratada|testemunha|cpf|cnpj|anexo|modelo|declaracao|edital|pregao|processo|item|lote|municipio|prefeitura|secretaria|departamento|estado|governo|conforme|objeto|valor|termo|referencia|estudo|minuta|contrato|aviso)\b")]
    private static partial Regex NomeProibido();

    [GeneratedRegex(@"\b(contratada|fornecedor|compromitente|detentora|licitante|empresa vencedora|proponente)\b")]
    private static partial Regex AbaixoTerceiro();

    [GeneratedRegex(@"(contratad[ao]|fornecedor|fabricante|empresa vencedora|proponente|detentora|licitante vencedor|escritorio de contabilidade|razao social da|dados da empresa|representante legal da)")]
    private static partial Regex MarcadorTerceiro();

    [GeneratedRegex(@"(pregoeir|agente de contratac|comissao|setor de (licitac|compras|contratos)|departamento de (licitac|compras)|divisao de (licitac|compras)|esclareciment|impugnac|prefeitura|secretaria|camara municipal|fiscal do contrato|gestor do contrato|orgao|entidade promotora|contratante)")]
    private static partial Regex MarcadorOrgao();

    [GeneratedRegex(@"(municipio|prefeitura|fundo|secretaria|camara|governo|estado|ministerio|autarquia|fundacao|servico social|servico nacional|sesi|senai|sesc|senac|sebrae|banco|companhia|universidade|instituto|tribunal|consorcio|empresa (publica|brasileira)|inscrit)")]
    private static partial Regex MarcadorEntidadePublica();

    [GeneratedRegex(@"(bolsa nacional de compras|\bbnc\b|\bbll\b|licitanet|portal de compras publicas|compras\.gov|comprasnet|licitacoes-e|bbmnet|licitar digital|suporte (tecnico )?(da|do) (plataforma|sistema))")]
    private static partial Regex PlataformaCitada();

    [GeneratedRegex(@"^(gmail|hotmail|yahoo|outlook|bol|uol|terra|live|icloud|ig|msn)\.")]
    private static partial Regex ProvedorGratuito();

    [GeneratedRegex(@"(?<![\p{L}])(?:(?i:secretaria|departamento|diretoria|coordenadoria|coordena[çc][ãa]o|divis[ãa]o|ger[êe]ncia|superintend[êe]ncia|assessoria|fundo)|SECRETARIA|DEPARTAMENTO|DIRETORIA|COORDENADORIA|DIVIS[ÃA]O|GER[ÊE]NCIA|FUNDO)(?:[ \t]+(?:Municipal|Estadual|Regional|Geral|Nacional|MUNICIPAL|ESTADUAL|REGIONAL|GERAL|NACIONAL))?[ \t]+(?:de|da|do|das|dos|DE|DA|DO|DAS|DOS)[ \t]+\p{Lu}[\p{L}]+(?:[ \t]+(?:(?:e|de|da|do|das|dos|E|DE|DA|DO|DAS|DOS)[ \t]+)?\p{Lu}[\p{L}]+){0,4}")]
    private static partial Regex Unidades();

    [GeneratedRegex(@"receita federal|fundo de garantia|previdencia|justica do trabalho|tesouro nacional|fazenda (nacional|estadual|municipal|publica)|secretaria de politicas\b|seguridade social|divida ativa|^setor de (atividade|economia)")]
    private static partial Regex UnidadeExterna();

    [GeneratedRegex(@"^(\p{L}+)\b.*\b\1\b")]
    private static partial Regex UnidadeRepetida();

    [GeneratedRegex(@"(?<ancora>(?i:com\s+sede|sediad[oa]|situad[oa]|localizad[oa]|estabelecid[oa]))\s+(?i:na|no|à|em)\s+(?=(?<end>[^\n;]{8,260}))")]
    private static partial Regex Sedes();

    [GeneratedRegex(@"\s(?i:torna|atrav[ée]s|neste\s+ato|inscrit[oa]|representad[oa]|doravante|por\s+interm[ée]dio|por\s+meio|juntamente|realizar[áa]|nos\s+termos|pessoa\s+jur[íi]dica|com\s+sede|CNPJ)\b|\.\s+\p{Lu}")]
    private static partial Regex FimEndereco();

    [GeneratedRegex(@"(?i:preg[ãa]o(?:\s+eletr[ôo]nico)?|edital|concorr[êe]ncia(?:\s+eletr[ôo]nica)?|dispensa(?:\s+eletr[ôo]nica)?|tomada\s+de\s+pre[çc]os)\s*(?i:n[º°o.]*)\s*(?<num>\d{1,6}\s*/\s*\d{4})")]
    private static partial Regex NumeroEdital();

    [GeneratedRegex(@"(?i:processo(?:\s+licitat[óo]rio|\s+administrativo)?)\s*(?i:n[º°o.]*)\s*(?<num>\d[\d./\-]{2,30}\d)")]
    private static partial Regex NumeroProcesso();
}

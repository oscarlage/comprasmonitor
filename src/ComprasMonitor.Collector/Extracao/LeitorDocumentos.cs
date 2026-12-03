using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace ComprasMonitor.Collector.Extracao;

public sealed record DocumentoLido(
    string Nome, string Url, string? Formato, SituacaoDocumento Situacao, TextoDocumento? Texto,
    string? Sha256, long Bytes, int? Paginas, string? Erro, bool DentroDeZip);

public sealed record LimitesLeitura(long TamanhoMaximoBytes, long DescompactadoMaximoBytes, int MaxPaginasPdf)
{
    public const int MaxEntradasZip = 200;
    public const int ProfundidadeMaximaZip = 2;
    /// <summary>Razão descompactado/compactado acima disso é tratada como ZIP bomb.</summary>
    public const int RazaoMaximaCompressao = 150;
}

/// <summary>
/// Converte um documento baixado em texto por página. Formato detectado pelos bytes iniciais, não
/// pela extensão nem pelo Content-Type — o PNCP serve tudo como application/octet-stream e o nome
/// vem só no Content-Disposition. Suportados: PDF com texto (PdfPig), DOCX (Open XML SDK) e ZIP
/// com esses formatos (inclusive ZIP dentro de ZIP, como no edital do BNB). DOC binário e PDF
/// digitalizado são reportados como <see cref="SituacaoDocumento.NaoSuportado"/> /
/// <see cref="SituacaoDocumento.SemTexto"/>: não há conversor nem OCR no container, e declarar
/// suporte sem ter seria capacidade fake.
/// Entradas de ZIP são lidas só em memória (nunca extraídas para disco): path traversal no nome
/// da entrada não tem efeito, o nome serve apenas de rótulo.
/// </summary>
public static class LeitorDocumentos
{
    public static List<DocumentoLido> Ler(Stream conteudo, string nome, string url, LimitesLeitura limites)
    {
        var saida = new List<DocumentoLido>();
        long orcamentoZip = limites.DescompactadoMaximoBytes;
        Ler(conteudo, nome, url, limites, 0, saida, ref orcamentoZip, dentroDeZip: false);
        return saida;
    }

    private static void Ler(Stream conteudo, string nome, string url, LimitesLeitura limites, int profundidade,
        List<DocumentoLido> saida, ref long orcamentoZip, bool dentroDeZip)
    {
        var bytes = conteudo.Length;
        conteudo.Position = 0;
        var sha = Convert.ToHexStringLower(SHA256.HashData(conteudo));
        conteudo.Position = 0;
        var formato = Detectar(conteudo);

        DocumentoLido Resultado(SituacaoDocumento s, TextoDocumento? t = null, int? paginas = null, string? erro = null) =>
            new(nome, url, formato, s, t, sha, bytes, paginas, erro, dentroDeZip);

        try
        {
            switch (formato)
            {
                case "pdf":
                    saida.Add(LerPdf(conteudo, nome, url, limites, Resultado));
                    break;
                case "docx":
                    saida.Add(LerDocx(conteudo, nome, url, Resultado));
                    break;
                case "zip":
                    if (profundidade >= LimitesLeitura.ProfundidadeMaximaZip)
                    {
                        saida.Add(Resultado(SituacaoDocumento.NaoSuportado, erro: "ZIP aninhado além do limite de profundidade."));
                        break;
                    }
                    LerZip(conteudo, nome, url, limites, profundidade, saida, ref orcamentoZip);
                    break;
                case "doc":
                    saida.Add(Resultado(SituacaoDocumento.NaoSuportado, erro: "Formato DOC (Word 97-2003) sem conversor disponível."));
                    break;
                case "office":
                    saida.Add(Resultado(SituacaoDocumento.NaoSuportado, erro: "Planilha/apresentação: sem dados de contato a extrair."));
                    break;
                default:
                    saida.Add(Resultado(SituacaoDocumento.NaoSuportado, erro: "Formato não reconhecido."));
                    break;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            saida.Add(Resultado(SituacaoDocumento.Falha, erro: $"Arquivo inválido ou corrompido ({formato ?? "desconhecido"}): {Resumo(ex)}"));
        }
    }

    public static string? Detectar(Stream s)
    {
        Span<byte> cab = stackalloc byte[8];
        s.Position = 0;
        var n = s.ReadAtLeast(cab, 8, throwOnEndOfStream: false);
        s.Position = 0;
        if (n >= 4 && cab[0] == '%' && cab[1] == 'P' && cab[2] == 'D' && cab[3] == 'F') return "pdf";
        if (n >= 8 && cab[0] == 0xD0 && cab[1] == 0xCF && cab[2] == 0x11 && cab[3] == 0xE0) return "doc";
        if (n >= 4 && cab[0] == 'P' && cab[1] == 'K' && cab[2] == 3 && cab[3] == 4)
        {
            try
            {
                using var zip = new ZipArchive(s, ZipArchiveMode.Read, leaveOpen: true);
                if (zip.GetEntry("word/document.xml") is not null) return "docx";
                if (zip.GetEntry("[Content_Types].xml") is not null) return "office";
                return "zip";
            }
            catch (InvalidDataException) { return "zip"; }
            finally { s.Position = 0; }
        }
        // Alguns portais anexam PDF com lixo antes do cabeçalho; o padrão PDF tolera até 1 KB.
        var inicio = new byte[Math.Min(1024, (int)s.Length)];
        s.ReadAtLeast(inicio, inicio.Length, throwOnEndOfStream: false);
        s.Position = 0;
        return Encoding.ASCII.GetString(inicio).Contains("%PDF-") ? "pdf" : null;
    }

    private static DocumentoLido LerPdf(Stream conteudo, string nome, string url, LimitesLeitura limites,
        Func<SituacaoDocumento, TextoDocumento?, int?, string?, DocumentoLido> resultado)
    {
        using var pdf = PdfDocument.Open(conteudo, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
        if (pdf.IsEncrypted)
            return resultado(SituacaoDocumento.Falha, null, pdf.NumberOfPages, "PDF protegido por senha.");

        var paginas = new List<PaginaTexto>();
        var caracteres = 0;
        var total = Math.Min(pdf.NumberOfPages, limites.MaxPaginasPdf);
        for (var i = 1; i <= total; i++)
        {
            var texto = KeywordNormalizer.ReplaceInvalidSurrogates(ContentOrderTextExtractor.GetText(pdf.GetPage(i)));
            caracteres += texto.Count(c => !char.IsWhiteSpace(c));
            paginas.Add(new PaginaTexto(i, texto));
        }
        // Menos de ~40 caracteres por página = imagem digitalizada (sem OCR disponível).
        if (caracteres < Math.Max(100, 40 * total))
            return resultado(SituacaoDocumento.SemTexto, null, pdf.NumberOfPages, "PDF sem camada de texto (digitalizado); OCR não disponível.");
        var erro = pdf.NumberOfPages > total ? $"Lidas só as primeiras {total} de {pdf.NumberOfPages} páginas." : null;
        return resultado(SituacaoDocumento.Lido, new TextoDocumento(nome, url, paginas), pdf.NumberOfPages, erro);
    }

    private static DocumentoLido LerDocx(Stream conteudo, string nome, string url,
        Func<SituacaoDocumento, TextoDocumento?, int?, string?, DocumentoLido> resultado)
    {
        using var doc = WordprocessingDocument.Open(conteudo, false);
        var main = doc.MainDocumentPart ?? throw new InvalidDataException("DOCX sem documento principal.");
        var sb = new StringBuilder();
        foreach (var parte in main.HeaderParts.Select(h => h.Header as DocumentFormat.OpenXml.OpenXmlElement)
                     .Append(main.Document?.Body)
                     .Concat(main.FooterParts.Select(f => f.Footer)))
        {
            if (parte is null) continue;
            foreach (var p in parte.Descendants<Paragraph>())
                sb.Append(p.InnerText).Append('\n');
        }
        var texto = KeywordNormalizer.ReplaceInvalidSurrogates(sb.ToString());
        if (texto.Count(c => !char.IsWhiteSpace(c)) < 50)
            return resultado(SituacaoDocumento.SemTexto, null, null, "DOCX sem texto.");
        return resultado(SituacaoDocumento.Lido, new TextoDocumento(nome, url, [new PaginaTexto(null, texto)]), null, null);
    }

    private static void LerZip(Stream conteudo, string nome, string url, LimitesLeitura limites, int profundidade,
        List<DocumentoLido> saida, ref long orcamentoZip)
    {
        using var zip = new ZipArchive(conteudo, ZipArchiveMode.Read, leaveOpen: true);
        var entradas = zip.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
        if (entradas.Count > LimitesLeitura.MaxEntradasZip)
        {
            saida.Add(new DocumentoLido(nome, url, "zip", SituacaoDocumento.Falha, null, null, conteudo.Length, null,
                $"ZIP com {entradas.Count} arquivos (limite {LimitesLeitura.MaxEntradasZip}).", profundidade > 0));
            return;
        }

        foreach (var entrada in entradas)
        {
            var rotulo = $"{nome} › {Path.GetFileName(entrada.FullName.Replace('\\', '/'))}";
            var razao = entrada.CompressedLength > 0 ? entrada.Length / (double)entrada.CompressedLength : double.MaxValue;
            if (entrada.Length > limites.TamanhoMaximoBytes || entrada.Length > orcamentoZip || razao > LimitesLeitura.RazaoMaximaCompressao)
            {
                saida.Add(new DocumentoLido(rotulo, url, null, SituacaoDocumento.Falha, null, null, entrada.Length, null,
                    razao > LimitesLeitura.RazaoMaximaCompressao ? "Taxa de compressão suspeita (possível ZIP bomb)." : "Arquivo descompactado acima do limite.", true));
                continue;
            }

            using var memoria = new MemoryStream();
            try
            {
                // O tamanho declarado no cabeçalho pode mentir: corta pelo que de fato sai do inflate.
                using var origem = entrada.Open();
                var buffer = new byte[81920];
                int n;
                while ((n = origem.Read(buffer)) > 0)
                {
                    if (memoria.Length + n > limites.TamanhoMaximoBytes || memoria.Length + n > orcamentoZip)
                        throw new InvalidDataException("Conteúdo descompactado acima do limite.");
                    memoria.Write(buffer, 0, n);
                }
            }
            catch (InvalidDataException ex)
            {
                saida.Add(new DocumentoLido(rotulo, url, null, SituacaoDocumento.Falha, null, null, memoria.Length, null,
                    $"Entrada do ZIP corrompida ou acima do limite: {ex.Message}", true));
                continue;
            }
            orcamentoZip -= memoria.Length;
            Ler(memoria, rotulo, url, limites, profundidade + 1, saida, ref orcamentoZip, dentroDeZip: true);
        }
    }

    private static string Resumo(Exception ex)
    {
        var msg = ex.Message.ReplaceLineEndings(" ");
        return msg.Length > 300 ? msg[..300] : msg;
    }
}

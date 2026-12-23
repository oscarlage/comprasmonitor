using ComprasMonitor.Collector.Alerting;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Domain.Entities;
using Microsoft.AspNetCore.Html;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Reconhece a própria empresa nos dados do certame para destacá-la na tela: pelo CNPJ nos campos
/// de identificação e, em texto livre, pela mesma regra do alerta de menção
/// (<see cref="MencaoDetector"/>) — o que alerta é o que aparece destacado.
/// </summary>
public sealed class DestaqueEmpresa(Company? empresa)
{
    private readonly string _documento = Cnpj.Normalizar(empresa?.Document);

    public bool Eh(string? documento) => _documento.Length > 0 && Cnpj.Normalizar(documento) == _documento;

    public bool Citada(string? texto) => empresa is not null && !string.IsNullOrEmpty(texto) && MencaoDetector.Detecta(texto, empresa);

    /// <summary>Texto codificado para HTML com as citações à empresa marcadas; <paramref name="inteiro"/>
    /// marca tudo (nome vindo do portal pode diferir do cadastrado).</summary>
    public IHtmlContent Destacar(string? texto, bool inteiro = false)
    {
        var html = new HtmlContentBuilder();
        if (string.IsNullOrEmpty(texto)) return html;

        IReadOnlyList<Range> trechos = inteiro ? [Range.All] : empresa is null ? [] : MencaoDetector.Trechos(texto, empresa);
        var posicao = 0;
        foreach (var trecho in trechos)
        {
            var (inicio, tamanho) = trecho.GetOffsetAndLength(texto.Length);
            html.Append(texto[posicao..inicio]).AppendHtml("<mark class=\"cm-empresa-mark\">")
                .Append(texto.Substring(inicio, tamanho)).AppendHtml("</mark>");
            posicao = inicio + tamanho;
        }
        return html.Append(texto[posicao..]);
    }
}

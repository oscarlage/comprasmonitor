using System.Text.Encodings.Web;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;

namespace ComprasMonitor.UnitTests;

public class DestaqueEmpresaTests
{
    private static readonly DestaqueEmpresa Empresa = new(new Company
    {
        Id = Guid.NewGuid(), Name = "Minha Empresa", Document = "11.111.111/0001-11", Aliases = ["Minha Empresa LTDA", " "],
    });

    private static string Html(string? texto, bool inteiro = false)
    {
        using var saida = new StringWriter();
        Empresa.Destacar(texto, inteiro).WriteTo(saida, HtmlEncoder.Default);
        return saida.ToString().Replace("<mark class=\"cm-empresa-mark\">", "[").Replace("</mark>", "]");
    }

    [Fact]
    public void Eh_ComparaCnpjComOuSemPontuacao()
    {
        Assert.True(Empresa.Eh("11111111000111"));
        Assert.True(Empresa.Eh("11.111.111/0001-11"));
        Assert.False(Empresa.Eh("22222222000122"));
        Assert.False(Empresa.Eh(null));
        Assert.False(new DestaqueEmpresa(null).Eh(""));
        Assert.False(new DestaqueEmpresa(null).Citada("Minha Empresa"));
    }

    [Theory]
    [InlineData("Sr. Fornecedor MINHA EMPRESA LTDA, CNPJ 11.111.111/0001-11, envie", "Sr. Fornecedor [MINHA EMPRESA LTDA], CNPJ [11.111.111/0001-11], envie")]
    [InlineData("CNPJ 11111111000111", "CNPJ [11111111000111]")]
    [InlineData("Minha EmpresaX e 22.222.222/0001-22", "Minha EmpresaX e 22.222.222/0001-22")]
    [InlineData("<b>x</b> Minha Empresa", "&lt;b&gt;x&lt;/b&gt; [Minha Empresa]")]
    [InlineData(null, "")]
    public void Destacar_MarcaCitacoesECodificaOHtml(string? texto, string esperado) => Assert.Equal(esperado, Html(texto));

    [Fact]
    public void Destacar_Inteiro_MarcaONomeDoPortal() => Assert.Equal("[M &amp; E (1)]", Html("M & E (1)", inteiro: true));
}

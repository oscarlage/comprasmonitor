using ComprasMonitor.Collector.Opportunities;

namespace ComprasMonitor.UnitTests;

public class KeywordNormalizerTests
{
    [Theory]
    [InlineData("Wi-Fi", "wi-fi")]
    [InlineData("WIFI", "wifi")]
    [InlineData("WíFi", "wifi")]
    [InlineData("  Access Point  ", "access point")]
    [InlineData("Conexão", "conexao")]
    [InlineData("INFRAESTRUTURA DE REDE", "infraestrutura de rede")]
    public void Normalize_RemoveAcentoEDiferencaDeCaixa(string entrada, string esperado)
    {
        Assert.Equal(esperado, KeywordNormalizer.Normalize(entrada));
    }

    [Fact]
    public void Normalize_TextoVazioOuNulo_RetornaVazio()
    {
        Assert.Equal(string.Empty, KeywordNormalizer.Normalize(null));
        Assert.Equal(string.Empty, KeywordNormalizer.Normalize("   "));
    }

    [Fact]
    public void Normalize_SurrogateSolto_NaoLancaExcecao()
    {
        Assert.Equal("cabo � rede", KeywordNormalizer.Normalize("Cabo \uD83D Rede"));
        Assert.Equal("fim�", KeywordNormalizer.Normalize("Fim\uDE00"));
        Assert.Equal("ok \U0001F600", KeywordNormalizer.Normalize("OK \U0001F600"));
    }

    [Theory]
    [InlineData("Cabo ￾ Rede", "cabo � rede")]
    [InlineData("Cabo ￿ Rede", "cabo � rede")]
    [InlineData("Cabo ﷐ Rede", "cabo � rede")]
    [InlineData("Cabo 🿾 Rede", "cabo �� rede")]
    public void Normalize_NaoCaractereUnicode_NaoLancaExcecao(string entrada, string esperado)
    {
        Assert.Equal(esperado, KeywordNormalizer.Normalize(entrada));
    }
}

using ComprasMonitor.Collector.Alerting;

namespace ComprasMonitor.UnitTests;

public class KeywordDetectorTests
{
    [Fact]
    public void PalavraChaveExata_EhDetectada()
    {
        var encontradas = KeywordDetector.Detecta("A empresa Concorrente Ltda apresentou recurso.", ["Concorrente Ltda"]);
        Assert.Equal(["Concorrente Ltda"], encontradas);
    }

    [Fact]
    public void PalavraChave_ComparacaoIgnoraMaiusculasMinusculas()
    {
        var encontradas = KeywordDetector.Detecta("Foi apresentado RECURSO contra a decisão.", ["recurso"]);
        Assert.Equal(["recurso"], encontradas);
    }

    [Fact]
    public void SubstringParcial_NaoEhDetectada()
    {
        var encontradas = KeywordDetector.Detecta("A empresa Recursaria Ltda participou.", ["Recurso"]);
        Assert.Empty(encontradas);
    }

    [Fact]
    public void VariasPalavrasChave_TodasEncontradasSaoRetornadas()
    {
        var encontradas = KeywordDetector.Detecta("Concorrente A apresentou recurso.", ["Concorrente A", "recurso", "Concorrente B"]);
        Assert.Equal(["Concorrente A", "recurso"], encontradas);
    }

    [Fact]
    public void SemPalavrasChaveCadastradas_NaoDetectaNada()
    {
        var encontradas = KeywordDetector.Detecta("Qualquer texto de exemplo.", []);
        Assert.Empty(encontradas);
    }
}

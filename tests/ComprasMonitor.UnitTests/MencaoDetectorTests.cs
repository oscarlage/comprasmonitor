using ComprasMonitor.Collector.Alerting;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class MencaoDetectorTests
{
    private static Company NovaEmpresa(string[]? aliases = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = "SEGER COMERCIAL IMPORTADORA E EXPORTADORA S.A.",
        Document = "04287754000125",
        Aliases = aliases ?? [],
    };

    [Fact]
    public void CnpjFormatado_EhDetectado()
    {
        var empresa = NovaEmpresa();
        Assert.True(MencaoDetector.Detecta("Solicitamos manifestação do CNPJ 04.287.754/0001-25.", empresa));
    }

    [Fact]
    public void CnpjSemFormatacao_EhDetectado()
    {
        var empresa = NovaEmpresa();
        Assert.True(MencaoDetector.Detecta("Fornecedor 04287754000125 deve se manifestar.", empresa));
    }

    [Fact]
    public void RazaoSocialCompleta_EhDetectada()
    {
        var empresa = NovaEmpresa();
        Assert.True(MencaoDetector.Detecta(
            "Solicitamos manifestação da empresa SEGER COMERCIAL IMPORTADORA E EXPORTADORA S.A.", empresa));
    }

    [Fact]
    public void AliasCadastrado_EhDetectado()
    {
        var empresa = NovaEmpresa(["SEGER"]);
        Assert.True(MencaoDetector.Detecta("A empresa SEGER está desclassificada.", empresa));
    }

    [Fact]
    public void SubstringParcial_NaoEhDetectada()
    {
        var empresa = NovaEmpresa(["SEGER"]);
        Assert.False(MencaoDetector.Detecta("A empresa SEGERAL não participou desta fase.", empresa));
    }

    [Fact]
    public void MensagemSemRelacao_NaoEhDetectada()
    {
        var empresa = NovaEmpresa(["SEGER"]);
        Assert.False(MencaoDetector.Detecta("A sessão foi encerrada às 18h.", empresa));
    }

    [Fact]
    public void CnpjDeOutraEmpresaNoTexto_NaoEhDetectado()
    {
        var empresa = NovaEmpresa();
        Assert.False(MencaoDetector.Detecta("Fornecedor 12345678000199 foi desclassificado.", empresa));
    }
}

using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;

namespace ComprasMonitor.UnitTests;

public class MessagePresentationTests
{
    [Theory]
    [InlineData("O fornecedor foi desclassificado por inexequibilidade.", "Desclassificação")]
    [InlineData("A proposta foi desclassificada.", "Desclassificação")]
    [InlineData("A proposta foi desclassificada por não apresentar os documentos.", "Desclassificação")]
    [InlineData("Desclassificamos a proposta do fornecedor.", "Desclassificação")]
    [InlineData("A proposta não foi desclassificada.", "Menção à desclassificação")]
    [InlineData("A proposta será desclassificada se não enviar os documentos.", "Menção à desclassificação")]
    [InlineData("A desclassificação foi revertida.", "Menção à desclassificação")]
    [InlineData("Prezado, esclareça sua proposta.", null)]
    public void DistinguishesCompletedActionFromWarnings(string text, string? expected)
    {
        var message = new Message { ChaveMensagemOrigem = Guid.NewGuid(), Texto = text };
        Assert.Equal(expected, MessagePresentation.EventLabel(message));
    }
    [Fact]
    public void KeepsConvocationHighlight() => Assert.Equal("Convocação", MessagePresentation.EventLabel(
        new Message { ChaveMensagemOrigem = Guid.NewGuid(), Texto = "Envie os documentos", Categoria = "8" }));
}

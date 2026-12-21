using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>Opção do seletor de item na seção de mensagens: valor da query string, rótulo e
/// quantas mensagens do certame caem nela.</summary>
public sealed record OpcaoFiltroMensagens(string Valor, string Rotulo, int Quantidade);

/// <summary>
/// Filtro das mensagens do chat por item (página do processo). Casa
/// <see cref="Message.IdentificadorItem"/> com o valor exato que veio do portal ("G1", "19"),
/// sem expandir grupo para os itens dele: o portal já diz a que item/grupo a mensagem se
/// refere, e misturar as duas coisas esconderia essa informação. As opções saem das
/// mensagens gravadas, não da lista de itens — assim aparece também item que ainda não foi
/// capturado (só a descrição fica faltando) e nunca aparece opção que dá lista vazia.
/// </summary>
public static class FiltroMensagensItem
{
    /// <summary>Valor da opção "mensagens sem item" (avisos gerais do certame).</summary>
    public const string SemItem = "certame";

    public static IQueryable<Message> Aplicar(IQueryable<Message> mensagens, string? filtro) => filtro switch
    {
        null or "" => mensagens,
        SemItem => mensagens.Where(m => m.IdentificadorItem == null || m.IdentificadorItem == ""),
        _ => mensagens.Where(m => m.IdentificadorItem == filtro),
    };

    /// <summary>Opções na ordem de exibição dos itens (<see cref="OrdemItens"/>); identificadores
    /// sem item cadastrado vêm depois, e "Certame (sem item)" por último.</summary>
    public static IReadOnlyList<OpcaoFiltroMensagens> Opcoes(
        IReadOnlyDictionary<string, int> quantidadePorIdentificador, IEnumerable<ProcessItem> itensOrdenados)
    {
        var opcoes = new List<OpcaoFiltroMensagens>();
        var usados = new HashSet<string>();
        foreach (var item in itensOrdenados)
        {
            if (!usados.Add(item.Identificador) || !quantidadePorIdentificador.TryGetValue(item.Identificador, out var qtd))
                continue;
            var tipo = item.Tipo == "G" ? "Grupo" : "Item";
            var nome = item.Tipo == "G" ? item.Identificador.TrimStart('G', 'g') : item.Identificador;
            var rotulo = string.IsNullOrWhiteSpace(item.Descricao) ? $"{tipo} {nome}" : $"{tipo} {nome} — {Resumo(item.Descricao)}";
            opcoes.Add(new OpcaoFiltroMensagens(item.Identificador, rotulo, qtd));
        }

        foreach (var (identificador, qtd) in quantidadePorIdentificador
                     .Where(p => !string.IsNullOrEmpty(p.Key) && !usados.Contains(p.Key))
                     .OrderBy(p => Posicao(p.Key)).ThenBy(p => p.Key, StringComparer.Ordinal))
            opcoes.Add(new OpcaoFiltroMensagens(identificador, $"Item {identificador}", qtd));

        var semItem = quantidadePorIdentificador.GetValueOrDefault(string.Empty);
        if (semItem > 0)
            opcoes.Add(new OpcaoFiltroMensagens(SemItem, "Certame (sem item)", semItem));
        return opcoes;
    }

    private static string Resumo(string texto) => texto.Length <= 60 ? texto : texto[..57].TrimEnd() + "...";

    private static int Posicao(string identificador)
    {
        var digitos = new string(identificador.Where(char.IsDigit).ToArray());
        return int.TryParse(digitos, out var n) ? n : int.MaxValue;
    }
}

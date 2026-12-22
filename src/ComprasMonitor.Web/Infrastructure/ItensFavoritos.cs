using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Itens que a empresa disputa num processo ("favoritos"): os indicados em
/// <see cref="Process.MeusItens"/> (estrela na página do processo ou "Meus itens" na extensão) mais
/// os que já têm proposta capturada do CNPJ dela. Filtro único da página do processo e do relatório.
///
/// Grupo entra sempre inteiro (grupo + todos os seus itens), porque a disputa é pelo grupo: basta
/// um item dele ser favorito. Isso também mantém corretos o ranking dos itens e a desclassificação
/// herdada, que dependem das propostas do grupo.
/// </summary>
public sealed class ItensFavoritos
{
    private readonly string _documentoEmpresa;
    private readonly HashSet<Guid> _ids;
    private readonly HashSet<Guid> _comPropostaDaEmpresa;
    private readonly List<ProcessItem> _itens;
    private readonly HashSet<int> _numerosNaoCapturados;
    private readonly string[] _identificadores;

    private ItensFavoritos(string documentoEmpresa, IEnumerable<ProcessItem> itens, IEnumerable<int> indicados, IEnumerable<Guid> itensComProposta)
    {
        _documentoEmpresa = documentoEmpresa;
        var todos = itens.ToList();
        var porNumero = todos.Where(i => i.Tipo != "G").ToLookup(i => i.Numero);
        var numeros = indicados.ToHashSet();
        var comProposta = itensComProposta.ToHashSet();

        _comPropostaDaEmpresa = todos.Where(i => comProposta.Contains(i.Id)).Select(Raiz).ToHashSet();
        var raizes = numeros.SelectMany(n => porNumero[n]).Select(Raiz).Concat(_comPropostaDaEmpresa).ToHashSet();
        _itens = todos.Where(i => raizes.Contains(Raiz(i))).ToList();
        _ids = _itens.Select(i => i.Id).ToHashSet();
        _numerosNaoCapturados = numeros.Where(n => !porNumero.Contains(n)).ToHashSet();
        _identificadores = _itens.Select(i => i.Identificador).Concat(_numerosNaoCapturados.Select(n => n.ToString())).Distinct().ToArray();
        Quantidade = raizes.Count + _numerosNaoCapturados.Count;
    }

    public static ItensFavoritos De(Process processo, string? documentoEmpresa, IEnumerable<Proposal> propostas)
    {
        var documento = Digitos(documentoEmpresa);
        var daEmpresa = documento.Length == 0 ? []
            : processo.Participants.Where(p => Digitos(p.Identificacao) == documento).Select(p => p.Id).ToHashSet();
        return new ItensFavoritos(documento, processo.Items, SelecaoItens.Ler(processo.MeusItens) ?? [],
            propostas.Where(p => daEmpresa.Contains(p.ParticipantId)).Select(p => p.ProcessItemId));
    }

    /// <summary>Grupos e itens avulsos favoritos (o grupo conta uma vez), inclusive os indicados
    /// por número que ainda não foram capturados.</summary>
    public int Quantidade { get; }

    public bool Contem(ProcessItem item) => _ids.Contains(item.Id);

    /// <summary>Favorito por ter proposta capturada do CNPJ da empresa — não dá para desmarcar.</summary>
    public bool TemPropostaDaEmpresa(ProcessItem item) => _comPropostaDaEmpresa.Contains(Raiz(item));

    /// <summary>
    /// Tira as mensagens dirigidas a itens de outros. Ficam os avisos gerais do certame (sem item)
    /// e o que o portal dirigiu ao CNPJ da empresa: esconder uma suspensão de sessão ou uma
    /// convocação faria o usuário perder prazo.
    /// </summary>
    public IQueryable<Message> Filtrar(IQueryable<Message> mensagens)
    {
        var (identificadores, documento) = (_identificadores, _documentoEmpresa);
        return mensagens.Where(m => m.IdentificadorItem == null || m.IdentificadorItem == ""
            || identificadores.Contains(m.IdentificadorItem)
            || (documento != "" && m.IdentificadorDestinatario == documento));
    }

    /// <summary>
    /// Itens da API oficial que correspondem aos favoritos. Como a numeração das duas fontes não tem
    /// correspondência confirmada (ver <see cref="ItemOficial"/>), o número igual só vale se grupo e
    /// quantidade, quando conhecidos nas duas, não o desmentirem. Item vencido pela empresa entra sempre.
    /// </summary>
    public IReadOnlyList<ItemOficial> Filtrar(IEnumerable<ItemOficial> oficiais) =>
        oficiais.Where(o => VencidoPelaEmpresa(o) || _itens.Any(i => Corresponde(i, o))
            || (o.NumeroItemCompra is { } n && _numerosNaoCapturados.Contains(n))).ToList();

    /// <summary>Itens favoritos (sem contar a linha do grupo) que não acharam par na lista oficial —
    /// para avisar na tela em vez de o item sumir calado.</summary>
    public int SemCorrespondenciaOficial(IReadOnlyCollection<ItemOficial> oficiais) => oficiais.Count == 0 ? 0
        : _itens.Count(i => i.Tipo != "G" && !oficiais.Any(o => Corresponde(i, o)))
          + _numerosNaoCapturados.Count(n => !oficiais.Any(o => o.NumeroItemCompra == n));

    /// <summary>Quem disputa algum favorito: tem proposta capturada em um deles ou o venceu no
    /// resultado oficial.</summary>
    public IReadOnlyList<Participant> Filtrar(
        IEnumerable<Participant> participantes, IEnumerable<Proposal> propostas, IEnumerable<ItemOficial> oficiaisFavoritos)
    {
        var comProposta = propostas.Where(p => _ids.Contains(p.ProcessItemId)).Select(p => p.ParticipantId).ToHashSet();
        var vencedores = oficiaisFavoritos.Where(o => o.TemResultado).Select(o => Digitos(o.FornecedorCodigo)).Where(d => d.Length > 0).ToHashSet();
        return participantes.Where(p => comProposta.Contains(p.Id) || vencedores.Contains(Digitos(p.Identificacao))).ToList();
    }

    /// <summary>Novo valor de <see cref="Process.MeusItens"/> ao marcar/desmarcar um grupo ou item
    /// avulso, preservando os demais. Falso quando é um grupo sem nenhum item capturado: a indicação
    /// é por número de item, então não há o que gravar.</summary>
    public static bool TentarAlternar(string? meusItens, ProcessItem item, IEnumerable<ProcessItem> itens, bool marcar, out string? novo)
    {
        novo = meusItens;
        var raiz = Raiz(item);
        var numeros = itens.Where(i => i.Tipo != "G" && Raiz(i) == raiz).Select(i => i.Numero).ToList();
        if (numeros.Count == 0) return false;
        var selecao = new SortedSet<int>(SelecaoItens.Ler(meusItens) ?? []);
        if (marcar) selecao.UnionWith(numeros); else selecao.ExceptWith(numeros);
        novo = SelecaoItens.Escrever([.. selecao]);
        return true;
    }

    private bool VencidoPelaEmpresa(ItemOficial o) =>
        o.TemResultado && _documentoEmpresa.Length > 0 && Digitos(o.FornecedorCodigo) == _documentoEmpresa;

    private bool Corresponde(ProcessItem item, ItemOficial oficial)
    {
        if (item.Tipo == "G")
            // Só enquanto os itens do grupo não foram capturados; depois, quem casa são eles.
            return !_itens.Any(i => i.ParentItemId == item.Id) && oficial.NumeroGrupo is > 0 && oficial.NumeroGrupo == OrdemItens.Posicao(item);
        if (oficial.NumeroItemCompra != item.Numero) return false;
        var grupo = item.ParentItemId is { } pai ? _itens.FirstOrDefault(i => i.Id == pai) : null;
        if (oficial.NumeroGrupo is > 0 && (item.Tipo == "I" || (grupo is not null && OrdemItens.Posicao(grupo) != oficial.NumeroGrupo)))
            return false;
        return item.QuantidadeSolicitada is not { } q || oficial.Quantidade is not { } qo || q == qo;
    }

    private static Guid Raiz(ProcessItem item) => item.ParentItemId ?? item.Id;

    private static string Digitos(string? texto) => new((texto ?? "").Where(char.IsAsciiDigit).ToArray());
}

using ClosedXML.Excel;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Web.Infrastructure.Relatorio;

/// <summary>Planilha do relatório do processo: uma aba por seção, cada uma como tabela do
/// Excel (filtro e ordenação prontos). Valores em moeda/percentual/data ficam como número/data
/// de verdade — não texto — para permitir soma e filtro.</summary>
public static class ProcessoRelatorioExcel
{
    private const string FormatoMoeda = "\"R$\" #,##0.00";
    private const string FormatoPct = "0.0%";
    private const string FormatoPctSinal = "+0.0%;-0.0%;0.0%";
    private const string FormatoData = "dd/mm/yyyy hh:mm";

    public static string ItemRotulo(ProcessItem i) => i.Tipo switch
    {
        "G" => $"Grupo {i.Identificador.TrimStart('G', 'g')}",
        "S" when i.ParentItem is { } g => $"{g.Identificador} · Item {i.Identificador}",
        _ => $"Item {i.Identificador}",
    };

    public static byte[] Gerar(ProcessoRelatorio r)
    {
        using var wb = new XLWorkbook();
        var p = r.Processo;
        var v = r.Valores;

        var resumo = wb.Worksheets.Add("Resumo");
        var linhas = new (string, object?, string?)[]
        {
            ("Processo", p.Title ?? $"{r.ModalidadeNome ?? $"Modalidade {p.ModalidadeCodigo}"} {p.Numero}/{p.Ano}", null),
            ("Órgão", p.OrgaoNome, null),
            ("UASG", p.ComprasGovId is null ? null : p.Uasg, null),
            ("Identificador Compras.gov", p.ComprasGovId, null),
            ("Identificador PNCP", p.PncpId, null),
            ("Modalidade", r.ModalidadeNome is null ? $"Código {p.ModalidadeCodigo}" : $"{p.ModalidadeCodigo:D2} – {r.ModalidadeNome}", null),
            ("Número / Ano", $"{p.Numero}/{p.Ano}", null),
            ("Objeto", p.Object, null),
            ("Critério de julgamento (código do portal)", p.CriterioJulgamento, null),
            ("Modo de disputa (código do portal)", p.ModoDisputa, null),
            ("Abertura da sessão", p.DataPrevistaAberturaSessaoTexto, null),
            ("Data do certame (ajustada)", p.DataCertameManual is { } ajustada ? BrasiliaTime.Format(ajustada) : null, null),
            ("Status de monitoramento", p.MonitoringStatus.ToString(), null),
            ("", null, null),
            ("Valor estimado — portal (extensão)", v.EstimadoPortal, FormatoMoeda),
            ("Valor final dos vencedores — portal", v.FinalVencedoresPortal, FormatoMoeda),
            ("Economia — portal", ResumoValores.Economia(v.EstimadoPortal, v.FinalVencedoresPortal), FormatoPct),
            ("Valor estimado — API oficial", v.EstimadoOficial, FormatoMoeda),
            ("Valor homologado — API oficial", v.HomologadoOficial, FormatoMoeda),
            ("Economia — API oficial", ResumoValores.Economia(v.EstimadoOficial, v.HomologadoOficial), FormatoPct),
            ("", null, null),
            ("Itens (portal)", v.ItensPortal, null),
            ("Itens homologados (portal)", v.ItensHomologadosPortal, null),
            ("Itens (API oficial)", v.ItensOficiais, null),
            ("Itens com resultado (API oficial)", v.ItensComResultadoOficial, null),
            ("Licitantes", v.Licitantes, null),
            ("Propostas", v.Propostas, null),
            ("Desclassificações", v.Desclassificacoes, null),
            ("", null, null),
            ("Itens considerados", r.Favoritos is { } f ? $"Somente favoritos ({f.Quantidade})" : "Todos", null),
            ("Relatório gerado em (Brasília)", BrasiliaTime.Format(r.GeradoEm), null),
        };
        for (var i = 0; i < linhas.Length; i++)
        {
            var (rotulo, valor, formato) = linhas[i];
            resumo.Cell(i + 1, 1).Value = rotulo;
            resumo.Cell(i + 1, 1).Style.Font.Bold = true;
            resumo.Cell(i + 1, 2).Value = ParaCelula(valor);
            if (formato is not null) resumo.Cell(i + 1, 2).Style.NumberFormat.Format = formato;
        }
        resumo.Column(1).Width = 42;
        resumo.Column(2).Width = 90;
        resumo.Column(2).Style.Alignment.WrapText = true;

        Aba(wb, "Itens", ["Item", "Descrição", "Qtd.", "Unidade", "Estimado unit.", "Estimado total", "Sigiloso", "Situação", "Homologado", "Propostas", "Vencedor / 1º", "Valor final", "Desconto s/ estimado", "Sua posição", "Sua dif. p/ vencedor"],
            [null, null, null, null, FormatoMoeda, FormatoMoeda, null, null, null, null, null, FormatoMoeda, FormatoPct, null, FormatoPctSinal],
            r.Itens.Select(i =>
            {
                var venc = i.Vencedor;
                var estimado = i.Item.ValorEstimadoTotal ?? i.Item.ValorEstimado;
                return new object?[]
                {
                    ItemRotulo(i.Item), i.Item.Descricao, i.Item.QuantidadeSolicitada, i.Item.UnidadeFornecimento,
                    i.Item.ValorEstimadoUnitario, estimado, SimNao(i.Item.PossuiOrcamentoSigiloso), ComprasMonitor.Domain.SituacaoItem.Rotulo(i.Item), SimNao(i.Item.Homologado),
                    i.Ranking.Count, venc?.Licitante.Nome, venc?.Proposta.TotalVigente,
                    ResumoValores.Economia(estimado, venc?.Proposta.TotalVigente), i.SuaEmpresa?.Posicao,
                    i.SuaEmpresa is { } sua ? i.DiferencaParaReferencia(sua) : null,
                };
            }));

        Aba(wb, "Ranking por item", ["Item", "Posição", "Licitante", "CNPJ/CPF", "UF", "ME/EPP", "Marca", "Modelo", "Qtd. ofertada", "Inicial unit.", "Inicial total", "Após lances unit.", "Após lances total", "Negociado unit.", "Negociado total", "Dif. p/ homologada (ou 1º)", "Redução s/ inicial", "Situação", "Motivo da desclassificação", "Anexos (código)", "Diligência (código)", "Sua empresa"],
            [null, null, null, null, null, null, null, null, null, FormatoMoeda, FormatoMoeda, FormatoMoeda, FormatoMoeda, FormatoMoeda, FormatoMoeda, FormatoPctSinal, FormatoPct, null, null, null, null, null],
            r.Itens.SelectMany(i => i.Ranking.Select(pos => new object?[]
            {
                ItemRotulo(i.Item), pos.Posicao, pos.Licitante.Nome, pos.Licitante.Identificacao, pos.Licitante.Uf,
                SimNao(pos.Proposta.DeclaracaoMeEpp), pos.Proposta.MarcaFabricante, pos.Proposta.ModeloVersao, pos.Proposta.QuantidadeOfertada,
                pos.Proposta.ValorInicialUnitario, pos.Proposta.ValorInicialTotal, pos.Proposta.ValorFinalUnitario, pos.Proposta.ValorFinalTotal,
                pos.Proposta.ValorNegociadoUnitario, pos.Proposta.ValorNegociadoTotal,
                i.DiferencaParaReferencia(pos), pos.Reducao, pos.Situacao, pos.Proposta.MotivoDesclassificacao,
                pos.Proposta.SituacaoUltimaSolicitacaoAnexos, pos.Proposta.SituacaoUltimaDiligencia, pos.SuaEmpresa ? "Sim" : "",
            })));

        Aba(wb, "Licitantes", ["Licitante", "CNPJ/CPF", "UF", "Sua empresa", "Itens disputados", "1º lugar", "Vencidos (portal)", "Desclassificações", "Melhor posição", "Valor vencido (portal)", "Itens vencidos (API oficial)", "Valor homologado (API oficial)"],
            [null, null, null, null, null, null, null, null, null, FormatoMoeda, null, FormatoMoeda],
            r.Licitantes.Select(l => new object?[]
            {
                l.Licitante.Nome, l.Licitante.Identificacao, l.Licitante.Uf, l.SuaEmpresa ? "Sim" : "", l.ItensDisputados, l.PrimeiroLugar,
                l.Vencidos, l.Desclassificacoes, l.MelhorPosicao, l.ValorVencidoPortal, l.ItensVencidosOficial, l.ValorHomologadoOficial,
            }));

        Aba(wb, "Resultado oficial", ["Grupo", "Item", "Descrição", "Qtd.", "Estimado unit.", "Estimado total", "Situação nos dados abertos", "Vencedor", "CNPJ/CPF", "Qtd. resultado", "Homologado unit.", "Homologado total", "Desconto", "Data do resultado"],
            [null, null, null, null, FormatoMoeda, FormatoMoeda, null, null, null, null, FormatoMoeda, FormatoMoeda, FormatoPct, "dd/mm/yyyy"],
            r.ResultadoOficial.Select(o => new object?[]
            {
                o.NumeroGrupo is > 0 ? o.NumeroGrupo : null, o.NumeroItemCompra, o.DescricaoResumida, o.Quantidade, o.ValorUnitarioEstimado, o.ValorTotalEstimado,
                o.SituacaoCompraItemNome, o.TemResultado ? o.FornecedorNome : null, o.TemResultado ? o.FornecedorCodigo : null, o.QuantidadeResultado,
                o.ValorUnitarioResultado, o.ValorTotalResultado,
                o.TemResultado ? ResumoValores.Economia(o.ValorTotalEstimado, o.ValorTotalResultado) : null,
                o.DataResultado is { } d ? ParaBrasilia(d) : null,
            }));

        Aba(wb, "Desclassificações", ["Item", "Licitante", "CNPJ/CPF", "Sua empresa", "Situação", "Motivo"],
            [null, null, null, null, null, null],
            r.Desclassificacoes.Select(d => new object?[]
                { ItemRotulo(d.Item), d.Licitante.Nome, d.Licitante.Identificacao, d.SuaEmpresa ? "Sim" : "", d.Situacao, d.Motivo }));

        Aba(wb, "Habilitação e diligências", ["Item", "Licitante", "CNPJ/CPF", "Sua empresa", "Anexos (código do portal)", "Diligência (código do portal)"],
            [null, null, null, null, null, null],
            r.Habilitacao.Select(h => new object?[]
                { ItemRotulo(h.Item), h.Licitante.Nome, h.Licitante.Identificacao, h.SuaEmpresa ? "Sim" : "", h.SituacaoAnexos, h.SituacaoDiligencia }));

        Aba(wb, "Recursos (menções)", ["Quando (Brasília)", "Fonte", "Item", "Destinatário", "Texto"],
            [FormatoData, null, null, null, null],
            r.MencoesRecurso.Select(Evento));

        Aba(wb, "Quadro informativo", ["Incluído em", "Tipo (código)", "Mensagem", "Resposta do órgão"],
            [FormatoData, null, null, null],
            r.Informativos.Select(i => new object?[] { i.DataHoraInclusao, i.Tipo, i.Mensagem, i.Resposta }));

        Aba(wb, "Linha do tempo", ["Quando (Brasília)", "Fonte", "Item", "Destinatário", "Texto"],
            [FormatoData, null, null, null, null],
            r.LinhaDoTempo.Select(Evento));

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static object?[] Evento(EventoRelatorio e) =>
        [e.QuandoEmUtc ? ParaBrasilia(new DateTimeOffset(DateTime.SpecifyKind(e.Quando, DateTimeKind.Utc))) : e.Quando, e.Fonte, e.Item, e.Autor, e.Texto];

    private static DateTime ParaBrasilia(DateTimeOffset utc) =>
        DateTime.ParseExact(BrasiliaTime.Format(utc, "yyyy-MM-dd HH:mm:ss"), "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static string SimNao(bool v) => v ? "Sim" : "Não";

    private static void Aba(XLWorkbook wb, string nome, string[] cabecalhos, string?[] formatos, IEnumerable<object?[]> linhas)
    {
        var ws = wb.Worksheets.Add(nome);
        for (var c = 0; c < cabecalhos.Length; c++)
            ws.Cell(1, c + 1).Value = cabecalhos[c];

        var linha = 2;
        foreach (var valores in linhas)
        {
            for (var c = 0; c < valores.Length; c++)
            {
                var cell = ws.Cell(linha, c + 1);
                cell.Value = ParaCelula(valores[c]);
                if (formatos[c] is { } f) cell.Style.NumberFormat.Format = f;
            }
            linha++;
        }

        if (linha == 2)
        {
            ws.Cell(2, 1).Value = "Sem registros.";
            ws.Row(1).Style.Font.Bold = true;
        }
        else
        {
            ws.Range(1, 1, linha - 1, cabecalhos.Length).CreateTable();
        }
        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents(1, Math.Min(linha, 200), 8, 60);
        foreach (var col in ws.ColumnsUsed().Where(c => c.Width >= 60))
            col.Style.Alignment.WrapText = true;
    }

    private static XLCellValue ParaCelula(object? valor) => valor switch
    {
        null => Blank.Value,
        string s => s.Length > 32000 ? s[..32000] : s,
        decimal d => d,
        int i => i,
        bool b => b,
        DateTime dt => dt,
        _ => valor.ToString(),
    };
}

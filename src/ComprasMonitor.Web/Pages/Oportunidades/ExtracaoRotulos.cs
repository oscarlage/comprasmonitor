using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Web.Pages.Oportunidades;

/// <summary>Textos e cores da extração de dados — "nenhum dado" e "falha de leitura" precisam
/// ser visualmente distintos.</summary>
public static class ExtracaoRotulos
{
    public static string Situacao(SituacaoExtracao? s) => s switch
    {
        null or SituacaoExtracao.Pendente => "Pendente",
        SituacaoExtracao.EmProcessamento => "Em processamento",
        SituacaoExtracao.DadosEncontrados => "Dados encontrados",
        SituacaoExtracao.NenhumDadoAdicional => "Nenhum dado adicional",
        SituacaoExtracao.Parcial => "Processamento parcial",
        SituacaoExtracao.Falha => "Falha",
        SituacaoExtracao.ReprocessamentoNecessario => "Reprocessamento solicitado",
        _ => s.ToString()!
    };

    public static string Classe(SituacaoExtracao? s) => s switch
    {
        SituacaoExtracao.DadosEncontrados => "status-success",
        SituacaoExtracao.Parcial => "status-julgamento",
        SituacaoExtracao.Falha => "status-danger",
        SituacaoExtracao.EmProcessamento or SituacaoExtracao.ReprocessamentoNecessario => "status-interesse",
        _ => "status-encerrado"
    };

    public static string Sincronizacao(SituacaoSincronizacao s) => s switch
    {
        SituacaoSincronizacao.NaoAplicavel => "não enviado",
        SituacaoSincronizacao.Pendente => "pendente",
        SituacaoSincronizacao.Sincronizado => "sincronizado",
        SituacaoSincronizacao.Falha => "falha",
        SituacaoSincronizacao.Revisao => "revisão necessária",
        _ => s.ToString()
    };

    public static string Regime(RegimeJuridico r) => r switch
    {
        RegimeJuridico.Lei14133 => "Lei 14.133/2021",
        RegimeJuridico.Lei13303 => "Lei 13.303/2016",
        RegimeJuridico.RegulamentoProprio => "Regulamento próprio",
        RegimeJuridico.Outro => "Outro regime legal",
        _ => "Não identificado"
    };

    public static string SituacaoRegime(SituacaoRegime s) => s switch
    {
        Domain.Entities.SituacaoRegime.Declarado => "declarado",
        Domain.Entities.SituacaoRegime.Sugerido => "sugerido pela natureza",
        Domain.Entities.SituacaoRegime.Confirmado => "confirmado",
        Domain.Entities.SituacaoRegime.Divergente => "divergente — revisar",
        _ => "não identificado"
    };

    public static string Natureza(NaturezaJuridica n) => n switch
    {
        NaturezaJuridica.AdministracaoDireta => "Administração direta",
        NaturezaJuridica.Autarquia => "Autarquia",
        NaturezaJuridica.FundacaoPublica => "Fundação pública",
        NaturezaJuridica.EmpresaPublica => "Empresa pública",
        NaturezaJuridica.SociedadeEconomiaMista => "Sociedade de economia mista",
        NaturezaJuridica.ServicoSocialAutonomo => "Serviço social autônomo (Sistema S)",
        NaturezaJuridica.ConsorcioPublico => "Consórcio público",
        NaturezaJuridica.Outra => "Outra",
        _ => "Não identificada"
    };

    public static string Esfera(EsferaAdministrativa e) => e switch
    {
        EsferaAdministrativa.NaoAplicavel => "Não aplicável",
        EsferaAdministrativa.NaoIdentificada => "Não identificada",
        _ => e.ToString()
    };

    public static string Tipo(TipoDado t) => t switch
    {
        TipoDado.Cnpj => "CNPJ",
        TipoDado.Email => "E-mail",
        TipoDado.Telefone => "Telefone",
        TipoDado.Responsavel => "Responsável",
        TipoDado.Unidade => "Unidade administrativa",
        TipoDado.Site => "Site",
        TipoDado.NumeroEdital => "Número do edital",
        TipoDado.NumeroProcesso => "Número do processo",
        TipoDado.Fundamentacao => "Fundamentação legal",
        _ => t.ToString()
    };

    public static string Vinculo(VinculoDado v) => v switch
    {
        VinculoDado.Orgao => "Órgão",
        VinculoDado.Terceiro => "Terceiro",
        _ => "Indeterminado"
    };

    public static string Documento(SituacaoDocumento s) => s switch
    {
        SituacaoDocumento.Lido => "Lido",
        SituacaoDocumento.SemTexto => "Sem texto (digitalizado)",
        SituacaoDocumento.NaoSuportado => "Não suportado",
        SituacaoDocumento.Repetido => "Repetido",
        SituacaoDocumento.Falha => "Falha",
        _ => s.ToString()
    };
}

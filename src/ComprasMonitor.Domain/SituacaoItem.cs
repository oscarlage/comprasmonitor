using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Domain;

/// <summary>
/// Texto de tela da situação e das características do item/grupo, a partir dos códigos brutos do
/// portal. Códigos e textos lidos em 30/12/2026 da lista pública do próprio portal
/// (<c>/comprasnet-fase-externa/api/v1/enums</c>) e da regra da página "Acompanhar Contratação"
/// (COMPRASGOV_API_MAPEADA.md, seções 6.1, 6.2 e 6.4). Código que não está na lista aparece como
/// código, nunca com um texto suposto: a situação orienta prazo de recurso.
/// </summary>
public static class SituacaoItem
{
    /// <summary>Nulo quando a captura não trouxe nem fase nem situação.</summary>
    public static string? Rotulo(ProcessItem item)
    {
        var inativa = Inativa(item.Situacao);
        if (item.Homologado) return inativa is null ? "Homologado" : $"Homologado ({inativa.ToLowerInvariant()})";

        var complemento = item.Fase switch
        {
            "PE" => " (aguardando encerramento)",
            "AR" => " (aberto para recursos)",
            "AC" => " (aberto para contrarrazões)",
            "D1" => " (aguardando decisão de recursos)",
            "D2" => " (decisão de recursos em análise)",
            "HE" when item.Situacao == "1" => " (aguardando adjudicação)",
            "AE" => " (aguardando homologação)",
            _ => "",
        };
        if (inativa is not null) return inativa + complemento;

        return item.Fase switch
        {
            null => item.Situacao switch { null => null, "1" => "Ativo", var s => $"Situação {s}" },
            // Antes da seleção de fornecedores.
            "AS" => "Aguardando abertura da sessão pública",
            "AP" => "Pendente da análise de propostas",
            "F" => "Aguardando disputa",
            "AA" => "Aguardando abertura",
            "LS" => "Abertura suspensa",
            "LA" => "Etapa aberta",
            "LF" => "Etapa fechada",
            "AL" => "Etapa aberta (aleatório)",
            "FE" => "Aguardando encerramento",
            "RA" => "Aguardando decisão sobre reinício",
            "AF" => "Aguardando disputa fechada",
            "AM" => "Aguardando desempate ME/EPP",
            "DM" => "Em desempate ME/EPP",
            "A7" => "Aguardando desempate 7174",
            "D7" => "Em desempate 7174",
            "DF" => "Em disputa final",
            // Seleção de fornecedores.
            "B3" => "Aguardando decisão sobre item de cota",
            "JT" => "Aguardando julgamento de técnica",
            "E" => "Aguardando julgamento",
            "JE" => "Aguardando habilitação",
            "PR" => "Aguardando reinício do julgamento/habilitação",
            "JR" => "Reaberto para julgamento/habilitação",
            "PE" or "HE" or "AR" or "AC" or "D1" or "D2" => "Julgado e habilitado" + complemento,
            "AE" => "Adjudicado" + complemento,
            var fase => $"Fase {fase}",
        };
    }

    /// <summary>Cor do selo: verde homologado, vermelho encerrado sem resultado, amarelo prazo recursal
    /// aberto (é quando a empresa precisa agir), cinza o resto.</summary>
    public static string ClasseSelo(ProcessItem item) =>
        item.Homologado ? "bg-success"
        : Inativa(item.Situacao) is not null ? "bg-danger"
        : item.Fase is "AR" or "AC" ? "bg-warning text-dark"
        : "bg-secondary";

    public static string BeneficioMeEpp(ProcessItem item) =>
        item.TipoTratamentoDiferenciadoMeEpp switch
        {
            _ when item.ParticipacaoExclusivaMeEpp => "Participação exclusiva ME/EPP",
            null or "0" => "Nenhum",
            "1" => "Exclusividade ME/EPP",
            "2" => "Subcontratação ME/EPP",
            "3" => "Cota reservada ME/EPP",
            "9" => "Sem benefícios ME/EPP",
            var codigo => $"Código {codigo}",
        };

    /// <summary>"Com margem de preferência (CICS)", como no portal; nulo quando não se aplica.</summary>
    public static string? MargemPreferencia(ProcessItem item) =>
        !item.UtilizaMargemPreferencia ? null
        : "Com margem de preferência" + item.ResolucaoMargemPreferencia switch
        {
            null => "",
            "1" => " (CIIA-PAC)",
            "2" => " (CICS)",
            var codigo => $" (resolução {codigo})",
        };

    private static string? Inativa(string? situacao) => situacao switch
    {
        "2" => "Cancelado",
        "3" or "13" => "Anulado",
        "4" or "14" => "Revogado",
        "5" => "Suspenso",
        "6" => "Deserto",
        "7" => "Fracassado na análise",
        "8" => "Fracassado",
        "9" => "Fracassado na disputa",
        _ => null,
    };
}

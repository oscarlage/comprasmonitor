namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Catálogo de eventos padrão semeado para toda empresa nova (ver migration
/// SeedAlertRules e Pages/Account/Signup). Editável por empresa depois — isto é só o
/// ponto de partida. Severidade baixa nunca gera alert_deliveries (regra do motor de
/// eventos, ainda não implementado): fica só como contador de novidade no dashboard.
/// </summary>
public static class DefaultAlertRules
{
    public sealed record Definition(
        string Evento,
        AlertSeverity Severidade,
        bool NotificarVendedor,
        bool NotificarGerente,
        string[] Canais,
        bool IgnoraSilencio);

    public static readonly IReadOnlyList<Definition> Catalog =
    [
        new("convocacao_dirigida", AlertSeverity.Critico, true, true, ["telegram", "email"], true),
        new("mencao_empresa", AlertSeverity.Critico, true, true, ["sistema", "telegram", "email"], true),
        new("palavra_chave_processo", AlertSeverity.Medio, true, false, ["sistema", "telegram"], false),
        new("prazo_proximo", AlertSeverity.Critico, true, true, ["telegram", "email"], true),
        new("mensagem_dirigida", AlertSeverity.Alto, true, true, ["telegram", "email"], false),
        new("nossa_desclassificacao", AlertSeverity.Alto, true, true, ["telegram", "email"], false),
        new("mudanca_fase", AlertSeverity.Alto, true, false, ["telegram", "email"], false),
        new("nossa_classificacao_mudou", AlertSeverity.Medio, true, false, ["telegram"], false),
        new("concorrente_desclassificado", AlertSeverity.Medio, true, false, ["telegram"], false),
        new("novo_informativo", AlertSeverity.Medio, true, false, ["telegram"], false),
        new("certame_homologado", AlertSeverity.Medio, true, false, ["telegram"], false),
        new("oportunidade_relevante", AlertSeverity.Alto, true, true, ["sistema", "telegram", "email"], false),
        new("mensagem_geral", AlertSeverity.Baixo, false, false, [], false),
        new("proposta_atualizada", AlertSeverity.Baixo, false, false, [], false),
    ];
}

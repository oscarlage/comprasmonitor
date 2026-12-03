namespace ComprasMonitor.Domain.Entities;

public enum OpportunityDecisionType
{
    Participar,
    NaoParticipar,
    /// <summary>Ainda sem decisão: a empresa está buscando apoio do fabricante. Sai da fila de
    /// pendentes (e dos alertas) e fica na aba "Em análise" até virar Participar ou Não participar.</summary>
    EmAnalise
}

/// <summary>
/// Decisão da empresa sobre uma oportunidade forte (ver tela /Oportunidades/Fortes). Oportunidades
/// são globais; a decisão é por empresa (RLS). "Participar" também cria o processo monitorado —
/// esta linha só registra quem decidiu e quando, e tira a oportunidade da fila de pendentes.
/// </summary>
public sealed class OpportunityDecision
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }

    public Guid OpportunityId { get; set; }
    public Opportunity? Opportunity { get; set; }

    public OpportunityDecisionType Decision { get; set; }

    public Guid? DecidedByUserId { get; set; }
    public User? DecidedByUser { get; set; }
    public DateTimeOffset DecidedAt { get; set; }
}

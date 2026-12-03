using System.Security.Cryptography;
using System.Text;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities;

/// <summary>
/// Calcula os hashes usados pelo OpportunitySyncService para saber se algo mudou sem comparar
/// campo a campo em toda execução, e produz os OpportunityChangeEvent quando o RawHash difere
/// entre coletas. Uma oportunidade sem alteração entre ciclos nunca gera evento (ver spec "não
/// alertar repetidamente").
/// </summary>
public static class ChangeDetector
{
    /// <summary>Hash de tudo que a spec pede para monitorar (status, objeto, descrição, datas,
    /// documentos, itens — ver §20). Precisa cobrir itens/documentos também: uma oportunidade
    /// cujo status/objeto não mudou mas cujos itens mudaram (ex.: quantidade revisada) ainda é
    /// uma mudança relevante e não pode passar despercebida pelo "fast path" de RawHash igual.</summary>
    public static string ComputeRawHash(NormalizedOpportunity opportunity) => Sha256(string.Join('|',
        opportunity.Status, opportunity.Object, opportunity.Title, opportunity.Modality, opportunity.ProcessType,
        opportunity.BuyerEntity, opportunity.BuyerUnit,
        opportunity.ProposalStartAt?.ToString("o"), opportunity.ProposalEndAt?.ToString("o"),
        opportunity.SessionAt?.ToString("o"), opportunity.PublishedAt?.ToString("o"),
        string.Join(';', opportunity.Items.Select(i => $"{i.Number}:{i.Description}:{i.Quantity}:{i.Unit}")),
        string.Join(';', opportunity.Documents.Select(d => $"{d.Name}:{d.Url}")))
        // Só entra quando informada (PNCP): não muda o hash das oportunidades dos murais.
        + (opportunity.Sphere is { } sphere ? $"|{sphere}" : "")
        + (opportunity.City is { } city ? $"|{opportunity.Uf}|{city}" : ""));

    /// <summary>Hash só do que entra na classificação — usado para evitar recalcular score
    /// quando nada relevante mudou (ex.: só o status mudou, mas o objeto/itens são os mesmos).</summary>
    public static string ComputeContentHash(NormalizedOpportunity opportunity) => Sha256(string.Join('|',
        opportunity.Title, opportunity.Object, opportunity.Description,
        string.Join(';', opportunity.Items.Select(i => i.Description)),
        string.Join(';', opportunity.Documents.Select(d => d.Name))));

    public static List<OpportunityChangeEvent> Detect(Opportunity existing, NormalizedOpportunity incoming, DateTimeOffset detectedAt)
    {
        var events = new List<OpportunityChangeEvent>();

        void AddIfChanged(OpportunityChangeEventType type, string field, string? oldValue, string? newValue)
        {
            if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
                events.Add(new OpportunityChangeEvent
                {
                    Id = Guid.NewGuid(),
                    EventType = type,
                    Field = field,
                    OldValue = oldValue,
                    NewValue = newValue,
                    DetectedAt = detectedAt
                });
        }

        AddIfChanged(OpportunityChangeEventType.StatusChanged, nameof(Opportunity.Status), existing.Status, incoming.Status);
        AddIfChanged(OpportunityChangeEventType.ObjectChanged, nameof(Opportunity.Object), existing.Object, incoming.Object);
        AddIfChanged(OpportunityChangeEventType.DateChanged, nameof(Opportunity.ProposalStartAt),
            existing.ProposalStartAt?.ToString("o"), incoming.ProposalStartAt?.ToString("o"));
        AddIfChanged(OpportunityChangeEventType.DateChanged, nameof(Opportunity.ProposalEndAt),
            existing.ProposalEndAt?.ToString("o"), incoming.ProposalEndAt?.ToString("o"));
        AddIfChanged(OpportunityChangeEventType.DateChanged, nameof(Opportunity.SessionAt),
            existing.SessionAt?.ToString("o"), incoming.SessionAt?.ToString("o"));

        return events;
    }

    private static string Sha256(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexStringLower(bytes);
    }
}

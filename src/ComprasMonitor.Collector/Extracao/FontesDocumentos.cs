using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Extracao;

public sealed record FonteDocumento(string Nome, string Url);

public interface IFontesDocumentos
{
    Task<IReadOnlyList<FonteDocumento>> ListarAsync(Opportunity oportunidade, CancellationToken ct);
}

/// <summary>
/// Onde estão os documentos de uma oportunidade, por prioridade: (1) API oficial do PNCP
/// (/api/pncp/v1/orgaos/{cnpj}/compras/{ano}/{seq}/arquivos — mesma rota já usada por
/// <see cref="PncpClient.GetArquivosAsync"/>, confirmada em 30/10/2026: devolve título, tipo e
/// URL; o download responde 200 octet-stream com o nome no Content-Disposition); (2) os links
/// de documento que o conector gravou em <see cref="OpportunityDocument"/>. Edital e termo de
/// referência vêm primeiro, pois concentram os contatos.
/// </summary>
public sealed class FontesDocumentos(PncpClient pncp) : IFontesDocumentos
{
    public async Task<IReadOnlyList<FonteDocumento>> ListarAsync(Opportunity oportunidade, CancellationToken ct)
    {
        var fontes = new List<FonteDocumento>();
        if (oportunidade.Connector == ConnectorIds.PncpApi && PncpId(oportunidade.ExternalId))
        {
            foreach (var a in await pncp.GetArquivosAsync(oportunidade.ExternalId, ct))
                fontes.Add(new FonteDocumento(a.Titulo ?? a.TipoDocumentoNome ?? "Documento PNCP", a.Url!));
        }
        fontes.AddRange(oportunidade.Documents.Select(d => new FonteDocumento(d.Name, d.Url)));

        return fontes
            .DistinctBy(f => f.Url)
            .OrderBy(f => Prioridade(f.Nome))
            .ToList();
    }

    public static int Prioridade(string nome)
    {
        var n = KeywordNormalizer.Normalize(nome);
        if (n.Contains("edital")) return 0;
        if (n.Contains("termo de referencia") || n.StartsWith("tr ") || n.Contains("projeto basico")) return 1;
        if (n.Contains("anexo")) return 2;
        return 3;
    }

    private static bool PncpId(string id)
    {
        try { PncpClient.Identity(id); return true; }
        catch (Exception) { return false; }
    }
}

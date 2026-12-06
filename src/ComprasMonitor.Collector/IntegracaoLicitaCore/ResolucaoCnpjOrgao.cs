using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

public sealed record CnpjResolvido(string Cnpj, string Fonte);

/// <summary>Um órgão a resolver. <see cref="Chave"/> só identifica a entrada no resultado (id da oportunidade ou do processo).</summary>
public sealed record EntradaOrgao(Guid Chave, string? Portal, string? ExternalId, string? PncpId, Guid? OportunidadeId, string OrgaoChave);

/// <summary>
/// CNPJ do órgão (decisão O7: sem CNPJ válido nada vai ao LicitaCore). Fontes, na ordem, aceitando só valor com DV
/// válido: PNCP (prefixo do id), informado pela empresa, extração do edital, cadastro de órgãos (leitura do global).
/// O valor informado vem antes da extração: é a escolha explícita do usuário e corrige uma extração errada só
/// para aquela empresa. Resolve em lote, sem chamada externa.
/// </summary>
public static class ResolucaoCnpjOrgao
{
    public const string FontePncp = "pncp", FonteInformado = "informado", FonteExtracao = "extracao", FonteOrgaoColetado = "orgao_coletado";

    /// <summary>Chave estável do órgão no portal: portal|uf|nome normalizado (minúsculas, sem acento).</summary>
    public static string ChaveOrgao(string? portal, string? uf, string? nome)
    {
        var chave = $"{portal ?? "-"}|{(string.IsNullOrWhiteSpace(uf) ? "-" : uf.Trim().ToLowerInvariant())}|{KeywordNormalizer.Normalize(nome)}";
        return chave.Length <= 300 ? chave : chave[..300];
    }

    /// <summary>Prefixo de 14 dígitos de um id PNCP ({cnpj}-1-{seq}/{ano}) com DV válido; nulo se não for PNCP.</summary>
    public static string? CnpjDoPncpId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        try
        {
            var cnpj = PncpClient.Identity(id.Trim()).Cnpj;
            return Cnpj.Valido(cnpj) ? Cnpj.Normalizar(cnpj) : null;
        }
        catch (System.ComponentModel.DataAnnotations.ValidationException)
        {
            return null;
        }
    }

    /// <summary>Portal do processo: a primeira fonte, a oportunidade do conector ou, sem nenhuma, PNCP/Compras.gov pelo id.</summary>
    public static string PortalDe(ContextoProcesso c) =>
        c.Fontes.FirstOrDefault()?.Portal ?? c.Oportunidade?.Portal
        ?? (!string.IsNullOrEmpty(c.Processo.PncpId) ? PortalIds.Pncp : PortalIds.ComprasGov);

    public static string OrgaoNomeDe(ContextoProcesso c) => c.Oportunidade?.BuyerEntity ?? c.Processo.OrgaoNome ?? "";

    /// <summary>Chave do órgão de um processo: a mesma no Participar e na migração, para o CNPJ informado valer nos dois.</summary>
    public static string ChaveOrgaoDe(ContextoProcesso c) => ChaveOrgao(PortalDe(c), c.Oportunidade?.Uf ?? c.Processo.PncpUf, OrgaoNomeDe(c));

    public static EntradaOrgao EntradaDe(Guid chave, ContextoProcesso c, Guid? opportunityId, string orgaoChave) =>
        new(chave, c.Fontes.FirstOrDefault()?.Portal, c.Fontes.FirstOrDefault()?.ExternalProcessId, c.Processo.PncpId,
            c.Oportunidade?.Id ?? opportunityId, orgaoChave);

    public static EntradaOrgao EntradaDeOportunidade(Opportunity o) =>
        new(o.Id, o.Portal, o.ExternalId, o.Portal == PortalIds.Pncp ? o.ExternalId : null, o.Id, ChaveOrgao(o.Portal, o.Uf, o.BuyerEntity));

    public static async Task<Dictionary<Guid, CnpjResolvido>> ResolverAsync(
        ComprasMonitorDbContext db, IReadOnlyCollection<EntradaOrgao> entradas, CancellationToken ct)
    {
        var resultado = new Dictionary<Guid, CnpjResolvido>();
        if (entradas.Count == 0)
            return resultado;

        var chaves = entradas.Select(e => e.OrgaoChave).Distinct().ToList();
        var informados = await db.CnpjsOrgaosInformados.AsNoTracking()
            .Where(c => chaves.Contains(c.OrgaoChave))
            .ToDictionaryAsync(c => c.OrgaoChave, c => c.Cnpj, ct);

        var oportunidades = entradas.Where(e => e.OportunidadeId != null).Select(e => e.OportunidadeId!.Value).Distinct().ToList();
        var extraidos = new Dictionary<Guid, string>();
        var coletados = new Dictionary<Guid, string>();
        if (oportunidades.Count > 0)
        {
            var extracoes = await db.ExtracoesEditais.AsNoTracking()
                .Where(x => oportunidades.Contains(x.OpportunityId) && x.ConcluidaEm != null && x.OrgaoCnpj != null)
                .OrderByDescending(x => x.ConcluidaEm)
                .Select(x => new { x.OpportunityId, x.OrgaoCnpj })
                .ToListAsync(ct);
            foreach (var x in extracoes)
                if (!extraidos.ContainsKey(x.OpportunityId) && Cnpj.Valido(x.OrgaoCnpj))
                    extraidos[x.OpportunityId] = Cnpj.Normalizar(x.OrgaoCnpj);

            var origens = await db.OrigensContatosOrgaos.AsNoTracking()
                .Where(o => oportunidades.Contains(o.OportunidadeId))
                .Select(o => new { o.OportunidadeId, o.Contato!.Orgao!.Cnpj })
                .Distinct()
                .ToListAsync(ct);
            foreach (var o in origens.OrderBy(o => o.Cnpj, StringComparer.Ordinal))
                if (!coletados.ContainsKey(o.OportunidadeId) && Cnpj.Valido(o.Cnpj))
                    coletados[o.OportunidadeId] = Cnpj.Normalizar(o.Cnpj);
        }

        foreach (var e in entradas)
        {
            if (CnpjDoPncpId(e.PncpId ?? (e.Portal == PortalIds.Pncp ? e.ExternalId : null)) is { } pncp)
                resultado[e.Chave] = new(pncp, FontePncp);
            else if (informados.TryGetValue(e.OrgaoChave, out var informado) && Cnpj.Valido(informado))
                resultado[e.Chave] = new(Cnpj.Normalizar(informado), FonteInformado);
            else if (e.OportunidadeId is { } oid && extraidos.TryGetValue(oid, out var extraido))
                resultado[e.Chave] = new(extraido, FonteExtracao);
            else if (e.OportunidadeId is { } oid2 && coletados.TryGetValue(oid2, out var coletado))
                resultado[e.Chave] = new(coletado, FonteOrgaoColetado);
        }
        return resultado;
    }

    /// <summary>
    /// Grava o CNPJ informado pela empresa para o órgão e libera os acompanhamentos ainda não entregues do mesmo órgão
    /// (Requer CNPJ, Pendente, Falha e Revisão voltam para Pendente com o novo CNPJ). Valor com DV inválido recusa
    /// sem gravar nada. Só toca na empresa do contexto (query filter); nunca no cadastro global de órgãos.
    /// </summary>
    public static async Task<(bool Ok, string? Erro, int Liberados)> InformarAsync(
        ComprasMonitorDbContext db, Guid companyId, Guid? userId, string orgaoChave, string orgaoNome, string? cnpjTexto,
        DateTimeOffset agora, CancellationToken ct)
    {
        var cnpj = Cnpj.Normalizar(cnpjTexto);
        if (!Cnpj.Valido(cnpj))
            return (false, "CNPJ inválido", 0);

        var registro = await db.CnpjsOrgaosInformados.FirstOrDefaultAsync(c => c.OrgaoChave == orgaoChave, ct);
        if (registro is null)
        {
            db.CnpjsOrgaosInformados.Add(new CnpjOrgaoInformado
            {
                Id = Guid.NewGuid(), CompanyId = companyId, OrgaoChave = orgaoChave,
                OrgaoNome = orgaoNome.Length <= 300 ? orgaoNome : orgaoNome[..300],
                Cnpj = cnpj, InformadoPorUserId = userId, InformadoEm = agora, AtualizadoEm = agora,
            });
        }
        else
        {
            registro.Cnpj = cnpj;
            registro.InformadoPorUserId = userId;
            registro.AtualizadoEm = agora;
        }
        await db.SaveChangesAsync(ct);

        var liberados = await db.AcompanhamentosLicitaCore
            .Where(a => a.OrgaoChave == orgaoChave && a.Estado == EstadoAcompanhamento.Ativo
                && (a.EnvioCriacao == SituacaoEnvioCriacao.RequerCnpj || a.EnvioCriacao == SituacaoEnvioCriacao.Pendente
                    || a.EnvioCriacao == SituacaoEnvioCriacao.Falha || a.EnvioCriacao == SituacaoEnvioCriacao.Revisao))
            .ExecuteUpdateAsync(u => u
                .SetProperty(a => a.OrgaoCnpj, cnpj)
                .SetProperty(a => a.OrgaoCnpjFonte, FonteInformado)
                .SetProperty(a => a.EnvioCriacao, SituacaoEnvioCriacao.Pendente)
                .SetProperty(a => a.Tentativas, 0)
                .SetProperty(a => a.ProximaTentativaEm, (DateTimeOffset?)null)
                .SetProperty(a => a.PrimeiraFalhaTransitoriaEm, (DateTimeOffset?)null)
                .SetProperty(a => a.Erro, (string?)null)
                .SetProperty(a => a.AtualizadoEm, agora), ct);
        return (true, null, liberados);
    }
}

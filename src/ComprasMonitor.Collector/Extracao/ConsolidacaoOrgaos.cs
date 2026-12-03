using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ComprasMonitor.Collector.Extracao;

/// <summary>
/// Leva o resultado de cada extração concluída para o cadastro de órgãos (<see cref="OrgaoColetado"/>):
/// um órgão por CNPJ e, dentro dele, um contato por chave normalizada, com uma origem por edital.
/// Entra só o que vai para os destinos: dado do órgão (não de terceiro), não inválido e com
/// confiança mínima de <see cref="PayloadLicitaCore.ConfiancaMinima"/>. Reprocessar o mesmo edital
/// não duplica (a origem é única por contato e extração). Extração sem CNPJ válido é só marcada:
/// sem CNPJ não há como saber de qual órgão é o dado.
/// </summary>
public static class ConsolidacaoOrgaos
{
    private static readonly SituacaoExtracao[] Concluidas =
        [SituacaoExtracao.DadosEncontrados, SituacaoExtracao.NenhumDadoAdicional, SituacaoExtracao.Parcial];

    public static async Task<int> ConsolidarPendentesAsync(ComprasMonitorDbContext db, int limite, DateTimeOffset agora, ILogger logger, CancellationToken ct)
    {
        var pendentes = await db.ExtracoesEditais
            .Include(e => e.Opportunity)
            .Where(e => e.ConsolidadaEm == null && e.ConcluidaEm != null && Concluidas.Contains(e.Situacao))
            .OrderBy(e => e.ConcluidaEm)
            .Take(limite)
            .ToListAsync(ct);

        foreach (var ext in pendentes)
        {
            try
            {
                await ConsolidarAsync(db, ext, agora, ct);
                ext.ConsolidadaEm = agora;
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Falha isolada: descarta o que ficou pela metade e marca a extração, para ela não
                // travar o lote a cada ciclo. Reprocessar o edital tenta de novo.
                logger.LogError(ex, "Extração {ExtracaoId}: falha ao consolidar no cadastro de órgãos", ext.Id);
                db.ChangeTracker.Clear();
                await db.ExtracoesEditais.Where(e => e.Id == ext.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(e => e.ConsolidadaEm, agora), ct);
            }
        }
        return pendentes.Count;
    }

    private static async Task ConsolidarAsync(ComprasMonitorDbContext db, ExtracaoEdital ext, DateTimeOffset agora, CancellationToken ct)
    {
        if (ext.OrgaoCnpj is null || !Cnpj.Valido(ext.OrgaoCnpj)) return;

        var dados = await db.DadosExtraidos.AsNoTracking()
            .Where(d => d.ExtracaoId == ext.Id && d.Vinculo == VinculoDado.Orgao
                && d.Validacao != ValidacaoDado.Invalido && d.Confianca >= PayloadLicitaCore.ConfiancaMinima)
            .ToListAsync(ct);

        var opp = ext.Opportunity;
        var orgao = await db.OrgaosColetados.Include(o => o.Contatos).FirstOrDefaultAsync(o => o.Cnpj == ext.OrgaoCnpj, ct);
        if (orgao is null)
        {
            orgao = new OrgaoColetado
            {
                Id = Guid.NewGuid(), Cnpj = ext.OrgaoCnpj, Nome = Limitar(opp?.BuyerEntity ?? ext.OrgaoCnpj, 300),
                PrimeiraColetaEm = agora,
            };
            db.OrgaosColetados.Add(orgao);
        }

        // Dados mais recentes do portal prevalecem; "não identificado" nunca apaga o que já se sabe.
        if (!string.IsNullOrWhiteSpace(opp?.BuyerEntity)) orgao.Nome = Limitar(opp.BuyerEntity.Trim(), 300);
        orgao.Uf = opp?.Uf ?? orgao.Uf;
        orgao.Municipio = opp?.City ?? orgao.Municipio;
        if (ext.Esfera != EsferaAdministrativa.NaoIdentificada) orgao.Esfera = ext.Esfera;
        if (ext.Natureza != NaturezaJuridica.NaoIdentificada) orgao.Natureza = ext.Natureza;
        var regime = ext.RegimeDeclarado != RegimeJuridico.NaoIdentificado ? ext.RegimeDeclarado : ext.RegimeEsperado;
        if (regime != RegimeJuridico.NaoIdentificado) orgao.Regime = regime;
        orgao.UltimaColetaEm = agora;

        // Reprocessamento do mesmo edital: os contatos que já têm origem dele não contam de novo.
        var origensJaGravadas = await db.OrigensContatosOrgaos
            .Where(o => o.ExtracaoId == ext.Id && o.Contato!.OrgaoId == orgao.Id)
            .Select(o => o.ContatoId).ToHashSetAsync(ct);
        if (origensJaGravadas.Count == 0) orgao.QtdEditais++;

        foreach (var grupo in dados.Select(d => (Dado: d, Tipo: Tipo(d.Tipo)))
                     .Where(x => x.Tipo is not null)
                     .GroupBy(x => (x.Tipo!.Value, Chave(x.Tipo!.Value, x.Dado))))
        {
            var (tipo, chave) = grupo.Key;
            if (chave.Length == 0) continue;
            var melhor = grupo.MaxBy(x => x.Dado.Confianca).Dado;

            var contato = orgao.Contatos.FirstOrDefault(c => c.Tipo == tipo && c.Chave == chave);
            if (contato is null)
            {
                contato = new ContatoOrgao
                {
                    Id = Guid.NewGuid(), OrgaoId = orgao.Id, Tipo = tipo, Chave = chave,
                    Valor = Valor(tipo, melhor), PrimeiraVezEm = agora,
                };
                orgao.Contatos.Add(contato);
                db.ContatosOrgaos.Add(contato);
            }
            else if (origensJaGravadas.Contains(contato.Id))
                continue;

            if (melhor.Confianca >= contato.ConfiancaMaxima)
            {
                contato.ConfiancaMaxima = melhor.Confianca;
                contato.Valor = Valor(tipo, melhor);
            }
            if (!string.IsNullOrWhiteSpace(melhor.Papel)) contato.Papel = melhor.Papel;
            contato.QtdEditais++;
            contato.UltimaVezEm = agora;
            db.OrigensContatosOrgaos.Add(new OrigemContatoOrgao
            {
                Id = Guid.NewGuid(), ContatoId = contato.Id, ExtracaoId = ext.Id, OportunidadeId = ext.OpportunityId,
                DocumentoNome = melhor.DocumentoNome, DocumentoUrl = melhor.DocumentoUrl, Pagina = melhor.Pagina,
                Trecho = melhor.Trecho, Confianca = melhor.Confianca, Metodo = melhor.Metodo, ColetadoEm = melhor.ColetadoEm,
            });
        }
    }

    private static TipoContatoOrgao? Tipo(TipoDado tipo) => tipo switch
    {
        TipoDado.Email => TipoContatoOrgao.Email,
        TipoDado.Telefone => TipoContatoOrgao.Telefone,
        TipoDado.Responsavel => TipoContatoOrgao.Responsavel,
        TipoDado.Unidade => TipoContatoOrgao.Unidade,
        TipoDado.Site => TipoContatoOrgao.Site,
        TipoDado.Endereco => TipoContatoOrgao.Endereco,
        _ => null
    };

    /// <summary>Chave de deduplicação dentro do órgão.</summary>
    public static string Chave(TipoContatoOrgao tipo, DadoExtraido d) => tipo switch
    {
        TipoContatoOrgao.Email => d.ValorNormalizado.Trim().ToLowerInvariant(),
        TipoContatoOrgao.Telefone => new string(d.ValorNormalizado.Where(char.IsAsciiDigit).ToArray()),
        TipoContatoOrgao.Site => d.ValorNormalizado.Trim().ToLowerInvariant().TrimEnd('/'),
        _ => Limitar(KeywordNormalizer.Normalize(d.ValorNormalizado), 300)
    };

    private static string Valor(TipoContatoOrgao tipo, DadoExtraido d) =>
        Limitar(tipo == TipoContatoOrgao.Unidade ? d.ValorOriginal.Trim() : d.ValorNormalizado.Trim(), 300);

    private static string Limitar(string s, int max) => s.Length <= max ? s : s[..max];
}

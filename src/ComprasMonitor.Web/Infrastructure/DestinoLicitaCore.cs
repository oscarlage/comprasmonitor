using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Conferência comum às telas administrativas que falam com o LicitaCore sem depender de LICITACORE_PROCESSOS_ATIVO
/// (teste de integração e simulação da migração): fora de demonstração/trial, LicitaCore vinculado no espelho do
/// BillingCore e credenciais configuradas. Devolve o destino (tenant do LicitaCore) ou a explicação do bloqueio.
/// </summary>
public static class DestinoLicitaCore
{
    public static async Task<(string? Erro, DestinoEntrega? Destino)> PrepararAsync(
        ComprasMonitorDbContext db, Guid companyId, bool trial, ExtracaoOptions extracao, CancellationToken ct)
    {
        if (trial)
            return ("Acesso de demonstração: somente leitura.", null);
        var empresa = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == companyId, ct);
        if (empresa is null || empresa.DemoOfCompanyId is not null)
            return ("Empresas de demonstração não usam o LicitaCore.", null);
        var assinatura = await db.AssinaturasEmpresas.AsNoTracking().FirstOrDefaultAsync(ct);
        var destino = assinatura is not null && DestinosEntrega.Ativa(assinatura) ? DestinosEntrega.Escolher(assinatura) : null;
        if (destino is null || destino.Sistema != DestinosEntrega.LicitaCore)
            return (OportunidadeParticipar.MensagemSemLicitaCore, null);
        if (!extracao.LicitaCoreConfigurado)
            return ("A integração com o LicitaCore não está configurada neste ambiente.", null);
        return (null, destino);
    }
}

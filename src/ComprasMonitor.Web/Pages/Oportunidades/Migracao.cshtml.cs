using System.Security.Claims;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Collector.IntegracaoLicitaCore;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ComprasMonitor.Web.Pages.Oportunidades;

/// <summary>
/// F3: migração dos processos em andamento da empresa para o LicitaCore. Primeiro a simulação (não grava nada aqui
/// nem lá e funciona com LICITACORE_PROCESSOS_ATIVO desligada); depois, só com a variável ligada e confirmação
/// explícita, a execução real, que cria os acompanhamentos e envia pelo mesmo caminho do Participar. As regras ficam
/// em <see cref="MigracaoProcessos"/>; a tela só apresenta. Só administrador, fora de demonstração/trial.
/// </summary>
[Authorize(Roles = "Admin")]
public class MigracaoModel(
    ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany, AcompanhamentoOptions opcoes, ExtracaoOptions extracao,
    IHttpClientFactory httpFactory, ILogger<MigracaoModel> logger) : PageModel
{
    /// <summary>
    /// Teto da simulação (uma chamada por processo com CNPJ); o que passar aparece como "não simulado". Fica abaixo do
    /// proxy_read_timeout padrão (60 s) do nginx na frente, para a resposta chegar antes de o proxy cortar.
    /// </summary>
    public static readonly TimeSpan OrcamentoSimulacao = TimeSpan.FromSeconds(45);
    /// <summary>Teto do envio imediato na execução; o resto fica com o serviço de fundo.</summary>
    public static readonly TimeSpan OrcamentoEnvio = TimeSpan.FromSeconds(30);

    [BindProperty] public List<Guid> Ignorar { get; set; } = [];
    /// <summary>Processos que estavam na simulação conferida: a execução só migra a interseção com os elegíveis de agora.</summary>
    [BindProperty] public List<Guid> Exibidos { get; set; } = [];
    [BindProperty] public bool Confirmo { get; set; }

    public bool Integra => opcoes.Ativo;
    public string? Bloqueio { get; set; }
    public string? Tenant { get; set; }
    public SimulacaoMigracao? Simulacao { get; set; }
    public ResumoMigracao? Resumo { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        var (erro, destino) = await PrepararAsync(ct);
        Bloqueio = erro;
        Tenant = destino?.LocalTenantId;
    }

    public async Task<IActionResult> OnPostSimularAsync(CancellationToken ct)
    {
        var (erro, destino) = await PrepararAsync(ct);
        Bloqueio = erro;
        Tenant = destino?.LocalTenantId;
        if (erro is not null || destino is null)
            return Page();
        var clientes = ClientesLicitaCore.Criar(httpFactory.CreateClient(LicitaCoreClient.HttpClientName), extracao);
        Simulacao = await new MigracaoProcessos(opcoes, logger)
            .SimularAsync(db, currentCompany.CompanyId, destino.LocalTenantId, clientes?.Criacao, OrcamentoSimulacao, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostExecutarAsync(CancellationToken ct)
    {
        var (erro, destino) = await PrepararAsync(ct);
        Bloqueio = erro;
        Tenant = destino?.LocalTenantId;
        if (erro is not null || destino is null)
            return Page();
        if (!opcoes.Ativo)
        {
            Bloqueio = "O envio ao LicitaCore está desligado (LICITACORE_PROCESSOS_ATIVO). Só a simulação está disponível.";
            return Page();
        }
        if (!Confirmo)
        {
            TempData["Erro"] = "Marque a confirmação para executar a migração.";
            return RedirectToPage();
        }
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Forbid();

        var clientes = ClientesLicitaCore.Criar(httpFactory.CreateClient(LicitaCoreClient.HttpClientName), extracao);
        Resumo = await new MigracaoProcessos(opcoes, logger).ExecutarAsync(
            db, currentCompany.CompanyId, destino.LocalTenantId, userId, Ignorar, clientes?.Criacao, extracao.Ativa,
            DateTimeOffset.UtcNow, OrcamentoEnvio, ct, exibidos: Exibidos);
        return Page();
    }

    private Task<(string? Erro, DestinoEntrega? Destino)> PrepararAsync(CancellationToken ct) =>
        DestinoLicitaCore.PrepararAsync(db, currentCompany.CompanyId, User.HasClaim(c => c.Type == AppClaimTypes.TrialExpiresAt), extracao, ct);

    public static string Rotulo(SituacaoLinhaMigracao s) => s switch
    {
        SituacaoLinhaMigracao.RequerCnpj => "Requer CNPJ",
        SituacaoLinhaMigracao.Simulado => "Seria criada",
        SituacaoLinhaMigracao.FalhaSimulacao => "Recusada na simulação",
        SituacaoLinhaMigracao.NaoSimulado => "Não simulado",
        SituacaoLinhaMigracao.JaAcompanhado => "Já acompanhado",
        _ => s.ToString(),
    };

    /// <summary>Acompanhamento existente: encerrado mostra o motivo (desfeito, prazo, oportunidade encerrada/excluída).</summary>
    public static string RotuloExistente(LinhaMigracao l) => l.EstadoExistente == EstadoAcompanhamento.Encerrado
        ? "Encerrado" + (l.MotivoEncerramentoExistente switch
        {
            "desfeito" => " (participação desfeita)",
            "prazo" => " (prazo de acompanhamento)",
            "oportunidade_encerrada" => " (oportunidade encerrada no LicitaCore)",
            "oportunidade_excluida" => " (oportunidade excluída no LicitaCore)",
            null => "",
            var m => $" ({m})",
        })
        : l.AcompanhamentoExistente is { } envio ? EnviosModel.Rotulo(envio) : "";

    public static string RotuloOrigem(string? origem) => origem switch
    {
        "vendedor_processo" => "vendedor do processo",
        "solicitante" => "solicitante",
        "gerente_comercial" => "gerente comercial",
        "nenhum" => "nenhum",
        null => "",
        _ => origem,
    };
}

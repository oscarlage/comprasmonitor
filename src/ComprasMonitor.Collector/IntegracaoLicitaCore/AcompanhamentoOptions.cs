using Microsoft.Extensions.Configuration;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

/// <summary>
/// Configuração do Participar -> LicitaCore (variáveis de ambiente / web.env). <see cref="Ativo"/> é a chave
/// GLOBAL de rollout (LICITACORE_PROCESSOS_ATIVO, padrão desligado): desligada, o Participar segue o fluxo
/// antigo (criar Process e abrir Processos) e o serviço de fundo não roda. As credenciais do LicitaCore são as
/// mesmas da entrega de órgãos (<c>ExtracaoOptions</c>) — nada de segredo aqui.
/// </summary>
public sealed record AcompanhamentoOptions(
    bool Ativo,
    int DiasAposEncerramento,
    int EsperaExtracaoMinutos,
    int TimeoutParticiparSegundos,
    int JanelaRetentativaDias)
{
    public static readonly AcompanhamentoOptions Desligado = new(false, 90, 30, 8, 7);

    public static AcompanhamentoOptions From(IConfiguration config) => new(
        Ativo: bool.TryParse(config["LICITACORE_PROCESSOS_ATIVO"], out var ativo) && ativo,
        DiasAposEncerramento: Inteiro(config["ACOMPANHAMENTO_DIAS_APOS_ENCERRAMENTO"], 90, 1, 3650),
        EsperaExtracaoMinutos: Inteiro(config["LICITACORE_ESPERA_EXTRACAO_MINUTOS"], 30, 0, 1440),
        TimeoutParticiparSegundos: Inteiro(config["LICITACORE_TIMEOUT_PARTICIPAR_SEGUNDOS"], 8, 1, 60),
        JanelaRetentativaDias: Inteiro(config["LICITACORE_JANELA_RETENTATIVA_DIAS"], 7, 1, 60));

    private static int Inteiro(string? valor, int padrao, int min, int max) =>
        int.TryParse(valor, out var v) ? Math.Clamp(v, min, max) : padrao;
}

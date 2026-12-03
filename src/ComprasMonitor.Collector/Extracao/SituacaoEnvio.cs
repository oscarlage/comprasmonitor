using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Extracao;

/// <summary>Como um órgão coletado está em relação ao envio ao destino integrado (LicitaCore ou ARP Mailer).</summary>
public enum EstadoEnvio
{
    Entregue,
    NaFila,
    Falha,
    Revisao,
    NaoEnviado
}

/// <summary>
/// Explica, para a tela de envios, em que pé está cada órgão e por que ainda não chegou ao destino.
/// Lê o mesmo estado que <see cref="EntregaOrgaos"/> grava; não decide nada sobre o envio.
/// Por que existe: a operação precisava saber o que foi coletado e o que não foi enviado, e o motivo
/// só aparecia órgão a órgão, no detalhe.
/// </summary>
public static class SituacaoEnvio
{
    /// <summary>Só órgão com e-mail, telefone ou responsável entra no planejamento (<see cref="EntregaOrgaos.PlanejarAsync"/>).</summary>
    public static bool ContatoUtil(TipoContatoOrgao tipo) =>
        tipo is TipoContatoOrgao.Email or TipoContatoOrgao.Telefone or TipoContatoOrgao.Responsavel;

    /// <param name="entrega">Linha de entrega da empresa logada para o órgão; nula se nunca foi planejada.</param>
    /// <param name="ultimaColetaEm">Última vez que o órgão apareceu num edital.</param>
    /// <param name="temContatoUtil">O órgão tem e-mail, telefone ou responsável.</param>
    /// <param name="temDestino">A empresa logada tem destino integrado espelhado do BillingCore.</param>
    public static (EstadoEnvio Estado, string? Motivo) Avaliar(EntregaOrgao? entrega, DateTimeOffset ultimaColetaEm,
        bool temContatoUtil, bool temDestino, int maxTentativas = EntregaOrgaos.MaxTentativasPadrao)
    {
        if (entrega is null)
        {
            if (!temContatoUtil)
                return (EstadoEnvio.NaoEnviado, "Sem e-mail, telefone ou responsável do órgão nos editais lidos: não há o que enviar.");
            if (!temDestino)
                return (EstadoEnvio.NaoEnviado, "A empresa não tem LicitaCore nem ARP Mailer vinculado na assinatura (BillingCore).");
            return (EstadoEnvio.NaoEnviado, "Coletado e ainda não avaliado para envio; entra na próxima rodada.");
        }

        var recoletado = entrega.AvaliadaEm < ultimaColetaEm;
        return entrega.Situacao switch
        {
            SituacaoEntrega.Entregue when recoletado =>
                (EstadoEnvio.Entregue, "Entregue, mas o órgão apareceu em edital novo depois; os dados novos vão na próxima rodada."),
            SituacaoEntrega.Entregue => (EstadoEnvio.Entregue, null),
            SituacaoEntrega.Pendente when entrega.Tentativas == 0 => (EstadoEnvio.NaFila, "Na fila de envio."),
            SituacaoEntrega.Pendente => (EstadoEnvio.NaFila, "Na fila de envio, aguardando nova tentativa."),
            SituacaoEntrega.Falha when entrega.Tentativas >= maxTentativas =>
                (EstadoEnvio.Falha, "O envio falhou e as tentativas automáticas acabaram: " + (entrega.Erro ?? "sem detalhe do erro.")),
            SituacaoEntrega.Falha => (EstadoEnvio.Falha, "O envio falhou e será tentado de novo: " + (entrega.Erro ?? "sem detalhe do erro.")),
            SituacaoEntrega.Revisao =>
                (EstadoEnvio.Revisao, "O destino pediu revisão humana (ex.: CNPJ em mais de uma conta): " + (entrega.Erro ?? "sem detalhe.")),
            _ => (EstadoEnvio.NaoEnviado, null)
        };
    }

    /// <summary>
    /// O contato já foi ao destino: o órgão está entregue e o contato foi visto pela última vez até o momento da entrega.
    /// Um contato visto depois vai na próxima rodada (o hash do órgão muda e a entrega volta a Pendente).
    /// </summary>
    public static bool ContatoEnviado(ContatoOrgao contato, EntregaOrgao? entrega) =>
        entrega is { Situacao: SituacaoEntrega.Entregue, EntregueEm: { } em } && contato.UltimaVezEm <= em;

    public static string Rotulo(EstadoEnvio e) => e switch
    {
        EstadoEnvio.Entregue => "Entregue",
        EstadoEnvio.NaFila => "Na fila",
        EstadoEnvio.Falha => "Falha",
        EstadoEnvio.Revisao => "Revisão",
        EstadoEnvio.NaoEnviado => "Não enviado",
        _ => e.ToString()
    };

    public static string Badge(EstadoEnvio e) => e switch
    {
        EstadoEnvio.Entregue => "bg-success",
        EstadoEnvio.NaFila => "bg-secondary",
        EstadoEnvio.Falha => "bg-danger",
        EstadoEnvio.Revisao => "bg-warning text-dark",
        _ => "bg-light text-dark"
    };
}

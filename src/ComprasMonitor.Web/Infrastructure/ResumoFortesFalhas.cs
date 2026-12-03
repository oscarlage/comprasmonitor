using System.Collections.Concurrent;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Falhas recentes do envio automático do resumo de fortes, por empresa (em memória — some ao
/// reiniciar, o que só antecipa uma nova tentativa). Espera crescente entre tentativas (5 min,
/// dobrando até 2 h): sem ela, um SMTP recusando login era tentado a cada minuto, ~1.400 logins
/// recusados por dia no Gmail. Também mostra o último erro em Empresa → Resumo por e-mail.
/// </summary>
public sealed class ResumoFortesFalhas
{
    private static readonly TimeSpan Inicial = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Maxima = TimeSpan.FromHours(2);

    public sealed record Falha(string Mensagem, DateTimeOffset Em, int Tentativas, DateTimeOffset ProximaTentativa);

    private readonly ConcurrentDictionary<Guid, Falha> _falhas = new();

    public Falha? Ultima(Guid companyId) => _falhas.GetValueOrDefault(companyId);

    public bool PodeTentar(Guid companyId, DateTimeOffset now) =>
        !_falhas.TryGetValue(companyId, out var f) || now >= f.ProximaTentativa;

    public void RegistrarFalha(Guid companyId, string mensagem, DateTimeOffset now) =>
        _falhas.AddOrUpdate(companyId,
            _ => new Falha(mensagem, now, 1, now + Inicial),
            (_, f) =>
            {
                var espera = TimeSpan.FromTicks(Math.Min(Inicial.Ticks << Math.Min(f.Tentativas, 10), Maxima.Ticks));
                return new Falha(mensagem, now, f.Tentativas + 1, now + espera);
            });

    public void Limpar(Guid companyId) => _falhas.TryRemove(companyId, out _);
}

using System.Text.Json;
using ComprasMonitor.Collector;

// Ferramenta de estudo manual — Adendo 2 de COMPRASGOV_API_MAPEADA.md.
//
// Continua o roteiro de "entrada assistida": um operador humano resolve login e hCaptcha
// manualmente numa janela visível do Chromium; a partir daí a ferramenta testa se a MESMA
// sessão aceita chamadas automatizadas subsequentes sem novo desafio. Isso é diferente de
// resolver o captcha automaticamente — o humano resolve, sempre, na tela. Ver a nota de
// classe de ComprasGovClient.CreateAssistedAsync.
//
// Uso: dotnet run --project tools/EntradaAssistida -- {comprasgov_id}
// O id precisa ser de um certame CONFIRMADAMENTE ATIVO (não usar as amostras antigas do
// mapeamento — o Adendo 2 descobriu que elas já expiraram).

if (args.Length != 1 || string.IsNullOrWhiteSpace(args[0]))
{
    Console.Error.WriteLine("Uso: dotnet run --project tools/EntradaAssistida -- {comprasgov_id}");
    Console.Error.WriteLine("O comprasgov_id precisa ser de um certame ativo agora, verificado na interface do portal.");
    return 1;
}

var comprasGovId = args[0];
var resultados = new List<object>();

Console.WriteLine($"[C0] Abrindo Chromium visível para o certame {comprasGovId}...");
Console.WriteLine("Resolva o login gov.br e o hCaptcha manualmente na janela que vai abrir.");
Console.WriteLine("Quando terminar (a SPA do certame estiver carregada e navegável), volte aqui e pressione Enter.");

await using var client = await ComprasGovClient.CreateAssistedAsync(comprasGovId, aguardarOperador: () =>
{
    Console.ReadLine();
    return Task.CompletedTask;
});

Console.WriteLine("[C0] Operador confirmou entrada. Iniciando chamadas automatizadas de teste.\n");

async Task RegistrarAsync(string etapa, string descricao, Func<Task<ComprasGovResponse>> chamada)
{
    Console.WriteLine($"[{etapa}] {descricao}");
    try
    {
        var resposta = await chamada();
        Console.WriteLine($"    status={resposta.HttpStatus} tempo={resposta.ResponseTimeMs}ms tamanho={resposta.Body.Length}b");
        resultados.Add(new
        {
            etapa,
            descricao,
            timestamp = DateTimeOffset.UtcNow,
            resposta.HttpStatus,
            resposta.ResponseTimeMs,
            bodyLength = resposta.Body.Length,
            bodyPreview = resposta.Body.Length > 500 ? resposta.Body[..500] : resposta.Body,
            resposta.Headers,
        });
    }
    catch (Exception ex)
    {
        Console.WriteLine($"    ERRO: {ex.Message}");
        resultados.Add(new { etapa, descricao, timestamp = DateTimeOffset.UtcNow, erro = ex.Message });
    }
}

// C1 — chamada imediata: a sessão aceita automação logo após a entrada assistida?
await RegistrarAsync("C1", "GetItensAsync imediatamente após entrada assistida", () => client.GetItensAsync(comprasGovId));

// C2 — 30s depois: ainda aceita sem novo desafio?
Console.WriteLine("\nAguardando 30s antes de C2...");
await Task.Delay(TimeSpan.FromSeconds(30));
await RegistrarAsync("C2", "GetItensAsync 30s após C1", () => client.GetItensAsync(comprasGovId));

// C3 — mais 60s (90s total): a janela de validade é maior que alguns segundos?
Console.WriteLine("\nAguardando mais 60s antes de C3...");
await Task.Delay(TimeSpan.FromSeconds(60));
await RegistrarAsync("C3", "GetItensAsync 90s após C1", () => client.GetItensAsync(comprasGovId));

// C4-C6 só fazem sentido se C1..C3 revelaram algum item/grupo real para consultar.
Console.WriteLine("\nPara C4-C6, informe o número de um item ou grupo válido retornado acima (ex.: 1, -1). Enter para pular.");
var numeroInput = Console.ReadLine();
if (int.TryParse(numeroInput, out var numero))
{
    await RegistrarAsync("C4", $"GetDetalhamentoAsync numero={numero}", () => client.GetDetalhamentoAsync(comprasGovId, numero));
    await RegistrarAsync("C5", $"GetPropostasAsync numero={numero}", () => client.GetPropostasAsync(comprasGovId, numero));
}
else
{
    Console.WriteLine("[C4/C5] Pulado — nenhum número informado.");
}

await RegistrarAsync("C6a", "GetChatAsync", () => client.GetChatAsync(comprasGovId));
await RegistrarAsync("C6b", "GetInformativosAsync", () => client.GetInformativosAsync(comprasGovId));

var logPath = Path.Combine(Directory.GetCurrentDirectory(), $"entrada-assistida-{DateTime.Now:yyyyMMdd-HHmmss}.json");
await File.WriteAllTextAsync(logPath, JsonSerializer.Serialize(resultados, new JsonSerializerOptions { WriteIndented = true }));

Console.WriteLine($"\nLog completo salvo em: {logPath}");
Console.WriteLine("Revise o conteúdo (pode ter dado de certame real) antes de compartilhar ou commitar qualquer coisa.");
Console.WriteLine("Use os resultados para atualizar o Adendo 2 de COMPRASGOV_API_MAPEADA.md.");

return 0;

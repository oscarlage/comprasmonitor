namespace ComprasMonitor.Collector.Extracao;

/// <summary>
/// Diretório privado de trabalho de uma extração: fora de wwwroot, permissão 700 no Linux, apagado
/// no Dispose (inclusive após exceção, timeout ou cancelamento). Se o processo morrer no meio,
/// <see cref="LimparOrfaos"/> — chamado a cada ciclo do worker — remove o que sobrou.
/// </summary>
public sealed class PastaTemporaria : IDisposable
{
    public string Caminho { get; }

    private PastaTemporaria(string caminho) => Caminho = caminho;

    public static PastaTemporaria Criar(string raiz)
    {
        GarantirRaiz(raiz);
        var caminho = Path.Combine(raiz, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(caminho);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(caminho, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new PastaTemporaria(caminho);
    }

    public string NovoArquivo() => Path.Combine(Caminho, Guid.NewGuid().ToString("N") + ".bin");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Caminho))
                Directory.Delete(Caminho, recursive: true);
        }
        catch (IOException) { /* arquivo preso: LimparOrfaos remove no próximo ciclo */ }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Remove subpastas mais velhas que <paramref name="idadeMaxima"/>. Retorna quantas.</summary>
    public static int LimparOrfaos(string raiz, TimeSpan idadeMaxima, DateTime? agoraUtc = null)
    {
        if (!Directory.Exists(raiz)) return 0;
        var limite = (agoraUtc ?? DateTime.UtcNow) - idadeMaxima;
        var removidas = 0;
        foreach (var dir in Directory.EnumerateDirectories(raiz))
        {
            try
            {
                if (Directory.GetCreationTimeUtc(dir) > limite) continue;
                Directory.Delete(dir, recursive: true);
                removidas++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return removidas;
    }

    private static void GarantirRaiz(string raiz)
    {
        if (Directory.Exists(raiz)) return;
        Directory.CreateDirectory(raiz);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(raiz, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}

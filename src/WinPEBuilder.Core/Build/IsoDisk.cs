using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Core.Build;

/// <summary>Monta e desmonta uma ISO como unidade (PowerShell Mount-DiskImage), para copiar arquivos de dentro dela.</summary>
internal static class IsoDisk
{
    private static string PsQuote(string value) => "'" + value.Replace("'", "''") + "'";

    /// <summary>Monta a ISO e devolve a letra da unidade.</summary>
    public static async Task<char> MountAsync(IProcessRunner runner, string iso, Action<string> log, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        var script = $"(Mount-DiskImage -ImagePath {PsQuote(iso)} -PassThru | Get-Volume).DriveLetter";
        var command = new CommandSpec("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script}\"");
        log("> " + command);
        var exit = await runner.RunAsync(command, lines.Add, cancellationToken).ConfigureAwait(false);
        var letter = lines.Select(l => l.Trim()).FirstOrDefault(l => l.Length == 1 && char.IsLetter(l[0]));
        if (exit != 0 || letter is null)
        {
            throw new BuildException($"Não foi possível montar a ISO.{Environment.NewLine}{string.Join(Environment.NewLine, lines)}");
        }

        return letter[0];
    }

    /// <summary>Desmonta a ISO; nunca lança (caminho de limpeza).</summary>
    public static async Task DismountAsync(IProcessRunner runner, string iso, Action<string> log)
    {
        try
        {
            var script = $"Dismount-DiskImage -ImagePath {PsQuote(iso)} | Out-Null";
            await runner.RunAsync(
                new CommandSpec("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script}\""),
                line => ToolExecution.LogLine(log, line),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            log("Aviso ao desmontar a ISO: " + ex.Message);
        }
    }
}

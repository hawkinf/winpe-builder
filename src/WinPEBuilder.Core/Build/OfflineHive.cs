using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Core.Build;

/// <summary>
/// Hives do registro de uma imagem offline carregados em HKLM (reg.exe): carregar, descarregar com novas tentativas e achar os que
/// ficaram presos por uma execução interrompida — tanto os que o Windows nomeia pelo caminho do arquivo (montagem do DISM) quanto
/// os de nome fixo que o próprio app carrega (WOW64). É o único lugar que conhece o reg.exe.
/// </summary>
internal static class OfflineHive
{
    /// <summary>Caminho completo (nunca pelo PATH: o processo roda elevado).</summary>
    public static string RegExe => Path.Combine(Environment.SystemDirectory, "reg.exe");

    public static string KeyOf(string name) => $"HKLM\\{name}";

    /// <summary>Carrega o arquivo de hive em HKLM\<paramref name="name"/>; falha vira <see cref="BuildException"/>.</summary>
    public static Task LoadAsync(IProcessRunner runner, string name, string hiveFile, string toolName, Action<string> log, CancellationToken ct) =>
        ToolExecution.ExecuteAsync(runner, new CommandSpec(RegExe, $"load {KeyOf(name)} {CommandSpec.Quote(hiveFile)}"), toolName, log, ct);

    /// <summary>Uma tentativa, sem lançar (sobras de nome conhecido: se não estiver carregado, só falha em silêncio). Devolve o código.</summary>
    public static Task<int> TryUnloadAsync(IProcessRunner runner, string key, Action<string> log) =>
        ToolExecution.TryRunAsync(runner, new CommandSpec(RegExe, $"unload {CommandSpec.Quote(key)}"), log);

    /// <summary>
    /// Descarrega com até <paramref name="attempts"/> tentativas, liberando antes os handles do .NET (o reg unload falha enquanto
    /// houver uma RegistryKey aberta). Nunca lança; true se saiu.
    /// </summary>
    public static async Task<bool> UnloadAsync(IProcessRunner runner, string key, Action<string> log, int attempts = 3, TimeSpan? retryDelay = null)
    {
        var delay = retryDelay ?? TimeSpan.FromMilliseconds(500);
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            if (await TryUnloadAsync(runner, key, log).ConfigureAwait(false) == 0)
            {
                return true;
            }

            if (attempt < attempts)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Task.Delay(delay * attempt).ConfigureAwait(false);
            }
        }

        log($"Aviso: não foi possível descarregar o hive {key}; ele será limpo na próxima geração/reinício.");
        return false;
    }

    /// <summary>
    /// Chaves de HKLM (saída de "reg query HKLM") que são hives carregados de dentro de <paramref name="folder"/>.
    /// O Windows nomeia o hive com o caminho do arquivo, com barras normais: {guid}C:/pasta/mount/Windows/...
    /// </summary>
    public static IReadOnlyList<string> KeysLoadedFrom(IEnumerable<string> regQueryLines, string folder)
    {
        var needle = Path.GetFullPath(folder).TrimEnd('\\').Replace('\\', '/') + "/";
        return regQueryLines
            .Select(l => l.Trim())
            .Where(l => l.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase)
                && l.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>Descarrega (uma tentativa cada) os hives de HKLM que vieram de <paramref name="folder"/>. Devolve quantos saíram.</summary>
    public static async Task<int> UnloadLoadedFromAsync(IProcessRunner runner, string folder, Action<string> log)
    {
        var lines = new List<string>();
        try
        {
            await runner.RunAsync(new CommandSpec(RegExe, "query HKLM"), lines.Add, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            log("Aviso na limpeza: " + ex.Message);
            return 0;
        }

        var unloaded = 0;
        foreach (var key in KeysLoadedFrom(lines, folder))
        {
            log("> reg unload " + key);
            if (await TryUnloadAsync(runner, key, log).ConfigureAwait(false) == 0)
            {
                unloaded++;
            }
        }

        return unloaded;
    }
}

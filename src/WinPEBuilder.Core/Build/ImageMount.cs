using WinPEBuilder.Core.Adk;
using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Core.Build;

/// <summary>
/// Ciclo de vida da imagem (boot.wim) montada numa pasta: montar, gravar (commit), descartar e liberar uma montagem esquecida
/// por uma execução interrompida. Quem gera o WinPE só enxerga estas operações; os detalhes do DISM (/Discard, /Cleanup-*)
/// e do registro (hives presos, erro 0xC1420117) ficam aqui.
/// </summary>
public sealed class ImageMount(IProcessRunner runner, AdkInstall kit, string mountDirectory, Action<string> log)
{
    /// <summary>true entre um <see cref="MountAsync"/> bem-sucedido e o <see cref="CommitAsync"/>/<see cref="DiscardAsync"/>.</summary>
    public bool IsMounted { get; private set; }

    /// <summary>Mensagem para o usuário quando a imagem ficou presa e nada mais pode ser feito automaticamente.</summary>
    public string StuckMessage =>
        $"Uma imagem do WinPE de uma geração anterior continua montada em {mountDirectory} e não pôde ser liberada " +
        "(o Windows ainda mantém o registro dela carregado). Reinicie o computador e gere de novo; se persistir, " +
        "abra o Prompt de Comando como administrador e rode: dism /Cleanup-Wim  e depois  dism /Cleanup-Mountpoints.";

    private CommandSpec Dism(string arguments) => new(kit.DismExe, arguments, Environment: kit.BuildEnvironment());

    private string UnmountArguments(string mode) => $"/Unmount-Image /MountDir:{CommandSpec.Quote(mountDirectory)} /{mode}";

    private bool HasContent() =>
        Directory.Exists(mountDirectory) && Directory.EnumerateFileSystemEntries(mountDirectory).Any();

    /// <summary>
    /// Monta o índice <paramref name="index"/> de <paramref name="wimPath"/> na pasta (só leitura se <paramref name="readOnly"/>: serve
    /// para copiar arquivos de um install.wim; depois use <see cref="DiscardAsync"/>). Falha do DISM vira <see cref="BuildException"/>.
    /// </summary>
    public async Task MountAsync(string wimPath, CancellationToken cancellationToken, bool readOnly = false, int index = 1)
    {
        Directory.CreateDirectory(mountDirectory);
        await ToolExecution.ExecuteAsync(
            runner,
            Dism($"/Mount-Image /ImageFile:{CommandSpec.Quote(wimPath)} /Index:{index} /MountDir:{CommandSpec.Quote(mountDirectory)}" + (readOnly ? " /ReadOnly" : string.Empty)),
            "DISM", log, cancellationToken).ConfigureAwait(false);
        IsMounted = true;
    }

    /// <summary>Desmonta gravando as alterações no .wim.</summary>
    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        await ToolExecution.ExecuteAsync(runner, Dism(UnmountArguments("Commit")), "DISM", log, cancellationToken).ConfigureAwait(false);
        IsMounted = false;
    }

    /// <summary>
    /// Caminho de erro/cancelamento: se esta execução deixou a imagem montada, desmonta descartando (senão a pasta fica travada).
    /// Nunca lança exceção.
    /// </summary>
    public async Task DiscardAsync()
    {
        if (!IsMounted)
        {
            return;
        }

        log("Desmontando a imagem (descartando alterações)…");
        await ToolExecution.TryRunAsync(runner, Dism(UnmountArguments("Discard")), log).ConfigureAwait(false);
        IsMounted = false;
    }

    /// <summary>
    /// Antes de apagar uma pasta de trabalho antiga: libera qualquer montagem esquecida. Se a imagem continuar montada
    /// (a pasta ainda tem conteúdo), lança <see cref="BuildException"/> com <see cref="StuckMessage"/> — nunca se apaga por cima
    /// de uma imagem montada, porque o DISM não conseguiria mais desmontá-la.
    /// </summary>
    /// <param name="cleanupMountpoints">false quando outra montagem já rodou o /Cleanup-Mountpoints (que é global e demora).</param>
    public async Task ReleaseLeftoverAsync(bool cleanupMountpoints = true)
    {
        if (cleanupMountpoints)
        {
            await ToolExecution.TryRunAsync(runner, Dism("/Cleanup-Mountpoints"), log).ConfigureAwait(false);
        }

        if (HasContent())
        {
            await TryUnmountOrUnloadHivesAsync().ConfigureAwait(false);
        }

        if (HasContent())
        {
            throw new BuildException(StuckMessage);
        }
    }

    /// <summary>
    /// Se o desmonte normal falhar com 0xC1420117, os hives do registro da imagem (HKLM\{guid}...\mount\...) ficaram carregados
    /// e seguram o NTUSER.DAT: descarrega esses hives e tenta de novo.
    /// </summary>
    private async Task TryUnmountOrUnloadHivesAsync()
    {
        var unmount = Dism(UnmountArguments("Discard"));
        if (await ToolExecution.TryRunAsync(runner, unmount, log).ConfigureAwait(false) == 0 && !HasContent())
        {
            return;
        }

        log("O desmonte não terminou; descarregando os hives do registro presos à imagem…");
        var unloaded = await UnloadHivesAsync().ConfigureAwait(false);
        await ToolExecution.TryRunAsync(runner, Dism("/Cleanup-Wim"), log).ConfigureAwait(false);
        if (unloaded > 0 || HasContent())
        {
            await ToolExecution.TryRunAsync(runner, unmount, log).ConfigureAwait(false);
        }
    }

    private static string RegExe => Path.Combine(Environment.SystemDirectory, "reg.exe");

    /// <summary>Descarrega (reg unload) os hives de HKLM que vieram da pasta de montagem. Devolve quantos saíram.</summary>
    private async Task<int> UnloadHivesAsync()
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
        foreach (var key in HiveKeys(lines, mountDirectory))
        {
            log("> reg unload " + key);
            if (await ToolExecution.TryRunAsync(runner, new CommandSpec(RegExe, $"unload {CommandSpec.Quote(key)}"), log).ConfigureAwait(false) == 0)
            {
                unloaded++;
            }
        }

        return unloaded;
    }

    /// <summary>
    /// Chaves de HKLM (saída de "reg query HKLM") que são hives carregados de dentro de <paramref name="mountDirectory"/>.
    /// O Windows nomeia o hive com o caminho do arquivo, com barras normais: {guid}C:/pasta/mount/Windows/...
    /// </summary>
    private static IReadOnlyList<string> HiveKeys(IEnumerable<string> regQueryLines, string mountDirectory)
    {
        var needle = Path.GetFullPath(mountDirectory).TrimEnd('\\').Replace('\\', '/') + "/";
        return regQueryLines
            .Select(l => l.Trim())
            .Where(l => l.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase)
                && l.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }
}

using Microsoft.Win32;
using WinPEBuilder.Core.Adk;
using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Core.Build.Wow64;

/// <summary>
/// Adiciona o WOW64 (programas de 32 bits) ao WinPE de 64 bits já montado, copiando de uma ISO do Windows 64 bits da MESMA versão:
/// arquivos (System32/SysWOW64/WinSxS) do install.wim montado só leitura e chaves do registro (Wow6432Node, classes, SideBySide).
/// O ADK não traz esse pacote; é o mesmo método usado por projetos como o PhoenixPE.
/// </summary>
internal sealed class Wow64Installer(IProcessRunner runner, AdkInstall kit, Func<char, string> isoRootFromDrive)
{
    private const string SourceHiveName = "WPB_WOW_SRC";
    private const string TargetHiveName = "WPB_WOW_DST";

    private const string SourceMountFolderName = "wow64-src";
    private const string SourceHiveCopyFileName = "wow64-software.hive";

    private static string RegExe => Path.Combine(Environment.SystemDirectory, "reg.exe");

    private static string SourceMountOf(BuildLayout layout) => Path.Combine(layout.WorkDirectory, SourceMountFolderName);

    private static string SourceHiveCopyOf(BuildLayout layout) => Path.Combine(layout.WorkDirectory, SourceHiveCopyFileName);

    /// <summary>
    /// Antes de apagar a pasta de trabalho: libera o que uma geração interrompida no meio do WOW64 deixou preso — os dois hives de
    /// nome fixo (o do WinPE segura a imagem principal, então sai ANTES de ela ser liberada) e o install.wim montado em wow64-src.
    /// Sem sobras do WOW64 não roda nada. Se o install.wim continuar montado, lança <see cref="BuildException"/> e não apaga nada.
    /// </summary>
    internal static async Task ReleaseHivesLeftoverAsync(IProcessRunner runner, BuildLayout layout, Action<string> log)
    {
        if (!File.Exists(SourceHiveCopyOf(layout)) && !Directory.Exists(SourceMountOf(layout)))
        {
            return;
        }

        log("Liberando sobras do WOW64 de uma geração anterior (registro)…");
        await ToolExecution.TryRunAsync(runner, new CommandSpec(RegExe, $"unload HKLM\\{TargetHiveName}"), log).ConfigureAwait(false);
        await ToolExecution.TryRunAsync(runner, new CommandSpec(RegExe, $"unload HKLM\\{SourceHiveName}"), log).ConfigureAwait(false);
    }

    /// <summary>Segunda parte da limpeza (depois da imagem principal): desmonta o install.wim esquecido em wow64-src.</summary>
    internal static Task ReleaseMountLeftoverAsync(IProcessRunner runner, AdkInstall kit, BuildLayout layout, Action<string> log) =>
        Directory.Exists(SourceMountOf(layout))
            ? new ImageMount(runner, kit, SourceMountOf(layout), log).ReleaseLeftoverAsync(cleanupMountpoints: false)
            : Task.CompletedTask;

    /// <summary>"10.0.26100" a partir da saída do DISM /Get-WimInfo; null se não achar.</summary>
    internal static string? ParseWimVersion(IEnumerable<string> dismLines) => DismInfo.Version(dismLines);

    /// <summary>Revisão (UBR, ex.: 1742) do Windows montado, lida da versão do kernel; null se não houver kernel.</summary>
    internal static int? MountedRevision(string mount)
    {
        var kernel = Path.Combine(mount, "Windows", "System32", "ntoskrnl.exe");
        if (!File.Exists(kernel))
        {
            return null;
        }

        var revision = System.Diagnostics.FileVersionInfo.GetVersionInfo(kernel).FilePrivatePart;
        return revision > 0 ? revision : null;
    }

    /// <summary>Idioma padrão ("pt-BR"); null se não achar.</summary>
    internal static string? ParseDefaultLanguage(IEnumerable<string> dismLines) => DismInfo.DefaultLanguageOf(dismLines);

    /// <summary>Número de compilação (3º número) de "10.0.26100"; null se inválido.</summary>
    internal static string? BuildNumber(string? version)
    {
        var parts = (version ?? string.Empty).Split('.');
        return parts.Length >= 3 ? parts[2] : null;
    }

    private async Task<(string? Version, string? Language, int? Revision)> ReadWimInfoAsync(string wim, Action<string> log, CancellationToken ct)
    {
        var lines = new List<string>();
        var command = new CommandSpec(kit.DismExe, $"/Get-WimInfo /WimFile:{CommandSpec.Quote(wim)} /Index:1", Environment: kit.BuildEnvironment());
        log("> " + command);
        await runner.RunAsync(command, lines.Add, ct).ConfigureAwait(false);
        foreach (var line in lines.Where(l => l.Contains(':') && (l.Contains("Vers", StringComparison.OrdinalIgnoreCase) || l.Contains("Service Pack", StringComparison.OrdinalIgnoreCase)
            || l.Contains("ServicePack", StringComparison.OrdinalIgnoreCase))))
        {
            log("  " + line.Trim());
        }

        return (DismInfo.Version(lines), DismInfo.DefaultLanguageOf(lines), DismInfo.Revision(lines));
    }

    public async Task InstallAsync(string isoPath, BuildLayout layout, Action<string> log, CancellationToken ct)
    {
        log("WOW64: montando a ISO do Windows…");
        var drive = await IsoDisk.MountAsync(runner, isoPath, log, ct).ConfigureAwait(false);
        var sourceMount = SourceMountOf(layout);
        var source = new ImageMount(runner, kit, sourceMount, log);
        try
        {
            var root = isoRootFromDrive(drive);
            var installWim = Path.Combine(root, "sources", "install.wim");
            if (!File.Exists(installWim))
            {
                throw new BuildException(File.Exists(Path.Combine(root, "sources", "install.esd"))
                    ? "Esta ISO usa install.esd, que o WinPE Builder não consegue ler para o WOW64. Use uma ISO com sources\\install.wim."
                    : "A ISO não tem sources\\install.wim: não é uma ISO de instalação do Windows 64 bits.");
            }

            var language = await EnsureSameBuildAsync(installWim, layout.BootWim, layout.Mount, log, ct).ConfigureAwait(false);

            log("WOW64: montando o install.wim (somente leitura)…");
            await source.MountAsync(installWim, ct, readOnly: true, index: 1).ConfigureAwait(false);

            await GrantWriteAccessAsync(layout, log).ConfigureAwait(false);

            log("WOW64: copiando arquivos…");
            var result = await Task.Run(() => Wow64Copier.Copy(sourceMount, layout.Mount, log, ct, language), ct).ConfigureAwait(false);
            if (result.Copied == 0 && result.Skipped == 0)
            {
                throw new BuildException("Nenhum arquivo do WOW64 foi encontrado nesta ISO. Confira se é uma ISO do Windows 64 bits.");
            }

            log("WOW64: copiando o registro (Wow6432Node, classes, SideBySide)…");
            await MergeRegistryAsync(sourceMount, layout, log, ct).ConfigureAwait(false);
            log("WOW64: pronto.");
        }
        finally
        {
            await source.DiscardAsync().ConfigureAwait(false);
            await IsoDisk.DismountAsync(runner, isoPath, log).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A WinSxS (e a Manifests) da imagem pertence ao TrustedInstaller: nem o administrador cria arquivos nelas. Toma posse só dessas
    /// duas pastas (SEM recursão: recursivo leva minutos e falha em milhares de arquivos) e dá controle total, com herança, aos
    /// Administradores; o que criarmos dentro herda a permissão.
    /// </summary>
    private async Task GrantWriteAccessAsync(BuildLayout layout, Action<string> log)
    {
        var results = new List<string>();
        foreach (var folder in new[] { Path.Combine(layout.Mount, "Windows", "WinSxS"), Path.Combine(layout.Mount, "Windows", "WinSxS", "Manifests") })
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            var owner = await ToolExecution.TryRunAsync(runner, new CommandSpec(Path.Combine(Environment.SystemDirectory, "takeown.exe"), $"/F {CommandSpec.Quote(folder)} /A"), _ => { }).ConfigureAwait(false);
            var grant = await ToolExecution.TryRunAsync(runner, new CommandSpec(Path.Combine(Environment.SystemDirectory, "icacls.exe"), $"{CommandSpec.Quote(folder)} /grant *S-1-5-32-544:(OI)(CI)(F)"), _ => { }).ConfigureAwait(false);
            results.Add($"{Path.GetFileName(folder)}: takeown {owner}, icacls {grant}");
        }

        // A SysWOW64 do ADK (~300 arquivos x86 de outra revisão) será substituída: toma posse recursiva (é pequena, leva segundos).
        var syswow = Path.Combine(layout.Mount, "Windows", "SysWOW64");
        if (Directory.Exists(syswow))
        {
            var owner = await ToolExecution.TryRunAsync(runner, new CommandSpec(Path.Combine(Environment.SystemDirectory, "takeown.exe"), $"/F {CommandSpec.Quote(syswow)} /R /A /D Y"), _ => { }).ConfigureAwait(false);
            var grant = await ToolExecution.TryRunAsync(runner, new CommandSpec(Path.Combine(Environment.SystemDirectory, "icacls.exe"), $"{CommandSpec.Quote(syswow)} /grant *S-1-5-32-544:(OI)(CI)(F) /T /C /Q"), _ => { }).ConfigureAwait(false);
            results.Add($"SysWOW64: takeown {owner}, icacls {grant}");
        }

        log("WOW64: permissões ajustadas (" + string.Join("; ", results) + ").");
    }

    /// <summary>Confere a versão e devolve o idioma padrão do Windows da ISO (null se desconhecido).</summary>
    private async Task<string?> EnsureSameBuildAsync(string installWim, string bootWim, string mount, Action<string> log, CancellationToken ct)
    {
        var (source, language, sourceRevision) = await ReadWimInfoAsync(installWim, log, ct).ConfigureAwait(false);
        var (target, _, targetRevision) = await ReadWimInfoAsync(bootWim, log, ct).ConfigureAwait(false);
        // O boot.wim (arquivo) só muda ao salvar: com a atualização cumulativa já aplicada na imagem montada, vale a revisão do kernel dela.
        if (MountedRevision(mount) is { } mounted)
        {
            targetRevision = mounted;
        }

        log($"WOW64: versão do Windows da ISO = {source ?? "?"}; versão do WinPE = {target ?? "?"}.");
        if (BuildNumber(source) is { } a && BuildNumber(target) is { } b && a != b)
        {
            throw new BuildException(
                $"O WOW64 precisa vir de um Windows da MESMA versão do WinPE. A ISO escolhida é a versão {source} e o WinPE é {target}. " +
                $"Use uma ISO do Windows 64 bits com a compilação {b}.");
        }

        if (sourceRevision is { } sr && targetRevision is { } tr && sr != tr)
        {
            log($"Aviso: o WinPE é a revisão {target}.{tr} e a ISO é {source}.{sr}. Com revisões diferentes só programas de CONSOLE de 32 bits "
                + "funcionam; os GRÁFICOS falham ao abrir (testado em 2026-12-18: 0xC0000005). Para programas gráficos de 32 bits, marque "
                + $"\"Atualização cumulativa\" com a atualização da revisão {sr} (Microsoft Update Catalog), ou gere com a origem "
                + "\"boot.wim de uma ISO\" usando esta MESMA ISO (sem launcher).");
        }

        return language;
    }

    private async Task MergeRegistryAsync(string sourceMount, BuildLayout layout, Action<string> log, CancellationToken ct)
    {
        var sourceHive = Path.Combine(sourceMount, "Windows", "System32", "config", "SOFTWARE");
        var targetHive = Path.Combine(layout.Mount, "Windows", "System32", "config", "SOFTWARE");
        if (!File.Exists(sourceHive) || !File.Exists(targetHive))
        {
            throw new BuildException("Não foi possível achar o registro (SOFTWARE) da ISO ou do WinPE para o WOW64.");
        }

        // O hive montado só leitura não pode ser carregado direto (o Windows precisa criar arquivos de log ao lado): trabalha numa cópia.
        var sourceCopy = SourceHiveCopyOf(layout);
        File.Copy(sourceHive, sourceCopy, overwrite: true);
        File.SetAttributes(sourceCopy, FileAttributes.Normal);

        // Sobras de uma tentativa interrompida (os nomes são fixos): descarrega antes de carregar de novo.
        await ToolExecution.TryRunAsync(runner, new CommandSpec(RegExe, $"unload HKLM\\{TargetHiveName}"), _ => { }).ConfigureAwait(false);
        await ToolExecution.TryRunAsync(runner, new CommandSpec(RegExe, $"unload HKLM\\{SourceHiveName}"), _ => { }).ConfigureAwait(false);

        await ToolExecution.ExecuteAsync(runner, new CommandSpec(RegExe, $"load HKLM\\{SourceHiveName} {CommandSpec.Quote(sourceCopy)}"), "reg load (origem)", log, ct).ConfigureAwait(false);
        var sourceLoaded = true;
        var targetLoaded = false;
        try
        {
            await ToolExecution.ExecuteAsync(runner, new CommandSpec(RegExe, $"load HKLM\\{TargetHiveName} {CommandSpec.Quote(targetHive)}"), "reg load (WinPE)", log, ct).ConfigureAwait(false);
            targetLoaded = true;

            using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var sourceRoot = baseKey.OpenSubKey(SourceHiveName) ?? throw new BuildException("Hive de origem do WOW64 não pôde ser aberto."))
            using (var targetRoot = baseKey.OpenSubKey(TargetHiveName, writable: true) ?? throw new BuildException("Hive do WinPE não pôde ser aberto para o WOW64."))
            {
                var keys = 0;
                foreach (var tree in Wow64Files.RegistryTrees)
                {
                    keys += RegistryCopier.CopyTree(sourceRoot, targetRoot, tree);
                }

                foreach (var pattern in Wow64Files.WinnersPatterns)
                {
                    keys += RegistryCopier.CopyMatching(sourceRoot, targetRoot, Wow64Files.WinnersParent, pattern);
                }

                log($"WOW64: {keys} chave(s) do registro copiada(s).");
            }
        }
        finally
        {
            // Os handles do .NET precisam estar liberados para o reg unload funcionar.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            if (targetLoaded)
            {
                await UnloadAsync(TargetHiveName, log).ConfigureAwait(false);
            }

            if (sourceLoaded)
            {
                await UnloadAsync(SourceHiveName, log).ConfigureAwait(false);
            }
        }
    }

    private async Task UnloadAsync(string hive, Action<string> log)
    {
        var command = new CommandSpec(RegExe, $"unload HKLM\\{hive}");
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            if (await ToolExecution.TryRunAsync(runner, command, log).ConfigureAwait(false) == 0)
            {
                return;
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(500 * attempt).ConfigureAwait(false);
        }

        log($"Aviso: não foi possível descarregar o hive {hive}; ele será limpo na próxima geração/reinício.");
    }
}

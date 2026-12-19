using WinPEBuilder.Core.Programs;
using WinPEBuilder.Core.Adk;
using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Core.Build;

/// <summary>
/// Gera o WinPE: prepara a base (ADK/copype ou boot.wim de ISO), monta o boot.wim, aplica pacotes e
/// ajustes, desmonta com commit. A etapa final (arquivos do usuário e ISO) é encadeada em BuildAsync.
/// </summary>
/// <param name="runner">Executa DISM/copype/oscdimg.</param>
/// <param name="locator">Acha o ADK instalado.</param>
/// <param name="allowedWorkRoot">
/// Pasta-mãe onde a pasta de trabalho pode ser apagada. Qualquer WorkDirectory fora dela é recusado,
/// para que um erro de configuração nunca apague pastas do usuário.
/// </param>
/// <param name="isoRootFromDrive">Raiz de uma ISO montada na letra dada (troca só em testes).</param>
public sealed class WinPeBuildService(
    IProcessRunner runner,
    AdkLocator locator,
    string allowedWorkRoot,
    Func<char, string>? isoRootFromDrive = null)
{
    private readonly Func<char, string> _isoRoot = isoRootFromDrive ?? (letter => letter + @":\");

    private sealed record BuildStep(string Name, Func<Task> Execute);

    /// <summary>Estado de uma geração em andamento.</summary>
    private sealed class BuildRun(BuildOptions options, AdkInstall kit, BuildLayout layout, ImageMount image, IBaseImageSource source, Action<string> log, CancellationToken ct)
    {
        public BuildOptions Options { get; } = options;
        public AdkInstall Kit { get; } = kit;
        public BuildLayout Layout { get; } = layout;
        public Action<string> Log { get; } = log;
        public CancellationToken Ct { get; } = ct;
        public ImageMount Image { get; } = image;
        public IBaseImageSource Source { get; } = source;

        /// <summary>Idioma da imagem (pacotes de idioma dos opcionais): en-us no WinPE do ADK, o da ISO na origem ISO.</summary>
        public string ImageLanguage { get; set; } = "en-us";
    }

    public async Task BuildAsync(BuildOptions options, IProgress<BuildProgress> progress, Action<string> log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(log);

        var errors = options.Validate();
        if (errors.Count > 0)
        {
            throw new BuildException(string.Join(Environment.NewLine, errors));
        }

        if (!FileSystemHelper.IsInside(options.WorkDirectory, allowedWorkRoot))
        {
            throw new BuildException($"A pasta de trabalho precisa ficar dentro de {allowedWorkRoot}.");
        }

        foreach (var warning in options.CompatibilityWarnings)
        {
            log("Aviso: " + warning);
        }

        CheckFilesFolder(options);
        var source = BaseImageSources.For(options.Source, _isoRoot);
        var kit = source.ResolveKit(locator, options);
        options = source.Adjust(options, kit, log);
        var layout = new BuildLayout(Path.GetFullPath(options.WorkDirectory));
        var run = new BuildRun(options, kit, layout, new ImageMount(runner, kit, layout.Mount, log), source, log, cancellationToken);
        var steps = PlanSteps(run);

        try
        {
            for (var i = 0; i < steps.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Report(new BuildProgress(i + 1, steps.Count, steps[i].Name));
                log($"== [{i + 1}/{steps.Count}] {steps[i].Name}");
                await steps[i].Execute().ConfigureAwait(false);
            }
        }
        finally
        {
            // Falha ou cancelamento com a imagem montada: descarta, senão a pasta fica travada.
            await run.Image.DiscardAsync().ConfigureAwait(false);
        }

        progress.Report(new BuildProgress(steps.Count, steps.Count, "Concluído"));
    }

    // ---- planejamento -------------------------------------------------------------------------------

    private List<BuildStep> PlanSteps(BuildRun run)
    {
        var o = run.Options;
        var steps = new List<BuildStep>
        {
            new("Preparando a pasta de trabalho", () => PrepareWorkDirectoryAsync(run)),
        };

        steps.Add(new(run.Source.CreateStepName, async () =>
        {
            var context = new BaseImageContext(run.Options, run.Kit, run.Layout, runner, run.Log, run.Ct);
            await run.Source.CreateAsync(context).ConfigureAwait(false);
            run.ImageLanguage = context.ImageLanguage ?? "en-us";
        }));

        steps.Add(new("Montando o boot.wim", () => MountAsync(run)));

        if (o.EffectiveComponents.Count > 0)
        {
            steps.Add(new("Adicionando pacotes opcionais", () => AddPackagesAsync(run)));
        }

        // Ordem da Microsoft para atualizar o WinPE: pacotes opcionais, depois a atualização cumulativa, depois a limpeza.
        if (o.UpdateEnabled)
        {
            steps.Add(new("Aplicando a atualização cumulativa (pode levar de 10 a 40 minutos)", () => ApplyUpdateAsync(run)));
        }

        steps.Add(new("Aplicando ajustes (teclado, espaço temporário)", () => ConfigureAsync(run)));

        if (o.Wow64Enabled)
        {
            steps.Add(new("Adicionando o WOW64 (programas de 32 bits)", () => AddWow64Async(run)));
        }

        if (o.EffectiveFilesMode != FilesMode.None || o.InstallLauncher)
        {
            steps.Add(new("Criando o script de inicialização (startnet.cmd)", () => WriteStartnetAsync(run)));
        }

        if (o.InstallLauncher)
        {
            steps.Add(new("Instalando o launcher (área de trabalho e menu Iniciar)", () => InstallLauncherAsync(run)));
        }

        if (o.EffectiveFilesMode == FilesMode.InsideImage)
        {
            steps.Add(new("Copiando os arquivos para dentro da imagem", () => CopyFilesAsync(run, Path.Combine(run.Layout.Mount, StartnetScript.FilesFolderName))));
        }

        steps.Add(new("Desmontando e salvando o boot.wim", () => UnmountAsync(run)));

        if (o.UpdateEnabled)
        {
            steps.Add(new("Compactando o boot.wim (remove o que a atualização substituiu)", () => CompactBootWimAsync(run)));
        }

        if (o.EffectiveFilesMode == FilesMode.OnIso)
        {
            steps.Add(new("Copiando os arquivos para a mídia da ISO", () => CopyFilesAsync(run, Path.Combine(run.Layout.Media, StartnetScript.FilesFolderName))));
        }

        steps.Add(new("Gerando a ISO (oscdimg)", () => CreateIsoAsync(run)));
        return steps;
    }

    // ---- etapas ---------------------------------------------------------------------------------------

    private async Task PrepareWorkDirectoryAsync(BuildRun run)
    {
        var work = run.Layout.WorkDirectory;
        if (Directory.Exists(work))
        {
            run.Log("Limpando restos de uma geração anterior…");
            // Sobras de montagem de uma execução interrompida impediriam apagar a pasta. Os hives do WOW64 saem primeiro (o do
            // WinPE segura a imagem principal); o install.wim do WOW64 sai depois, sem repetir o /Cleanup-Mountpoints global.
            await Wow64.Wow64Installer.ReleaseHivesLeftoverAsync(runner, run.Layout, run.Log).ConfigureAwait(false);
            await run.Image.ReleaseLeftoverAsync().ConfigureAwait(false);
            await Wow64.Wow64Installer.ReleaseMountLeftoverAsync(runner, run.Kit, run.Layout, run.Log).ConfigureAwait(false);

            try
            {
                FileSystemHelper.DeleteDirectory(work);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                run.Log("Detalhe técnico: " + ex.Message);
                throw new BuildException(run.Image.StuckMessage);
            }
        }

        var parent = Path.GetDirectoryName(work);
        if (parent is not null)
        {
            Directory.CreateDirectory(parent);
        }

        run.Source.PrepareLayout(run.Layout);
    }

    private Task MountAsync(BuildRun run) => run.Image.MountAsync(run.Layout.BootWim, run.Ct);

    private async Task AddPackagesAsync(BuildRun run)
    {
        var components = OptionalComponents.Resolve(run.Options.EffectiveComponents);
        var ocs = run.Kit.OptionalComponentsDirectory(run.Options.Architecture);
        foreach (var component in components)
        {
            var neutral = Path.Combine(ocs, component.Name + ".cab");
            if (!File.Exists(neutral))
            {
                throw new BuildException($"Pacote não encontrado no ADK: {neutral}");
            }

            await DismAsync(run, $"/Image:{CommandSpec.Quote(run.Layout.Mount)} /Add-Package /PackagePath:{CommandSpec.Quote(neutral)}").ConfigureAwait(false);

            var lang = run.ImageLanguage.ToLowerInvariant();
            var language = Path.Combine(ocs, lang, $"{component.Name}_{lang}.cab");
            if (File.Exists(language))
            {
                await DismAsync(run, $"/Image:{CommandSpec.Quote(run.Layout.Mount)} /Add-Package /PackagePath:{CommandSpec.Quote(language)}").ConfigureAwait(false);
            }
            else
            {
                run.Log($"Aviso: {component.Name} não tem pacote de idioma {lang}; seguindo sem ele.");
            }
        }
    }

    private async Task ConfigureAsync(BuildRun run)
    {
        var o = run.Options;
        if (!string.IsNullOrEmpty(o.InputLocale))
        {
            await DismAsync(run, $"/Image:{CommandSpec.Quote(run.Layout.Mount)} /Set-InputLocale:{o.InputLocale}").ConfigureAwait(false);
        }

        if (o.ScratchSpaceMb > 0)
        {
            await DismAsync(run, $"/Image:{CommandSpec.Quote(run.Layout.Mount)} /Set-ScratchSpace:{o.ScratchSpaceMb}").ConfigureAwait(false);
        }
    }

    private Task AddWow64Async(BuildRun run) =>
        new Wow64.Wow64Installer(runner, run.Kit, _isoRoot).InstallAsync(run.Options.Wow64IsoPath!, run.Layout, run.Log, run.Ct);

    private async Task ApplyUpdateAsync(BuildRun run)
    {
        // O DISM usa a pasta temporária do sistema por padrão; a atualização precisa de alguns GB: fica na pasta de trabalho.
        var scratch = Path.Combine(run.Layout.WorkDirectory, "dism-scratch");
        Directory.CreateDirectory(scratch);
        var image = $"/Image:{CommandSpec.Quote(run.Layout.Mount)}";
        var scratchArg = $"/ScratchDir:{CommandSpec.Quote(scratch)}";

        run.Log($"Atualização: aplicando {Path.GetFileName(run.Options.UpdatePackagePath)}…");
        await DismAsync(run, $"{image} /Add-Package /PackagePath:{CommandSpec.Quote(run.Options.UpdatePackagePath!)} {scratchArg}").ConfigureAwait(false);

        run.Log("Atualização: removendo os componentes substituídos (/ResetBase)…");
        await DismAsync(run, $"{image} /Cleanup-Image /StartComponentCleanup /ResetBase {scratchArg}").ConfigureAwait(false);

        if (Wow64.Wow64Installer.MountedRevision(run.Layout.Mount) is { } revision)
        {
            run.Log($"Atualização: o WinPE agora é a revisão {revision}.");
        }
    }

    private Task UnmountAsync(BuildRun run) => run.Image.CommitAsync(run.Ct);

    /// <summary>Exporta o índice para um boot.wim novo: o salvo depois da atualização guarda as versões antigas e fica bem maior.</summary>
    private async Task CompactBootWimAsync(BuildRun run)
    {
        var boot = run.Layout.BootWim;
        var compact = boot + ".novo";
        if (File.Exists(compact))
        {
            File.Delete(compact);
        }

        await DismAsync(run, $"/Export-Image /SourceImageFile:{CommandSpec.Quote(boot)} /SourceIndex:1 /DestinationImageFile:{CommandSpec.Quote(compact)} /Compress:max /Bootable").ConfigureAwait(false);
        var before = new FileInfo(boot).Length;
        File.Delete(boot);
        File.Move(compact, boot);
        run.Log($"boot.wim: {before / (1024 * 1024)} MB → {new FileInfo(boot).Length / (1024 * 1024)} MB.");
    }

    private async Task CreateIsoAsync(BuildRun run)
    {
        var boot = BootFiles.Resolve(run.Kit, run.Options, run.Layout);
        run.Log($"Boot BIOS: {boot.EtfsBoot}");
        run.Log($"Boot UEFI: {boot.EfiSys}");

        // Deixa o layout completo (fwfiles) também no modo ISO, para o MakeWinPEMedia/pendrive.
        Directory.CreateDirectory(run.Layout.FwFiles);
        foreach (var file in boot.AllFiles)
        {
            var target = Path.Combine(run.Layout.FwFiles, Path.GetFileName(file));
            if (!string.Equals(Path.GetFullPath(file), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(file, target, overwrite: true);
            }
        }

        var output = Path.GetFullPath(run.Options.OutputIsoPath);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        if (File.Exists(output))
        {
            try
            {
                File.Delete(output);
            }
            catch (IOException ex)
            {
                throw new BuildException($"Não foi possível substituir a ISO existente (está em uso?): {ex.Message}");
            }
        }

        var command = new CommandSpec(run.Kit.OscdimgExe, BootFiles.BuildOscdimgArguments(boot, run.Layout.Media, output, run.Options.VolumeLabel));
        await ExecuteAsync(run, command, "oscdimg").ConfigureAwait(false);

        if (!File.Exists(output) || new FileInfo(output).Length == 0)
        {
            throw new BuildException("O oscdimg terminou sem gerar a ISO. Veja o log.");
        }

        run.Log($"ISO gerada: {output} ({new FileInfo(output).Length / (1024 * 1024)} MB)");
    }

    private static async Task WriteStartnetAsync(BuildRun run)
    {
        var system32 = Path.Combine(run.Layout.Mount, "Windows", "System32");
        Directory.CreateDirectory(system32);
        var script = StartnetScript.Build(run.Options.EffectiveFilesMode);
        await File.WriteAllBytesAsync(Path.Combine(system32, "startnet.cmd"), StartnetScript.ToBytes(script), run.Ct).ConfigureAwait(false);
        if (run.Options.InstallLauncher)
        {
            // O launcher vira o shell do WinPE (sem o prompt na tela). Fechar o shell reinicia o PC, por isso o cmd.exe fica
            // como ultimo item: so aparece se o launcher terminar.
            await File.WriteAllBytesAsync(
                Path.Combine(system32, StartnetScript.WinpeshlFileName), StartnetScript.ToBytes(StartnetScript.BuildWinpeshlIni()), run.Ct).ConfigureAwait(false);
            run.Log($"{StartnetScript.WinpeshlFileName} gravado: o launcher e o shell do WinPE (sem prompt na tela; se ele terminar, abre um prompt de comando).");
        }

        run.Log($"startnet.cmd gravado. No WinPE a pasta fica em %ARQUIVOS% e na unidade {StartnetScript.DriveLetter}: ({StartnetScript.DriveLetter}:\\startup.cmd, se existir, roda sozinho).");
    }

    private static async Task InstallLauncherAsync(BuildRun run)
    {
        var system32 = Path.Combine(run.Layout.Mount, "Windows", "System32");
        Directory.CreateDirectory(system32);
        var target = Path.Combine(system32, StartnetScript.LauncherFileName);
        await Task.Run(() => File.Copy(run.Options.LauncherExePath!, target, overwrite: true), run.Ct).ConfigureAwait(false);
        run.Log($"Launcher instalado em X:\\Windows\\System32\\{StartnetScript.LauncherFileName} (é o shell do WinPE, iniciado pelo winpeshl.ini; requer o pacote .NET, adicionado automaticamente).");
    }

    /// <summary>Copia a pasta de arquivos do usuário e os programas (com programs.json) para <paramref name="destination"/>.</summary>
    private static Task CopyFilesAsync(BuildRun run, string destination) => Task.Run(() =>
    {
        Directory.CreateDirectory(destination);

        var source = run.Options.FilesFolder;
        if (!string.IsNullOrEmpty(source))
        {
            var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).ToList();
            var bytes = files.Sum(f => new FileInfo(f).Length);
            run.Log($"Copiando {files.Count} arquivo(s), {bytes / (1024 * 1024)} MB, de {source}");
            FileSystemHelper.CopyDirectory(source, destination, run.Ct);
        }

        var programs = run.Options.Programs;
        if (programs.Count > 0)
        {
            run.Log($"Copiando {programs.Count} programa(s), {ProgramStaging.TotalBytes(programs) / (1024 * 1024)} MB, para {ProgramStaging.ProgramsFolderName}\\");
            ProgramStaging.Stage(programs, destination, run.Ct, run.Options.DesktopLayout, run.Options.StartMenuOrder, run.Options.Wallpaper);
        }

        File.WriteAllText(Path.Combine(destination, StartnetScript.MarkerFileName), "WinPE Builder");
    }, run.Ct);

    /// <summary>Limite de arquivos dentro do boot.wim: tudo isso é carregado na RAM do PC.</summary>
    public const long MaxInsideImageBytes = 1024L * 1024 * 1024;

    /// <summary>Recusa pastas que se sobrepõem à de trabalho e arquivos grandes demais para a RAM.</summary>
    private static void CheckFilesFolder(BuildOptions options)
    {
        if (options.EffectiveFilesMode == FilesMode.None)
        {
            return;
        }

        var work = Path.GetFullPath(options.WorkDirectory).TrimEnd('\\');
        var copiedFolders = new List<string>();
        if (!string.IsNullOrEmpty(options.FilesFolder))
        {
            copiedFolders.Add(Path.GetFullPath(options.FilesFolder).TrimEnd('\\'));
        }

        copiedFolders.AddRange(options.Programs.Where(p => p.CopyFolder).Select(p => p.SourceFolder.TrimEnd('\\')));
        foreach (var folder in copiedFolders)
        {
            if (FileSystemHelper.IsInside(folder, work) || FileSystemHelper.IsInside(work, folder) ||
                string.Equals(folder, work, StringComparison.OrdinalIgnoreCase))
            {
                throw new BuildException("A pasta de arquivos (ou de um programa) não pode conter nem estar dentro da pasta de trabalho do aplicativo.");
            }
        }

        if (options.EffectiveFilesMode == FilesMode.InsideImage)
        {
            var bytes = ProgramStaging.TotalBytes(options.Programs);
            if (options.Wallpaper.HasImage && File.Exists(options.Wallpaper.ImagePath))
            {
                bytes += new FileInfo(options.Wallpaper.ImagePath).Length;
            }

            if (!string.IsNullOrEmpty(options.FilesFolder))
            {
                bytes += Directory.EnumerateFiles(options.FilesFolder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            }

            if (bytes > MaxInsideImageBytes)
            {
                throw new BuildException(
                    $"Os arquivos somam {bytes / (1024 * 1024)} MB; dentro da imagem o limite é {MaxInsideImageBytes / (1024 * 1024)} MB (ocupam RAM). Use o modo \"na ISO\".");
            }
        }
    }

    // ---- ferramentas ------------------------------------------------------------------------------------

    private Task DismAsync(BuildRun run, string arguments) =>
        ExecuteAsync(run, new CommandSpec(run.Kit.DismExe, arguments, Environment: run.Kit.BuildEnvironment()), "DISM");

    private Task ExecuteAsync(BuildRun run, CommandSpec command, string toolName) =>
        ToolExecution.ExecuteAsync(runner, command, toolName, run.Log, run.Ct);
}

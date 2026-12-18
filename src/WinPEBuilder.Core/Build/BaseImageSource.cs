using WinPEBuilder.Core.Adk;
using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Core.Build;

/// <summary>O que uma origem da imagem-base precisa para criar o boot.wim e a mídia (pastas media\ e fwfiles\).</summary>
internal sealed record BaseImageContext(
    BuildOptions Options, AdkInstall Kit, BuildLayout Layout, IProcessRunner Runner, Action<string> Log, CancellationToken Ct);

/// <summary>
/// Origem da imagem-base do WinPE: o seam entre o pipeline de geração e "de onde vem o boot.wim". Dois adapters reais:
/// <see cref="AdkBaseImageSource"/> (copype do ADK) e <see cref="IsoBaseImageSource"/> (boot.wim de uma ISO do Windows).
/// Tudo o que só vale para uma das origens fica no adapter; o pipeline não pergunta "qual é a origem?".
/// </summary>
internal interface IBaseImageSource
{
    /// <summary>Nome da etapa que cria a base (aparece no progresso).</summary>
    string CreateStepName { get; }

    /// <summary>Aviso quando há programas mas a origem não permite o launcher; null se não há o que avisar.</summary>
    string? LauncherNotice(BuildOptions options);

    /// <summary>Acha as ferramentas (DISM/oscdimg e, no ADK, o WinPE add-on) ou lança <see cref="BuildException"/> amigável.</summary>
    AdkInstall ResolveKit(AdkLocator locator, BuildOptions options);

    /// <summary>Cria as pastas que a origem precisa que existam antes da etapa de criação (a pasta de trabalho acabou de ser limpa).</summary>
    void PrepareLayout(BuildLayout layout);

    /// <summary>Cria media\sources\boot.wim (e o restante da mídia de boot) na pasta de trabalho.</summary>
    Task CreateAsync(BaseImageContext context);
}

internal static class BaseImageSources
{
    public static IBaseImageSource For(WinPeSourceKind kind, Func<char, string> isoRootFromDrive) => kind switch
    {
        WinPeSourceKind.Adk => new AdkBaseImageSource(),
        WinPeSourceKind.BootWimFromIso => new IsoBaseImageSource(isoRootFromDrive),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Origem desconhecida."),
    };
}

/// <summary>WinPE oficial do ADK: o copype cria a pasta de trabalho inteira (media, fwfiles, mount).</summary>
internal sealed class AdkBaseImageSource : IBaseImageSource
{
    public string CreateStepName => "Criando a base do WinPE (copype)";

    public string? LauncherNotice(BuildOptions options) => null;

    public AdkInstall ResolveKit(AdkLocator locator, BuildOptions options)
    {
        var kit = locator.FindWinPe(options.Architecture)
            ?? throw new BuildException(
                $"O WinPE add-on do ADK para {options.Architecture.ToDisplayName()} não está instalado. Instale-o na seção Requisitos"
                + (options.Architecture == WinPeArchitecture.X86 ? " (32 bits exige o ADK do Windows 10 2004) ou use a fonte \"boot.wim de uma ISO\"." : "."));
        if (!kit.HasDeploymentTools)
        {
            throw new BuildException($"A instalação do ADK em {kit.KitsRoot} está sem o recurso Deployment Tools (DISM/oscdimg). Reinstale o ADK.");
        }

        return kit;
    }

    public void PrepareLayout(BuildLayout layout)
    {
        // O copype cria a pasta sozinho.
    }

    public async Task CreateAsync(BaseImageContext context)
    {
        var command = CommandSpec.Cmd(
            context.Kit.CopypeCmd,
            $"{context.Options.Architecture.ToAdkName()} {CommandSpec.Quote(context.Layout.WorkDirectory)}",
            context.Kit.BuildEnvironment());
        await ToolExecution.ExecuteAsync(context.Runner, command, "copype", context.Log, context.Ct).ConfigureAwait(false);

        if (!File.Exists(context.Layout.BootWim))
        {
            throw new BuildException("O copype terminou sem criar media\\sources\\boot.wim. Veja o log.");
        }
    }
}

/// <summary>boot.wim (índice 1) de uma ISO de instalação do Windows, montada só para copiar. Sem pacotes opcionais nem .NET.</summary>
internal sealed class IsoBaseImageSource(Func<char, string> isoRootFromDrive) : IBaseImageSource
{
    public string CreateStepName => "Extraindo o boot.wim da ISO";

    public string? LauncherNotice(BuildOptions options) => options.Programs.Count == 0
        ? null
        : "Aviso: com a origem \"boot.wim de uma ISO\" não há .NET no WinPE, então o launcher (área de trabalho/menu Iniciar) "
          + $"não será instalado. Os programas ficam em %ARQUIVOS%\\{Programs.ProgramStaging.ProgramsFolderName} (unidade {StartnetScript.DriveLetter}:).";

    public AdkInstall ResolveKit(AdkLocator locator, BuildOptions options) =>
        locator.FindDeploymentTools()
            ?? throw new BuildException("O Deployment Tools do ADK (DISM + oscdimg) não está instalado. Instale-o na seção Requisitos.");

    public void PrepareLayout(BuildLayout layout)
    {
        // Sem copype, nós mesmos criamos o mesmo layout.
        Directory.CreateDirectory(layout.Media);
        Directory.CreateDirectory(layout.Mount);
        Directory.CreateDirectory(layout.FwFiles);
    }

    public async Task CreateAsync(BaseImageContext context)
    {
        var iso = context.Options.SourceIsoPath!;
        var drive = await MountIsoAsync(context, iso).ConfigureAwait(false);
        try
        {
            var root = isoRootFromDrive(drive);
            var sourceWim = Path.Combine(root, "sources", "boot.wim");
            if (!File.Exists(sourceWim))
            {
                throw new BuildException("A ISO não tem sources\\boot.wim — não é uma ISO de instalação do Windows.");
            }

            var expectedEfi = context.Options.Architecture == WinPeArchitecture.X64 ? "bootx64.efi" : "bootia32.efi";
            if (!File.Exists(Path.Combine(root, "efi", "boot", expectedEfi)))
            {
                context.Log($"AVISO: a ISO não tem efi\\boot\\{expectedEfi}; ela pode ser de outra arquitetura ou sem suporte a UEFI.");
            }

            context.Log("Copiando arquivos de boot (boot, efi, bootmgr)…");
            foreach (var folder in new[] { "boot", "efi" })
            {
                var from = Path.Combine(root, folder);
                if (Directory.Exists(from))
                {
                    FileSystemHelper.CopyDirectory(from, Path.Combine(context.Layout.Media, folder), context.Ct);
                }
            }

            foreach (var file in new[] { "bootmgr", "bootmgr.efi" })
            {
                var from = Path.Combine(root, file);
                if (File.Exists(from))
                {
                    var to = Path.Combine(context.Layout.Media, file);
                    File.Copy(from, to, overwrite: true);
                    File.SetAttributes(to, FileAttributes.Normal);
                }
            }

            Directory.CreateDirectory(context.Layout.SourcesDirectory);
            // Índice 1 do boot.wim de instalação = WinPE puro (o índice 2 é o Setup). /Bootable marca-o como o de boot.
            var export = new CommandSpec(
                context.Kit.DismExe,
                $"/Export-Image /SourceImageFile:{CommandSpec.Quote(sourceWim)} /SourceIndex:1 " +
                $"/DestinationImageFile:{CommandSpec.Quote(context.Layout.BootWim)} /Compress:max /Bootable",
                Environment: context.Kit.BuildEnvironment());
            await ToolExecution.ExecuteAsync(context.Runner, export, "DISM", context.Log, context.Ct).ConfigureAwait(false);
        }
        finally
        {
            await DismountIsoAsync(context, iso).ConfigureAwait(false);
        }
    }

    private static string PsQuote(string value) => "'" + value.Replace("'", "''") + "'";

    private static async Task<char> MountIsoAsync(BaseImageContext context, string iso)
    {
        var lines = new List<string>();
        var script = $"(Mount-DiskImage -ImagePath {PsQuote(iso)} -PassThru | Get-Volume).DriveLetter";
        var command = new CommandSpec("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script}\"");
        context.Log("> " + command);
        var exit = await context.Runner.RunAsync(command, lines.Add, context.Ct).ConfigureAwait(false);
        var letter = lines.Select(l => l.Trim()).FirstOrDefault(l => l.Length == 1 && char.IsLetter(l[0]));
        if (exit != 0 || letter is null)
        {
            throw new BuildException($"Não foi possível montar a ISO.{Environment.NewLine}{string.Join(Environment.NewLine, lines)}");
        }

        return letter[0];
    }

    private static async Task DismountIsoAsync(BaseImageContext context, string iso)
    {
        try
        {
            var script = $"Dismount-DiskImage -ImagePath {PsQuote(iso)} | Out-Null";
            await context.Runner.RunAsync(
                new CommandSpec("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script}\""),
                line => ToolExecution.LogLine(context.Log, line),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            context.Log("Aviso ao desmontar a ISO: " + ex.Message);
        }
    }
}

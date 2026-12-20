using WinPEBuilder.Core.Programs;

namespace WinPEBuilder.Core.Build;

/// <summary>Resultado de transformar a configuração do usuário em opções de geração.</summary>
/// <param name="Options">As opções prontas e válidas; null quando há <paramref name="Errors"/>.</param>
/// <param name="Errors">Mensagens amigáveis, prontas para mostrar ao usuário.</param>
public sealed record BuildRequestResult(BuildOptions? Options, IReadOnlyList<string> Errors);

/// <summary>
/// O pedido de geração: transforma o que o usuário escolheu (<see cref="UserSettings"/>) no que será gerado
/// (<see cref="BuildOptions"/>) e faz as pré-checagens que não dependem de janela. A GUI só lê os controles e pergunta.
/// </summary>
public static class BuildRequest
{
    /// <summary>Espaço livre recomendado na unidade da pasta de trabalho e na da ISO (copype + imagem montada + ISO).</summary>
    public const long RecommendedFreeBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>
    /// Monta as opções a partir da configuração. Regras: pacotes opcionais só valem na origem ADK; a ISO de origem só conta
    /// na origem ISO; sem pasta de arquivos o modo de arquivos é "nenhum"; o layout da área de trabalho é podado.
    /// </summary>
    /// <param name="settings">Configuração (tela ou arquivo .winpe.json).</param>
    /// <param name="workDirectory">Pasta de trabalho da arquitetura escolhida (<see cref="AppPaths.WorkDirectory"/>).</param>
    /// <param name="launcherExePath">Caminho do WinPELauncher.exe ao lado do aplicativo.</param>
    public static BuildRequestResult FromSettings(UserSettings settings, string workDirectory, string? launcherExePath)
    {
        ArgumentNullException.ThrowIfNull(settings);
        BuildOptions options;
        try
        {
            options = new BuildOptions
            {
                Architecture = settings.Architecture,
                Source = settings.Source,
                SourceIsoPath = settings.Source == WinPeSourceKind.BootWimFromIso ? Path.GetFullPath(settings.SourceIsoPath) : null,
                WorkDirectory = workDirectory,
                OutputIsoPath = Path.GetFullPath(settings.OutputIsoPath),
                OptionalComponents = settings.Source == WinPeSourceKind.Adk ? settings.Components : [],
                InputLocale = settings.InputLocale,
                VolumeLabel = settings.VolumeLabel,
                FilesFolder = string.IsNullOrEmpty(settings.FilesFolder) ? null : Path.GetFullPath(settings.FilesFolder),
                FilesMode = string.IsNullOrEmpty(settings.FilesFolder) ? FilesMode.None : settings.FilesMode,
                Programs = settings.Programs,
                DesktopLayout = PrunedLayout(settings.Programs, settings.DesktopLayout),
                StartMenuOrder = settings.StartMenuOrder,
                Wallpaper = settings.Wallpaper,
                LauncherExePath = launcherExePath,
                Wow64IsoPath = settings.Architecture == WinPeArchitecture.X64 && !string.IsNullOrWhiteSpace(settings.Wow64IsoPath)
                    ? Path.GetFullPath(settings.Wow64IsoPath)
                    : null,
                UpdatePackagePath = string.IsNullOrWhiteSpace(settings.UpdatePackagePath) ? null : Path.GetFullPath(settings.UpdatePackagePath),
                DriversFolder = string.IsNullOrWhiteSpace(settings.DriversFolder) ? null : Path.GetFullPath(settings.DriversFolder),
                DisplayLanguage = settings.Source == WinPeSourceKind.Adk ? WinPeLanguages.Normalize(settings.DisplayLanguage) : null,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new BuildRequestResult(null, ["Algum caminho informado é inválido. Confira os campos de ISO, arquivos e saída."]);
        }

        var errors = options.Validate();
        return errors.Count > 0 ? new BuildRequestResult(null, errors) : new BuildRequestResult(options, []);
    }

    /// <summary>Layout só com ícones que ainda existem (e células válidas); vazio se o usuário nunca usou o editor visual.</summary>
    private static Dictionary<string, DesktopSlot> PrunedLayout(IReadOnlyList<ProgramEntry> programs, IReadOnlyDictionary<string, DesktopSlot> layout) =>
        layout.Count == 0
            ? []
            : DesktopLayoutHelper.Normalize(DesktopLayoutHelper.Items(programs), layout);

    /// <summary>
    /// Unidades (da pasta de trabalho e da ISO) com menos de <paramref name="neededBytes"/> livres. Se não for possível medir,
    /// devolve vazio: a checagem nunca bloqueia a geração por si só.
    /// </summary>
    /// <param name="freeBytesOf">Espaço livre de uma unidade (raiz, ex. "C:\"), ou null se não estiver pronta; troca só em testes.</param>
    public static IReadOnlyList<string> LowSpaceDrives(
        string workRoot, string outputIsoPath, long neededBytes = RecommendedFreeBytes, Func<string, long?>? freeBytesOf = null)
    {
        freeBytesOf ??= DriveFreeBytes;
        try
        {
            var roots = new[] { Path.GetPathRoot(Path.GetFullPath(workRoot)), Path.GetPathRoot(Path.GetFullPath(outputIsoPath)) };
            return roots
                .Where(r => !string.IsNullOrEmpty(r))
                .Select(r => r!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(r => freeBytesOf(r) is { } free && free < neededBytes)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return [];
        }
    }

    private static long? DriveFreeBytes(string root)
    {
        var drive = new DriveInfo(root);
        return drive.IsReady ? drive.AvailableFreeSpace : null;
    }
}

using WinPEBuilder.Core;
using WinPEBuilder.Core.Build;
using WinPEBuilder.Core.Programs;

namespace WinPEBuilder.Tests;

/// <summary>Regras "configuração do usuário → opções de geração" (antes só existiam no code-behind da janela).</summary>
public sealed class BuildRequestTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "wpb-req-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    private string Dir(string name)
    {
        var path = Path.Combine(_temp, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private string File_(string name)
    {
        Directory.CreateDirectory(_temp);
        var path = Path.Combine(_temp, name);
        File.WriteAllText(path, "x");
        return path;
    }

    private UserSettings Settings() => new()
    {
        OutputIsoPath = Path.Combine(_temp, "saida", "winpe.iso"),
        Components = ["WinPE-WMI", "WinPE-PowerShell"],
    };

    private static BuildRequestResult Make(UserSettings s) =>
        BuildRequest.FromSettings(s, @"C:\work\amd64", launcherExePath: null);

    private static ProgramEntry Program(string id, string exe, string? folder = null) => new()
    {
        Id = id,
        Name = id,
        SourceExe = exe,
        DesktopFolder = folder ?? string.Empty,
    };

    [Fact]
    public void ValidSettings_ProduceOptionsWithAbsolutePathsAndNoErrors()
    {
        var result = Make(Settings());

        Assert.Empty(result.Errors);
        var o = Assert.IsType<BuildOptions>(result.Options);
        Assert.Equal(@"C:\work\amd64", o.WorkDirectory);
        Assert.True(Path.IsPathRooted(o.OutputIsoPath));
        Assert.Equal(["WinPE-WMI", "WinPE-PowerShell"], o.OptionalComponents);
    }

    [Fact]
    public void IsoSource_DropsOptionalComponents_AndUsesTheIsoPath()
    {
        var iso = File_("win.iso");
        var result = Make(Settings() with { Source = WinPeSourceKind.BootWimFromIso, SourceIsoPath = iso });

        Assert.Empty(result.Errors);
        Assert.Empty(result.Options!.OptionalComponents);
        Assert.Equal(iso, result.Options.SourceIsoPath);
    }

    [Fact]
    public void AdkSource_IgnoresTheIsoPath()
    {
        var result = Make(Settings() with { Source = WinPeSourceKind.Adk, SourceIsoPath = "isso-nao-e-usado" });

        Assert.Null(result.Options!.SourceIsoPath);
    }

    [Fact]
    public void EmptyFilesFolder_MeansNoFilesMode_EvenWhenSettingsSayOnIso()
    {
        var result = Make(Settings() with { FilesFolder = string.Empty, FilesMode = FilesMode.OnIso });

        Assert.Equal(FilesMode.None, result.Options!.FilesMode);
        Assert.Null(result.Options.FilesFolder);
    }

    [Fact]
    public void FilesFolder_KeepsTheChosenMode()
    {
        var folder = Dir("arquivos");
        var result = Make(Settings() with { FilesFolder = folder, FilesMode = FilesMode.InsideImage });

        Assert.Equal(FilesMode.InsideImage, result.Options!.FilesMode);
        Assert.Equal(folder, result.Options.FilesFolder);
    }

    [Fact]
    public void LayoutOfRemovedPrograms_IsPruned_AndEmptyLayoutStaysEmpty()
    {
        var exe = File_("a.exe");
        var program = Program("a", exe);
        var layout = new Dictionary<string, DesktopSlot>
        {
            ["p:a"] = new(1, 1),
            ["p:fantasma"] = new(2, 2),
        };

        var pruned = Make(Settings() with { Programs = [program], DesktopLayout = layout }).Options!;
        var empty = Make(Settings() with { Programs = [program] }).Options!;

        Assert.Equal(["p:a"], pruned.DesktopLayout.Keys);
        Assert.Empty(empty.DesktopLayout);
    }

    [Fact]
    public void InvalidPath_GivesFriendlyMessageInsteadOfThrowing()
    {
        var result = Make(Settings() with { OutputIsoPath = "C:\\pasta\\<invalido>|.iso\0" });

        Assert.Null(result.Options);
        Assert.Contains("caminho informado é inválido", Assert.Single(result.Errors));
    }

    [Fact]
    public void IsoSourceWithoutIso_FailsLikeTheOldCodeBehindDid()
    {
        var result = Make(Settings() with { Source = WinPeSourceKind.BootWimFromIso, SourceIsoPath = string.Empty });

        Assert.Null(result.Options);
        Assert.Single(result.Errors);
    }

    [Fact]
    public void ValidationErrors_AreReturnedTogetherWithoutOptions()
    {
        var result = Make(Settings() with { VolumeLabel = "rótulo inválido!", OutputIsoPath = Path.Combine(_temp, "x.txt") });

        Assert.Null(result.Options);
        Assert.True(result.Errors.Count >= 2);
    }

    [Fact]
    public void UserSettingsFields_AreAllKnown_SoNewFieldsAreNotForgotten()
    {
        // Falha quando alguém acrescenta um campo em UserSettings: lembre de (1) BuildRequest.FromSettings, (2) CollectSettings e
        // ApplySettings da MainWindow e (3) ConfigFileTests.SaveThenRead_RestoresEverything, e só então acrescente o nome aqui.
        string[] known =
        [
            "Architecture", "Components", "DesktopLayout", "DisplayLanguage", "DriversFolder", "FilesFolder", "FilesMode", "FormatVersion", "InputLocale",
            "OutputIsoPath", "Programs", "Source", "SourceIsoPath", "StartMenuOrder", "UpdatePackagePath", "VolumeLabel", "Wallpaper", "Wow64IsoPath",
        ];

        var actual = typeof(UserSettings).GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").Order().ToArray();

        Assert.Equal(known.Order().ToArray(), actual);
    }

    [Fact]
    public void Language_AppliesOnlyToTheAdkSource_AndTheOriginalOneMeansNoChange()
    {
        Assert.Equal("pt-BR", Make(Settings() with { DisplayLanguage = " pt-BR " }).Options!.DisplayLanguage);
        Assert.Null(Make(Settings() with { DisplayLanguage = "en-us" }).Options!.DisplayLanguage);
        Assert.Null(Make(Settings() with { DisplayLanguage = string.Empty }).Options!.DisplayLanguage);

        var iso = Make(Settings() with { DisplayLanguage = "pt-BR", Source = WinPeSourceKind.BootWimFromIso, SourceIsoPath = File_("win.iso") });
        Assert.Null(iso.Options!.DisplayLanguage);
    }

    [Fact]
    public void DriversFolder_IsCheckedOnlyWhenChosen()
    {
        Assert.Null(Make(Settings()).Options!.DriversFolder);

        var empty = Dir("drivers");
        Assert.Contains(".inf", Assert.Single(Make(Settings() with { DriversFolder = empty }).Errors));
        File.WriteAllText(Path.Combine(empty, "autorun.inf"), "x");
        Assert.Contains(".inf", Assert.Single(Make(Settings() with { DriversFolder = empty }).Errors));

        File.WriteAllText(Path.Combine(Dir(@"drivers\rede"), "net.inf"), "x");
        Assert.Equal(empty, Make(Settings() with { DriversFolder = empty }).Options!.DriversFolder);

        Assert.Contains("não existe", Assert.Single(Make(Settings() with { DriversFolder = Path.Combine(_temp, "sumiu") }).Errors));
        Assert.Contains("pasta própria", Assert.Single(Make(Settings() with { DriversFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows) }).Errors));
    }

    [Fact]
    public void LowSpaceDrives_ReportsOnlyDrivesBelowTheLimit_WithoutDuplicates()
    {
        var free = new Dictionary<string, long> { [@"C:\"] = 1_000, [@"D:\"] = 9_000 };

        var same = BuildRequest.LowSpaceDrives(@"C:\app\work", @"C:\iso\a.iso", 5_000, r => free[r]);
        var mixed = BuildRequest.LowSpaceDrives(@"C:\app\work", @"D:\iso\a.iso", 5_000, r => free[r]);
        var plenty = BuildRequest.LowSpaceDrives(@"D:\app\work", @"D:\iso\a.iso", 5_000, r => free[r]);

        Assert.Equal([@"C:\"], same);
        Assert.Equal([@"C:\"], mixed);
        Assert.Empty(plenty);
    }

    [Fact]
    public void LowSpaceDrives_NotReadyDriveOrBadPath_NeverBlocks()
    {
        Assert.Empty(BuildRequest.LowSpaceDrives(@"C:\a", @"C:\b.iso", 5_000, _ => null));
        Assert.Empty(BuildRequest.LowSpaceDrives("\0", "\0", 5_000, _ => 0));
    }
}

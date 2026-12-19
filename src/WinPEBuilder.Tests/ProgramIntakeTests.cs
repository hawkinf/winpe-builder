using WinPEBuilder.Core;
using WinPEBuilder.Core.Programs;

namespace WinPEBuilder.Tests;

/// <summary>Admissão de programas (antes só alcançável abrindo as janelas): extensões, lugar de exibição, ids, pasta importada.</summary>
public sealed class ProgramIntakeTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "wpb-intake-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    private string File_(string relative, ushort? machine = null)
    {
        var path = Path.Combine(_temp, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (machine is null)
        {
            File.WriteAllText(path, "x");
        }
        else
        {
            var bytes = new byte[256];
            bytes[0] = (byte)'M';
            bytes[1] = (byte)'Z';
            BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
            bytes[0x80] = (byte)'P';
            bytes[0x81] = (byte)'E';
            BitConverter.GetBytes(machine.Value).CopyTo(bytes, 0x84);
            File.WriteAllBytes(path, bytes);
        }

        return path;
    }

    private ProgramForm Form(string exe, string name = "Meu Programa", bool desktop = true, bool menu = true, string folder = "") =>
        new(name, "Ferramentas", exe, "", CopyFolder: false, SourceRoot: "", folder, desktop, menu);

    [Theory]
    [InlineData("a.exe", true)]
    [InlineData("a.CMD", true)]
    [InlineData("a.bat", true)]
    [InlineData("a.com", true)]
    [InlineData("a.txt", false)]
    [InlineData("a.msi", false)]
    public void IsProgramFile_AcceptsOnlyRunnableExtensionsOfExistingFiles(string name, bool expected)
    {
        Assert.Equal(expected, ProgramIntake.IsProgramFile(File_(name)));
    }

    [Fact]
    public void IsProgramFile_MissingFileOrFolder_IsFalse()
    {
        Assert.False(ProgramIntake.IsProgramFile(Path.Combine(_temp, "nao-existe.exe")));
        Directory.CreateDirectory(Path.Combine(_temp, "pasta.exe"));
        Assert.False(ProgramIntake.IsProgramFile(Path.Combine(_temp, "pasta.exe")));
    }

    [Fact]
    public void ProgramShownNowhere_IsRejectedByValidate_NotJustByTheWindows()
    {
        var exe = File_("a.exe");
        var hidden = new ProgramEntry { Id = "a", Name = "A", SourceExe = exe, ShowOnDesktop = false, ShowInStartMenu = false };

        Assert.Contains(ProgramEntry.Validate([hidden]), e => e.Contains("pelo menos um lugar"));
        Assert.Empty(ProgramEntry.Validate([hidden with { ShowInStartMenu = true }]));
        Assert.Empty(ProgramEntry.Validate([hidden with { DesktopFolder = "Ferramentas" }]));
    }

    [Fact]
    public void FromForm_BuildsTrimmedEntryWithUniqueId_AndDefaultCategory()
    {
        var exe = File_("meu.exe");

        var result = ProgramIntake.FromForm(Form("  " + exe + " ", "  Meu Programa ") with { Category = "  " }, existing: null, otherIds: ["meu-programa"]);

        Assert.True(result.IsOk);
        var entry = Assert.Single(result.Entries);
        Assert.Equal("Meu Programa", entry.Name);
        Assert.Equal("meu-programa-2", entry.Id);
        Assert.Equal(ProgramEntry.DefaultCategory, entry.Category);
        Assert.Equal(exe, entry.SourceExe);
    }

    [Fact]
    public void FromForm_EditingKeepsTheExistingId()
    {
        var exe = File_("meu.exe");
        var existing = new ProgramEntry { Id = "antigo", Name = "Antigo", SourceExe = exe };

        var result = ProgramIntake.FromForm(Form(exe, "Novo Nome"), existing, otherIds: []);

        Assert.Equal("antigo", Assert.Single(result.Entries).Id);
    }

    [Fact]
    public void FromForm_ReportsProblemsInsteadOfThrowing()
    {
        var bad = ProgramIntake.FromForm(Form(File_("leia.txt"), "Texto"), null, []);
        var nowhere = ProgramIntake.FromForm(Form(File_("b.exe"), "B", desktop: false, menu: false), null, []);
        var missing = ProgramIntake.FromForm(Form(Path.Combine(_temp, "sumiu.exe")), null, []);

        Assert.Contains(bad.Problems, p => p.Contains("só são aceitos"));
        Assert.Contains(nowhere.Problems, p => p.Contains("pelo menos um lugar"));
        Assert.Contains(missing.Problems, p => p.Contains("não existe mais"));
        Assert.All(new[] { bad, nowhere, missing }, r => Assert.Empty(r.Entries));
    }

    [Fact]
    public void FromFolder_BuildsOneEntryPerRow_WithUniqueIdsAndSharedRoot()
    {
        var a = File_(@"app\a.exe");
        var b = File_(@"app\sub\b.exe");
        var root = Path.Combine(_temp, "app");
        IntakeRow[] rows = [new(a, "Ferramenta", true, true), new(b, "Ferramenta", false, true)];

        var result = ProgramIntake.FromFolder(rows, root, " Disco ", desktopFolder: null, existingIds: ["ferramenta"]);

        Assert.True(result.IsOk);
        Assert.Equal(["ferramenta-2", "ferramenta-3"], result.Entries.Select(e => e.Id));
        Assert.All(result.Entries, e =>
        {
            Assert.True(e.CopyFolder);
            Assert.Equal(root, e.SourceRoot);
            Assert.Equal("Disco", e.Category);
            Assert.Equal(string.Empty, e.DesktopFolder);
        });
    }

    [Fact]
    public void FromFolder_WithDesktopFolder_PutsEveryProgramInIt()
    {
        var a = File_(@"app\a.exe");

        var result = ProgramIntake.FromFolder([new(a, "A", false, false)], Path.Combine(_temp, "app"), "", "Meus Discos", []);

        Assert.True(result.IsOk);
        Assert.Equal("Meus Discos", Assert.Single(result.Entries).DesktopFolder);
    }

    [Fact]
    public void FromFolder_KeepingSubfolders_MirrorsTheSourceTreeInsideTheDesktopFolder()
    {
        var root = Path.Combine(_temp, "app");
        IntakeRow[] rows =
        [
            new(File_(@"app\a.exe"), "A", false, true),
            new(File_(@"app\Discos\b.exe"), "B", false, true),
            new(File_(@"app\Discos\Particoes\c.exe"), "C", false, true),
        ];

        var result = ProgramIntake.FromFolder(rows, root, "", "Ferramentas", [], keepSubfolders: true);

        Assert.True(result.IsOk);
        Assert.Equal(
            ["Ferramentas", "Ferramentas/Discos", "Ferramentas/Discos/Particoes"],
            result.Entries.Select(e => e.DesktopFolder));
    }

    [Fact]
    public void FromFolder_KeepingSubfolders_DeeperThanTheLimit_StaysInTheDeepestAllowedLevel()
    {
        var deep = File_(@"app\a\b\c\d\e\x.exe");

        var result = ProgramIntake.FromFolder([new(deep, "X", false, true)], Path.Combine(_temp, "app"), "", "F", [], keepSubfolders: true);

        Assert.True(result.IsOk, string.Join(" | ", result.Problems));
        Assert.Equal("F/a/b/c", Assert.Single(result.Entries).DesktopFolder);
    }

    [Fact]
    public void FromFolder_KeepingSubfolders_LongSubfolderName_IsCutToTheSegmentLimit()
    {
        var longName = new string('n', FolderPath.MaxSegmentLength + 5);
        var exe = File_($@"app\{longName}\x.exe");

        var result = ProgramIntake.FromFolder([new(exe, "X", false, true)], Path.Combine(_temp, "app"), "", "F", [], keepSubfolders: true);

        Assert.True(result.IsOk, string.Join(" | ", result.Problems));
        Assert.Equal("F/" + new string('n', FolderPath.MaxSegmentLength), Assert.Single(result.Entries).DesktopFolder);
    }

    [Fact]
    public void FromFolder_KeepingSubfolders_WithoutDesktopFolder_ProgramsStayLoose()
    {
        var exe = File_(@"app\Discos\x.exe");

        var result = ProgramIntake.FromFolder([new(exe, "X", true, true)], Path.Combine(_temp, "app"), "", null, [], keepSubfolders: true);

        Assert.Equal(string.Empty, Assert.Single(result.Entries).DesktopFolder);
    }

    [Fact]
    public void FromFolder_KeepingSubfolders_TreeOpensInTheDesigner_AndSameNameInOtherCaseIsOneFolder()
    {
        var root = Path.Combine(_temp, "app");
        IntakeRow[] rows =
        [
            new(File_(@"app\a.exe"), "A", false, true),
            new(File_(@"app\Discos\b.exe"), "B", false, true),
            new(File_(@"app\Rede\c.exe"), "C", false, true),
        ];
        var entries = ProgramIntake.FromFolder(rows, root, "", "Ferr", [], keepSubfolders: true).Entries;
        var extra = entries[1] with { Id = "d", Name = "D", DesktopFolder = "ferr/DISCOS" };

        var model = new DesignerModel([.. entries, extra], null);
        var top = model.FolderContents("Ferr");

        Assert.Equal(["Ferr/Discos", "Ferr/Rede"], top.Subfolders);
        Assert.Equal(["a"], top.Programs.Select(p => p.Id));
        Assert.Equal(["b", "d"], model.FolderContents("Ferr/Discos").Programs.Select(p => p.Id));
    }

    [Fact]
    public void FromFolder_InputProblems_AreFriendlyAndProduceNoEntries()
    {
        var a = File_(@"app\a.exe");
        var root = Path.Combine(_temp, "app");
        IntakeRow[] one = [new(a, "A", true, true)];

        Assert.Contains("pasta válida", Assert.Single(ProgramIntake.FromFolder(one, "", "", null, []).Problems));
        Assert.Contains("pelo menos um programa", Assert.Single(ProgramIntake.FromFolder([], root, "", null, []).Problems));
        Assert.Contains("nome da pasta", Assert.Single(ProgramIntake.FromFolder(one, root, "", "  ", []).Problems));

        var nowhere = ProgramIntake.FromFolder([new(a, "A", false, false)], root, "", null, []);
        Assert.Empty(nowhere.Entries);
        Assert.Contains(nowhere.Problems, p => p.Contains("pelo menos um lugar"));
    }

    [Fact]
    public void CompatibilityByPath_MatchesTheEntryBasedAnswer()
    {
        var x86 = File_("x86.exe", 0x014C);
        var x64 = File_("x64.exe", 0x8664);
        var script = File_("a.cmd");

        Assert.NotNull(ProgramCompatibility.Check(x86, WinPeArchitecture.X64));
        Assert.Null(ProgramCompatibility.Check(x64, WinPeArchitecture.X64));
        Assert.Null(ProgramCompatibility.Check(script, WinPeArchitecture.X64));
        Assert.Equal("32 bits ⚠", ProgramCompatibility.Label(x86, WinPeArchitecture.X64));
        Assert.Equal("64 bits", ProgramCompatibility.Label(x64, WinPeArchitecture.X64));
        Assert.Equal(
            ProgramCompatibility.Check(new ProgramEntry { Name = "x", SourceExe = x86 }, WinPeArchitecture.X64),
            ProgramCompatibility.Check(x86, WinPeArchitecture.X64));
    }
}

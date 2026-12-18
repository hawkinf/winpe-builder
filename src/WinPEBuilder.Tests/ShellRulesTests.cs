using WinPEBuilder.Core.Programs;
using WinPEBuilder.Launcher.Model;

namespace WinPEBuilder.Tests;

/// <summary>
/// As regras de pasta/menu Iniciar existem num arquivo só (ShellRules), compilado no Core e no launcher. Aqui elas são testadas
/// uma vez, com os dois adapters (ProgramEntry e ProgramItem) para provar que dão o mesmo resultado.
/// </summary>
public sealed class ShellRulesTests
{
    private static ProgramEntry Entry(string id, string name, string category = "Programas", string folder = "", bool menu = true) => new()
    {
        Id = id,
        Name = name,
        Category = category,
        SourceExe = @"C:\x\" + id + ".exe",
        DesktopFolder = folder,
        ShowInStartMenu = menu,
    };

    private static ProgramItem Item(string id, string name, string category = "Programas", string folder = "", bool menu = true) => new()
    {
        Id = id,
        Name = name,
        Category = category,
        Folder = folder,
        StartMenu = menu,
    };

    [Theory]
    [InlineData(" a / b ", "f:A/B")]
    [InlineData("Ferramentas", "f:FERRAMENTAS")]
    [InlineData("A//B/", "f:A/B")]
    [InlineData("", "f:")]
    public void FolderKey_IgnoresCaseSpacesAndEmptyLevels(string path, string expected)
    {
        Assert.Equal(expected, ShellRules.FolderKey(path));
        Assert.Equal(expected, FolderPath.Key(path));
        Assert.Equal(expected, ManifestReader.FolderKey(path));
    }

    [Fact]
    public void FolderContents_SameAnswerForBothAdapters()
    {
        var specs = new (string Id, string Name, string Folder)[]
        {
            ("a", "Zeta", "Disco"), ("b", "alfa", "disco/Teste"), ("c", "Beta", "Disco"), ("d", "Solto", ""), ("e", "Outro", "Rede"),
        };
        var entries = specs.Select(s => Entry(s.Id, s.Name, folder: s.Folder)).ToList();
        var items = specs.Select(s => Item(s.Id, s.Name, folder: s.Folder)).ToList();

        var fromCore = DesktopLayoutHelper.FolderContents(entries, "Disco");
        var fromLauncher = ManifestReader.FolderContents(items, "Disco");

        Assert.Equal(["Beta", "Zeta"], fromCore.Programs.Select(p => p.Name));
        Assert.Equal(fromCore.Programs.Select(p => p.Id), fromLauncher.Programs.Select(p => p.Id));
        Assert.Equal(["disco/Teste"], fromCore.Subfolders);
        Assert.Equal(fromCore.Subfolders, fromLauncher.Subfolders);
    }

    [Fact]
    public void FolderContents_ProgramWithInvalidFolderIsInNoFolder()
    {
        var tooLong = new string('x', FolderPath.MaxSegmentLength + 1);

        var view = DesktopLayoutHelper.FolderContents([Entry("a", "A", folder: tooLong)], tooLong);

        Assert.Empty(view.Programs);
        Assert.Empty(view.Subfolders);
    }

    [Fact]
    public void StartMenu_SameOrderForBothAdapters_WithAndWithoutManualOrder()
    {
        var specs = new (string Id, string Name, string Category, bool Menu)[]
        {
            ("a", "Zeta", "Rede", true), ("b", "alfa", "Disco", true), ("c", "Beta", "disco ", true), ("d", "Oculto", "Rede", false),
            ("e", "Padrao", "", true),
        };
        var entries = specs.Select(s => Entry(s.Id, s.Name, s.Category, menu: s.Menu)).ToList();
        var items = specs.Select(s => Item(s.Id, s.Name, s.Category, menu: s.Menu)).ToList();

        foreach (IList<string>? order in new IList<string>?[] { null, new[] { "c:REDE", "p:a", "c:DISCO", "p:c" } })
        {
            var core = StartMenuModel.Build(entries, order is null ? null : [.. order])
                .Select(g => g.Category + ":" + string.Join(",", g.Programs.Select(p => p.Id))).ToList();
            var launcher = ManifestReader.GroupForStartMenu(items, order)
                .Select(g => g.Key + ":" + string.Join(",", g.Value.Select(p => p.Id))).ToList();

            Assert.Equal(core, launcher);
            Assert.DoesNotContain("d", core.SelectMany(line => line.Split(':')[1].Split(',')));
        }
    }

    [Fact]
    public void StartMenu_DefaultAndManualOrderRulesHold()
    {
        var items = new[] { Item("a", "Zeta", "Rede"), Item("b", "alfa", "Disco"), Item("c", "Beta", "disco "), Item("e", "Padrao", "") };

        var alphabetical = ShellRules.GroupForStartMenu(items).Select(g => g.Name).ToList();
        var manual = ShellRules.GroupForStartMenu(items, ["c:REDE", "c:PROGRAMAS"]).Select(g => g.Name).ToList();

        Assert.Equal(["Disco", "Programas", "Rede"], alphabetical);
        Assert.Equal(["Rede", "Programas", "Disco"], manual);
        Assert.Equal(["b", "c"], ShellRules.GroupForStartMenu(items).First().Items.Select(p => p.Id));
    }
}

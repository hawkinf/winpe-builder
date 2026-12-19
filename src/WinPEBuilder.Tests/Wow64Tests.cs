using Microsoft.Win32;
using WinPEBuilder.Core;
using WinPEBuilder.Core.Adk;
using WinPEBuilder.Core.Build;
using WinPEBuilder.Core.Build.Wow64;
using WinPEBuilder.Core.Programs;

namespace WinPEBuilder.Tests;

/// <summary>WOW64 (programas de 32 bits no WinPE x64): lista de arquivos, cópia, registro, versão e regras de opções.</summary>
public sealed class Wow64Tests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "wpb-wow-" + Guid.NewGuid().ToString("N"));
    private string Src => Path.Combine(_temp, "src");
    private string Dst => Path.Combine(_temp, "dst");

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            foreach (var f in Directory.EnumerateFiles(_temp, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }

            Directory.Delete(_temp, recursive: true);
        }
    }

    private static void Put(string root, string relative, string content = "x")
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    // ---- lista ----

    [Fact]
    public void FileList_IsEmbeddedAndCoversTheWow64Core()
    {
        var entries = Wow64Files.Entries;

        Assert.True(entries.Count > 250);
        Assert.Contains(entries, e => e.RelativePath == @"\Windows\System32\wow64.dll" && !e.WithMui);
        Assert.Contains(entries, e => e.RelativePath == @"\Windows\SysWOW64\kernel32.dll" && e.WithMui);
        Assert.Contains(entries, e => e.RelativePath == @"\Windows\SysWOW64\C_*.NLS");
        Assert.All(entries, e => Assert.StartsWith(@"\Windows\", e.RelativePath, StringComparison.OrdinalIgnoreCase));
    }

    // ---- cópia de arquivos ----

    [Fact]
    public void Copy_CopiesListedFilesWildcardsDirectoriesMuiAndWinSxS_NeverOverwritesExisting()
    {
        Put(Src, @"Windows\System32\wow64.dll", "novo");
        Put(Src, @"Windows\System32\ntdll.dll", "do-install-wim");
        Put(Src, @"Windows\System32\imageres.dll", "res");
        Put(Src, @"Windows\SysWOW64\kernel32.dll");
        Put(Src, @"Windows\SysWOW64\en-US\kernel32.dll.mui");
        Put(Src, @"Windows\SysWOW64\pt-BR\kernel32.dll.mui");
        Put(Src, @"Windows\SysWOW64\C_1252.NLS");
        Put(Src, @"Windows\SysWOW64\KBDUS.DLL");
        Put(Src, @"Windows\SysWOW64\wbem\repository\a.mof");
        Put(Src, @"Windows\SysWOW64\naolistado.dll");
        Put(Src, @"Windows\WinSxS\x86_microsoft.windows.common-controls_6595b64144ccf1df_6.0.1_none_abc\comctl32.dll");
        Put(Src, @"Windows\WinSxS\amd64_outro_1.0\nao.dll");
        Put(Src, @"Windows\WinSxS\Manifests\x86_microsoft.windows.common-controls_6595b64144ccf1df_6.0.1_none_abc.manifest");
        Put(Dst, @"Windows\System32\ntdll.dll", "do-winpe");
        Put(Dst, @"Windows\SysWOW64\kernel32.dll", "x86-velho-do-adk");

        var result = Wow64Copier.Copy(Src, Dst, _ => { }, CancellationToken.None);

        Assert.Equal("novo", File.ReadAllText(Path.Combine(Dst, @"Windows\System32\wow64.dll")));
        Assert.Equal("do-winpe", File.ReadAllText(Path.Combine(Dst, @"Windows\System32\ntdll.dll"))); // nunca sobrescreve o do WinPE
        Assert.True(File.Exists(Path.Combine(Dst, @"Windows\SysWOW64\kernel32.dll")));
        Assert.True(File.Exists(Path.Combine(Dst, @"Windows\SysWOW64\en-US\kernel32.dll.mui")));
        Assert.True(File.Exists(Path.Combine(Dst, @"Windows\SysWOW64\pt-BR\kernel32.dll.mui")));
        Assert.True(File.Exists(Path.Combine(Dst, @"Windows\SysWOW64\C_1252.NLS")));
        Assert.True(File.Exists(Path.Combine(Dst, @"Windows\SysWOW64\KBDUS.DLL")));
        Assert.True(File.Exists(Path.Combine(Dst, @"Windows\SysWOW64\wbem\repository\a.mof")));
        Assert.True(File.Exists(Path.Combine(Dst, @"Windows\SysWOW64\imageres.dll")));
        Assert.False(File.Exists(Path.Combine(Dst, @"Windows\SysWOW64\naolistado.dll")));
        Assert.True(File.Exists(Path.Combine(Dst, @"Windows\WinSxS\x86_microsoft.windows.common-controls_6595b64144ccf1df_6.0.1_none_abc\comctl32.dll")));
        Assert.False(Directory.Exists(Path.Combine(Dst, @"Windows\WinSxS\amd64_outro_1.0")));
        Assert.True(File.Exists(Path.Combine(Dst, @"Windows\WinSxS\Manifests\x86_microsoft.windows.common-controls_6595b64144ccf1df_6.0.1_none_abc.manifest")));
        Assert.True(result.Copied + result.Replaced >= 10);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(1, result.Replaced); // SysWOW64 do ADK (outra revisão) é trocada: o conjunto x86 fica de uma revisão só
        Assert.Equal("x", File.ReadAllText(Path.Combine(Dst, @"Windows\SysWOW64\kernel32.dll")));
        Assert.True(result.Missing > 0);
    }

    [Fact]
    public void Copy_ClearsReadOnlyAttribute_AndHonoursCancellation()
    {
        Put(Src, @"Windows\SysWOW64\kernel32.dll");
        File.SetAttributes(Path.Combine(Src, @"Windows\SysWOW64\kernel32.dll"), FileAttributes.ReadOnly);

        Wow64Copier.Copy(Src, Dst, _ => { }, CancellationToken.None);

        Assert.Equal(FileAttributes.Normal, File.GetAttributes(Path.Combine(Dst, @"Windows\SysWOW64\kernel32.dll")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => Wow64Copier.Copy(Src, Path.Combine(_temp, "dst2"), _ => { }, cts.Token));
    }


    [Theory]
    [InlineData("x86_microsoft.windows.c..-controls.resources_6595b64144ccf1df_5.82.26100.1591_af-za_518a2f37f5eafad8", false, true)]
    [InlineData("x86_microsoft.windows.c..-controls.resources_6595b64144ccf1df_5.82.26100.1591_pt-br_a1b2c3", false, false)]
    [InlineData("x86_microsoft.windows.c..-controls.resources_6595b64144ccf1df_5.82.26100.1591_en-us_a1b2c3", false, false)]
    [InlineData("x86_microsoft.windows.common-controls_6595b64144ccf1df_6.0.26100.1_none_abc", false, false)]
    public void ResourceFolders_OfUnusedLanguages_AreSkipped(string name, bool _, bool unwanted)
    {
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "en-us", "pt-BR" };

        Assert.Equal(unwanted, Wow64Copier.IsUnwantedResourceLanguage(name, wanted));
    }

    [Fact]
    public void Languages_AreDiscoveredFromSysWow64_AlwaysIncludingEnUs()
    {
        Put(Src, @"Windows\SysWOW64\pt-BR\a.mui");
        Put(Src, @"Windows\SysWOW64\wbem\b.dll");
        Put(Src, @"Windows\SysWOW64\drivers\c.sys");

        var languages = Wow64Copier.Languages(Src);

        Assert.Equal(["en-us", "pt-br"], languages.Select(l => l.ToLowerInvariant()).Order());
    }

    [Fact]
    public void Copy_SkipsWinSxSResourceFoldersOfOtherLanguages_AndKeepsWantedOnes()
    {
        Put(Src, @"Windows\SysWOW64\pt-BR\x.mui");
        Put(Src, @"Windows\WinSxS\x86_microsoft.windows.c..-controls.resources_6595b64144ccf1df_5.82.1_pt-br_aaa\comctl32.dll.mui");
        Put(Src, @"Windows\WinSxS\x86_microsoft.windows.c..-controls.resources_6595b64144ccf1df_5.82.1_af-za_bbb\comctl32.dll.mui");
        Put(Src, @"Windows\WinSxS\Manifests\x86_microsoft.windows.c..-controls.resources_6595b64144ccf1df_5.82.1_pt-br_aaa.manifest");
        Put(Src, @"Windows\WinSxS\Manifests\x86_microsoft.windows.c..-controls.resources_6595b64144ccf1df_5.82.1_af-za_bbb.manifest");

        Wow64Copier.Copy(Src, Dst, _ => { }, CancellationToken.None);

        Assert.True(Directory.Exists(Path.Combine(Dst, @"Windows\WinSxS\x86_microsoft.windows.c..-controls.resources_6595b64144ccf1df_5.82.1_pt-br_aaa")));
        Assert.False(Directory.Exists(Path.Combine(Dst, @"Windows\WinSxS\x86_microsoft.windows.c..-controls.resources_6595b64144ccf1df_5.82.1_af-za_bbb")));
        Assert.True(File.Exists(Path.Combine(Dst, @"Windows\WinSxS\Manifests\x86_microsoft.windows.c..-controls.resources_6595b64144ccf1df_5.82.1_pt-br_aaa.manifest")));
        Assert.False(File.Exists(Path.Combine(Dst, @"Windows\WinSxS\Manifests\x86_microsoft.windows.c..-controls.resources_6595b64144ccf1df_5.82.1_af-za_bbb.manifest")));
    }

    // ---- registro ----

    [Theory]
    [InlineData("x86_microsoft.windows.common-controls_6595b64144ccf1df_6.0.1_none_abc", "x86_microsoft.windows.common-controls_*", true)]
    [InlineData("X86_MICROSOFT.WINDOWS.COMMON-CONTROLS_1", "x86_microsoft.windows.common-controls_*", true)]
    [InlineData("amd64_microsoft.windows.common-controls_1", "x86_microsoft.windows.common-controls_*", false)]
    [InlineData("x86_microsoft.windows.gdiplus_abc", "x86_microsoft.windows.c..-controls.resources_*", false)]
    [InlineData("abc", "abc", true)]
    [InlineData("abcd", "abc", false)]
    [InlineData("xabc", "abc", false)]
    [InlineData("anything", "*", true)]
    public void RegistryCopier_WildcardMatch(string name, string pattern, bool expected) =>
        Assert.Equal(expected, RegistryCopier.Matches(name, pattern));

    [Fact]
    public void RegistryCopier_CopiesValuesOfEveryKindAndNestedKeys_AndMatchingChildren()
    {
        var root = @"Software\WPB_Test_" + Guid.NewGuid().ToString("N");
        using var hkcu = Registry.CurrentUser;
        try
        {
            using (var src = hkcu.CreateSubKey(root + @"\src"))
            {
                using var tree = src.CreateSubKey(@"Wow6432Node\CLSID\{abc}");
                tree.SetValue(string.Empty, "padrão");
                tree.SetValue("Numero", 42, RegistryValueKind.DWord);
                tree.SetValue("Grande", 1234567890123L, RegistryValueKind.QWord);
                tree.SetValue("Multi", new[] { "a", "b" }, RegistryValueKind.MultiString);
                tree.SetValue("Bin", new byte[] { 1, 2, 3 }, RegistryValueKind.Binary);
                tree.SetValue("Exp", "%SystemRoot%\\x", RegistryValueKind.ExpandString);
                using var inner = tree.CreateSubKey(@"InprocServer32");
                inner.SetValue(string.Empty, @"C:\x.dll");
                src.CreateSubKey(@"Winners\x86_um_1.0").SetValue("v", "1");
                src.CreateSubKey(@"Winners\x86_um_2.0").SetValue("v", "2");
                src.CreateSubKey(@"Winners\amd64_um_1.0").SetValue("v", "3");
            }

            using var s = hkcu.OpenSubKey(root + @"\src")!;
            using var d = hkcu.CreateSubKey(root + @"\dst");
            var keys = RegistryCopier.CopyTree(s, d, @"Wow6432Node\CLSID");
            var matched = RegistryCopier.CopyMatching(s, d, "Winners", "x86_um_*");
            var none = RegistryCopier.CopyTree(s, d, "NaoExiste");

            using var copied = d.OpenSubKey(@"Wow6432Node\CLSID\{abc}")!;
            Assert.Equal("padrão", copied.GetValue(string.Empty));
            Assert.Equal(42, copied.GetValue("Numero"));
            Assert.Equal(1234567890123L, copied.GetValue("Grande"));
            Assert.Equal(new[] { "a", "b" }, (string[])copied.GetValue("Multi")!);
            Assert.Equal(new byte[] { 1, 2, 3 }, (byte[])copied.GetValue("Bin")!);
            Assert.Equal("%SystemRoot%\\x", copied.GetValue("Exp", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
            Assert.Equal(RegistryValueKind.ExpandString, copied.GetValueKind("Exp"));
            Assert.Equal(@"C:\x.dll", d.OpenSubKey(@"Wow6432Node\CLSID\{abc}\InprocServer32")!.GetValue(string.Empty));
            Assert.Equal(3, keys); // CLSID + {abc} + InprocServer32
            Assert.Equal(2, matched);
            Assert.NotNull(d.OpenSubKey(@"Winners\x86_um_1.0"));
            Assert.NotNull(d.OpenSubKey(@"Winners\x86_um_2.0"));
            Assert.Null(d.OpenSubKey(@"Winners\amd64_um_1.0"));
            Assert.Equal(0, none);
        }
        finally
        {
            hkcu.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }

    // ---- versão ----

    [Fact]
    public void ParseWimVersion_ReadsTheImageVersion_NotTheDismToolVersion()
    {
        string[] english =
        [
            "Deployment Image Servicing and Management tool", "Version: 10.0.19041.3636", "",
            "Details for image : D:\\sources\\install.wim", "Index : 1", "Name : Windows 11 Pro", "Version : 10.0.26100", "ServicePack Build : 1742",
        ];
        string[] portuguese = ["Versão: 10.0.19041.3636", "Detalhes da imagem", "Versão : 10.0.26100", "Build do Service Pack : 1"];

        Assert.Equal("10.0.26100", DismInfo.Version(english));
        Assert.Equal("10.0.26100", DismInfo.Version(portuguese));
        Assert.Null(DismInfo.Version(["nada aqui"]));
        Assert.Equal("pt-BR", DismInfo.DefaultLanguageOf(["Languages :", "\tpt-BR (Default)"]));
        Assert.Equal("en-US", DismInfo.DefaultLanguageOf(["Idiomas :", "\ten-US (Padrão)"]));
        Assert.Null(DismInfo.DefaultLanguageOf(["sem idioma"]));
        Assert.Equal("26100", DismInfo.BuildNumber("10.0.26100"));
        Assert.Null(DismInfo.BuildNumber(null));
    }

    [Fact]
    public async Task ReadWimInfo_RunsGetWimInfoOnIndex1_AndParsesVersionLanguageAndRevision()
    {
        var kit = new AdkInstall(Path.Combine(_temp, "kit"));
        var runner = new ScriptedRunner(_ => (0, ["Version : 10.0.26100", "ServicePack Build : 1742", "Languages :", "\tpt-BR (Default)"]));

        var info = await DismInfo.ReadAsync(runner, kit, @"D:\sources\install.wim", CancellationToken.None);

        Assert.Equal(("10.0.26100", "pt-BR", (int?)1742, "26100"), (info.Version, info.Language, info.Revision, info.BuildNumber));
        var command = Assert.Single(runner.Commands);
        Assert.Equal(kit.DismExe, command.FileName);
        Assert.Equal("/Get-WimInfo /WimFile:\"D:\\sources\\install.wim\" /Index:1", command.Arguments);
    }

    [Fact]
    public void MountedRevision_ReadsTheKernelOfTheMountedImage_NullWithoutAVersionedKernel()
    {
        var mount = Path.Combine(_temp, "mount");
        var kernel = Path.Combine(mount, "Windows", "System32", "ntoskrnl.exe");
        Assert.Null(DismInfo.MountedRevision(mount));          // sem kernel

        Directory.CreateDirectory(Path.GetDirectoryName(kernel)!);
        File.WriteAllText(kernel, "não é um executável");
        Assert.Null(DismInfo.MountedRevision(mount));          // sem informação de versão

        File.Copy(Path.Combine(Environment.SystemDirectory, "ntoskrnl.exe"), kernel, overwrite: true);
        Assert.True(DismInfo.MountedRevision(mount) > 0);      // kernel real: a revisão (UBR) do Windows deste PC
    }

    // ---- opções ----

    private BuildOptions Options(string? wow64, WinPeArchitecture arch = WinPeArchitecture.X64) => new()
    {
        WorkDirectory = Path.Combine(_temp, "work"),
        OutputIsoPath = Path.Combine(_temp, "out.iso"),
        Architecture = arch,
        Wow64IsoPath = wow64,
    };

    [Fact]
    public void Options_Wow64_OnlyForX64_AndNeedsAnExistingIso()
    {
        var iso = Path.Combine(_temp, "win.iso");
        Put(_temp, "win.iso");

        Assert.Empty(Options(iso).Validate());
        Assert.Contains(Options(iso, WinPeArchitecture.X86).Validate(), e => e.Contains("só existe no WinPE de 64 bits"));
        Assert.Contains(Options(Path.Combine(_temp, "sumiu.iso")).Validate(), e => e.Contains("Selecione a ISO"));
        Assert.Empty(Options(null).Validate());
        Assert.False(Options("  ").Wow64Enabled);
        Assert.True(Options(iso).Wow64Enabled);
    }

    [Fact]
    public void Compatibility_X86OnX64_WarnsOnlyWithoutWow64()
    {
        var exe = Path.Combine(_temp, "x86.exe");
        var bytes = new byte[256];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        bytes[0x80] = (byte)'P';
        bytes[0x81] = (byte)'E';
        BitConverter.GetBytes((ushort)0x014C).CopyTo(bytes, 0x84);
        Directory.CreateDirectory(_temp);
        File.WriteAllBytes(exe, bytes);

        Assert.NotNull(ProgramCompatibility.Check(exe, WinPeArchitecture.X64));
        Assert.Null(ProgramCompatibility.Check(exe, new WinPeTarget(WinPeArchitecture.X64, Wow64: true)));
        Assert.Equal("32 bits ⚠", ProgramCompatibility.Label(exe, WinPeArchitecture.X64));
        Assert.Equal("32 bits", ProgramCompatibility.Label(exe, new WinPeTarget(WinPeArchitecture.X64, Wow64: true)));
        Assert.Null(ProgramCompatibility.Check(exe, new WinPeTarget(WinPeArchitecture.X86, Wow64: true))); // 32 bits no x86 sempre roda
    }

    [Fact]
    public void Target_Wow64OnlyCountsOnX64_AndTheDefaultIsX64WithoutWow64()
    {
        Assert.True(new WinPeTarget(WinPeArchitecture.X64, Wow64: true).HasWow64);
        Assert.False(new WinPeTarget(WinPeArchitecture.X86, Wow64: true).HasWow64);
        Assert.Equal(new WinPeTarget(WinPeArchitecture.X64), default);
        WinPeTarget fromArchitecture = WinPeArchitecture.X86;
        Assert.Equal(new WinPeTarget(WinPeArchitecture.X86, Wow64: false), fromArchitecture);
    }

    [Fact]
    public void Warnings_WithWow64Target_DoNotFlag32BitPrograms_ButStillFlagArm64()
    {
        var x86 = Path.Combine(_temp, "x86.exe");
        var arm = Path.Combine(_temp, "arm.exe");
        foreach (var (path, machine) in new[] { (x86, (ushort)0x014C), (arm, (ushort)0xAA64) })
        {
            var bytes = new byte[256];
            bytes[0] = (byte)'M';
            bytes[1] = (byte)'Z';
            BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
            bytes[0x80] = (byte)'P';
            bytes[0x81] = (byte)'E';
            BitConverter.GetBytes(machine).CopyTo(bytes, 0x84);
            Directory.CreateDirectory(_temp);
            File.WriteAllBytes(path, bytes);
        }

        List<ProgramEntry> programs = [new() { Name = "Velho", SourceExe = x86 }, new() { Name = "Braço", SourceExe = arm }];

        Assert.Equal(2, ProgramCompatibility.Warnings(programs, WinPeArchitecture.X64).Count);
        var withWow64 = ProgramCompatibility.Warnings(programs, new WinPeTarget(WinPeArchitecture.X64, Wow64: true));
        Assert.StartsWith("Braço:", Assert.Single(withWow64));
    }

    [Fact]
    public void BuildRequest_MapsTheWow64Iso_OnlyForX64()
    {
        var iso = Path.Combine(_temp, "win.iso");
        Put(_temp, "win.iso");
        var settings = new UserSettings { OutputIsoPath = Path.Combine(_temp, "o.iso"), Wow64IsoPath = iso };

        var x64 = BuildRequest.FromSettings(settings, Path.Combine(_temp, "w"), null);
        var x86 = BuildRequest.FromSettings(settings with { Architecture = WinPeArchitecture.X86 }, Path.Combine(_temp, "w"), null);

        Assert.Equal(iso, x64.Options!.Wow64IsoPath);
        Assert.Null(x86.Options!.Wow64IsoPath);
        var missing = (settings with { Wow64IsoPath = "Z:\\nao.iso" }).FindMissingFiles();
        Assert.Contains(missing, m => m.Contains("WOW64"));
        Assert.DoesNotContain(settings.FindMissingFiles(), m => m.Contains("WOW64"));
    }

    // ---- orquestração (runner simulado) ----

    private (Wow64Installer Installer, ScriptedRunner Runner, BuildLayout Layout) Installer(string isoRoot, string installVersion, string bootVersion)
    {
        var runner = new ScriptedRunner(c =>
        {
            if (c.FileName.EndsWith("powershell.exe", StringComparison.OrdinalIgnoreCase) && c.Arguments.Contains("Mount-DiskImage"))
            {
                return (0, ["E"]);
            }

            if (c.Arguments.StartsWith("/Get-WimInfo"))
            {
                var version = c.Arguments.Contains("install.wim") ? installVersion : bootVersion;
                return (0, ["Deployment Image Servicing and Management tool", "Version: 10.0.19041.3636", "Index : 1", $"Version : {version}"]);
            }

            return (0, []);
        });
        var layout = new BuildLayout(Path.Combine(_temp, "work"));
        Directory.CreateDirectory(layout.Mount);
        return (new Wow64Installer(runner, new AdkInstall(Path.Combine(_temp, "kit")), _ => isoRoot), runner, layout);
    }

    [Fact]
    public async Task Install_DifferentWindowsBuild_IsRefusedBeforeAnythingIsMountedOrCopied_AndTheIsoIsDismounted()
    {
        var root = Path.Combine(_temp, "iso");
        Put(root, @"sources\install.wim");
        var (installer, runner, layout) = Installer(root, "10.0.19045", "10.0.26100");

        var ex = await Assert.ThrowsAsync<BuildException>(() => installer.InstallAsync(@"C:\x\win.iso", layout, _ => { }, CancellationToken.None));

        Assert.Contains("MESMA versão", ex.Message);
        Assert.Contains("19045", ex.Message);
        Assert.Contains("26100", ex.Message);
        Assert.Contains(runner.Commands, c => c.Arguments.Contains("Dismount-DiskImage"));
        Assert.DoesNotContain(runner.Commands, c => c.Arguments.StartsWith("/Mount-Image"));
    }

    [Fact]
    public async Task Install_IsoWithoutInstallWim_OrWithEsd_GivesFriendlyMessages()
    {
        var empty = Path.Combine(_temp, "iso-vazia");
        Directory.CreateDirectory(Path.Combine(empty, "sources"));
        var esd = Path.Combine(_temp, "iso-esd");
        Put(esd, @"sources\install.esd");

        var (a, _, layoutA) = Installer(empty, "10.0.26100", "10.0.26100");
        var (b, _, layoutB) = Installer(esd, "10.0.26100", "10.0.26100");

        var none = await Assert.ThrowsAsync<BuildException>(() => a.InstallAsync("x.iso", layoutA, _ => { }, CancellationToken.None));
        var esdEx = await Assert.ThrowsAsync<BuildException>(() => b.InstallAsync("x.iso", layoutB, _ => { }, CancellationToken.None));

        Assert.Contains("install.wim", none.Message);
        Assert.Contains("install.esd", esdEx.Message);
    }

    [Fact]
    public async Task Install_SameBuild_MountsInstallWimReadOnly_ThenDiscardsItAndDismountsTheIso()
    {
        var root = Path.Combine(_temp, "iso");
        Put(root, @"sources\install.wim");
        var (installer, runner, layout) = Installer(root, "10.0.26100", "10.0.26100");

        // sem arquivos de origem o instalador recusa ("nenhum arquivo do WOW64"), mas só depois de montar só leitura e antes de tocar no registro
        var ex = await Assert.ThrowsAsync<BuildException>(() => installer.InstallAsync("x.iso", layout, _ => { }, CancellationToken.None));

        Assert.Contains("Nenhum arquivo do WOW64", ex.Message);
        var mount = Assert.Single(runner.Commands, c => c.Arguments.StartsWith("/Mount-Image"));
        Assert.Contains("/ReadOnly", mount.Arguments);
        Assert.Contains("install.wim", mount.Arguments);
        Assert.Contains(runner.Commands, c => c.Arguments.StartsWith("/Unmount-Image") && c.Arguments.EndsWith("/Discard"));
        Assert.Contains(runner.Commands, c => c.Arguments.Contains("Dismount-DiskImage"));
        Assert.DoesNotContain(runner.Commands, c => c.FileName.EndsWith("reg.exe", StringComparison.OrdinalIgnoreCase));
    }
}

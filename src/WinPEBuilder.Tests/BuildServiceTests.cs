using WinPEBuilder.Core;
using WinPEBuilder.Core.Adk;
using WinPEBuilder.Core.Build;
using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Tests;

/// <summary>Runner que registra os comandos e deixa o teste simular o efeito deles no disco.</summary>
internal sealed class ScriptedRunner(Func<CommandSpec, (int Exit, string[] Lines)> handler) : IProcessRunner
{
    public List<CommandSpec> Commands { get; } = [];

    public Task<int> RunAsync(CommandSpec command, Action<string> onOutput, CancellationToken cancellationToken)
    {
        Commands.Add(command);
        var (exit, lines) = handler(command);
        foreach (var line in lines)
        {
            onOutput(line);
        }

        return Task.FromResult(exit);
    }
}

public sealed class BuildServiceTests : IDisposable
{
    // Curto de propósito: com a atualização cumulativa a pasta de trabalho é recusada acima de 80 caracteres.
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "wpb" + Guid.NewGuid().ToString("N")[..10]);
    private string WorkRoot => Path.Combine(_temp, "app");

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

    private static void Touch(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    private AdkInstall FakeKit(WinPeArchitecture arch, params string[] components)
    {
        var kit = new AdkInstall(Path.Combine(_temp, "kit"));
        Touch(kit.DismExe);
        Touch(kit.OscdimgExe);
        Touch(kit.CopypeCmd);
        Touch(kit.WinPeWim(arch));
        var oscdimgDir = Path.Combine(kit.DeploymentToolsRoot, arch.ToAdkName(), "Oscdimg");
        Touch(Path.Combine(oscdimgDir, "etfsboot.com"));
        Touch(Path.Combine(oscdimgDir, "efisys.bin"));
        Touch(Path.Combine(oscdimgDir, "efisys_noprompt.bin"));
        Directory.CreateDirectory(kit.OptionalComponentsDirectory(arch));
        foreach (var c in components)
        {
            Touch(Path.Combine(kit.OptionalComponentsDirectory(arch), c + ".cab"));
            Touch(Path.Combine(kit.OptionalComponentsDirectory(arch), "en-us", c + "_en-us.cab"));
        }

        return kit;
    }

    private BuildOptions Options(WinPeArchitecture arch = WinPeArchitecture.X64, IReadOnlyList<string>? components = null) => new()
    {
        Architecture = arch,
        WorkDirectory = Path.Combine(WorkRoot, "work", arch.ToAdkName()),
        OutputIsoPath = Path.Combine(_temp, "out", "x.iso"),
        OptionalComponents = components ?? [],
    };

    /// <summary>
    /// Testes que RODAM a atualização precisam de uma pasta de trabalho real (dentro de <see cref="WorkRoot"/>, no TEMP) que caiba no
    /// limite do <see cref="CumulativeUpdateFeature"/>. Se o TEMP desta máquina for longo demais, falha aqui com a explicação, em vez
    /// de um erro de validação confuso no meio do teste.
    /// </summary>
    private static BuildOptions WithRoomForTheUpdate(BuildOptions options)
    {
        var length = Path.GetFullPath(options.WorkDirectory).Length;
        Assert.True(
            length <= CumulativeUpdateFeature.MaxWorkDirectoryLength,
            $"O TEMP desta máquina ({Path.GetTempPath()}) deixa a pasta de trabalho do teste com {length} caracteres; a atualização aceita até "
            + $"{CumulativeUpdateFeature.MaxWorkDirectoryLength}. Rode os testes com um TEMP mais curto (ex.: set TEMP=C:\\t).");
        return options;
    }

    /// <summary>Simula o copype criando o mesmo layout que ele cria.</summary>
    private (int, string[]) FakeCopype(CommandSpec c, string workDir)
    {
        if (c.FileName.EndsWith("oscdimg.exe", StringComparison.OrdinalIgnoreCase))
        {
            Touch(Path.Combine(_temp, "out", "x.iso"));
        }

        if (c.FileName.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase) && c.Arguments.Contains("copype.cmd"))
        {
            Touch(Path.Combine(workDir, "media", "sources", "boot.wim"));
            Directory.CreateDirectory(Path.Combine(workDir, "mount"));
            Directory.CreateDirectory(Path.Combine(workDir, "fwfiles"));
        }

        return (0, []);
    }

    private static readonly IProgress<BuildProgress> NoProgress = new Progress<BuildProgress>(_ => { });

    [Fact]
    public void Resolve_AddsDependenciesInInstallOrder()
    {
        var names = OptionalComponents.Resolve(["WinPE-DismCmdlets"]).Select(c => c.Name).ToList();
        Assert.Equal(["WinPE-WMI", "WinPE-NetFx", "WinPE-Scripting", "WinPE-PowerShell", "WinPE-DismCmdlets"], names);
        Assert.Throws<ArgumentException>(() => OptionalComponents.Resolve(["WinPE-Inventado"]));
    }

    [Fact]
    public void Resolve_Duplicates_AreCollapsed()
    {
        var names = OptionalComponents.Resolve(["winpe-wmi", "WinPE-WMI", "WinPE-NetFx"]).Select(c => c.Name).ToList();
        Assert.Equal(["WinPE-WMI", "WinPE-NetFx"], names);
    }

    [Fact]
    public void Validate_ReportsFriendlyErrors()
    {
        var bad = new BuildOptions
        {
            WorkDirectory = "w",
            OutputIsoPath = "saida.txt",
            Source = WinPeSourceKind.BootWimFromIso,
            OptionalComponents = ["WinPE-WMI"],
            ScratchSpaceMb = 100,
            VolumeLabel = "tem espaco",
            FilesMode = FilesMode.OnIso,
            FilesFolder = Path.Combine(_temp, "naoexiste"),
        };
        Assert.Equal(6, bad.Validate().Count);
        Assert.Empty(Options().Validate());
    }

    [Fact]
    public async Task Adk_RunsCopypeMountPackagesConfigureUnmountInOrder()
    {
        var kit = FakeKit(WinPeArchitecture.X64, "WinPE-WMI", "WinPE-NetFx", "WinPE-Scripting", "WinPE-PowerShell");
        var options = Options(components: ["WinPE-PowerShell"]);
        var runner = new ScriptedRunner(c => FakeCopype(c, options.WorkDirectory));
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        await service.BuildAsync(options, NoProgress, _ => { }, CancellationToken.None);

        var args = runner.Commands.Select(c => c.Arguments).ToList();
        Assert.Contains("copype.cmd", args[0]);
        Assert.Contains("amd64", args[0]);
        Assert.StartsWith("/Mount-Image", args[1]);
        Assert.Contains("/Index:1", args[1]);

        var packages = args.Where(a => a.Contains("/Add-Package")).ToList();
        Assert.Equal(8, packages.Count); // 4 pacotes (PowerShell + 3 dependências) x (neutro + en-us)
        Assert.Contains("WinPE-WMI.cab", packages[0]);
        Assert.Contains("WinPE-WMI_en-us.cab", packages[1]);
        Assert.Contains("WinPE-PowerShell.cab", packages[6]);

        Assert.Contains(args, a => a.Contains("/Set-InputLocale:pt-BR"));
        Assert.Contains(args, a => a.Contains("/Set-ScratchSpace:512"));
        Assert.EndsWith("/Commit", args[^2]);
        Assert.Contains("-bootdata:2#p0,e,b", args[^1]); // última etapa: oscdimg
        Assert.EndsWith("oscdimg.exe", runner.Commands[^1].FileName);
        Assert.DoesNotContain(args, a => a.Contains("/Discard"));
        Assert.All(runner.Commands.Where(c => c.FileName == kit.DismExe), c => Assert.Equal(kit.WinPeRoot, c.Environment!["WinPERoot"]));
    }

    [Fact]
    public async Task Update_IsAppliedAfterThePackages_CleanedUp_ThenTheBootWimIsCompacted()
    {
        var kit = FakeKit(WinPeArchitecture.X64, "WinPE-WMI", "WinPE-NetFx");
        var msu = Path.Combine(_temp, "windows11.0-kb5043080-x64_abc.msu");
        Touch(msu);
        var options = WithRoomForTheUpdate(Options(components: ["WinPE-NetFx"]) with { UpdatePackagePath = msu });
        var bootWim = Path.Combine(options.WorkDirectory, "media", "sources", "boot.wim");
        var runner = new ScriptedRunner(c =>
        {
            if (c.Arguments.StartsWith("/Export-Image"))
            {
                File.WriteAllBytes(bootWim + ".novo", [1, 2, 3]);
            }

            return FakeCopype(c, options.WorkDirectory);
        });
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);
        var log = new List<string>();

        await service.BuildAsync(options, NoProgress, log.Add, CancellationToken.None);

        var args = runner.Commands.Select(c => c.Arguments).ToList();
        var update = args.FindIndex(a => a.Contains("/Add-Package") && a.Contains(".msu"));
        var lastPackage = args.FindLastIndex(a => a.Contains("/Add-Package") && a.Contains(".cab"));
        var cleanup = args.FindIndex(a => a.Contains("/Cleanup-Image /StartComponentCleanup /ResetBase"));
        var keyboard = args.FindIndex(a => a.Contains("/Set-InputLocale"));
        var commit = args.FindIndex(a => a.EndsWith("/Commit"));
        var export = args.FindIndex(a => a.StartsWith("/Export-Image"));
        Assert.True(lastPackage < update && update < cleanup && cleanup < keyboard && keyboard < commit && commit < export, string.Join(" | ", args));
        Assert.Contains("/ScratchDir:", args[update]);
        Assert.Contains("dism-scratch", args[update]);
        Assert.Contains("/Bootable", args[export]);
        Assert.Equal(3, new FileInfo(bootWim).Length); // o compactado substituiu o original
        Assert.False(File.Exists(bootWim + ".novo"));
    }

    [Fact]
    public void Update_TheAppsDefaultWorkDirectory_FitsTheLimit_ForBothArchitectures()
    {
        var paths = AppPaths.Default();

        foreach (var arch in new[] { WinPeArchitecture.X64, WinPeArchitecture.X86 })
        {
            var work = paths.WorkDirectory(arch);
            Assert.True(work.Length <= CumulativeUpdateFeature.MaxWorkDirectoryLength, $"{work} tem {work.Length} caracteres");
        }
    }

    [Fact]
    public void Update_Validation_NeedsAnExistingMsuOrCab_OfTheSameArchitecture()
    {
        var good = Path.Combine(_temp, "windows11.0-kb5043080-x64_abc.msu");
        var cab = Path.Combine(_temp, "Windows11.0-KB5043080-x64.cab");
        var x86 = Path.Combine(_temp, "windows10.0-kb5000000-x86_abc.msu");
        var txt = Path.Combine(_temp, "leia.txt");
        foreach (var f in new[] { good, cab, x86, txt })
        {
            Touch(f);
        }

        // Só valida (nada roda): pasta de trabalho curta e fixa, para o resultado não depender do tamanho do TEMP desta máquina.
        BuildOptions Short(WinPeArchitecture arch = WinPeArchitecture.X64) => Options(arch) with { WorkDirectory = @"C:\wpb\work\" + arch.ToAdkName() };

        Assert.Empty((Short() with { UpdatePackagePath = good }).Validate());
        Assert.Empty((Short() with { UpdatePackagePath = cab }).Validate());
        Assert.Contains((Short() with { UpdatePackagePath = txt }).Validate(), e => e.Contains("atualização cumulativa"));
        Assert.Contains((Short() with { UpdatePackagePath = Path.Combine(_temp, "sumiu.msu") }).Validate(), e => e.Contains("atualização cumulativa"));
        Assert.Contains((Short() with { UpdatePackagePath = x86 }).Validate(), e => e.Contains("outra arquitetura"));
        Assert.Contains((Short(WinPeArchitecture.X86) with { UpdatePackagePath = good }).Validate(), e => e.Contains("outra arquitetura"));
        Assert.Empty((Short(WinPeArchitecture.X86) with { UpdatePackagePath = x86 }).Validate());

        var limit = @"C:\" + new string('p', CumulativeUpdateFeature.MaxWorkDirectoryLength - 3);
        Assert.Empty((Short() with { UpdatePackagePath = good, WorkDirectory = limit }).Validate());                                    // 80: aceita
        Assert.Contains((Short() with { UpdatePackagePath = good, WorkDirectory = limit + "p" }).Validate(), e => e.Contains("81 caracteres")); // 81: recusa
        Assert.False(CumulativeUpdateFeature.ArchitectureMismatch("kb123.msu", WinPeArchitecture.X64)); // sem arquitetura no nome: não recusa
        Assert.True(CumulativeUpdateFeature.ArchitectureMismatch("windows11.0-kb5043080-arm64_x.msu", WinPeArchitecture.X64));
        Assert.False(Options().UpdateEnabled);

        var deep = Options() with { UpdatePackagePath = good, WorkDirectory = @"C:\" + new string('p', 90) + @"\work\amd64" };
        Assert.Contains(deep.Validate(), e => e.Contains("caminho longo demais"));
        Assert.Empty((deep with { UpdatePackagePath = null }).Validate()); // sem atualização o caminho longo não importa
    }

    [Fact]
    public async Task WithoutUpdate_NoUpdateCleanupOrExportStep()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options();
        var runner = new ScriptedRunner(c => FakeCopype(c, options.WorkDirectory));
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        await service.BuildAsync(options, NoProgress, _ => { }, CancellationToken.None);

        Assert.DoesNotContain(runner.Commands, c => c.Arguments.Contains("/Cleanup-Image") || c.Arguments.StartsWith("/Export-Image") || c.Arguments.Contains(".msu"));
    }

    [Fact]
    public async Task Adk_PackageFailure_DiscardsMountAndThrows()
    {
        var kit = FakeKit(WinPeArchitecture.X64, "WinPE-WMI");
        var options = Options(components: ["WinPE-WMI"]);
        var runner = new ScriptedRunner(c =>
        {
            if (c.Arguments.Contains("/Add-Package"))
            {
                return (1, ["Error: 0x80070002"]);
            }

            return FakeCopype(c, options.WorkDirectory);
        });
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        var ex = await Assert.ThrowsAsync<BuildException>(() =>
            service.BuildAsync(options, NoProgress, _ => { }, CancellationToken.None));

        Assert.Contains("0x80070002", ex.Message);
        Assert.EndsWith("/Discard", runner.Commands[^1].Arguments);
        Assert.Contains("/Unmount-Image", runner.Commands[^1].Arguments);
    }

    [Fact]
    public async Task Adk_ExistingWorkDirectory_IsCleanedIncludingReadOnlyFiles()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options();
        var stale = Path.Combine(options.WorkDirectory, "media", "velho.txt");
        Touch(stale);
        File.SetAttributes(stale, FileAttributes.ReadOnly);
        var runner = new ScriptedRunner(c => FakeCopype(c, options.WorkDirectory));
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        await service.BuildAsync(options, NoProgress, _ => { }, CancellationToken.None);

        Assert.False(File.Exists(stale));
        Assert.Contains("/Cleanup-Mountpoints", runner.Commands[0].Arguments);
    }

    [Fact]
    public async Task StaleMountWithLoadedHives_UnloadsThemThenUnmountsAndCleans()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options();
        var mount = Path.Combine(options.WorkDirectory, "mount");
        Touch(Path.Combine(mount, "Users", "Default", "NTUSER.DAT"));
        var hive = @"HKEY_LOCAL_MACHINE\{bf1a281b-ad7b-4476-ac95-f47682990ce7}" + mount.Replace('\\', '/') + "/Users/Default/ntuser.dat";
        var unloaded = false;
        var runner = new ScriptedRunner(c =>
        {
            if (c.FileName.EndsWith("reg.exe", StringComparison.OrdinalIgnoreCase) && c.Arguments.StartsWith("query"))
            {
                return (0, [@"HKEY_LOCAL_MACHINE\SOFTWARE", hive]);
            }

            if (c.FileName.EndsWith("reg.exe", StringComparison.OrdinalIgnoreCase) && c.Arguments.StartsWith("unload"))
            {
                unloaded = true;
                return (0, ["A operação foi concluída com êxito."]);
            }

            if (c.Arguments.StartsWith("/Unmount-Image"))
            {
                if (!unloaded)
                {
                    return (unchecked((int)0xc1420117), ["Erro: 0xc1420117"]);
                }

                Directory.Delete(mount, recursive: true);
                return (0, []);
            }

            return FakeCopype(c, options.WorkDirectory);
        });
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        await service.BuildAsync(options, NoProgress, _ => { }, CancellationToken.None);

        Assert.Contains(runner.Commands, c => c.FileName.EndsWith("reg.exe", StringComparison.OrdinalIgnoreCase) && c.Arguments.Contains("unload") && c.Arguments.Contains("{bf1a281b"));
        Assert.DoesNotContain(runner.Commands, c => c.FileName.EndsWith("reg.exe", StringComparison.OrdinalIgnoreCase) && c.Arguments.Contains(@"HKEY_LOCAL_MACHINE\SOFTWARE"));
    }

    /// <summary>Simula uma geração que morreu no meio do WOW64: install.wim montado em wow64-src e os dois hives carregados.</summary>
    private (string Wow64Mount, string HiveCopy) LeaveWow64Leftovers(BuildOptions options)
    {
        var wow64Mount = Path.Combine(options.WorkDirectory, "wow64-src");
        Touch(Path.Combine(wow64Mount, "Windows", "System32", "config", "SOFTWARE"));
        var hiveCopy = Path.Combine(options.WorkDirectory, "wow64-software.hive");
        Touch(hiveCopy);
        return (wow64Mount, hiveCopy);
    }

    private static bool IsRegUnload(CommandSpec c, string hive) =>
        c.FileName.EndsWith("reg.exe", StringComparison.OrdinalIgnoreCase) && c.Arguments.StartsWith("unload")
        && c.Arguments.Contains(@"HKLM\" + hive, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public async Task StaleWow64Leftovers_HivesAreUnloadedAndTheInstallWimIsUnmounted_BeforeTheWorkFolderIsDeleted()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options();
        var (wow64Mount, _) = LeaveWow64Leftovers(options);
        var runner = new ScriptedRunner(c =>
        {
            if (c.Arguments.StartsWith("/Unmount-Image") && c.Arguments.Contains("wow64-src"))
            {
                Directory.Delete(wow64Mount, recursive: true);
                return (0, []);
            }

            return FakeCopype(c, options.WorkDirectory);
        });
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        await service.BuildAsync(options, NoProgress, _ => { }, CancellationToken.None);

        var copype = runner.Commands.FindIndex(c => c.Arguments.Contains("copype.cmd"));
        var unloadDst = runner.Commands.FindIndex(c => IsRegUnload(c, "WPB_WOW_DST"));
        var unloadSrc = runner.Commands.FindIndex(c => IsRegUnload(c, "WPB_WOW_SRC"));
        var unmount = runner.Commands.FindIndex(c => c.Arguments.StartsWith("/Unmount-Image") && c.Arguments.Contains("wow64-src") && c.Arguments.Contains("/Discard"));
        Assert.True(unloadDst >= 0 && unloadSrc >= 0, "os hives do WOW64 não foram descarregados");
        Assert.True(unmount >= 0, "o install.wim montado em wow64-src não foi desmontado");
        Assert.True(unloadDst < unmount && unloadSrc < unmount && unmount < copype, "a limpeza precisa vir antes de apagar e recriar a pasta");
    }

    [Fact]
    public async Task StaleWow64MountThatCannotBeReleased_FailsWithFriendlyMessageAndDeletesNothing()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options();
        var (wow64Mount, _) = LeaveWow64Leftovers(options);
        var software = Path.Combine(wow64Mount, "Windows", "System32", "config", "SOFTWARE");
        var runner = new ScriptedRunner(c => c.Arguments.StartsWith("/Unmount-Image") ? (unchecked((int)0xc1420117), ["Erro: 0xc1420117"]) : FakeCopype(c, options.WorkDirectory));
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        var ex = await Assert.ThrowsAsync<BuildException>(() => service.BuildAsync(options, NoProgress, _ => { }, CancellationToken.None));

        Assert.Contains("wow64-src", ex.Message);
        Assert.True(File.Exists(software));
    }

    [Fact]
    public async Task WithoutWow64Leftovers_NoRegistryCommandIsRun()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options();
        Touch(Path.Combine(options.WorkDirectory, "media", "velho.txt"));
        var runner = new ScriptedRunner(c => FakeCopype(c, options.WorkDirectory));
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        await service.BuildAsync(options, NoProgress, _ => { }, CancellationToken.None);

        Assert.DoesNotContain(runner.Commands, c => c.FileName.EndsWith("reg.exe", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(runner.Commands, c => c.Arguments.Contains("wow64-src"));
    }

    [Fact]
    public async Task StaleMountThatCannotBeReleased_FailsWithFriendlyMessageAndDeletesNothing()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options();
        var ntuser = Path.Combine(options.WorkDirectory, "mount", "Users", "Default", "NTUSER.DAT");
        Touch(ntuser);
        var runner = new ScriptedRunner(c => c.FileName.EndsWith("reg.exe", StringComparison.OrdinalIgnoreCase) ? (1, []) : (unchecked((int)0xc1420117), ["Erro: 0xc1420117"]));
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        var ex = await Assert.ThrowsAsync<BuildException>(() => service.BuildAsync(options, NoProgress, _ => { }, CancellationToken.None));

        Assert.Contains("Reinicie", ex.Message);
        Assert.True(File.Exists(ntuser));
    }

    [Fact]
    public async Task WorkDirectoryOutsideAllowedRoot_IsRefusedAndNothingDeleted()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var precious = Path.Combine(_temp, "documentos");
        Touch(Path.Combine(precious, "importante.txt"));
        var options = Options() with { WorkDirectory = precious };
        var runner = new ScriptedRunner(_ => (0, []));
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        await Assert.ThrowsAsync<BuildException>(() => service.BuildAsync(options, NoProgress, _ => { }, CancellationToken.None));

        Assert.True(File.Exists(Path.Combine(precious, "importante.txt")));
        Assert.Empty(runner.Commands);
    }

    [Fact]
    public async Task MissingWinPeAddon_GivesFriendlyMessage()
    {
        var service = new WinPeBuildService(new ScriptedRunner(_ => (0, [])), new AdkLocator([Path.Combine(_temp, "vazio")]), WorkRoot);
        var ex = await Assert.ThrowsAsync<BuildException>(() =>
            service.BuildAsync(Options(WinPeArchitecture.X86), NoProgress, _ => { }, CancellationToken.None));
        Assert.Contains("32 bits", ex.Message);
    }

    [Fact]
    public async Task Cancellation_AfterMount_DiscardsImage()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options();
        using var cts = new CancellationTokenSource();
        var runner = new ScriptedRunner(c =>
        {
            if (c.Arguments.StartsWith("/Mount-Image"))
            {
                cts.Cancel();
            }

            return FakeCopype(c, options.WorkDirectory);
        });
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.BuildAsync(options, NoProgress, _ => { }, cts.Token));

        Assert.EndsWith("/Discard", runner.Commands[^1].Arguments);
    }

    [Fact]
    public async Task BootWimFromIso_CopiesBootFilesExportsIndex1AndMounts()
    {
        var kit = FakeKit(WinPeArchitecture.X86); // só Deployment Tools é necessário nesta fonte
        var isoRoot = Path.Combine(_temp, "isoroot");
        Touch(Path.Combine(isoRoot, "sources", "boot.wim"));
        Touch(Path.Combine(isoRoot, "boot", "etfsboot.com"));
        Touch(Path.Combine(isoRoot, "boot", "boot.sdi"));
        Touch(Path.Combine(isoRoot, "efi", "boot", "bootia32.efi"));
        Touch(Path.Combine(isoRoot, "bootmgr"));
        Touch(Path.Combine(isoRoot, "sources", "install.wim")); // não pode ser copiado
        var iso = Path.Combine(_temp, "win.iso");
        Touch(iso);
        var options = Options(WinPeArchitecture.X86) with { Source = WinPeSourceKind.BootWimFromIso, SourceIsoPath = iso };
        var runner = new ScriptedRunner(c =>
        {
            if (c.FileName == "powershell.exe" && c.Arguments.Contains("Mount-DiskImage"))
            {
                return (0, ["", "Z"]);
            }

            if (c.Arguments.StartsWith("/Export-Image"))
            {
                Touch(Path.Combine(options.WorkDirectory, "media", "sources", "boot.wim"));
            }

            if (c.FileName.EndsWith("oscdimg.exe", StringComparison.OrdinalIgnoreCase))
            {
                Touch(options.OutputIsoPath);
            }

            return (0, []);
        });
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot, _ => isoRoot);

        await service.BuildAsync(options, NoProgress, _ => { }, CancellationToken.None);

        var media = Path.Combine(options.WorkDirectory, "media");
        Assert.True(File.Exists(Path.Combine(media, "boot", "boot.sdi")));
        Assert.True(File.Exists(Path.Combine(media, "efi", "boot", "bootia32.efi")));
        Assert.True(File.Exists(Path.Combine(media, "bootmgr")));
        Assert.False(File.Exists(Path.Combine(media, "sources", "install.wim")));

        var export = runner.Commands.Single(c => c.Arguments.StartsWith("/Export-Image"));
        Assert.Contains("/SourceIndex:1", export.Arguments);
        Assert.Contains("/Bootable", export.Arguments);
        Assert.Contains(runner.Commands, c => c.Arguments.Contains("Dismount-DiskImage"));
        Assert.Contains(runner.Commands, c => c.Arguments.StartsWith("/Mount-Image"));

        // O boot.wim das ISOs do Windows 10 espera rodar de X:\$windows.~bt; sem isto o WinPE mostra erro e reinicia.
        var target = runner.Commands.FindIndex(c => c.Arguments.EndsWith(@"/Set-TargetPath:X:\"));
        Assert.True(target > 0 && target < runner.Commands.FindIndex(c => c.Arguments.Contains("/Commit")));
        Assert.DoesNotContain(runner.Commands, c => c.Arguments.Contains("copype"));
    }

    [Fact]
    public async Task IsoSource_WithoutDeploymentTools_GivesFriendlyMessage_AndTouchesNothing()
    {
        var iso = Path.Combine(_temp, "win.iso");
        Touch(iso);
        var runner = new ScriptedRunner(_ => (0, []));
        var service = new WinPeBuildService(runner, new AdkLocator([Path.Combine(_temp, "vazio")]), WorkRoot);
        var options = Options() with { Source = WinPeSourceKind.BootWimFromIso, SourceIsoPath = iso };

        var ex = await Assert.ThrowsAsync<BuildException>(() => service.BuildAsync(options, NoProgress, _ => { }, CancellationToken.None));

        Assert.Contains("Deployment Tools", ex.Message);
        Assert.Empty(runner.Commands);
    }

    [Fact]
    public async Task AdkSource_ReportsItsCreateStep_AndNoIsoStep()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options();
        var steps = new List<string>();
        var runner = new ScriptedRunner(c => FakeCopype(c, options.WorkDirectory));
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        await service.BuildAsync(options, new SyncProgress<BuildProgress>(p => steps.Add(p.Message)), _ => { }, CancellationToken.None);

        Assert.DoesNotContain(runner.Commands, c => c.Arguments.Contains("/Set-TargetPath"));
        Assert.Contains("Criando a base do WinPE (copype)", steps);
        Assert.DoesNotContain("Extraindo o boot.wim da ISO", steps);
    }

    [Fact]
    public async Task Plan_UpdatePackagesAndFiles_RunsEveryStepInTheMicrosoftOrder()
    {
        var kit = FakeKit(WinPeArchitecture.X64, "WinPE-WMI");
        var msu = Path.Combine(_temp, "windows11.0-kb5043080-x64_abc.msu");
        Touch(msu);
        var files = Path.Combine(_temp, "arquivos");
        Touch(Path.Combine(files, "a.txt"));
        var options = WithRoomForTheUpdate(Options(components: ["WinPE-WMI"]) with { UpdatePackagePath = msu, FilesMode = FilesMode.OnIso, FilesFolder = files });
        var bootWim = Path.Combine(options.WorkDirectory, "media", "sources", "boot.wim");
        var runner = new ScriptedRunner(c =>
        {
            if (c.Arguments.StartsWith("/Export-Image"))
            {
                File.WriteAllBytes(bootWim + ".novo", [1]);
            }

            return FakeCopype(c, options.WorkDirectory);
        });
        var steps = new List<BuildProgress>();

        await new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot)
            .BuildAsync(options, new SyncProgress<BuildProgress>(steps.Add), _ => { }, CancellationToken.None);

        Assert.Equal(
        [
            "Preparando a pasta de trabalho",
            "Criando a base do WinPE (copype)",
            "Montando o boot.wim",
            "Adicionando pacotes opcionais",
            "Aplicando a atualização cumulativa (pode levar de 10 a 40 minutos)",
            "Aplicando ajustes (teclado, espaço temporário)",
            "Criando o script de inicialização (startnet.cmd)",
            "Desmontando e salvando o boot.wim",
            "Compactando o boot.wim (remove o que a atualização substituiu)",
            "Copiando os arquivos para a mídia da ISO",
            "Gerando a ISO (oscdimg)",
            "Concluído",
        ], steps.Select(s => s.Message));
        Assert.All(steps, s => Assert.Equal(11, s.Total));
    }

    [Fact]
    public async Task Plan_Wow64WithUpdate_ComesAfterTheAdjustments_AndBothCountInTheTotal()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var msu = Path.Combine(_temp, "windows11.0-kb5043080-x64_abc.msu");
        var iso = Path.Combine(_temp, "win11.iso");
        Touch(msu);
        Touch(iso);
        var isoRoot = Path.Combine(_temp, "isoroot");
        Touch(Path.Combine(isoRoot, "sources", "install.wim"));
        var options = WithRoomForTheUpdate(Options() with { UpdatePackagePath = msu, Wow64IsoPath = iso });
        var runner = new ScriptedRunner(c =>
        {
            if (c.FileName.EndsWith("powershell.exe", StringComparison.OrdinalIgnoreCase) && c.Arguments.Contains("Mount-DiskImage"))
            {
                return (0, ["E"]);
            }

            return c.Arguments.StartsWith("/Get-WimInfo") ? (0, ["Version : 10.0.26100"]) : FakeCopype(c, options.WorkDirectory);
        });
        var steps = new List<BuildProgress>();

        // Sem arquivos do WOW64 na "ISO" a etapa falha: basta para ver a ordem até ela e o total planejado.
        await Assert.ThrowsAsync<BuildException>(() => new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot, _ => isoRoot)
            .BuildAsync(options, new SyncProgress<BuildProgress>(steps.Add), _ => { }, CancellationToken.None));

        Assert.Equal(
        [
            "Preparando a pasta de trabalho",
            "Criando a base do WinPE (copype)",
            "Montando o boot.wim",
            "Aplicando a atualização cumulativa (pode levar de 10 a 40 minutos)",
            "Aplicando ajustes (teclado, espaço temporário)",
            "Adicionando o WOW64 (programas de 32 bits)",
        ], steps.Select(s => s.Message));
        Assert.All(steps, s => Assert.Equal(9, s.Total)); // + desmontar, compactar, ISO
    }

    private string DriversFolder()
    {
        var folder = Path.Combine(_temp, "drivers");
        Touch(Path.Combine(folder, "rede", "net.inf"));
        return folder;
    }

    /// <summary>DISM simulado que põe <paramref name="installed"/> drivers na imagem e termina com <paramref name="exit"/>.</summary>
    private ScriptedRunner DriverRunner(BuildOptions options, int installed, int exit) => new(c =>
    {
        if (!c.Arguments.Contains("/Add-Driver"))
        {
            return FakeCopype(c, options.WorkDirectory);
        }

        for (var i = 0; i < installed; i++)
        {
            Touch(Path.Combine(options.WorkDirectory, "mount", "Windows", "INF", $"oem{i}.inf"));
        }

        return (exit, exit == 0 ? [] : ["O pacote de driver não pôde ser instalado."]);
    });

    [Fact]
    public async Task Drivers_AreAddedRecursively_BetweenMountAndCommit()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options() with { DriversFolder = DriversFolder() };
        var runner = DriverRunner(options, installed: 2, exit: 0);
        var log = new List<string>();

        await new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot).BuildAsync(options, NoProgress, log.Add, CancellationToken.None);

        var add = runner.Commands.FindIndex(c => c.Arguments.Contains("/Add-Driver"));
        Assert.Contains($"/Driver:\"{options.DriversFolder}\" /Recurse", runner.Commands[add].Arguments);
        Assert.DoesNotContain("/ForceUnsigned", runner.Commands[add].Arguments);
        Assert.True(runner.Commands.FindIndex(c => c.Arguments.StartsWith("/Mount-Image")) < add);
        Assert.True(add < runner.Commands.FindIndex(c => c.Arguments.Contains("/Commit")));
        Assert.Contains("Drivers adicionados: 2.", log);
    }

    [Fact]
    public async Task Drivers_SomeRefused_FinishesWithAWarning()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options() with { DriversFolder = DriversFolder() };
        var log = new List<string>();

        await new WinPeBuildService(DriverRunner(options, installed: 1, exit: 50), new AdkLocator([kit.KitsRoot]), WorkRoot)
            .BuildAsync(options, NoProgress, log.Add, CancellationToken.None);

        Assert.Contains(log, l => l.StartsWith("Aviso: 1 driver(s)"));
        Assert.True(File.Exists(options.OutputIsoPath));
    }

    [Fact]
    public async Task Drivers_AllRefused_FailsAndDiscardsTheImage()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options() with { DriversFolder = DriversFolder() };
        var runner = DriverRunner(options, installed: 0, exit: 50);

        var ex = await Assert.ThrowsAsync<BuildException>(() => new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot)
            .BuildAsync(options, NoProgress, _ => { }, CancellationToken.None));

        Assert.Contains("Nenhum driver", ex.Message);
        Assert.Contains("64 bits", ex.Message);
        Assert.EndsWith("/Discard", runner.Commands[^1].Arguments);
    }

    [Fact]
    public async Task DisplayLanguage_InstallsThePackThenTheComponentPacks_ThenSwitches_KeepingTheKeyboard()
    {
        var kit = FakeKit(WinPeArchitecture.X64, "WinPE-WMI");
        var packs = Path.Combine(kit.OptionalComponentsDirectory(WinPeArchitecture.X64), "pt-br");
        Touch(Path.Combine(packs, "lp.cab"));
        Touch(Path.Combine(packs, "WinPE-WMI_pt-br.cab"));
        var options = Options(components: ["WinPE-WMI"]) with { DisplayLanguage = "pt-BR", InputLocale = "en-US" };
        var runner = new ScriptedRunner(c => FakeCopype(c, options.WorkDirectory));

        await new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot).BuildAsync(options, NoProgress, _ => { }, CancellationToken.None);

        int At(string text) => runner.Commands.FindIndex(c => c.Arguments.Contains(text));
        int[] order = [At("WinPE-WMI.cab"), At("lp.cab"), At("WinPE-WMI_pt-br.cab"), At("/Set-UILang:pt-BR"), At("/Set-SysLocale:pt-BR"), At("/Set-UserLocale:pt-BR"), At("/Set-InputLocale:en-US")];
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
    }

    [Fact]
    public async Task DisplayLanguage_MissingInTheAdk_FailsWithFriendlyMessage()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options() with { DisplayLanguage = "fr-FR" };
        var runner = new ScriptedRunner(c => FakeCopype(c, options.WorkDirectory));

        var ex = await Assert.ThrowsAsync<BuildException>(() => new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot)
            .BuildAsync(options, NoProgress, _ => { }, CancellationToken.None));

        Assert.Contains("fr-FR", ex.Message);
    }

    [Fact]
    public async Task LanguageAndDrivers_ComeBeforeTheCumulativeUpdate()
    {
        var kit = FakeKit(WinPeArchitecture.X64);
        Touch(Path.Combine(kit.OptionalComponentsDirectory(WinPeArchitecture.X64), "pt-br", "lp.cab"));
        var msu = Path.Combine(_temp, "windows11.0-kb5043080-x64_abc.msu");
        Touch(msu);
        var options = WithRoomForTheUpdate(Options() with { UpdatePackagePath = msu, DisplayLanguage = "pt-BR", DriversFolder = DriversFolder() });
        var runner = new ScriptedRunner(c =>
        {
            if (c.Arguments.StartsWith("/Export-Image"))
            {
                File.WriteAllBytes(Path.Combine(options.WorkDirectory, "media", "sources", "boot.wim.novo"), [1]);
            }

            return FakeCopype(c, options.WorkDirectory);
        });

        await new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot).BuildAsync(options, NoProgress, _ => { }, CancellationToken.None);

        int At(string text) => runner.Commands.FindIndex(c => c.Arguments.Contains(text));
        Assert.True(At("lp.cab") < At("/Add-Driver") && At("/Add-Driver") < At(".msu"));
    }

    [Theory]
    [InlineData("pt-BR", true)]
    [InlineData("sr-Latn-RS", true)]
    [InlineData("pt-BR /Add-Package", false)]
    [InlineData("..", false)]
    public void DisplayLanguage_IsValidated(string code, bool valid) =>
        Assert.Equal(valid, (Options() with { DisplayLanguage = code }).Validate().Count == 0);

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    [Fact]
    public void DismInfo_ReadsVersionRevisionAndLanguage_InEnglishAndPortuguese()
    {
        string[] en = ["Version: 10.0.19041.3636", "Version : 10.0.26100", "ServicePack Build : 1742", "Languages :", "        pt-BR (Default)"];
        string[] pt = ["Versão : 10.0.26100", "Build do Service Pack : 1", "Idiomas :", "        en-US (Padrão)"];

        Assert.Equal("10.0.26100", DismInfo.Version(en));
        Assert.Equal(1742, DismInfo.Revision(en));
        Assert.Equal("pt-BR", DismInfo.DefaultLanguageOf(en));
        Assert.Equal(1, DismInfo.Revision(pt));
        Assert.Equal("en-US", DismInfo.DefaultLanguageOf(pt));
        Assert.Equal(1742, DismInfo.Revision(["Compilação de ServicePack: 1742"])); // texto real do DISM em pt-BR
        Assert.Null(DismInfo.Revision(["nada"]));
    }

    [Fact]
    public async Task ProgressNoise_IsFilteredFromLog()
    {
        // O filtro é interno; verificamos indiretamente via log de uma execução com saída ruidosa.
        var logged = new List<string>();
        var kit = FakeKit(WinPeArchitecture.X64);
        var options = Options();
        var runner = new ScriptedRunner(c =>
        {
            var result = FakeCopype(c, options.WorkDirectory);
            return c.Arguments.StartsWith("/Mount-Image")
                ? (0, ["[==========================100,0%==========================]", "84% complete", "100% complete", "A operação foi concluída com êxito."])
                : result;
        });
        var service = new WinPeBuildService(runner, new AdkLocator([kit.KitsRoot]), WorkRoot);

        await service.BuildAsync(options, NoProgress, logged.Add, CancellationToken.None);

        Assert.DoesNotContain(logged, l => l.Contains("100,0%"));
        Assert.DoesNotContain(logged, l => l.EndsWith("% complete", StringComparison.Ordinal));
        Assert.Contains("A operação foi concluída com êxito.", logged);
    }
}

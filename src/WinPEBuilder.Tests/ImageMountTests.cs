using WinPEBuilder.Core.Adk;
using WinPEBuilder.Core.Build;
using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Tests;

/// <summary>Ciclo de vida da imagem montada, testado direto pela interface do módulo (sem copype nem pipeline).</summary>
public sealed class ImageMountTests : IDisposable
{
    private const int HivesStuck = unchecked((int)0xc1420117);

    private readonly string _temp = Path.Combine(Path.GetTempPath(), "wpb-mount-" + Guid.NewGuid().ToString("N"));
    private string MountDir => Path.Combine(_temp, "mount");
    private readonly List<string> _log = [];

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    private void FillMount()
    {
        var file = Path.Combine(MountDir, "Users", "Default", "NTUSER.DAT");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "x");
    }

    private ImageMount Make(ScriptedRunner runner) =>
        new(runner, new AdkInstall(Path.Combine(_temp, "kit")), MountDir, _log.Add);

    private string HiveKey(string mountDir) =>
        @"HKEY_LOCAL_MACHINE\{bf1a281b-ad7b-4476-ac95-f47682990ce7}" + Path.GetFullPath(mountDir).Replace('\\', '/') + "/Users/Default/ntuser.dat";

    private static bool IsReg(CommandSpec c, string verb) =>
        c.FileName.EndsWith("reg.exe", StringComparison.OrdinalIgnoreCase) && c.Arguments.StartsWith(verb);

    [Fact]
    public async Task MountThenCommit_RunsDismInOrder_AndTracksState()
    {
        var runner = new ScriptedRunner(_ => (0, []));
        var image = Make(runner);

        await image.MountAsync(@"C:\work\boot.wim", CancellationToken.None);
        Assert.True(image.IsMounted);
        await image.CommitAsync(CancellationToken.None);

        Assert.False(image.IsMounted);
        Assert.Contains("/Mount-Image", runner.Commands[0].Arguments);
        Assert.Contains("/Index:1", runner.Commands[0].Arguments);
        Assert.EndsWith("/Commit", runner.Commands[1].Arguments);
        Assert.True(Directory.Exists(MountDir));
    }

    [Fact]
    public async Task MountFailure_ThrowsFriendlyError_AndIsNotMounted()
    {
        var runner = new ScriptedRunner(_ => (5, ["Erro: 5", "Acesso negado."]));
        var image = Make(runner);

        var ex = await Assert.ThrowsAsync<BuildException>(() => image.MountAsync(@"C:\work\boot.wim", CancellationToken.None));

        Assert.Contains("DISM falhou", ex.Message);
        Assert.False(image.IsMounted);
    }

    [Fact]
    public async Task Discard_DoesNothingWhenNotMounted_AndNeverThrowsWhenMounted()
    {
        var okRunner = new ScriptedRunner(_ => (0, []));
        var notMounted = Make(okRunner);
        await notMounted.DiscardAsync();
        Assert.Empty(okRunner.Commands);

        var runner = new ScriptedRunner(c => c.Arguments.StartsWith("/Mount-Image") ? (0, []) : (HivesStuck, ["Erro: 0xc1420117"]));
        var image = Make(runner);
        await image.MountAsync(@"C:\work\boot.wim", CancellationToken.None);
        await image.DiscardAsync();

        Assert.False(image.IsMounted);
        Assert.EndsWith("/Discard", runner.Commands[^1].Arguments);
    }

    [Fact]
    public async Task ReleaseLeftover_EmptyMountDirectory_OnlyCleansMountpoints()
    {
        var runner = new ScriptedRunner(_ => (0, []));

        await Make(runner).ReleaseLeftoverAsync();

        Assert.Equal("/Cleanup-Mountpoints", Assert.Single(runner.Commands).Arguments);
    }

    [Fact]
    public async Task ReleaseLeftover_NormalUnmountWorks_NoRegistryTouched()
    {
        FillMount();
        var runner = new ScriptedRunner(c =>
        {
            if (c.Arguments.StartsWith("/Unmount-Image"))
            {
                Directory.Delete(MountDir, recursive: true);
            }

            return (0, []);
        });

        await Make(runner).ReleaseLeftoverAsync();

        Assert.DoesNotContain(runner.Commands, c => c.FileName.EndsWith("reg.exe", StringComparison.OrdinalIgnoreCase));
        Assert.False(Directory.Exists(MountDir));
    }

    [Fact]
    public async Task ReleaseLeftover_HivesHoldTheImage_AreUnloadedThenUnmountSucceeds()
    {
        FillMount();
        var unloaded = false;
        var runner = new ScriptedRunner(c =>
        {
            if (IsReg(c, "query"))
            {
                return (0, [@"HKEY_LOCAL_MACHINE\SOFTWARE", HiveKey(MountDir)]);
            }

            if (IsReg(c, "unload"))
            {
                unloaded = true;
                return (0, []);
            }

            if (c.Arguments.StartsWith("/Unmount-Image"))
            {
                if (!unloaded)
                {
                    return (HivesStuck, ["Erro: 0xc1420117"]);
                }

                Directory.Delete(MountDir, recursive: true);
            }

            return (0, []);
        });

        await Make(runner).ReleaseLeftoverAsync();

        Assert.True(unloaded);
        Assert.Contains(runner.Commands, c => c.Arguments == "/Cleanup-Wim");
        Assert.Equal(2, runner.Commands.Count(c => c.Arguments.StartsWith("/Unmount-Image")));
    }

    [Fact]
    public async Task ReleaseLeftover_OnlyUnloadsHivesOfItsOwnMountDirectory()
    {
        FillMount();
        var other = Path.Combine(_temp, "outra-pasta", "mount");
        var runner = new ScriptedRunner(c => IsReg(c, "query")
            ? (0, [HiveKey(other), HiveKey(MountDir)])
            : (HivesStuck, []));

        await Assert.ThrowsAsync<BuildException>(() => Make(runner).ReleaseLeftoverAsync());

        var unloads = runner.Commands.Where(c => IsReg(c, "unload")).ToList();
        var key = Assert.Single(unloads);
        Assert.Contains(Path.GetFullPath(MountDir).Replace('\\', '/'), key.Arguments);
    }

    [Fact]
    public async Task ReleaseLeftover_StillMounted_ThrowsStuckMessage_AndKeepsFiles()
    {
        FillMount();
        var runner = new ScriptedRunner(c => IsReg(c, "query") ? (0, []) : (HivesStuck, []));
        var image = Make(runner);

        var ex = await Assert.ThrowsAsync<BuildException>(() => image.ReleaseLeftoverAsync());

        Assert.Equal(image.StuckMessage, ex.Message);
        Assert.Contains("Reinicie", ex.Message);
        Assert.True(File.Exists(Path.Combine(MountDir, "Users", "Default", "NTUSER.DAT")));
    }
}

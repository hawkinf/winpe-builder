using WinPEBuilder.Core.Build;

namespace WinPEBuilder.Tests;

/// <summary>Hives da imagem offline (reg.exe simulado): novas tentativas, hives presos por caminho e por nome.</summary>
public sealed class OfflineHiveTests
{
    private static bool IsReg(Core.Processes.CommandSpec c, string verb) =>
        c.FileName.EndsWith("reg.exe", StringComparison.OrdinalIgnoreCase) && c.Arguments.StartsWith(verb, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void RegExe_IsTheFullSystem32Path_NeverResolvedByPath()
    {
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "reg.exe"), OfflineHive.RegExe);
    }

    [Fact]
    public async Task Unload_FailsTwiceThenSucceeds_TriesThreeTimes()
    {
        var calls = 0;
        var runner = new ScriptedRunner(c => IsReg(c, "unload") && ++calls < 3 ? (1, ["Acesso negado."]) : (0, []));

        var ok = await OfflineHive.UnloadAsync(runner, OfflineHive.KeyOf("X"), _ => { }, retryDelay: TimeSpan.Zero);

        Assert.True(ok);
        Assert.Equal(3, runner.Commands.Count);
        Assert.All(runner.Commands, c => Assert.Equal("unload \"HKLM\\X\"", c.Arguments));
    }

    [Fact]
    public async Task Unload_AlwaysFails_GivesUpWithAWarning_NeverThrows()
    {
        var runner = new ScriptedRunner(_ => (1, []));
        var log = new List<string>();

        var ok = await OfflineHive.UnloadAsync(runner, OfflineHive.KeyOf("X"), log.Add, attempts: 2, retryDelay: TimeSpan.Zero);

        Assert.False(ok);
        Assert.Equal(2, runner.Commands.Count);
        Assert.Contains(log, l => l.Contains("não foi possível descarregar") && l.Contains(@"HKLM\X"));
    }

    [Fact]
    public async Task Load_Failure_IsAFriendlyBuildException()
    {
        var runner = new ScriptedRunner(_ => (1, ["Erro: acesso negado"]));

        await Assert.ThrowsAsync<BuildException>(() => OfflineHive.LoadAsync(runner, "X", @"C:\a b\hive", "reg load", _ => { }, CancellationToken.None));

        Assert.Equal("load HKLM\\X \"C:\\a b\\hive\"", Assert.Single(runner.Commands).Arguments);
    }

    [Fact]
    public void KeysLoadedFrom_FindsOnlyHivesNamedAfterFilesInsideTheFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "w", "mount");
        var slashes = Path.GetFullPath(folder).Replace('\\', '/');
        string[] lines =
        [
            @"HKEY_LOCAL_MACHINE\SOFTWARE",
            @"HKEY_LOCAL_MACHINE\{guid}" + slashes + "/Windows/System32/config/SOFTWARE",
            @"HKEY_LOCAL_MACHINE\{guid}" + slashes + "2/Windows/System32/config/SYSTEM",   // outra pasta (mount2)
            @"   HKEY_LOCAL_MACHINE\{guid}" + slashes.ToUpperInvariant() + "/Users/Default/NTUSER.DAT",
        ];

        var keys = OfflineHive.KeysLoadedFrom(lines, folder);

        Assert.Equal(2, keys.Count);
        Assert.All(keys, k => Assert.DoesNotContain("mount2", k, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UnloadLoadedFrom_CountsOnlyTheOnesThatLeft()
    {
        var folder = Path.Combine(Path.GetTempPath(), "w", "mount");
        var slashes = Path.GetFullPath(folder).Replace('\\', '/');
        var runner = new ScriptedRunner(c => IsReg(c, "query")
            ? (0, [@"HKEY_LOCAL_MACHINE\{a}" + slashes + "/x", @"HKEY_LOCAL_MACHINE\{b}" + slashes + "/y"])
            : (c.Arguments.Contains("{a}") ? 0 : 1, []));

        Assert.Equal(1, await OfflineHive.UnloadLoadedFromAsync(runner, folder, _ => { }));
    }
}

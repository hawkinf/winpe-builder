using System.Diagnostics;
using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Tests;

/// <summary>ProcessRunner de verdade (cmd.exe): saída linha a linha, código de saída, ambiente, stdin fechado e cancelamento.</summary>
public sealed class ProcessRunnerTests
{
    private static CommandSpec Cmd(string script, IReadOnlyDictionary<string, string>? env = null, string? workingDirectory = null) =>
        new("cmd.exe", $"/d /c \"{script}\"", WorkingDirectory: workingDirectory, Environment: env);

    private static async Task<(int Exit, List<string> Lines)> Run(CommandSpec command, CancellationToken ct = default)
    {
        var lines = new List<string>();
        var exit = await new ProcessRunner().RunAsync(command, lines.Add, ct);
        return (exit, lines);
    }

    [Fact]
    public async Task CapturesStdoutAndStderrLines_AndExitCode()
    {
        var (exit, lines) = await Run(Cmd("echo um& echo dois 1>&2& exit /b 7"));

        Assert.Equal(7, exit);
        Assert.Contains(lines, l => l.Trim() == "um");
        Assert.Contains(lines, l => l.Trim() == "dois");
    }

    [Fact]
    public async Task PassesEnvironmentVariablesAndWorkingDirectory()
    {
        var dir = Path.GetTempPath().TrimEnd('\\');
        var env = new Dictionary<string, string> { ["WPB_TESTE"] = "valor-123" };

        var (exit, lines) = await Run(Cmd("echo %WPB_TESTE%& cd", env, dir));

        Assert.Equal(0, exit);
        Assert.Contains("valor-123", lines);
        Assert.Contains(lines, l => string.Equals(l.Trim(), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task StdinIsClosed_SoPromptsNeverHang()
    {
        var watch = Stopwatch.StartNew();

        var (_, lines) = await Run(Cmd("set /p resposta=Continuar? & echo fim"));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20));
        Assert.Contains(lines, l => l.Contains("fim"));
    }

    [Fact]
    public async Task Cancellation_KillsTheProcessTree_AndThrows()
    {
        using var cts = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();
        var task = Run(Cmd("ping -n 30 127.0.0.1 >nul"), cts.Token);

        await Task.Delay(500);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task MissingProgram_FailsWithAnException()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => Run(new CommandSpec(@"C:\nao\existe\programa.exe", "")));
    }
}

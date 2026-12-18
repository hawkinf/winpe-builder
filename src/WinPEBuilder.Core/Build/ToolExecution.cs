using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Core.Build;

/// <summary>Execução das ferramentas externas (DISM, copype, oscdimg, reg) com log filtrado e erro amigável.</summary>
internal static class ToolExecution
{
    /// <summary>Repassa a linha ao log, menos o ruído (barras de progresso do DISM e linhas vazias).</summary>
    public static void LogLine(Action<string> log, string line)
    {
        if (!BuildText.IsProgressNoise(line) && !string.IsNullOrWhiteSpace(line))
        {
            log(line);
        }
    }

    /// <summary>Executa o comando; código de saída diferente de 0/3010 vira <see cref="BuildException"/> com as últimas linhas.</summary>
    public static async Task ExecuteAsync(IProcessRunner runner, CommandSpec command, string toolName, Action<string> log, CancellationToken cancellationToken)
    {
        log("> " + command);
        var tail = new Queue<string>();
        var exit = await runner.RunAsync(command, line =>
        {
            LogLine(log, line);
            if (!string.IsNullOrWhiteSpace(line) && !BuildText.IsProgressNoise(line))
            {
                tail.Enqueue(line);
                if (tail.Count > 8)
                {
                    tail.Dequeue();
                }
            }
        }, cancellationToken).ConfigureAwait(false);

        if (exit is not (0 or 3010))
        {
            throw new BuildException(
                $"{toolName} falhou (código {exit}).{Environment.NewLine}{string.Join(Environment.NewLine, tail)}");
        }
    }

    /// <summary>Executa sem lançar exceção (limpeza em caminhos de erro). Devolve o código de saída, ou -1 se não pôde iniciar.</summary>
    public static async Task<int> TryRunAsync(IProcessRunner runner, CommandSpec command, Action<string> log)
    {
        try
        {
            return await runner.RunAsync(command, line => LogLine(log, line), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            log("Aviso na limpeza: " + ex.Message);
            return -1;
        }
    }
}

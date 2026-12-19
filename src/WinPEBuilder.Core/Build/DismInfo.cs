using System.Text.RegularExpressions;
using WinPEBuilder.Core.Adk;
using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Core.Build;

/// <summary>Versão, idioma padrão e revisão do índice 1 de um .wim, mais as linhas cruas do DISM (para o log).</summary>
internal sealed record WimInfo(string? Version, string? Language, int? Revision, IReadOnlyList<string> Lines)
{
    /// <summary>Número de compilação (3º número) da versão: "10.0.26100" → "26100"; null se desconhecido.</summary>
    public string? BuildNumber => DismInfo.BuildNumber(Version);
}

/// <summary>
/// Informação de uma imagem do Windows: <c>dism /Get-WimInfo</c> (saída em inglês ou português) e a revisão da imagem montada.
/// Único lugar que lê isso; a origem ISO, o WOW64 e a atualização cumulativa usam daqui.
/// </summary>
internal static partial class DismInfo
{
    /// <summary>Roda <c>dism /Get-WimInfo /Index:1</c> no .wim e interpreta a saída.</summary>
    public static async Task<WimInfo> ReadAsync(IProcessRunner runner, AdkInstall kit, string wim, CancellationToken ct)
    {
        var lines = new List<string>();
        await runner.RunAsync(
            new CommandSpec(kit.DismExe, $"/Get-WimInfo /WimFile:{CommandSpec.Quote(wim)} /Index:1", Environment: kit.BuildEnvironment()),
            lines.Add, ct).ConfigureAwait(false);
        return new WimInfo(Version(lines), DefaultLanguageOf(lines), Revision(lines), lines);
    }

    /// <summary>
    /// Revisão (UBR, ex.: 1742) do Windows montado em <paramref name="mount"/>, lida da versão do kernel; null se não houver kernel.
    /// Vale mais que o Get-WimInfo do .wim, que só muda depois do commit (ex.: logo após a atualização cumulativa).
    /// </summary>
    public static int? MountedRevision(string mount)
    {
        var kernel = Path.Combine(mount, "Windows", "System32", "ntoskrnl.exe");
        if (!File.Exists(kernel))
        {
            return null;
        }

        var revision = System.Diagnostics.FileVersionInfo.GetVersionInfo(kernel).FilePrivatePart;
        return revision > 0 ? revision : null;
    }

    /// <summary>Número de compilação (3º número) de "10.0.26100"; null se inválido.</summary>
    public static string? BuildNumber(string? version)
    {
        var parts = (version ?? string.Empty).Split('.');
        return parts.Length >= 3 ? parts[2] : null;
    }

    [GeneratedRegex(@"(?<![\d.])(\d+\.\d+\.\d+)(?!\.?\d)")]
    private static partial Regex ThreePartVersion();

    [GeneratedRegex(@"([A-Za-z]{2,3}-[A-Za-z0-9]{2,8})\s*\((Default|Padr[ãa]o)\)", RegexOptions.IgnoreCase)]
    private static partial Regex DefaultLanguage();

    [GeneratedRegex(@"^(ServicePack Build|Build do Service ?Pack|Compila[çc][ãa]o d[eo] Service ?Pack)\s*:\s*(?<n>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ServicePackBuild();

    /// <summary>"10.0.26100" da linha "Version : 10.0.26100" (não confunde com a versão do próprio DISM, que tem 4 números).</summary>
    public static string? Version(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("Version", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("Versão", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("Versao", StringComparison.OrdinalIgnoreCase))
            {
                var match = ThreePartVersion().Match(trimmed);
                if (match.Success)
                {
                    return match.Groups[1].Value;
                }
            }
        }

        return null;
    }

    /// <summary>Revisão (UBR) da linha "ServicePack Build : 1742"; null se não houver.</summary>
    public static int? Revision(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var match = ServicePackBuild().Match(line.Trim());
            if (match.Success && int.TryParse(match.Groups["n"].Value, out var value))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>Idioma padrão ("pt-BR") da linha "pt-BR (Default)"; null se não achar.</summary>
    public static string? DefaultLanguageOf(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var match = DefaultLanguage().Match(line);
            if (match.Success)
            {
                return match.Groups[1].Value;
            }
        }

        return null;
    }
}

using System.Text.RegularExpressions;

namespace WinPEBuilder.Core.Build;

/// <summary>Leitura da saída do <c>dism /Get-WimInfo</c> (em inglês ou português).</summary>
internal static partial class DismInfo
{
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

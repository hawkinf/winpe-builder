using System.Reflection;

namespace WinPEBuilder.Core.Build.Wow64;

/// <summary>Um arquivo (ou curinga no nome) do WOW64 a copiar do install.wim. <paramref name="WithMui"/>: copiar também o .mui dos idiomas.</summary>
internal sealed record Wow64Entry(string RelativePath, bool WithMui);

/// <summary>
/// O que o WOW64 "lite" precisa: arquivos de System32/SysWOW64, componentes WinSxS x86 e chaves do registro. A lista de arquivos vem
/// do PhoenixPE (MIT, (c) 2014-2026 Jonathan Holmgren / Homes32, Core/251-WoW64.script) e fica em <c>Wow64Files.txt</c> (recurso embutido).
/// </summary>
internal static class Wow64Files
{
    public static IReadOnlyList<Wow64Entry> Entries { get; } = Load();

    /// <summary>Pastas de \Windows\WinSxS (curinga * no nome) copiadas inteiras.</summary>
    public static IReadOnlyList<string> WinSxsDirectoryPatterns { get; } =
    [
        "x86_microsoft.windows.c..-controls.resources_*",
        "x86_microsoft.windows.common-controls*",
        "wow64_microsoft.windows.gdiplus.systemcopy_*",
        "x86_microsoft.windows.gdiplus_*",
        "x86_microsoft.windows.i..utomation.proxystub_*",
        "x86_microsoft.windows.isolationautomation_*",
        "x86_microsoft-windows-servicingstack_*",
    ];

    /// <summary>Manifestos de \Windows\WinSxS\Manifests (arquivos .manifest).</summary>
    public static IReadOnlyList<string> WinSxsManifestPatterns { get; } =
    [
        "x86_microsoft.windows.c..-controls.resources_*.manifest",
        "x86_microsoft.windows.common-controls_*.manifest",
        "wow64_microsoft.windows.gdiplus.systemcopy_*.manifest",
        "x86_microsoft.windows.gdiplus_*.manifest",
        "x86_microsoft.windows.i..utomation.proxystub_*.manifest",
        "x86_microsoft.windows.isolationautomation_*.manifest",
        "x86_microsoft.windows.systemcompatible_*.manifest",
        "x86_microsoft-windows-servicingstack_*.manifest",
    ];

    /// <summary>Chaves (relativas à raiz de SOFTWARE) copiadas inteiras do hive do install.wim para o da imagem.</summary>
    public static IReadOnlyList<string> RegistryTrees { get; } =
    [
        @"Classes\Wow6432Node\CLSID",
        @"Classes\Wow6432Node\Interface",
        @"Classes\Wow6432Node\DirectShow",
        @"Classes\Wow6432Node\Media Type",
        @"Classes\Wow6432Node\MediaFoundation",
        "Wow6432Node",
        @"Microsoft\Windows\CurrentVersion\SMI",
    ];

    /// <summary>Pai das chaves SideBySide\Winners e os nomes (com *) das que devem ser copiadas.</summary>
    public const string WinnersParent = @"Microsoft\Windows\CurrentVersion\SideBySide\Winners";

    public static IReadOnlyList<string> WinnersPatterns { get; } =
    [
        "x86_microsoft.windows.c..-controls.resources_*",
        "x86_microsoft.windows.common-controls_*",
        "wow64_microsoft.windows.gdiplus.systemcopy_*",
        "x86_microsoft.windows.gdiplus_*",
        "x86_microsoft.windows.i..utomation.proxystub_*",
        "x86_microsoft.windows.isolationautomation_*",
        "x86_microsoft.windows.systemcompatible_*",
        "x86_microsoft-windows-m..tion-isolationlayer_*",
    ];

    private static List<Wow64Entry> Load()
    {
        using var stream = typeof(Wow64Files).Assembly.GetManifestResourceStream("Wow64Files.txt")
            ?? throw new InvalidOperationException("Recurso Wow64Files.txt não encontrado.");
        using var reader = new StreamReader(stream);
        var entries = new List<Wow64Entry>();
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            line = line.Trim();
            if (line.Length == 0 || line[0] is '#' or '[')
            {
                continue;
            }

            var parts = line.Split('|');
            entries.Add(new Wow64Entry(parts[0].Trim(), parts.Length > 1 && parts[1].Trim().Equals("M", StringComparison.OrdinalIgnoreCase)));
        }

        return entries;
    }
}

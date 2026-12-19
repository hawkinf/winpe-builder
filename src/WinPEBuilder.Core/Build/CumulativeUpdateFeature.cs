using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Core.Build;

/// <summary>
/// Atualização cumulativa do Windows (.msu/.cab do Microsoft Update Catalog) aplicada ao WinPE — o jeito oficial de atualizar o
/// WinPE: depois dos pacotes opcionais, <c>/Add-Package</c> + <c>/Cleanup-Image /StartComponentCleanup /ResetBase</c>; depois do
/// commit, <c>/Export-Image</c> para tirar do boot.wim as versões substituídas.
/// </summary>
internal sealed class CumulativeUpdateFeature : IBuildFeature
{
    /// <summary>
    /// Com a pasta de trabalho a ~114 caracteres a atualização falhou (0x80073713, "Network Drivers" com ERROR_MOD_NOT_FOUND: caminhos
    /// da WinSxS passam de 260); a 17 funcionou (testado em 2026-12-19). A padrão (%LOCALAPPDATA%\WinPEBuilder\work\amd64) tem ~50.
    /// </summary>
    internal const int MaxWorkDirectoryLength = 80;

    /// <summary>O nome dos arquivos do Catalog diz a arquitetura ("windows11.0-kb5043080-x64_….msu"); nome sem ela não é recusado.</summary>
    internal static bool ArchitectureMismatch(string fileName, WinPeArchitecture architecture)
    {
        var name = fileName.ToLowerInvariant();
        var x64 = name.Contains("-x64") || name.Contains("amd64");
        var x86 = name.Contains("-x86");
        var arm = name.Contains("arm64");
        return arm || (architecture == WinPeArchitecture.X64 ? x86 && !x64 : x64);
    }

    public bool IsEnabled(BuildOptions options) => options.UpdateEnabled;

    public IEnumerable<string> Validate(BuildOptions options)
    {
        var package = options.UpdatePackagePath!;
        if (!(package.EndsWith(".msu", StringComparison.OrdinalIgnoreCase) || package.EndsWith(".cab", StringComparison.OrdinalIgnoreCase)) || !File.Exists(package))
        {
            yield return "Selecione o arquivo da atualização cumulativa (.msu ou .cab baixado do Microsoft Update Catalog).";
        }
        else if (ArchitectureMismatch(Path.GetFileName(package), options.Architecture))
        {
            yield return $"A atualização cumulativa escolhida é de outra arquitetura; baixe a versão {(options.Architecture == WinPeArchitecture.X64 ? "x64" : "x86")}.";
        }

        if (!string.IsNullOrWhiteSpace(options.WorkDirectory) && Path.GetFullPath(options.WorkDirectory).Length > MaxWorkDirectoryLength)
        {
            yield return $"A pasta de trabalho tem um caminho longo demais para aplicar a atualização ({Path.GetFullPath(options.WorkDirectory).Length} caracteres; o máximo é "
                + $"{MaxWorkDirectoryLength}): os arquivos da WinSxS passam do limite do Windows e o DISM falha com 0x80073713.";
        }
    }

    public IReadOnlyList<FeatureStep> Steps { get; } =
    [
        new(BuildSlot.AfterPackages, "Aplicando a atualização cumulativa (pode levar de 10 a 40 minutos)", ApplyAsync),
        new(BuildSlot.AfterCommit, "Compactando o boot.wim (remove o que a atualização substituiu)", CompactAsync),
    ];

    private static async Task ApplyAsync(FeatureContext context)
    {
        // O DISM usa a pasta temporária do sistema por padrão; a atualização precisa de alguns GB: fica na pasta de trabalho.
        var scratch = Path.Combine(context.Layout.WorkDirectory, "dism-scratch");
        Directory.CreateDirectory(scratch);
        var image = $"/Image:{CommandSpec.Quote(context.Layout.Mount)}";
        var scratchArg = $"/ScratchDir:{CommandSpec.Quote(scratch)}";

        context.Log($"Atualização: aplicando {Path.GetFileName(context.Options.UpdatePackagePath)}…");
        await context.DismAsync($"{image} /Add-Package /PackagePath:{CommandSpec.Quote(context.Options.UpdatePackagePath!)} {scratchArg}").ConfigureAwait(false);

        context.Log("Atualização: removendo os componentes substituídos (/ResetBase)…");
        await context.DismAsync($"{image} /Cleanup-Image /StartComponentCleanup /ResetBase {scratchArg}").ConfigureAwait(false);

        if (DismInfo.MountedRevision(context.Layout.Mount) is { } revision)
        {
            context.Log($"Atualização: o WinPE agora é a revisão {revision}.");
        }
    }

    /// <summary>Exporta o índice para um boot.wim novo: o salvo depois da atualização guarda as versões antigas e fica bem maior.</summary>
    private static async Task CompactAsync(FeatureContext context)
    {
        var boot = context.Layout.BootWim;
        var compact = boot + ".novo";
        if (File.Exists(compact))
        {
            File.Delete(compact);
        }

        await context.DismAsync($"/Export-Image /SourceImageFile:{CommandSpec.Quote(boot)} /SourceIndex:1 /DestinationImageFile:{CommandSpec.Quote(compact)} /Compress:max /Bootable").ConfigureAwait(false);
        var before = new FileInfo(boot).Length;
        File.Delete(boot);
        File.Move(compact, boot);
        context.Log($"boot.wim: {before / (1024 * 1024)} MB → {new FileInfo(boot).Length / (1024 * 1024)} MB.");
    }
}

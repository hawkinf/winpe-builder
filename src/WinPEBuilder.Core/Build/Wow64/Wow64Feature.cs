namespace WinPEBuilder.Core.Build.Wow64;

/// <summary>Opção WOW64 da geração: valida (só x64, ISO existente) e acrescenta a cópia depois dos ajustes.</summary>
internal sealed class Wow64Feature : IBuildFeature
{
    public bool IsEnabled(BuildOptions options) => options.Wow64Enabled;

    public IEnumerable<string> Validate(BuildOptions options)
    {
        if (options.Architecture != WinPeArchitecture.X64)
        {
            yield return "O WOW64 (programas de 32 bits) só existe no WinPE de 64 bits; desmarque-o ou escolha a arquitetura x64.";
        }

        if (!options.Wow64IsoPath!.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) || !File.Exists(options.Wow64IsoPath))
        {
            yield return "Selecione a ISO do Windows 64 bits (mesma versão do WinPE) de onde o WOW64 será copiado.";
        }
    }

    public IReadOnlyList<FeatureStep> Steps { get; } =
    [
        new(BuildSlot.AfterAdjustments, "Adicionando o WOW64 (programas de 32 bits)", context =>
            new Wow64Installer(context.Runner, context.Kit, context.IsoRoot).InstallAsync(context.Options.Wow64IsoPath!, context.Layout, context.Log, context.Ct)),
    ];
}

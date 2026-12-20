using WinPEBuilder.Core.Adk;
using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Core.Build;

/// <summary>Ponto do plano de geração onde a etapa de uma opção entra. A ordem segue a da Microsoft para atualizar o WinPE.</summary>
internal enum BuildSlot
{
    /// <summary>Logo depois dos pacotes opcionais, antes dos ajustes (ex.: atualização cumulativa).</summary>
    AfterPackages,

    /// <summary>Depois dos ajustes (teclado, espaço temporário), com a imagem ainda montada (ex.: WOW64).</summary>
    AfterAdjustments,

    /// <summary>Depois de desmontar e salvar o boot.wim (ex.: compactar).</summary>
    AfterCommit,
}

/// <summary>O que uma etapa de opção pode usar: ferramentas, kit, pastas, opções e log da geração em andamento.</summary>
internal sealed record FeatureContext(
    IProcessRunner Runner, AdkInstall Kit, BuildLayout Layout, BuildOptions Options, Func<char, string> IsoRoot, Action<string> Log, CancellationToken Ct)
{
    public Task DismAsync(string arguments) =>
        ToolExecution.ExecuteAsync(Runner, new CommandSpec(Kit.DismExe, arguments, Environment: Kit.BuildEnvironment()), "DISM", Log, Ct);
}

internal sealed record FeatureStep(BuildSlot Slot, string Name, Func<FeatureContext, Task> Execute);

/// <summary>
/// Uma opção da geração que se liga e desliga sozinha (WOW64, atualização cumulativa…): sabe quando está ligada, o que validar e
/// quais etapas acrescenta em que ponto do plano. Opção nova = um módulo destes + a tela; o serviço de geração não muda.
/// </summary>
internal interface IBuildFeature
{
    bool IsEnabled(BuildOptions options);

    /// <summary>Mensagens amigáveis do que está errado (só chamado com a opção ligada).</summary>
    IEnumerable<string> Validate(BuildOptions options);

    IReadOnlyList<FeatureStep> Steps { get; }
}

internal static class BuildFeatures
{
    /// <summary>Todas as opções, na ordem em que validam e em que entram num mesmo ponto do plano.</summary>
    public static IReadOnlyList<IBuildFeature> All { get; } =
        [new Wow64.Wow64Feature(), new DisplayLanguageFeature(), new DriversFeature(), new CumulativeUpdateFeature()];

    public static IEnumerable<IBuildFeature> EnabledFor(BuildOptions options) => All.Where(f => f.IsEnabled(options));
}

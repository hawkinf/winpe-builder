using System.Text.RegularExpressions;
using WinPEBuilder.Core.Processes;

namespace WinPEBuilder.Core.Build;

/// <summary>Idioma das telas do WinPE oferecido na interface.</summary>
public sealed record WinPeLanguage(string Code, string Name)
{
    public override string ToString() => $"{Name} ({Code})";
}

public static class WinPeLanguages
{
    /// <summary>O WinPE do ADK já vem neste idioma: escolhê-lo não muda nada.</summary>
    public const string BuiltIn = "en-US";

    public static IReadOnlyList<WinPeLanguage> All { get; } =
    [
        new(BuiltIn, "Inglês — original do WinPE"),
        new("pt-BR", "Português (Brasil)"),
        new("pt-PT", "Português (Portugal)"),
        new("es-ES", "Espanhol (Espanha)"),
        new("es-MX", "Espanhol (México)"),
        new("fr-FR", "Francês"),
        new("de-DE", "Alemão"),
        new("it-IT", "Italiano"),
    ];

    /// <summary>Vazio e o idioma original viram null (sem etapa de idioma).</summary>
    public static string? Normalize(string? code) =>
        string.IsNullOrWhiteSpace(code) || code.Trim().Equals(BuiltIn, StringComparison.OrdinalIgnoreCase) ? null : code.Trim();
}

/// <summary>
/// Idioma das telas do WinPE (mensagens do Windows, prompt): pacote de idioma do ADK (lp.cab), os pacotes de idioma dos opcionais
/// e depois <c>/Set-UILang</c>, <c>/Set-SysLocale</c> e <c>/Set-UserLocale</c>. O teclado continua sendo o escolhido pelo usuário.
/// Vem antes da atualização cumulativa: pacote de idioma posto depois dela ficaria desatualizado.
/// </summary>
internal sealed partial class DisplayLanguageFeature : IBuildFeature
{
    [GeneratedRegex("^[A-Za-z]{2,3}(-[A-Za-z]{4})?-[A-Za-z]{2}$")]
    private static partial Regex Code();

    public bool IsEnabled(BuildOptions options) => options.DisplayLanguage is not null;

    public IEnumerable<string> Validate(BuildOptions options)
    {
        if (!Code().IsMatch(options.DisplayLanguage!))
        {
            yield return "Idioma do WinPE inválido (use, por exemplo, pt-BR).";
        }

        if (options.Source != WinPeSourceKind.Adk)
        {
            yield return "O idioma do WinPE só pode ser trocado com a fonte ADK; na fonte ISO vale o idioma da ISO.";
        }
    }

    public IReadOnlyList<FeatureStep> Steps { get; } =
    [
        new(BuildSlot.AfterPackages, "Trocando o idioma do WinPE", ApplyAsync),
    ];

    private static async Task ApplyAsync(FeatureContext context)
    {
        var code = context.Options.DisplayLanguage!;
        var lower = code.ToLowerInvariant();
        var ocs = context.Kit.OptionalComponentsDirectory(context.Options.Architecture);
        var pack = Path.Combine(ocs, lower, "lp.cab");
        if (!File.Exists(pack))
        {
            throw new BuildException($"O ADK instalado não tem o idioma {code} para o WinPE. Escolha outro idioma.");
        }

        var image = $"/Image:{CommandSpec.Quote(context.Layout.Mount)}";
        await context.DismAsync($"{image} /Add-Package /PackagePath:{CommandSpec.Quote(pack)}").ConfigureAwait(false);
        foreach (var component in OptionalComponents.Resolve(context.Options.EffectiveComponents))
        {
            var language = Path.Combine(ocs, lower, $"{component.Name}_{lower}.cab");
            if (File.Exists(language))
            {
                await context.DismAsync($"{image} /Add-Package /PackagePath:{CommandSpec.Quote(language)}").ConfigureAwait(false);
            }
        }

        foreach (var setting in new[] { "Set-UILang", "Set-SysLocale", "Set-UserLocale" })
        {
            await context.DismAsync($"{image} /{setting}:{code}").ConfigureAwait(false);
        }
    }
}

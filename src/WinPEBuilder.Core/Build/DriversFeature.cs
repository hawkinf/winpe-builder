using WinPEBuilder.Core.Processes;
using WinPEBuilder.Core.Programs;

namespace WinPEBuilder.Core.Build;

/// <summary>
/// Drivers do usuário (rede, armazenamento…) colocados no WinPE: <c>DISM /Add-Driver /Recurse</c> sobre uma pasta com os .inf.
/// Pacotes de fabricante misturam arquitetura e versão, e o DISM devolve erro se UM deles não servir: se ao menos um driver entrou,
/// a geração segue com aviso no log; se nenhum entrou, para com mensagem clara.
/// </summary>
internal sealed class DriversFeature : IBuildFeature
{
    public bool IsEnabled(BuildOptions options) => options.DriversEnabled;

    public IEnumerable<string> Validate(BuildOptions options)
    {
        var folder = options.DriversFolder!;
        if (!Directory.Exists(folder))
        {
            yield return "A pasta de drivers escolhida não existe.";
        }
        else if (ProgramEntry.IsProtectedFolder(folder))
        {
            yield return $"A pasta de drivers não pode ser {folder} (pasta do sistema, do seu perfil ou a raiz de uma unidade). Coloque os drivers numa pasta própria.";
        }
        else if (!ContainsDriver(folder))
        {
            yield return "A pasta de drivers não tem nenhum arquivo .inf. Se o fabricante entrega um .exe ou .zip, extraia antes.";
        }
    }

    /// <summary>Há algum .inf de driver (o autorun.inf dos CDs não conta)? Subpastas sem permissão são puladas.</summary>
    internal static bool ContainsDriver(string folder) =>
        Directory.EnumerateFiles(folder, "*.inf", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Any(f => !Path.GetFileName(f).Equals("autorun.inf", StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<FeatureStep> Steps { get; } =
    [
        new(BuildSlot.AfterPackages, "Adicionando os drivers", AddAsync),
    ];

    private static async Task AddAsync(FeatureContext context)
    {
        var before = InstalledCount(context.Layout);
        BuildException? failure = null;
        try
        {
            await context.DismAsync(
                $"/Image:{CommandSpec.Quote(context.Layout.Mount)} /Add-Driver /Driver:{CommandSpec.Quote(context.Options.DriversFolder!)} /Recurse").ConfigureAwait(false);
        }
        catch (BuildException ex)
        {
            failure = ex;
        }

        var added = InstalledCount(context.Layout) - before;
        if (failure is null)
        {
            context.Log($"Drivers adicionados: {added}.");
        }
        else if (added > 0)
        {
            context.Log($"Aviso: {added} driver(s) adicionado(s), mas o DISM recusou outro(s) da pasta (outra arquitetura, sem assinatura ou incompleto). Veja as linhas acima.");
        }
        else
        {
            throw new BuildException(
                $"Nenhum driver da pasta pôde ser adicionado. Confira se são para {context.Options.Architecture.ToDisplayName()} e assinados.{Environment.NewLine}{failure.Message}");
        }
    }

    /// <summary>O Windows renomeia cada driver de terceiros para oemN.inf em Windows\INF.</summary>
    private static int InstalledCount(BuildLayout layout)
    {
        var inf = Path.Combine(layout.Mount, "Windows", "INF");
        return Directory.Exists(inf) ? Directory.EnumerateFiles(inf, "oem*.inf").Count() : 0;
    }
}

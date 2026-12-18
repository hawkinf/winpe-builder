using System.Text.RegularExpressions;

namespace WinPEBuilder.Core.Build.Wow64;

/// <summary>Resumo da cópia de arquivos do WOW64.</summary>
/// <param name="Copied">Arquivos copiados.</param>
/// <param name="Missing">Itens da lista que não existem neste Windows (normal: a lista cobre várias versões).</param>
/// <param name="Skipped">Arquivos que já existiam na imagem e foram mantidos (fora da SysWOW64 nunca se sobrescreve o que o WinPE tem).</param>
/// <param name="Replaced">Arquivos de SysWOW64 que o WinPE já tinha (de outra revisão) e foram trocados pelos da ISO.</param>
internal sealed record Wow64CopyResult(int Copied, int Missing, int Skipped, int Replaced = 0);

/// <summary>
/// Copia os arquivos do WOW64 de uma árvore do Windows (install.wim montado) para a imagem do WinPE montada. Cada pasta de origem é
/// listada UMA vez (listar a WinSxS ou a SysWOW64 dentro de um WIM montado é lento) e os curingas são resolvidos na memória.
/// </summary>
internal static partial class Wow64Copier
{
    [GeneratedRegex(@"^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})+$")]
    private static partial Regex LanguageFolder();

    /// <summary>Idiomas (minúsculos, ex.: "pt-br") encontrados em SysWOW64, sempre com "en-us" (o idioma do WinPE).</summary>
    internal static HashSet<string> Languages(string sourceRoot)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "en-us" };
        var syswow = Path.Combine(sourceRoot, "Windows", "SysWOW64");
        if (Directory.Exists(syswow))
        {
            foreach (var directory in Directory.EnumerateDirectories(syswow).Select(Path.GetFileName).Where(n => n is not null && LanguageFolder().IsMatch(n)))
            {
                set.Add(directory!);
            }
        }

        return set;
    }

    /// <summary>true se a pasta da WinSxS é de recursos de um idioma que não vamos usar (ex.: "..._af-za_518a2f...").</summary>
    internal static bool IsUnwantedResourceLanguage(string directoryName, ISet<string> wanted)
    {
        if (!directoryName.Contains(".resources_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parts = directoryName.Split('_');
        // formato: <prefixo>.resources_<token>_<versão>_<idioma>_<hash>
        var language = parts.Length >= 5 ? parts[^2] : null;
        return language is not null && LanguageFolder().IsMatch(language) && !wanted.Contains(language);
    }

    /// <param name="defaultLanguage">Idioma padrão do Windows de origem (ex.: "pt-BR"); null = descobre pelas pastas de SysWOW64.</param>
    public static Wow64CopyResult Copy(string sourceRoot, string destinationRoot, Action<string> log, CancellationToken cancellationToken, string? defaultLanguage = null)
    {
        var copied = 0;
        var missing = 0;
        var skipped = 0;
        var replaced = 0;
        var syswow = Path.Combine(destinationRoot, "Windows", "SysWOW64") + Path.DirectorySeparatorChar;
        var fileListings = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var languages = string.IsNullOrWhiteSpace(defaultLanguage)
            ? Languages(sourceRoot)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "en-us", defaultLanguage };

        string[] FilesIn(string directory)
        {
            if (!fileListings.TryGetValue(directory, out var names))
            {
                names = Directory.Exists(directory) ? Directory.GetFiles(directory).Select(f => Path.GetFileName(f)!).ToArray() : [];
                fileListings[directory] = names;
            }

            return names;
        }

        void CopyFile(string source, string destination)
        {
            if (File.Exists(destination))
            {
                // O WinPE do ADK já traz ~300 arquivos de 32 bits em SysWOW64 (de OUTRA revisão, para o servicing). Misturar revisões
                // dentro do conjunto x86 faz programas falharem com "ponto de entrada não encontrado": ali a cópia da ISO substitui.
                // (São hardlinks para a WinSxS com ACL própria: sobrescrever é negado, mas apagar o link e copiar funciona.)
                if (destination.StartsWith(syswow, StringComparison.OrdinalIgnoreCase))
                {
                    // Não mexe nos atributos antes: o administrador só tem leitura no ARQUIVO (alterar atributo é negado),
                    // mas pode apagar o link porque é dono da PASTA.
                    if ((File.GetAttributes(destination) & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(destination, FileAttributes.Normal);
                    }

                    File.Delete(destination);
                    File.Copy(source, destination);
                    File.SetAttributes(destination, FileAttributes.Normal);
                    replaced++;
                    return;
                }

                skipped++;
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination);
            File.SetAttributes(destination, FileAttributes.Normal);
            copied++;
        }

        void CopyDirectory(string source, string destination)
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                CopyFile(file, Path.Combine(destination, Path.GetRelativePath(source, file)));
            }
        }

        foreach (var entry in Wow64Files.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = entry.RelativePath.TrimStart('\\');
            var directory = Path.GetDirectoryName(relative) ?? string.Empty;
            var name = Path.GetFileName(relative);
            var sourceDirectory = Path.Combine(sourceRoot, directory);
            if (!Directory.Exists(sourceDirectory))
            {
                missing++;
                continue;
            }

            if (!name.Contains('*') && Directory.Exists(Path.Combine(sourceDirectory, name)))
            {
                CopyDirectory(Path.Combine(sourceDirectory, name), Path.Combine(destinationRoot, directory, name));
                continue;
            }

            var files = FilesIn(sourceDirectory).Where(f => Wildcard.Matches(f, name)).ToList();
            if (files.Count == 0)
            {
                missing++;
                continue;
            }

            foreach (var fileName in files)
            {
                CopyFile(Path.Combine(sourceDirectory, fileName), Path.Combine(destinationRoot, directory, fileName));
                if (entry.WithMui)
                {
                    foreach (var language in languages)
                    {
                        var mui = Path.Combine(sourceDirectory, language, fileName + ".mui");
                        if (File.Exists(mui))
                        {
                            CopyFile(mui, Path.Combine(destinationRoot, directory, language, fileName + ".mui"));
                        }
                    }
                }
            }
        }

        // imageres.dll nativo (só recursos) também em SysWOW64: os programas de 32 bits buscam os ícones lá.
        var imageres = Path.Combine(sourceRoot, "Windows", "System32", "imageres.dll");
        if (File.Exists(imageres))
        {
            CopyFile(imageres, Path.Combine(destinationRoot, "Windows", "SysWOW64", "imageres.dll"));
        }

        var winSxs = Path.Combine(sourceRoot, "Windows", "WinSxS");
        if (Directory.Exists(winSxs))
        {
            var directories = Directory.GetDirectories(winSxs).Select(d => Path.GetFileName(d)!).ToList();
            foreach (var pattern in Wow64Files.WinSxsDirectoryPatterns)
            {
                var found = directories.Where(d => Wildcard.Matches(d, pattern) && !IsUnwantedResourceLanguage(d, languages)).ToList();
                if (found.Count == 0)
                {
                    missing++;
                }

                foreach (var directory in found)
                {
                    CopyDirectory(Path.Combine(winSxs, directory), Path.Combine(destinationRoot, "Windows", "WinSxS", directory));
                }
            }

            var manifests = Path.Combine(winSxs, "Manifests");
            if (Directory.Exists(manifests))
            {
                var names = FilesIn(manifests);
                foreach (var pattern in Wow64Files.WinSxsManifestPatterns)
                {
                    var found = names.Where(f => Wildcard.Matches(f, pattern) && !IsUnwantedResourceLanguage(f, languages)).ToList();
                    if (found.Count == 0)
                    {
                        missing++;
                    }

                    foreach (var file in found)
                    {
                        CopyFile(Path.Combine(manifests, file), Path.Combine(destinationRoot, "Windows", "WinSxS", "Manifests", file));
                    }
                }
            }
        }
        else
        {
            missing++;
        }

        log($"WOW64: {copied} arquivo(s) copiado(s), {replaced} substituído(s) em SysWOW64, {skipped} mantido(s), {missing} item(ns) da lista ausentes neste Windows.");
        return new Wow64CopyResult(copied, missing, skipped, replaced);
    }
}

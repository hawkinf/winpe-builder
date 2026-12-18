using System.Security;
using Microsoft.Win32;

namespace WinPEBuilder.Core.Build.Wow64;

/// <summary>Copia chaves do registro (valores e subchaves) entre dois hives carregados.</summary>
internal static class RegistryCopier
{
    /// <summary>Copia a subchave <paramref name="relativePath"/> de <paramref name="sourceRoot"/> para o mesmo caminho em <paramref name="destinationRoot"/>.</summary>
    /// <returns>Quantidade de chaves copiadas (0 se a origem não tem a chave).</returns>
    public static int CopyTree(RegistryKey sourceRoot, RegistryKey destinationRoot, string relativePath)
    {
        using var source = sourceRoot.OpenSubKey(relativePath);
        if (source is null)
        {
            return 0;
        }

        using var destination = destinationRoot.CreateSubKey(relativePath, writable: true);
        return CopyContents(source, destination) + 1;
    }

    /// <summary>Copia as subchaves de <paramref name="parentPath"/> cujo nome combina com o <paramref name="pattern"/> (curinga *).</summary>
    public static int CopyMatching(RegistryKey sourceRoot, RegistryKey destinationRoot, string parentPath, string pattern)
    {
        using var parent = sourceRoot.OpenSubKey(parentPath);
        if (parent is null)
        {
            return 0;
        }

        var copied = 0;
        foreach (var name in parent.GetSubKeyNames().Where(n => Matches(n, pattern)))
        {
            copied += CopyTree(sourceRoot, destinationRoot, parentPath + "\\" + name);
        }

        return copied;
    }

    public static bool Matches(string name, string pattern) => Wildcard.Matches(name, pattern);

    private static int CopyContents(RegistryKey source, RegistryKey destination)
    {
        var count = 0;
        foreach (var valueName in source.GetValueNames())
        {
            try
            {
                var kind = source.GetValueKind(valueName);
                var value = source.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (value is not null)
                {
                    destination.SetValue(valueName, value, kind);
                }
            }
            catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException or ArgumentException)
            {
                // valor ilegível ou de tipo estranho: segue com os demais
            }
        }

        foreach (var subName in source.GetSubKeyNames())
        {
            try
            {
                using var sub = source.OpenSubKey(subName);
                if (sub is null)
                {
                    continue;
                }

                using var target = destination.CreateSubKey(subName, writable: true);
                count += CopyContents(sub, target) + 1;
            }
            catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
            {
                // subchave protegida: segue com as demais
            }
        }

        return count;
    }
}

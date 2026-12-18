namespace WinPEBuilder.Core.Build.Wow64;

/// <summary>Curinga simples: só o * (qualquer sequência), sem diferenciar maiúsculas.</summary>
internal static class Wildcard
{
    public static bool Matches(string name, string pattern)
    {
        var parts = pattern.Split('*');
        var position = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 0)
            {
                continue;
            }

            var index = name.IndexOf(part, position, StringComparison.OrdinalIgnoreCase);
            if (index < 0 || (i == 0 && index != 0))
            {
                return false;
            }

            position = index + part.Length;
        }

        return pattern.EndsWith('*') || parts[^1].Length == 0 || name.EndsWith(parts[^1], StringComparison.OrdinalIgnoreCase);
    }
}

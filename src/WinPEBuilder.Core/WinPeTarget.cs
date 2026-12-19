namespace WinPEBuilder.Core;

/// <summary>
/// O que o WinPE gerado executa: a arquitetura e, no x64, se leva o WOW64 (aí roda também programas de 32 bits). É o único dado
/// que as conferências de compatibilidade precisam; a tela cria um e o repassa às janelas, em vez de dois parâmetros soltos.
/// O padrão (<c>default</c>) é x64 sem WOW64.
/// </summary>
public readonly record struct WinPeTarget(WinPeArchitecture Architecture, bool Wow64 = false)
{
    /// <summary>WOW64 só existe no x64: no x86 ele é ignorado.</summary>
    public bool HasWow64 => Wow64 && Architecture == WinPeArchitecture.X64;

    /// <summary>Sem WOW64: o WinPE só da arquitetura.</summary>
    public static implicit operator WinPeTarget(WinPeArchitecture architecture) => new(architecture);
}

using WinPEBuilder.Core.Programs;

namespace WinPEBuilder.Core.Build;

/// <summary>De onde vêm os arquivos-base do WinPE.</summary>
public enum WinPeSourceKind
{
    /// <summary>WinPE oficial do Windows ADK (copype). Suporta pacotes opcionais.</summary>
    Adk,

    /// <summary>boot.wim (índice 1) extraído de uma ISO de instalação do Windows. Sem pacotes opcionais.</summary>
    BootWimFromIso,
}

/// <summary>Onde colocar a pasta de arquivos do usuário.</summary>
public enum FilesMode
{
    /// <summary>Não incluir arquivos.</summary>
    None,

    /// <summary>Na raiz da ISO (pasta \Arquivos). Não ocupa RAM; o WinPE mapeia a pasta como a unidade Z:.</summary>
    OnIso,

    /// <summary>Dentro do boot.wim (X:\Arquivos). Vai para a RAM — use só para poucos MB.</summary>
    InsideImage,
}

/// <summary>Tudo o que o usuário escolhe para gerar a ISO.</summary>
public sealed record BuildOptions
{
    public WinPeArchitecture Architecture { get; init; } = WinPeArchitecture.X64;

    public WinPeSourceKind Source { get; init; } = WinPeSourceKind.Adk;

    /// <summary>ISO do Windows com boot.wim (obrigatório quando Source = BootWimFromIso).</summary>
    public string? SourceIsoPath { get; init; }

    /// <summary>Pasta de trabalho (copype). Será apagada e recriada a cada geração.</summary>
    public required string WorkDirectory { get; init; }

    /// <summary>Caminho da ISO final.</summary>
    public required string OutputIsoPath { get; init; }

    /// <summary>Pacotes opcionais (nomes como "WinPE-PowerShell"); dependências são adicionadas sozinhas.</summary>
    public IReadOnlyList<string> OptionalComponents { get; init; } = [];

    /// <summary>Layout de teclado (ex.: "pt-BR"). Vazio mantém o padrão en-US.</summary>
    public string InputLocale { get; init; } = "pt-BR";

    /// <summary>Espaço temporário do WinPE em MB (32, 64, 128, 256 ou 512). 0 mantém o padrão.</summary>
    public int ScratchSpaceMb { get; init; } = 512;

    public string VolumeLabel { get; init; } = "WINPE";

    public string? FilesFolder { get; init; }

    public FilesMode FilesMode { get; init; } = FilesMode.None;

    /// <summary>Programas que aparecem no desktop/menu Iniciar do WinPE (copiados para Arquivos\Programas).</summary>
    public IReadOnlyList<ProgramEntry> Programs { get; init; } = [];

    /// <summary>Posição dos ícones na área de trabalho (editor visual). Vazio = o launcher arruma sozinho.</summary>
    public IReadOnlyDictionary<string, DesktopSlot> DesktopLayout { get; init; } = new Dictionary<string, DesktopSlot>();

    /// <summary>Ordem do menu Iniciar escolhida a mao (chaves c:CATEGORIA e p:id). Vazio = alfabetica.</summary>
    public IReadOnlyList<string> StartMenuOrder { get; init; } = [];

    /// <summary>Papel de parede da area de trabalho do WinPE (imagem ou cor).</summary>
    public WallpaperSettings Wallpaper { get; init; } = new();

    /// <summary>
    /// Modo realmente usado: com programas e sem pasta de arquivos escolhida, os programas vão na ISO
    /// (não ocupam RAM); o usuário só controla o modo se escolheu um.
    /// </summary>
    public FilesMode EffectiveFilesMode => FilesMode == FilesMode.None && Programs.Count > 0 ? FilesMode.OnIso : FilesMode;

    /// <summary>
    /// Caminho do WinPELauncher.exe (área de trabalho + menu Iniciar + ferramenta de resolução dentro do WinPE). Quando informado e a
    /// origem é o ADK, o launcher é instalado (e o pacote .NET é adicionado sozinho), COM ou SEM programas. Na origem ISO não: o .NET do
    /// ADK (outra revisão) não funciona no WinPE da ISO — testado em 2026-12-18, o launcher fecha sem abrir.
    /// </summary>
    public string? LauncherExePath { get; init; }

    /// <summary>O launcher só roda com .NET Framework (pacote WinPE-NetFx), que só existe na origem ADK.</summary>
    public bool InstallLauncher =>
        Source == WinPeSourceKind.Adk && !string.IsNullOrWhiteSpace(LauncherExePath);

    /// <summary>Pacotes realmente adicionados: os escolhidos mais o .NET quando o launcher será instalado.</summary>
    public IReadOnlyList<string> EffectiveComponents =>
        InstallLauncher && !OptionalComponents.Contains("WinPE-NetFx", StringComparer.OrdinalIgnoreCase)
            ? [.. OptionalComponents, "WinPE-NetFx"]
            : OptionalComponents;

    /// <summary>
    /// ISO de um Windows 64 bits da MESMA versão do WinPE, de onde se copia o WOW64 (programas de 32 bits no WinPE de 64 bits).
    /// Vazio = sem WOW64. Só vale para o WinPE x64.
    /// </summary>
    public string? Wow64IsoPath { get; init; }

    public bool Wow64Enabled => !string.IsNullOrWhiteSpace(Wow64IsoPath);

    /// <summary>
    /// Atualização cumulativa do Windows (.msu ou .cab do Microsoft Update Catalog) aplicada ao WinPE depois dos pacotes opcionais —
    /// o jeito oficial de atualizar o WinPE. Com ela o WinPE do ADK (revisão .1) passa a ter a revisão da atualização; a mesma
    /// revisão da ISO do WOW64 faz os programas GRÁFICOS de 32 bits funcionarem. Vazio = sem atualização.
    /// </summary>
    public string? UpdatePackagePath { get; init; }

    public bool UpdateEnabled => !string.IsNullOrWhiteSpace(UpdatePackagePath);

    /// <summary>Inicia direto, sem o "Pressione qualquer tecla para iniciar do CD" no UEFI.</summary>
    public bool BootWithoutPrompt { get; init; } = true;

    /// <summary>
    /// Programas que NÃO vão executar neste WinPE (ex.: 32 bits num WinPE de 64 bits). Só avisos — não impedem a geração.
    /// </summary>
    public IReadOnlyList<string> CompatibilityWarnings => ProgramCompatibility.Warnings(Programs, Architecture, Wow64Enabled);

    /// <summary>
    /// Com a pasta de trabalho a ~114 caracteres a atualização falhou (0x80073713, "Network Drivers" com ERROR_MOD_NOT_FOUND: caminhos
    /// da WinSxS passam de 260); a 17 funcionou (testado em 2026-12-19). A padrão (%LOCALAPPDATA%\WinPEBuilder\work\amd64) tem ~50.
    /// </summary>
    internal const int MaxUpdateWorkDirectoryLength = 80;

    /// <summary>O nome dos arquivos do Catalog diz a arquitetura ("windows11.0-kb5043080-x64_….msu"); nome sem ela não é recusado.</summary>
    internal static bool UpdateArchitectureMismatch(string fileName, WinPeArchitecture architecture)
    {
        var name = fileName.ToLowerInvariant();
        var x64 = name.Contains("-x64") || name.Contains("amd64");
        var x86 = name.Contains("-x86");
        var arm = name.Contains("arm64");
        return arm || (architecture == WinPeArchitecture.X64 ? x86 && !x64 : x64);
    }

    /// <summary>Valida as opções; devolve mensagens amigáveis (lista vazia = ok).</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (Source == WinPeSourceKind.BootWimFromIso)
        {
            if (string.IsNullOrWhiteSpace(SourceIsoPath) || !File.Exists(SourceIsoPath))
            {
                errors.Add("Selecione a ISO do Windows que contém o boot.wim.");
            }

            if (OptionalComponents.Count > 0)
            {
                errors.Add("Pacotes opcionais só funcionam com a fonte ADK; desmarque-os ou troque a fonte.");
            }

        }

        if (FilesMode != FilesMode.None && (string.IsNullOrWhiteSpace(FilesFolder) || !Directory.Exists(FilesFolder)))
        {
            errors.Add("A pasta de arquivos escolhida não existe.");
        }

        if (Wow64Enabled)
        {
            if (Architecture != WinPeArchitecture.X64)
            {
                errors.Add("O WOW64 (programas de 32 bits) só existe no WinPE de 64 bits; desmarque-o ou escolha a arquitetura x64.");
            }

            if (!Wow64IsoPath!.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) || !File.Exists(Wow64IsoPath))
            {
                errors.Add("Selecione a ISO do Windows 64 bits (mesma versão do WinPE) de onde o WOW64 será copiado.");
            }
        }

        if (UpdateEnabled && (!(UpdatePackagePath!.EndsWith(".msu", StringComparison.OrdinalIgnoreCase) || UpdatePackagePath.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
            || !File.Exists(UpdatePackagePath)))
        {
            errors.Add("Selecione o arquivo da atualização cumulativa (.msu ou .cab baixado do Microsoft Update Catalog).");
        }
        else if (UpdateEnabled && UpdateArchitectureMismatch(Path.GetFileName(UpdatePackagePath!), Architecture))
        {
            errors.Add($"A atualização cumulativa escolhida é de outra arquitetura; baixe a versão {(Architecture == WinPeArchitecture.X64 ? "x64" : "x86")}.");
        }

        if (UpdateEnabled && !string.IsNullOrWhiteSpace(WorkDirectory) && Path.GetFullPath(WorkDirectory).Length > MaxUpdateWorkDirectoryLength)
        {
            errors.Add($"A pasta de trabalho tem um caminho longo demais para aplicar a atualização ({Path.GetFullPath(WorkDirectory).Length} caracteres; o máximo é "
                + $"{MaxUpdateWorkDirectoryLength}): os arquivos da WinSxS passam do limite do Windows e o DISM falha com 0x80073713.");
        }

        errors.AddRange(ProgramEntry.Validate(Programs));
        errors.AddRange(WallpaperSettings.Validate(Wallpaper));

        if (InstallLauncher && !File.Exists(LauncherExePath))
        {
            errors.Add("O launcher (WinPELauncher.exe) não foi encontrado ao lado do aplicativo. Reinstale ou recompile o WinPE Builder.");
        }

        if (string.IsNullOrWhiteSpace(OutputIsoPath) || !OutputIsoPath.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Informe o caminho da ISO de saída (extensão .iso).");
        }

        if (ScratchSpaceMb is not (0 or 32 or 64 or 128 or 256 or 512))
        {
            errors.Add("O espaço temporário deve ser 32, 64, 128, 256 ou 512 MB.");
        }

        if (!System.Text.RegularExpressions.Regex.IsMatch(VolumeLabel ?? string.Empty, "^[A-Za-z0-9_]{1,32}$"))
        {
            errors.Add("O rótulo do volume deve ter 1 a 32 letras, números ou _.");
        }

        if (!string.IsNullOrEmpty(InputLocale) && !System.Text.RegularExpressions.Regex.IsMatch(InputLocale, "^[A-Za-z0-9:\\-]{2,32}$"))
        {
            errors.Add("Layout de teclado inválido (use, por exemplo, pt-BR).");
        }

        return errors;
    }
}

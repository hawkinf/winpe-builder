using System.Text;
using WinPEBuilder.Launcher.Model;

namespace WinPEBuilder.Core.Build;

/// <summary>Gera o startnet.cmd (e, com launcher, o winpeshl.ini) que o WinPE executa ao iniciar.</summary>
public static class StartnetScript
{
    /// <summary>Nome da pasta de arquivos, na raiz da ISO ou em X:\.</summary>
    public const string FilesFolderName = BootContract.FilesFolderName;

    /// <summary>Arquivo-marca criado dentro da pasta, usado pelo script para achar a unidade certa.</summary>
    public const string MarkerFileName = BootContract.MarkerFileName;

    /// <summary>Letra de unidade (rara de estar em uso no WinPE) atribuída à pasta de arquivos dentro do WinPE.</summary>
    public const char DriveLetter = BootContract.DriveLetter;

    /// <summary>Nome do launcher dentro de X:\Windows\System32.</summary>
    public const string LauncherFileName = BootContract.LauncherFileName;

    /// <summary>Arquivo que troca o shell padrão do WinPE (um cmd.exe) pelo launcher.</summary>
    public const string WinpeshlFileName = "winpeshl.ini";

    /// <summary>
    /// Texto do startnet.cmd. Só ASCII (o WinPE lê na página OEM), com CRLF.
    /// Define %ARQUIVOS% e a unidade <see cref="DriveLetter"/>:, e executa startup.cmd dela se existir.
    /// Se a letra já estiver em uso o subst falha em silêncio, mas %ARQUIVOS% continua correto.
    /// Com launcher o WinPE NÃO executa este script no boot (o winpeshl.ini lista só o launcher e um cmd.exe de reserva, e o próprio
    /// launcher faz esse trabalho); ele existe para quem abrir o prompt de reserva e quiser rodá-lo à mão.
    /// </summary>
    /// <param name="mode">Onde estão os arquivos do usuário.</param>
    public static string Build(FilesMode mode)
    {
        var lines = new List<string> { "@echo off", "wpeinit" };
        var env = BootContract.FilesEnvironmentVariable;

        switch (mode)
        {
            case FilesMode.None:
                break;

            case FilesMode.InsideImage:
                lines.Add($"rem WinPE Builder: arquivos dentro da imagem (RAM)");
                lines.Add($"if exist X:\\{FilesFolderName}\\{MarkerFileName} (");
                lines.Add($"  set {env}=X:\\{FilesFolderName}");
                lines.Add($"  subst {DriveLetter}: X:\\{FilesFolderName} 2>nul");
                lines.Add(")");
                AddStartupHook(lines);
                break;

            case FilesMode.OnIso:
                lines.Add($"rem WinPE Builder: procura a midia (CD/USB) que contem a pasta {FilesFolderName}");
                lines.Add("for %%d in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do (");
                lines.Add($"  if exist %%d:\\{FilesFolderName}\\{MarkerFileName} (");
                lines.Add($"    set {env}=%%d:\\{FilesFolderName}");
                lines.Add($"    subst {DriveLetter}: %%d:\\{FilesFolderName} 2>nul");
                lines.Add("    goto :arquivos_ok");
                lines.Add("  )");
                lines.Add(")");
                lines.Add(":arquivos_ok");
                AddStartupHook(lines);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "Modo desconhecido.");
        }

        return string.Join("\r\n", lines) + "\r\n";
    }

    private static void AddStartupHook(List<string> lines) =>
        lines.Add($"if exist {BootContract.StartupScriptOnDrive} call {BootContract.StartupScriptOnDrive}");

    /// <summary>
    /// winpeshl.ini que faz do launcher o shell do WinPE. O winpeshl executa os itens de [LaunchApps] em sequência, esperando cada
    /// um terminar: (1) o launcher, que fica aberto (é o shell — se ele terminar, o WinPE reinicia o PC) e cuida sozinho da
    /// inicialização (mapeia Z:, roda o wpeinit em SEGUNDO PLANO e depois o startup.cmd), então o desktop aparece na hora, sem
    /// prompt na tela; (2) um prompt de comando, que só aparece se o launcher travar ou terminar, para nunca cair num loop de
    /// reinicialização. O startnet.cmd não roda neste modo (só existe para quem abrir o prompt de reserva). Só ASCII, com CRLF.
    /// </summary>
    public static string BuildWinpeshlIni() => string.Join(
        "\r\n",
        "[LaunchApps]",
        $@"%SYSTEMROOT%\System32\{LauncherFileName}",
        @"%SYSTEMROOT%\System32\cmd.exe") + "\r\n";

    public static byte[] ToBytes(string script) => Encoding.ASCII.GetBytes(script);
}

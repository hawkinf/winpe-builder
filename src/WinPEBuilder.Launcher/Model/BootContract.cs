#nullable disable
namespace WinPEBuilder.Launcher.Model
{
    /// <summary>
    /// Combinado entre o que o WinPE Builder grava na mídia (Core) e o que o WinPE lê ao iniciar (startnet.cmd gerado e launcher).
    /// FONTE ÚNICA: este arquivo é compilado no Core e no launcher. Mudou um nome ou a letra? Mude só aqui.
    ///
    /// Como a pasta é achada no WinPE (dois mecanismos de propósito):
    /// - startnet.cmd (sem launcher): procura a marca <see cref="MarkerFileName"/> em C..Z, SEM o X: (no modo "na ISO" a pasta
    ///   nunca está no X:, que é a RAM do WinPE); o modo "dentro da imagem" usa X:\Arquivos direto.
    /// - launcher (shell): usa %ARQUIVOS% e, se faltar, procura <see cref="ManifestFileName"/> em C..Z, COM o X:, porque só
    ///   precisa da pasta quando há programas (e o programs.json só existe nesse caso).
    /// </summary>
    public static class BootContract
    {
        /// <summary>Nome da pasta de arquivos, na raiz da ISO ou em X:\.</summary>
        public const string FilesFolderName = "Arquivos";

        /// <summary>Arquivo-marca criado dentro da pasta, usado pelo startnet.cmd para achar a unidade certa.</summary>
        public const string MarkerFileName = ".winpe-files";

        /// <summary>Manifesto dos programas, na raiz da pasta de arquivos.</summary>
        public const string ManifestFileName = "programs.json";

        /// <summary>Variável de ambiente com o caminho da pasta de arquivos dentro do WinPE.</summary>
        public const string FilesEnvironmentVariable = "ARQUIVOS";

        /// <summary>Script do usuário que roda sozinho ao iniciar (na raiz da pasta de arquivos).</summary>
        public const string StartupScriptName = "startup.cmd";

        /// <summary>Letra (rara de estar em uso no WinPE) que o WinPE atribui à pasta de arquivos.</summary>
        public const char DriveLetter = 'Z';

        /// <summary>Nome do launcher dentro de X:\Windows\System32.</summary>
        public const string LauncherFileName = "WinPELauncher.exe";

        /// <summary>Raiz da unidade mapeada ("Z:\").</summary>
        public static string DriveRoot
        {
            get { return DriveLetter + ":\\"; }
        }

        /// <summary>Caminho do startup.cmd na unidade mapeada ("Z:\startup.cmd").</summary>
        public static string StartupScriptOnDrive
        {
            get { return DriveRoot + StartupScriptName; }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using WinPEBuilder.Launcher.Model;

namespace WinPEBuilder.Launcher
{
    internal static class Program
    {
        /// <summary>
        /// Uso: WinPELauncher.exe [--preview] [--resolution] [--manifest "C:\...\programs.json"]
        /// Sem argumentos: acha a pasta Arquivos por %ARQUIVOS% (ou varrendo as unidades) e vira a área de trabalho.
        /// --preview: janela normal para testar no Windows comum (não mexe na área de trabalho nem desliga nada).
        /// --resolution: abre só a ferramenta de resolução de tela (sem virar a área de trabalho).
        /// </summary>
        [STAThread]
        private static int Main(string[] args)
        {
            var preview = false;
            var onlyResolution = false;
            string manifestPath = null;
            for (var i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--preview", StringComparison.OrdinalIgnoreCase))
                {
                    preview = true;
                }
                else if (string.Equals(args[i], "--resolution", StringComparison.OrdinalIgnoreCase))
                {
                    onlyResolution = true;
                }
                else if (string.Equals(args[i], "--manifest", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    manifestPath = args[++i];
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => AppLog.Write("Erro não tratado: " + e.Exception);

            if (!preview && WinPeInit.IsWinPE())
            {
                FixMissingSystemFont();
            }

            if (onlyResolution)
            {
                // Só a ferramenta de resolução (ex.: chamada por um startup.cmd ou atalho), sem virar a área de trabalho.
                using (var form = new ResolutionForm(new ResolutionChanger(new WindowsDisplayApi()), preview))
                {
                    Application.Run(form);
                }

                return 0;
            }

            string filesRoot;
            if (manifestPath != null)
            {
                filesRoot = Path.GetDirectoryName(Path.GetFullPath(manifestPath));
            }
            else
            {
                filesRoot = ManifestReader.FindFilesRoot(Environment.GetEnvironmentVariable(BootContract.FilesEnvironmentVariable), File.Exists);
                manifestPath = filesRoot == null ? null : Path.Combine(filesRoot, ManifestReader.ManifestFileName);
            }

            var programs = new List<ProgramItem>();
            var layout = new List<LayoutEntry>();
            var menuOrder = new List<string>();
            WallpaperInfo wallpaper = null;
            string notice = null;
            if (manifestPath == null || !File.Exists(manifestPath))
            {
                // Sem programs.json = nenhum programa configurado (o launcher continua útil: menu Iniciar, resolução de tela).
                AppLog.Write("programs.json não encontrado: nenhum programa foi configurado nesta mídia.");
            }
            else
            {
                try
                {
                    var manifest = ManifestReader.Load(manifestPath);
                    programs = manifest.Programs;
                    layout = manifest.Layout;
                    menuOrder = manifest.MenuOrder;
                    wallpaper = manifest.Wallpaper;
                    AppLog.Write("Manifesto carregado: " + manifestPath + " (" + programs.Count + " programa(s))");
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
                {
                    notice = "Não foi possível ler o programs.json: " + ex.Message;
                    AppLog.Write(notice);
                }
            }

            var runner = new ProgramRunner(filesRoot ?? string.Empty);

            // No WinPE o launcher é o shell: ele mesmo mapeia Z:, roda o wpeinit em segundo plano e depois o startup.cmd.
            WinPeInit init = null;
            if (!preview && WinPeInit.IsWinPE())
            {
                init = new WinPeInit(filesRoot, runner);
                init.Start();
            }

            using (var desktop = new DesktopForm(runner, programs, layout, menuOrder, wallpaper, preview, notice, init == null ? null : (Func<string>)init.Poll))
            {
                Application.Run(desktop);
            }

            return 0;
        }

        /// <summary>
        /// O WinPE não traz a Segoe UI normal (só negrito, itálico…) e o Windows usava a ITÁLICA em todos os textos. Sem ela, a fonte
        /// do sistema passa a ser a Tahoma, que o WinPE tem.
        /// </summary>
        private static void FixMissingSystemFont()
        {
            var fonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
            if (File.Exists(Path.Combine(fonts, "segoeui.ttf")) || !File.Exists(Path.Combine(fonts, "tahoma.ttf")))
            {
                return;
            }

            AppLog.Write(Native.SetSystemFont("Tahoma") ? "Fonte do sistema: Tahoma (o WinPE não tem a Segoe UI normal)" : "Não foi possível trocar a fonte do sistema.");
        }
    }
}

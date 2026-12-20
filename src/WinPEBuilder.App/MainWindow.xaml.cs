using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WinPEBuilder.Core;
using WinPEBuilder.Core.Adk;
using WinPEBuilder.Core.Build;
using WinPEBuilder.Core.Processes;
using WinPEBuilder.Core.Programs;

namespace WinPEBuilder.App;

public partial class MainWindow : Window
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromHours(1) };

    private readonly AppPaths _paths = AppPaths.Default();
    private readonly ProcessRunner _runner = new();
    private readonly Dictionary<string, CheckBox> _componentBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<WinPeArchitecture> _builtThisSession = [];
    private readonly string _settingsPath;
    private readonly bool _ready;

    private List<ProgramEntry> _programs = [];
    private Dictionary<string, DesktopSlot> _layout = [];
    private List<string> _menuOrder = [];
    private WallpaperSettings _wallpaper = new();
    private int _summaryVersion;
    private string? _currentConfigPath;
    private CancellationTokenSource? _cts;
    private LogFile? _logFile;
    private AdkStatus _status = new(null, null, null);
    private string _lastOutputDefault = string.Empty;
    private bool _closeAfterOperation;

    public MainWindow()
    {
        InitializeComponent();
        _settingsPath = Path.Combine(_paths.Root, "settings.json");
        BuildComponentBoxes();
        ApplySettings(UserSettings.Load(_settingsPath));
        _ready = true;
        UpdateSourceState();
        RefreshStatus();
        Closing += MainWindow_Closing;
    }

    private AdkLocator Locator => AdkLocator.CreateDefault(_paths.KnownPrivateAdkRoots());

    private WinPeArchitecture SelectedArchitecture => ArchX86Radio.IsChecked == true ? WinPeArchitecture.X86 : WinPeArchitecture.X64;

    private bool Wow64Enabled => Wow64Check.IsChecked == true && SelectedArchitecture == WinPeArchitecture.X64;

    /// <summary>O que o WinPE escolhido executa (arquitetura + WOW64); repassado às janelas de programas.</summary>
    private WinPeTarget Target => new(SelectedArchitecture, Wow64Enabled);

    private WinPeSourceKind SelectedSource => SourceIsoRadio.IsChecked == true ? WinPeSourceKind.BootWimFromIso : WinPeSourceKind.Adk;

    /// <summary>Launcher compilado junto com o app (pasta launcher ao lado do .exe).</summary>
    private static string LauncherPath => Path.Combine(AppContext.BaseDirectory, "launcher", StartnetScript.LauncherFileName);

    private string DefaultOutputPath(WinPeArchitecture arch) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WinPEBuilder", $"WinPE_{arch.ToAdkName()}.iso");

    // ---- configurações ------------------------------------------------------------------------------

    private void BuildComponentBoxes()
    {
        foreach (var component in OptionalComponents.All)
        {
            var box = new CheckBox
            {
                Content = component.DisplayName,
                Tag = component,
                Margin = new Thickness(0, 2, 16, 2),
                ToolTip = component.Requires.Length == 0 ? component.Name : $"{component.Name} (requer: {string.Join(", ", component.Requires)})",
            };
            box.Click += ComponentBox_Click;
            _componentBoxes[component.Name] = box;
            ComponentsPanel.Children.Add(box);
        }
    }

    /// <summary>Marcar um pacote marca o que ele exige; desmarcar um pacote desmarca quem depende dele.</summary>
    private void ComponentBox_Click(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        var component = (OptionalComponent)box.Tag;
        if (box.IsChecked == true)
        {
            foreach (var requirement in component.Requires)
            {
                _componentBoxes[requirement].IsChecked = true;
            }
        }
        else
        {
            foreach (var other in OptionalComponents.All.Where(c => c.Requires.Contains(component.Name)))
            {
                _componentBoxes[other.Name].IsChecked = false;
            }
        }
    }

    private void ApplySettings(UserSettings s)
    {
        (s.Architecture == WinPeArchitecture.X86 ? ArchX86Radio : ArchX64Radio).IsChecked = true;
        (s.Source == WinPeSourceKind.BootWimFromIso ? SourceIsoRadio : SourceAdkRadio).IsChecked = true;
        IsoPathBox.Text = s.SourceIsoPath;
        foreach (var (name, box) in _componentBoxes)
        {
            box.IsChecked = s.Components.Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        KeyboardBox.Text = s.InputLocale;
        LanguageBox.ItemsSource ??= WinPeLanguages.All;
        LanguageBox.SelectedItem = WinPeLanguages.All.FirstOrDefault(l => l.Code.Equals(s.DisplayLanguage, StringComparison.OrdinalIgnoreCase)) ?? WinPeLanguages.All[0];
        DriversFolderBox.Text = s.DriversFolder;
        LabelBox.Text = s.VolumeLabel;
        FilesFolderBox.Text = s.FilesFolder;
        (s.FilesMode == FilesMode.InsideImage ? FilesInsideRadio : FilesOnIsoRadio).IsChecked = true;
        _programs = [.. s.Programs];
        _layout = new Dictionary<string, DesktopSlot>(s.DesktopLayout);
        _menuOrder = [.. s.StartMenuOrder];
        _wallpaper = s.Wallpaper ?? new WallpaperSettings();
        Wow64Check.IsChecked = !string.IsNullOrWhiteSpace(s.Wow64IsoPath);
        Wow64IsoBox.Text = s.Wow64IsoPath;
        UpdateCheck.IsChecked = !string.IsNullOrWhiteSpace(s.UpdatePackagePath);
        UpdatePathBox.Text = s.UpdatePackagePath;
        RefreshPrograms();
        _lastOutputDefault = DefaultOutputPath(s.Architecture);
        OutputBox.Text = string.IsNullOrWhiteSpace(s.OutputIsoPath) ? _lastOutputDefault : s.OutputIsoPath;
    }

    private UserSettings CollectSettings() => new()
    {
        Architecture = SelectedArchitecture,
        Source = SelectedSource,
        SourceIsoPath = IsoPathBox.Text.Trim(),
        Components = [.. _componentBoxes.Where(p => p.Value.IsChecked == true).Select(p => p.Key)],
        InputLocale = KeyboardBox.Text.Trim(),
        VolumeLabel = LabelBox.Text.Trim(),
        FilesFolder = FilesFolderBox.Text.Trim(),
        FilesMode = FilesInsideRadio.IsChecked == true ? FilesMode.InsideImage : FilesMode.OnIso,
        OutputIsoPath = OutputBox.Text.Trim(),
        Programs = [.. _programs],
        DesktopLayout = _layout,
        StartMenuOrder = [.. _menuOrder],
        Wallpaper = _wallpaper,
        Wow64IsoPath = Wow64Enabled ? Wow64IsoBox.Text.Trim() : string.Empty,
        UpdatePackagePath = UpdateCheck.IsChecked == true ? UpdatePathBox.Text.Trim() : string.Empty,
        DriversFolder = DriversFolderBox.Text.Trim(),
        DisplayLanguage = (LanguageBox.SelectedItem as WinPeLanguage)?.Code ?? WinPeLanguages.BuiltIn,
    };

    /// <summary>Monta as opções de geração a partir da tela; null (com mensagem) se algo estiver inválido.</summary>
    private BuildOptions? ReadOptions()
    {
        if (Wow64Enabled && string.IsNullOrWhiteSpace(Wow64IsoBox.Text))
        {
            ShowError("Marcado \"Permitir programas de 32 bits (WOW64)\": selecione a ISO do Windows 64 bits (mesma versão do WinPE) ou desmarque a opção.");
            return null;
        }

        if (UpdateCheck.IsChecked == true && string.IsNullOrWhiteSpace(UpdatePathBox.Text))
        {
            ShowError("Marcado \"Aplicar uma atualização cumulativa\": selecione o arquivo .msu ou desmarque a opção.");
            return null;
        }

        var s = CollectSettings();
        var request = BuildRequest.FromSettings(s, _paths.WorkDirectory(s.Architecture), LauncherPath);
        if (request.Options is null)
        {
            ShowError(string.Join(Environment.NewLine, request.Errors));
        }

        return request.Options;
    }

    // ---- gravar / carregar configuração --------------------------------------------------------------------

    private static string ConfigFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WinPEBuilder");

    private void ConfigSaveButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar a configuração",
            Filter = "Configuração do WinPE Builder (*.winpe.json)|*.winpe.json",
            DefaultExt = UserSettings.ConfigFileExtension,
            AddExtension = true,
            FileName = _currentConfigPath is null ? $"WinPE_{SelectedArchitecture.ToAdkName()}" : Path.GetFileName(_currentConfigPath),
            InitialDirectory = Directory.Exists(ConfigFolder) ? ConfigFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        if (!CollectSettings().TrySave(dialog.FileName, out var error))
        {
            ShowError(error ?? "Não foi possível gravar a configuração.");
            return;
        }

        _currentConfigPath = dialog.FileName;
        ConfigText.Text = $"Configuração gravada em: {dialog.FileName}";
        StatusText.Text = "Configuração gravada.";
    }

    private void ConfigOpenButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Abrir uma configuração",
            Filter = "Configuração do WinPE Builder (*.winpe.json;*.json)|*.winpe.json;*.json|Todos os arquivos (*.*)|*.*",
            InitialDirectory = Directory.Exists(ConfigFolder) ? ConfigFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        // Valida ANTES de mexer na tela: arquivo inválido nunca apaga o que o usuário já configurou.
        if (!UserSettings.TryRead(dialog.FileName, out var settings, out var error))
        {
            ShowError(error ?? "Não foi possível abrir a configuração.");
            return;
        }

        if (MessageBox.Show(this, "Carregar esta configuração substitui tudo o que está na tela agora. Continuar?\n\n" + dialog.FileName,
                "Abrir configuração", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        ApplySettings(settings);
        UpdateSourceState();
        _currentConfigPath = dialog.FileName;
        ConfigText.Text = $"Configuração carregada de: {dialog.FileName}";
        StatusText.Text = "Configuração carregada.";

        var missing = settings.FindMissingFiles();
        if (missing.Count > 0)
        {
            var shown = string.Join(Environment.NewLine, missing.Take(8).Select(m => "• " + m));
            var more = missing.Count > 8 ? $"{Environment.NewLine}… e mais {missing.Count - 8}." : string.Empty;
            MessageBox.Show(this,
                $"A configuração foi carregada, mas {missing.Count} arquivo(s) citado(s) não existem neste PC (normal se ela foi gravada em outro computador):"
                + Environment.NewLine + Environment.NewLine + shown + more
                + Environment.NewLine + Environment.NewLine + "Corrija os caminhos antes de gerar a ISO (o app avisará de novo).",
                "Arquivos não encontrados", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---- requisitos -------------------------------------------------------------------------------------

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshStatus();

    private void RefreshStatus()
    {
        _status = Locator.GetStatus();
        DeploymentToolsText.Text = Describe("Deployment Tools (DISM + oscdimg)", _status.DeploymentTools);
        WinPeX64Text.Text = Describe($"WinPE add-on {WinPeArchitecture.X64.ToDisplayName()}", _status.WinPeX64);
        WinPeX86Text.Text = Describe($"WinPE add-on {WinPeArchitecture.X86.ToDisplayName()}", _status.WinPeX86);
        UpdateSourceState();
    }

    private static string Describe(string what, AdkInstall? install) =>
        install is null ? $"✖ {what}: não encontrado" : $"✔ {what}: {install.KitsRoot}";

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        // Acompanha o nome padrão da ISO quando o usuário ainda não personalizou o caminho.
        if (string.Equals(OutputBox.Text.Trim(), _lastOutputDefault, StringComparison.OrdinalIgnoreCase))
        {
            _lastOutputDefault = DefaultOutputPath(SelectedArchitecture);
            OutputBox.Text = _lastOutputDefault;
        }

        UpdateSourceState();
        RefreshPrograms(ProgramsList.SelectedIndex);
    }

    private void UpdateSourceState()
    {
        if (!_ready)
        {
            return;
        }

        var useIso = SelectedSource == WinPeSourceKind.BootWimFromIso;
        IsoSourcePanel.IsEnabled = useIso;
        ComponentsPanel.IsEnabled = !useIso;
        LanguageBox.IsEnabled = !useIso;

        var arch = SelectedArchitecture;
        Wow64Check.IsEnabled = arch == WinPeArchitecture.X64;
        if (arch != WinPeArchitecture.X64)
        {
            Wow64Check.IsChecked = false;
        }

        Wow64Panel.IsEnabled = Wow64Enabled;
        UpdatePanel.IsEnabled = UpdateCheck.IsChecked == true;
        if (useIso)
        {
            SourceHint.Text = "Usa o boot.wim da ISO (WinPE básico, sem pacotes opcionais nem launcher). Ainda precisa do Deployment Tools para gerar a ISO. "
                + $"A ISO deve ser {arch.ToDisplayName()}.";
        }
        else if (_status.WinPeFor(arch) is null)
        {
            SourceHint.Text = arch == WinPeArchitecture.X86
                ? "WinPE add-on de 32 bits não instalado. Ele só existe no ADK do Windows 10 2004 (botão acima) — ou use \"boot.wim de uma ISO\" com uma ISO do Windows 32 bits."
                : "WinPE add-on de 64 bits não instalado. Use o botão \"Instalar ADK (64 bits)\".";
        }
        else
        {
            SourceHint.Text = "WinPE add-on encontrado: pronto para gerar.";
        }

        UpdateProgramsHint();
    }

    // ---- programas (desktop / menu Iniciar) -----------------------------------------------------------

    private sealed record ProgramRow(string Name, string Category, string Where, string Arch, string File);

    private static string DescribeWhere(ProgramEntry p)
    {
        var places = new List<string>();
        if (p.ShowOnDesktop)
        {
            places.Add("Desktop");
        }

        if (p.ShowInStartMenu)
        {
            places.Add("Iniciar");
        }

        if (!string.IsNullOrEmpty(p.DesktopFolder))
        {
            places.Add($"Pasta \"{p.DesktopFolder}\"");
        }

        return string.Join(" + ", places);
    }

    private void RefreshPrograms(int selectIndex = -1)
    {
        ProgramsList.ItemsSource = _programs
            .Select(p => new ProgramRow(p.Name, p.Category, DescribeWhere(p), ProgramCompatibility.Label(p, Target),
                File.Exists(p.SourceExe) ? p.SourceExe : "✖ não encontrado: " + p.SourceExe))
            .ToList();
        if (selectIndex >= 0 && selectIndex < _programs.Count)
        {
            ProgramsList.SelectedIndex = selectIndex;
        }

        UpdateProgramsHint();
        UpdateProgramsSummary();
    }

    private void UpdateProgramsHint()
    {
        if (!_ready)
        {
            return;
        }

        if (_programs.Count == 0)
        {
            ProgramsHint.Text = "Adicione programas para que apareçam com ícone na área de trabalho e no menu Iniciar do WinPE.";
            ProgramsHint.Foreground = System.Windows.Media.Brushes.Gray;
        }
        else if (SelectedSource == WinPeSourceKind.BootWimFromIso)
        {
            ProgramsHint.Text = "⚠ Com a origem \"boot.wim de uma ISO\" não há .NET no WinPE: os programas serão copiados (unidade Z:, pasta Programas), "
                + "mas o desktop e o menu Iniciar NÃO aparecem. Use a origem ADK.";
            ProgramsHint.Foreground = System.Windows.Media.Brushes.DarkOrange;
        }
        else
        {
            ProgramsHint.Text = "O launcher (desktop + menu Iniciar) é instalado automaticamente e o pacote .NET Framework é adicionado sozinho.";
            ProgramsHint.Foreground = System.Windows.Media.Brushes.DarkGreen;
        }

        var incompatible = ProgramCompatibility.Warnings(_programs, Target);
        if (incompatible.Count > 0)
        {
            ProgramsHint.Text += $"\n⚠ {incompatible.Count} programa(s) NÃO executam num WinPE de {SelectedArchitecture.ToDisplayName()} "
                + "(programas de 32 bits não rodam no WinPE de 64 bits). Veja a coluna Arq.";
            ProgramsHint.Foreground = System.Windows.Media.Brushes.DarkOrange;
        }
    }

    private async void UpdateProgramsSummary()
    {
        var version = ++_summaryVersion;
        var snapshot = _programs.ToList();
        if (snapshot.Count == 0)
        {
            ProgramsSummary.Text = string.Empty;
            return;
        }

        ProgramsSummary.Text = "Calculando tamanho…";
        string text;
        try
        {
            var bytes = await Task.Run(() => ProgramStaging.TotalBytes(snapshot));
            text = $"{snapshot.Count} programa(s), {bytes / (1024.0 * 1024):0.#} MB a copiar para a mídia.";
            if (bytes > 2L * 1024 * 1024 * 1024)
            {
                text += " ⚠ Grande: a ISO vai crescer bastante.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            text = $"{snapshot.Count} programa(s). Não foi possível medir o tamanho (algum arquivo sumiu?).";
        }

        if (version == _summaryVersion)
        {
            ProgramsSummary.Text = text;
        }
    }

    private void ProgramsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = ProgramsList.SelectedIndex >= 0;
        ProgramEditButton.IsEnabled = selected;
        ProgramRemoveButton.IsEnabled = selected;
    }

    private void ProgramAddButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ProgramWindow(null, _programs.Select(p => p.Category), _programs.Select(p => p.Id), target: Target) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is not null)
        {
            _programs.Add(dialog.Result);
            RefreshPrograms(_programs.Count - 1);
        }
    }

    private void DesignerButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new DesignerWindow(_programs, _layout, _menuOrder, _wallpaper, Target) { Owner = this };
        dialog.ShowDialog();
        if (!dialog.Saved)
        {
            return; // descartado: nada muda
        }

        _programs = [.. dialog.Programs];
        _layout = new Dictionary<string, DesktopSlot>(dialog.Layout);
        _menuOrder = [.. dialog.MenuOrder];
        _wallpaper = dialog.Wallpaper;
        RefreshPrograms();
    }

    private void ProgramAddFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new FolderImportWindow(_programs.Select(p => p.Id), target: Target) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Results.Count > 0)
        {
            _programs.AddRange(dialog.Results);
            RefreshPrograms(_programs.Count - 1);
        }
    }

    private void ProgramEditButton_Click(object sender, RoutedEventArgs e) => EditSelectedProgram();

    private void ProgramsList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ProgramsList.SelectedIndex >= 0)
        {
            EditSelectedProgram();
        }
    }

    private void EditSelectedProgram()
    {
        var index = ProgramsList.SelectedIndex;
        if (index < 0)
        {
            return;
        }

        var dialog = new ProgramWindow(_programs[index], _programs.Select(p => p.Category), _programs.Select(p => p.Id), target: Target) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is not null)
        {
            _programs[index] = dialog.Result;
            RefreshPrograms(index);
        }
    }

    private void ProgramRemoveButton_Click(object sender, RoutedEventArgs e)
    {
        var index = ProgramsList.SelectedIndex;
        if (index >= 0)
        {
            _programs.RemoveAt(index);
            RefreshPrograms(Math.Min(index, _programs.Count - 1));
        }
    }

    // ---- escolha de arquivos --------------------------------------------------------------------------

    private void Wow64BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "ISO do Windows 64 bits (*.iso)|*.iso", Title = "ISO do Windows 64 bits (mesma versão do WinPE) para o WOW64" };
        if (dialog.ShowDialog(this) == true)
        {
            Wow64IsoBox.Text = dialog.FileName;
        }
    }

    private void UpdateBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Atualização do Windows (*.msu;*.cab)|*.msu;*.cab", Title = "Atualização cumulativa do Windows (Microsoft Update Catalog)" };
        if (dialog.ShowDialog(this) == true)
        {
            UpdatePathBox.Text = dialog.FileName;
        }
    }

    private void IsoBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "ISO do Windows (*.iso)|*.iso", Title = "ISO de instalação do Windows" };
        if (dialog.ShowDialog(this) == true)
        {
            IsoPathBox.Text = dialog.FileName;
        }
    }

    private void FilesBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Pasta com os arquivos que irão para o WinPE" };
        if (dialog.ShowDialog(this) == true)
        {
            FilesFolderBox.Text = dialog.FolderName;
        }
    }

    private void DriversBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Pasta com os drivers (.inf) para o WinPE" };
        if (dialog.ShowDialog(this) == true)
        {
            DriversFolderBox.Text = dialog.FolderName;
        }
    }

    private void OutputBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "ISO (*.iso)|*.iso",
            Title = "Salvar a ISO do WinPE",
            FileName = Path.GetFileName(OutputBox.Text.Trim()),
            DefaultExt = ".iso",
        };
        if (dialog.ShowDialog(this) == true)
        {
            OutputBox.Text = dialog.FileName;
        }
    }

    // ---- execução (compartilhada entre instalar / gerar / gravar) ---------------------------------------

    private void Log(string line)
    {
        _logFile?.WriteLine(line);
        Dispatcher.BeginInvoke(() =>
        {
            LogBox.AppendText(line + Environment.NewLine);
            LogBox.ScrollToEnd();
        });
    }

    private void ShowError(string message) =>
        MessageBox.Show(this, message, "WinPE Builder", MessageBoxButton.OK, MessageBoxImage.Warning);

    private void SetBusy(bool busy)
    {
        ConfigPanel.IsEnabled = !busy;
        BuildButton.IsEnabled = !busy;
        UsbButton.IsEnabled = !busy && _builtThisSession.Contains(SelectedArchitecture);
        CancelButton.IsEnabled = busy;
        if (!busy)
        {
            Progress.IsIndeterminate = false;
            Progress.Value = 0;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "Cancelando…";
        _cts?.Cancel();
    }

    /// <summary>Roda uma operação longa com log em arquivo, cancelamento e tratamento de erros amigável.</summary>
    private async Task<bool> RunOperationAsync(string title, Func<CancellationToken, Task> operation)
    {
        SetBusy(true);
        _cts = new CancellationTokenSource();
        _logFile = LogFile.Create(Path.Combine(_paths.Root, "logs"));
        StatusText.Text = title;
        Log($"=== {title}");
        try
        {
            await operation(_cts.Token);
            StatusText.Text = "Concluído.";
            Log("Concluído.");
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Cancelado.";
            Log("Cancelado pelo usuário.");
        }
        catch (BuildException ex)
        {
            Fail(ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException
                                       or InvalidOperationException or Win32Exception)
        {
            Log("ERRO TÉCNICO: " + ex);
            Fail($"Ocorreu um erro inesperado. Os detalhes estão no log:{Environment.NewLine}{_logFile?.Path}");
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _logFile?.Dispose();
            _logFile = null;
            SetBusy(false);
            RefreshStatus();
            if (_closeAfterOperation)
            {
                Close();
            }
        }

        return false;
    }

    private void Fail(string message)
    {
        StatusText.Text = "Falhou.";
        Log("ERRO: " + message);
        MessageBox.Show(this, message, "Não foi possível concluir", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    // ---- instalar ADK -------------------------------------------------------------------------------------

    private async void InstallX64Button_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            this,
            "Será baixado e instalado o Windows ADK (Deployment Tools + WinPE add-on) da Microsoft no local padrão. Continuar?",
            "Instalar ADK (64 bits)", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm == MessageBoxResult.Yes)
        {
            await InstallAsync(AdkCatalog.Current, installPath: null);
        }
    }

    private async void InstallX86Button_Click(object sender, RoutedEventArgs e)
    {
        var release = AdkCatalog.Legacy2004;
        var target = _paths.PrivateAdkRoot(release.Id);
        var confirm = MessageBox.Show(
            this,
            "O WinPE de 32 bits só existe no ADK do Windows 10 2004 (a Microsoft removeu o x86 das versões novas).\n\n" +
            $"Será instalado numa pasta própria do aplicativo:\n{target}\n\n" +
            "Se o instalador recusar por já existir um ADK mais novo, use a origem \"boot.wim de uma ISO\" com uma ISO do Windows 32 bits. Continuar?",
            "Instalar ADK Windows 10 2004 (32 bits)", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm == MessageBoxResult.Yes)
        {
            await InstallAsync(release, target);
        }
    }

    private Task<bool> InstallAsync(AdkRelease release, string? installPath) =>
        RunOperationAsync($"Instalando: {release.DisplayName}", async ct =>
        {
            var progress = new Progress<InstallProgress>(p =>
            {
                Progress.IsIndeterminate = p.Fraction is null;
                Progress.Value = p.Fraction ?? 0;
                StatusText.Text = p.Message;
                Log(p.Message);
            });
            var installer = new AdkInstaller(_runner, new HttpFileDownloader(Http), _paths.Downloads);
            await installer.InstallAsync(release, installPath, progress, Log, ct);
        });

    // ---- gerar ISO ----------------------------------------------------------------------------------------

    private async void BuildButton_Click(object sender, RoutedEventArgs e)
    {
        var options = ReadOptions();
        if (options is null)
        {
            return;
        }

        CollectSettings().TrySave(_settingsPath);

        var incompatible = options.CompatibilityWarnings;
        if (incompatible.Count > 0 &&
            MessageBox.Show(this,
                "Estes programas NÃO vão executar neste WinPE:\n\n" + string.Join("\n\n", incompatible.Select(w => "• " + w))
                + "\n\nGerar a ISO mesmo assim?",
                "Programas incompatíveis", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        if (File.Exists(options.OutputIsoPath) &&
            MessageBox.Show(this, $"A ISO já existe e será substituída:\n{options.OutputIsoPath}\n\nContinuar?",
                "Substituir ISO", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        if (!HasEnoughDiskSpace(options))
        {
            return;
        }

        var service = new WinPeBuildService(_runner, Locator, _paths.Root);
        var ok = await RunOperationAsync($"Gerando WinPE {options.Architecture.ToDisplayName()}", async ct =>
        {
            var progress = new Progress<BuildProgress>(p =>
            {
                Progress.IsIndeterminate = false;
                Progress.Value = p.Total == 0 ? 0 : (double)(p.Step - 1) / p.Total;
                StatusText.Text = $"[{p.Step}/{p.Total}] {p.Message}";
            });
            await service.BuildAsync(options, progress, Log, ct);
        });

        if (ok)
        {
            _builtThisSession.Add(options.Architecture);
            OpenFolderButton.Tag = options.OutputIsoPath;
            OpenFolderButton.IsEnabled = true;
            UsbButton.IsEnabled = SelectedArchitecture == options.Architecture;
            Progress.Value = 1;
            MessageBox.Show(this, $"ISO gerada com sucesso:\n{options.OutputIsoPath}", "WinPE Builder", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    /// <summary>O copype + imagem montada + ISO precisam de alguns GB livres; avisa antes de começar.</summary>
    private bool HasEnoughDiskSpace(BuildOptions options)
    {
        var low = BuildRequest.LowSpaceDrives(_paths.Root, options.OutputIsoPath);
        return low.Count == 0 || MessageBox.Show(this,
            $"Pouco espaço livre em {string.Join(", ", low)} (menos de 4 GB). A geração pode falhar. Continuar mesmo assim?",
            "Pouco espaço em disco", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (OpenFolderButton.Tag is string iso && File.Exists(iso))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{iso}\"") { UseShellExecute = true });
        }
    }

    // ---- pendrive -----------------------------------------------------------------------------------------

    private async void UsbButton_Click(object sender, RoutedEventArgs e)
    {
        var arch = SelectedArchitecture;
        var kit = Locator.FindWinPe(arch);
        if (kit is null || !_builtThisSession.Contains(arch))
        {
            ShowError("Gere o WinPE desta arquitetura primeiro. A gravação em pendrive também exige o WinPE add-on do ADK.");
            return;
        }

        var writer = new UsbMediaWriter(_runner);
        var drives = writer.GetCandidates();
        if (drives.Count == 0)
        {
            ShowError("Nenhum pendrive removível encontrado. Conecte o pendrive e tente novamente.");
            return;
        }

        var dialog = new UsbWindow(drives) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedDrive is null)
        {
            return;
        }

        var letter = dialog.SelectedDrive.Letter;
        await RunOperationAsync($"Gravando no pendrive {letter}:", ct =>
            writer.WriteAsync(kit, _paths.WorkDirectory(arch), letter, Log, ct));
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_cts is not null)
        {
            var confirm = MessageBox.Show(this, "Há uma operação em andamento. Cancelar e sair?", "WinPE Builder",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }

            // Não fecha agora: o cancelamento precisa terminar (desmontar a imagem com /Discard) antes de sair,
            // senão o WIM ficaria montado e travaria a próxima geração.
            _closeAfterOperation = true;
            StatusText.Text = "Cancelando e limpando antes de sair…";
            _cts.Cancel();
            e.Cancel = true;
            return;
        }

        CollectSettings().TrySave(_settingsPath);
    }
}

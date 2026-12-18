using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinPEBuilder.Core;
using WinPEBuilder.Core.Programs;

namespace WinPEBuilder.App;

/// <summary>
/// Editor visual: mostra, sem executar nada, como o desktop e o menu Iniciar do WinPE vão ficar. Dá para arrastar os ícones,
/// adicionar e remover programas e, no fim, gravar ou descartar. A lógica fica em <see cref="DesignerModel"/> (testada);
/// aqui só há desenho e eventos de mouse.
/// </summary>
public partial class DesignerWindow : Window
{
    private const int Cell = DesktopLayoutHelper.CellSize;
    private const string ProgramFormat = "wpb-program";
    private const string FromFolderFormat = "wpb-from-folder";

    private sealed record ListRow(string Id, string Name, string Detail);

    private readonly DesignerModel _model;
    private readonly WinPeArchitecture _architecture;
    private readonly bool _wow64;
    private readonly Dictionary<string, Border> _desktopIcons = new();
    private readonly Dictionary<string, Border> _folderIcons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Border _highlight;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    private string? _selectedKey;   // ícone selecionado na área de trabalho
    private string? _selectedId;    // programa selecionado (lista, ícone ou janela da pasta)
    private string? _openFolderPath;  // pasta aberta na janela (caminho completo, qualquer nivel)
    private string? _selectedSubKey;  // subpasta selecionada dentro da janela da pasta
    private const string FolderFormat = "wpb-folder";
    private const string UpKey = "<up>";
    private string? _pendingDragFolderKey;
    private bool _suppressListEvents;
    private bool _finishing;

    // arrastar um ícone da área de trabalho
    private string? _dragKey;
    private Border? _dragIcon;
    private Point _dragStart;
    private Point _dragOffset;
    private bool _dragging;

    // arrastar da lista / da janela da pasta
    private string? _pendingDragId;
    private bool _pendingDragFromFolder;
    private Point _pendingDragStart;

    /// <summary>true se o usuário escolheu Gravar (o resultado está em Programs/Layout).</summary>
    public bool Saved { get; private set; }

    public IReadOnlyList<ProgramEntry> Programs => _model.Programs;

    public IReadOnlyDictionary<string, DesktopSlot> Layout => _model.Layout;

    /// <summary>Ordem do menu Iniciar (lista completa), para gravar.</summary>
    public IReadOnlyList<string> MenuOrder => _model.MenuOrder;

    public WallpaperSettings Wallpaper => _model.Wallpaper;

    public DesignerWindow(IEnumerable<ProgramEntry> programs, IReadOnlyDictionary<string, DesktopSlot>? layout, IEnumerable<string>? menuOrder = null,
        WallpaperSettings? wallpaper = null, WinPeArchitecture architecture = WinPeArchitecture.X64, bool wow64 = false)
    {
        InitializeComponent();
        _architecture = architecture;
        _wow64 = wow64;
        _model = new DesignerModel(programs, layout, menuOrder, wallpaper);
        _highlight = new Border
        {
            Width = Cell,
            Height = Cell,
            Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        Panel.SetZIndex(_highlight, 50);

        Clock.Text = DateTime.Now.ToString("HH:mm");
        _clock.Tick += (_, _) => Clock.Text = DateTime.Now.ToString("HH:mm");
        _clock.Start();
        Closed += (_, _) => _clock.Stop();

        ApplyWallpaper();
        Render();
    }

    // ==== desenho ===============================================================================================

    private void Render()
    {
        DesktopCanvas.Children.Clear();
        _desktopIcons.Clear();
        foreach (var item in _model.Items)
        {
            var slot = _model.Layout[item.Key];
            var icon = BuildDesktopIcon(item);
            Canvas.SetLeft(icon, (slot.Col * Cell) + 2);
            Canvas.SetTop(icon, (slot.Row * Cell) + 2);
            DesktopCanvas.Children.Add(icon);
            _desktopIcons[item.Key] = icon;
        }

        DesktopCanvas.Children.Add(_highlight);

        if (_openFolderPath is not null && !_model.FolderPaths.Any(p => FolderPath.Same(p, _openFolderPath)))
        {
            // a pasta aberta deixou de existir: sobe ate a mais proxima que ainda existe
            var candidate = FolderPath.Parent(_openFolderPath);
            while (candidate.Length > 0 && !_model.FolderPaths.Any(p => FolderPath.Same(p, candidate)))
            {
                candidate = FolderPath.Parent(candidate);
            }

            _openFolderPath = candidate.Length == 0 ? null : candidate;
            _selectedSubKey = null;
        }

        if (_selectedKey is not null && _model.FindItem(_selectedKey) is null)
        {
            _selectedKey = null;
        }

        if (_selectedId is not null && _model.Find(_selectedId) is null)
        {
            _selectedId = null;
        }

        RefreshFolderPanel();
        RefreshList();
        RefreshMenuTree();
        ApplySelection();
        EmptyHint.Visibility = _model.Programs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DirtyText.Text = _model.Dirty ? "● Não gravado" : string.Empty;
    }

    private static Border BuildIconVisual(ImageSource image, string label, string tooltip, bool warn = false)
    {
        var panel = new StackPanel { Width = Cell - 4 };
        var imageHost = new Grid { Width = 32, Height = 32, Margin = new Thickness(0, 6, 0, 3) };
        imageHost.Children.Add(new Image { Source = image, Width = 32, Height = 32 });
        if (warn)
        {
            // sinal de que o programa NÃO executa neste WinPE (ex.: 32 bits no WinPE de 64 bits)
            imageHost.Children.Add(new TextBlock
            {
                Text = "⚠",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.Orange,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -6, -6),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 2, ShadowDepth = 1, Opacity = 0.9 },
            });
        }

        panel.Children.Add(imageHost);
        panel.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = Brushes.White,
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 32,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(2, 0, 2, 0),
        });
        return new Border
        {
            Width = Cell - 4,
            Height = Cell - 4,
            Child = panel,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent,
            ToolTip = tooltip,
        };
    }

    private static ImageSource IconFor(ProgramEntry program) => ShellIcon.Get(program.SourceExe);

    private bool Incompatible(ProgramEntry program) => ProgramCompatibility.Check(program, _architecture, _wow64) is not null;

    private string ProgramTooltip(ProgramEntry program) =>
        ProgramCompatibility.Check(program, _architecture, _wow64) is { } message ? program.SourceExe + "\n⚠ Este programa " + message : program.SourceExe;

    private Border BuildDesktopIcon(DesktopItem item)
    {
        var icon = item.IsFolder
            ? BuildIconVisual(ShellIcon.Folder, item.Label, $"{item.Members.Count} programa(s) — duplo clique abre")
            : BuildIconVisual(IconFor(item.Program!), item.Label, ProgramTooltip(item.Program!), Incompatible(item.Program!));
        icon.Tag = item.Key;
        icon.MouseLeftButtonDown += Icon_MouseLeftButtonDown;
        icon.MouseMove += Icon_MouseMove;
        icon.MouseLeftButtonUp += Icon_MouseLeftButtonUp;
        icon.ContextMenu = BuildItemMenu(item);
        return icon;
    }

    private void ApplySelection()
    {
        var on = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        var border = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
        foreach (var (key, icon) in _desktopIcons)
        {
            var selected = key == _selectedKey;
            icon.Background = selected ? on : Brushes.Transparent;
            icon.BorderBrush = selected ? border : Brushes.Transparent;
        }

        foreach (var (id, icon) in _folderIcons)
        {
            var selected = string.Equals(id, _selectedId, StringComparison.OrdinalIgnoreCase);
            icon.Background = selected ? new SolidColorBrush(Color.FromRgb(0xCC, 0xE4, 0xF7)) : Brushes.Transparent;
            icon.BorderBrush = selected ? new SolidColorBrush(Color.FromRgb(0x66, 0xA8, 0xE0)) : Brushes.Transparent;
        }

        var canAct = _selectedId is not null || _selectedSubKey is not null || (_selectedKey is not null && _model.FindItem(_selectedKey) is { IsFolder: true });
        EditButton.IsEnabled = canAct;
        RemoveButton.IsEnabled = canAct;
    }

    private void RefreshList()
    {
        var rows = _model.Programs
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new ListRow(p.Id, p.Name, DescribeWithArch(p)))
            .ToList();
        _suppressListEvents = true;
        ProgramList.ItemsSource = rows;
        ProgramList.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Id, _selectedId, StringComparison.OrdinalIgnoreCase));
        _suppressListEvents = false;
    }

    private static string Describe(ProgramEntry p)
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
            places.Add($"Pasta {p.DesktopFolder}");
        }

        return $"{string.Join(" · ", places)}   |   {p.Category}";
    }

    private string DescribeWithArch(ProgramEntry p) =>
        ProgramCompatibility.Check(p, _architecture, _wow64) is null ? Describe(p) : "⚠ " + ProgramCompatibility.Label(p, _architecture, _wow64).Replace(" ⚠", string.Empty) + " — não executa neste WinPE   |   " + Describe(p);

    // ==== janela de pasta ========================================================================================

    private void RefreshFolderPanel()
    {
        FolderItems.Children.Clear();
        _folderIcons.Clear();
        if (_openFolderPath is null)
        {
            FolderPanel.Visibility = Visibility.Collapsed;
            return;
        }

        FolderPanel.Visibility = Visibility.Visible;
        var view = _model.FolderContents(_openFolderPath);
        FolderTitle.Text = string.Join(" > ", FolderPath.Segments(_openFolderPath));

        if (FolderPath.Depth(_openFolderPath) > 1)
        {
            FolderItems.Children.Add(BuildFolderNavIcon("..", UpKey, "Voltar para a pasta de cima (solte aqui para subir um nivel)", null));
        }

        foreach (var sub in view.Subfolders)
        {
            FolderItems.Children.Add(BuildFolderNavIcon(FolderPath.Leaf(sub), FolderPath.Key(sub), "Pasta - duplo clique abre", sub));
        }

        foreach (var member in view.Programs)
        {
            var icon = BuildIconVisual(IconFor(member), member.Name, ProgramTooltip(member), Incompatible(member));
            // dentro da janela branca o texto precisa ser escuro
            ((TextBlock)((StackPanel)icon.Child).Children[1]).Foreground = Brushes.Black;
            icon.Tag = member.Id;
            icon.Margin = new Thickness(2);
            icon.MouseLeftButtonDown += FolderIcon_MouseLeftButtonDown;
            icon.MouseMove += FolderIcon_MouseMove;
            icon.ContextMenu = BuildMemberMenu(member);
            _folderIcons[member.Id] = icon;
            FolderItems.Children.Add(icon);
        }
    }

    /// <summary>Icone de subpasta (ou "voltar") dentro da janela da pasta; aceita soltar programas e pastas em cima.</summary>
    private Border BuildFolderNavIcon(string label, string key, string tooltip, string? path)
    {
        var icon = BuildIconVisual(ShellIcon.Folder, label, tooltip);
        ((TextBlock)((StackPanel)icon.Child).Children[1]).Foreground = Brushes.Black;
        icon.Tag = key;
        icon.Margin = new Thickness(2);
        icon.AllowDrop = true;
        icon.MouseLeftButtonDown += NavIcon_MouseLeftButtonDown;
        icon.MouseMove += NavIcon_MouseMove;
        icon.DragOver += NavIcon_DragOver;
        icon.Drop += NavIcon_Drop;
        if (path is not null)
        {
            icon.ContextMenu = BuildSubfolderMenu(key);
        }

        return icon;
    }

    private void CloseFolder_Click(object sender, RoutedEventArgs e)
    {
        _openFolderPath = null;
        _selectedSubKey = null;
        RefreshFolderPanel();
    }

    private void OpenFolder(string key)
    {
        _openFolderPath = _model.FindFolderPath(key);
        _selectedSubKey = null;
        RefreshFolderPanel();
        ApplySelection();
    }

    private void NavigateTo(string? path)
    {
        _openFolderPath = string.IsNullOrEmpty(path) ? null : path;
        _selectedSubKey = null;
        RefreshFolderPanel();
        ApplySelection();
    }

    private void NavIcon_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var key = (string)((Border)sender).Tag;
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            NavigateTo(key == UpKey ? FolderPath.Parent(_openFolderPath) : _model.FindFolderPath(key));
            return;
        }

        if (key != UpKey)
        {
            _selectedSubKey = key;
            _selectedId = null;
            _selectedKey = null;
            ApplySelection();
            RefreshListSelectionOnly();
            _pendingDragFolderKey = key;
            _pendingDragId = null;
            _pendingDragStart = e.GetPosition(this);
        }
    }

    private void NavIcon_MouseMove(object sender, MouseEventArgs e) => TryStartExternalDrag(e, (DependencyObject)sender);

    private void NavIcon_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(ProgramFormat) || e.Data.GetDataPresent(FolderFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void NavIcon_Drop(object sender, DragEventArgs e)
    {
        var target = (string)((Border)sender).Tag;
        var folderPath = target == UpKey ? FolderPath.Parent(_openFolderPath) : _model.FindFolderPath(target);
        if (folderPath is not null)
        {
            if (e.Data.GetData(ProgramFormat) is string id)
            {
                _model.MoveToFolderPath(id, folderPath);
            }
            else if (e.Data.GetData(FolderFormat) is string source && folderPath.Length > 0)
            {
                _model.MoveFolder(source, FolderPath.Key(folderPath));
            }
        }

        e.Handled = true;
        Render();
    }

    private void FolderIcon_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var id = (string)((Border)sender).Tag;
        _selectedId = id;
        _selectedKey = null;
        _selectedSubKey = null;
        ApplySelection();
        RefreshListSelectionOnly();
        if (e.ClickCount == 2)
        {
            EditProgram(id);
        }
        else
        {
            _pendingDragId = id;
            _pendingDragFolderKey = null;
            _pendingDragFromFolder = true;
            _pendingDragStart = e.GetPosition(this);
        }

        e.Handled = true;
    }

    private void FolderIcon_MouseMove(object sender, MouseEventArgs e) => TryStartExternalDrag(e, (DependencyObject)sender);

    // ==== seleção ================================================================================================

    private void RefreshListSelectionOnly()
    {
        _suppressListEvents = true;
        ProgramList.SelectedItem = ProgramList.Items.OfType<ListRow>()
            .FirstOrDefault(r => string.Equals(r.Id, _selectedId, StringComparison.OrdinalIgnoreCase));
        _suppressListEvents = false;
    }

    private void SelectKey(string key)
    {
        _selectedSubKey = null;
        _selectedKey = key;
        _selectedId = _model.FindItem(key)?.Program?.Id;
        ApplySelection();
        RefreshListSelectionOnly();
    }

    private void ProgramList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressListEvents)
        {
            return;
        }

        _selectedId = (ProgramList.SelectedItem as ListRow)?.Id;
        _selectedKey = _selectedId is not null && _model.Find(_selectedId) is { ShowOnDesktop: true } p
            ? DesktopLayoutHelper.ProgramKey(p)
            : null;
        ApplySelection();
    }

    private void ProgramList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_selectedId is not null)
        {
            EditProgram(_selectedId);
        }
    }

    private void Desktop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // clicou no fundo (os ícones marcam o evento como tratado)
        _selectedSubKey = null;
        _selectedKey = null;
        _selectedId = null;
        ApplySelection();
        RefreshListSelectionOnly();
    }

    // ==== arrastar ícones da área de trabalho =======================================================================

    private void Icon_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var icon = (Border)sender;
        var key = (string)icon.Tag;
        SelectKey(key);
        e.Handled = true;

        if (e.ClickCount == 2)
        {
            ActivateItem(key);
            return;
        }

        _dragKey = key;
        _dragIcon = icon;
        _dragStart = e.GetPosition(DesktopCanvas);
        _dragOffset = e.GetPosition(icon);
        _dragging = false;
        icon.CaptureMouse();
    }

    private void Icon_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragIcon is null || !ReferenceEquals(sender, _dragIcon) || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var pos = e.GetPosition(DesktopCanvas);
        if (!_dragging && (Math.Abs(pos.X - _dragStart.X) > 4 || Math.Abs(pos.Y - _dragStart.Y) > 4))
        {
            _dragging = true;
            Panel.SetZIndex(_dragIcon, 100);
            _dragIcon.Opacity = 0.8;
        }

        if (_dragging)
        {
            Canvas.SetLeft(_dragIcon, pos.X - _dragOffset.X);
            Canvas.SetTop(_dragIcon, pos.Y - _dragOffset.Y);
            ShowHighlight(DesktopLayoutHelper.SlotAt(pos.X, pos.Y));
        }
    }

    private void Icon_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragIcon is null || !ReferenceEquals(sender, _dragIcon))
        {
            return;
        }

        var key = _dragKey!;
        var wasDragging = _dragging;
        var pos = e.GetPosition(DesktopCanvas);
        _dragIcon.ReleaseMouseCapture();
        _dragIcon = null;
        _dragKey = null;
        _dragging = false;
        HideHighlight();

        if (!wasDragging)
        {
            return;
        }

        var slot = DesktopLayoutHelper.SlotAt(pos.X, pos.Y);
        var occupant = _model.Layout.FirstOrDefault(kv => kv.Value == slot && kv.Key != key).Key;
        var dragged = _model.FindItem(key);
        if (occupant is not null && dragged is { IsFolder: false } && _model.FindItem(occupant) is { IsFolder: true })
        {
            _model.MoveIntoFolder(dragged.Program!.Id, occupant); // soltou sobre uma pasta: entra nela
        }
        else if (occupant is not null && dragged is { IsFolder: true } && _model.FindItem(occupant) is { IsFolder: true })
        {
            _model.MoveFolder(key, occupant); // pasta sobre pasta: vira subpasta
        }
        else
        {
            _model.MoveTo(key, slot); // célula livre: move; ocupada: troca de lugar
        }

        Render();
    }

    private void ShowHighlight(DesktopSlot slot)
    {
        Canvas.SetLeft(_highlight, slot.Col * Cell);
        Canvas.SetTop(_highlight, slot.Row * Cell);
        _highlight.Visibility = Visibility.Visible;
    }

    private void HideHighlight() => _highlight.Visibility = Visibility.Collapsed;

    // ==== arrastar da lista / da pasta para a área de trabalho ======================================================

    private void ProgramList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var container = ItemsControl.ContainerFromElement(ProgramList, (DependencyObject)e.OriginalSource) as ListBoxItem;
        _pendingDragId = (container?.DataContext as ListRow)?.Id;
        _pendingDragFolderKey = null;
        _pendingDragFromFolder = false;
        _pendingDragStart = e.GetPosition(this);
    }

    private void ProgramList_PreviewMouseMove(object sender, MouseEventArgs e) => TryStartExternalDrag(e, ProgramList);

    private void TryStartExternalDrag(MouseEventArgs e, DependencyObject source)
    {
        if ((_pendingDragId is null && _pendingDragFolderKey is null) || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _pendingDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(pos.Y - _pendingDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var data = _pendingDragFolderKey is not null
            ? new DataObject(FolderFormat, _pendingDragFolderKey)
            : new DataObject(ProgramFormat, _pendingDragId!);
        if (_pendingDragFolderKey is null && _pendingDragFromFolder)
        {
            data.SetData(FromFolderFormat, "1");
        }

        _pendingDragId = null;
        _pendingDragFolderKey = null;
        DragDrop.DoDragDrop(source, data, DragDropEffects.Copy | DragDropEffects.Move);
    }

    private void Desktop_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(ProgramFormat) || e.Data.GetDataPresent(FolderFormat) || e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            var pos = e.GetPosition(DesktopCanvas);
            ShowHighlight(DesktopLayoutHelper.SlotAt(pos.X, pos.Y));
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void Desktop_DragLeave(object sender, DragEventArgs e) => HideHighlight();

    private void Desktop_Drop(object sender, DragEventArgs e)
    {
        var pos = e.GetPosition(DesktopCanvas);
        var slot = DesktopLayoutHelper.SlotAt(pos.X, pos.Y);
        HideHighlight();

        if (e.Data.GetData(ProgramFormat) is string id)
        {
            DropProgram(id, slot, e.Data.GetDataPresent(FromFolderFormat));
            Render();
        }
        else if (e.Data.GetData(FolderFormat) is string folderKey)
        {
            DropFolder(folderKey, slot);
            Render();
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            // adia: não bloquear o Explorer enquanto os diálogos estão abertos
            Dispatcher.BeginInvoke(() => AddDropped(paths, slot));
        }

        e.Handled = true;
    }

    /// <summary>Pasta arrastada da janela de pasta: sobre outra pasta aninha nela; em lugar livre vai para a area de trabalho.</summary>
    private void DropFolder(string folderKey, DesktopSlot slot)
    {
        var occupant = _model.Layout.FirstOrDefault(kv => kv.Value == slot).Key;
        if (occupant is not null && _model.FindItem(occupant) is { IsFolder: true })
        {
            _model.MoveFolder(folderKey, occupant);
            return;
        }

        if (_model.MoveFolder(folderKey, null) && _model.Layout.ContainsKey(folderKey))
        {
            _model.MoveTo(folderKey, slot);
        }
    }

    private void DropProgram(string id, DesktopSlot slot, bool fromFolder)
    {
        var program = _model.Find(id);
        if (program is null)
        {
            return;
        }

        var occupant = _model.Layout.FirstOrDefault(kv => kv.Value == slot).Key;
        if (occupant is not null && _model.FindItem(occupant) is { IsFolder: true } folder)
        {
            if (!(fromFolder && string.Equals(program.DesktopFolder, folder.Label, StringComparison.CurrentCultureIgnoreCase)))
            {
                _model.MoveIntoFolder(id, occupant); // solto sobre uma pasta: entra nela
            }

            return;
        }

        if (fromFolder)
        {
            _model.TakeOutOfFolder(id, slot);
        }
        else if (program.ShowOnDesktop)
        {
            _model.MoveTo(DesktopLayoutHelper.ProgramKey(program), slot);
        }
        else
        {
            _model.ShowOnDesktopAt(id, slot);
        }
    }

    // ==== adicionar =============================================================================================

    private void AddDropped(string[] paths, DesktopSlot slot)
    {
        DesktopSlot? at = slot;
        foreach (var path in paths)
        {
            IReadOnlyList<ProgramEntry> results = [];
            if (Directory.Exists(path))
            {
                var dialog = new FolderImportWindow(_model.Ids, path, _architecture, _wow64) { Owner = this };
                if (dialog.ShowDialog() == true)
                {
                    results = dialog.Results;
                }
            }
            else if (ProgramIntake.IsProgramFile(path))
            {
                var dialog = new ProgramWindow(null, _model.Categories, _model.Ids, path, _architecture, _wow64) { Owner = this };
                if (dialog.ShowDialog() == true && dialog.Result is not null)
                {
                    results = [dialog.Result];
                }
            }

            if (results.Count > 0)
            {
                _model.Add(results, at);
                at = null; // só o primeiro cai na célula do mouse; os outros vão para as livres
                Render();
            }
        }
    }

    private void AddProgram_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ProgramWindow(null, _model.Categories, _model.Ids, architecture: _architecture, wow64: _wow64) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is not null)
        {
            _model.Add([dialog.Result]);
            SelectAfterAdd(dialog.Result);
        }
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new FolderImportWindow(_model.Ids, architecture: _architecture, wow64: _wow64) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Results.Count > 0)
        {
            _model.Add(dialog.Results);
            SelectAfterAdd(dialog.Results[0]);
        }
    }

    private void SelectAfterAdd(ProgramEntry program)
    {
        _selectedId = program.Id;
        _selectedKey = program.ShowOnDesktop ? DesktopLayoutHelper.ProgramKey(program) : null;
        Render();
    }

    // ==== editar / remover =======================================================================================

    private void ActivateItem(string key)
    {
        if (_model.FindItem(key) is not { } item)
        {
            return;
        }

        if (item.IsFolder)
        {
            OpenFolder(key);
        }
        else
        {
            EditProgram(item.Program!.Id);
        }
    }

    private void EditProgram(string id)
    {
        if (_model.Find(id) is not { } program)
        {
            return;
        }

        var dialog = new ProgramWindow(program, _model.Categories, _model.Ids, architecture: _architecture, wow64: _wow64) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is not null)
        {
            _model.Replace(dialog.Result);
            _selectedId = dialog.Result.Id;
            Render();
        }
    }

    private void RenameFolder(string key)
    {
        var path = _model.FindFolderPath(key);
        if (path is null)
        {
            return;
        }

        var name = InputWindow.Ask(this, "Renomear pasta", "Novo nome da pasta:", FolderPath.Leaf(path));
        if (name is null || !_model.RenameFolder(key, name))
        {
            if (name is not null)
            {
                MessageBox.Show(this, "Nome invalido (use ate 40 caracteres, sem /).", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            return;
        }

        var newPath = FolderPath.Combine(FolderPath.Parent(path), name.Trim());
        var newKey = FolderPath.Key(newPath);
        if (_openFolderPath is not null && FolderPath.IsSameOrInside(_openFolderPath, path))
        {
            _openFolderPath = FolderPath.Replace(_openFolderPath, path, newPath);
        }

        if (_selectedKey == key)
        {
            _selectedKey = newKey;
        }

        if (_selectedSubKey == key)
        {
            _selectedSubKey = newKey;
        }

        Render();
    }

    private void EditSelected()
    {
        if (_selectedId is not null)
        {
            EditProgram(_selectedId);
        }
        else if (_selectedSubKey is not null)
        {
            RenameFolder(_selectedSubKey);
        }
        else if (_selectedKey is not null && _model.FindItem(_selectedKey) is { IsFolder: true })
        {
            RenameFolder(_selectedKey);
        }
    }

    private void RemoveSelected()
    {
        if (_selectedId is not null)
        {
            _model.Remove(_selectedId);
            _selectedId = null;
            _selectedKey = null;
            Render();
        }
        else if (_selectedSubKey is not null)
        {
            RemoveFolderByKey(_selectedSubKey);
        }
        else if (_selectedKey is not null && _model.FindItem(_selectedKey) is { IsFolder: true })
        {
            RemoveFolderByKey(_selectedKey);
        }
    }

    private void RemoveFolderByKey(string key)
    {
        var path = _model.FindFolderPath(key);
        if (path is null)
        {
            return;
        }

        var count = _model.ProgramsUnder(path).Count;
        var answer = MessageBox.Show(this,
            $"Remover a pasta \"{FolderPath.Leaf(path)}\"?\n\nSim = remove a pasta E os {count} programa(s) dentro dela (inclusive nas subpastas)\nNao = so desfaz a pasta (o conteudo sobe um nivel)",
            "Remover pasta", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
        {
            _model.RemoveFolder(key);
        }
        else if (answer == MessageBoxResult.No)
        {
            _model.DissolveFolder(key);
        }
        else
        {
            return;
        }

        _selectedKey = null;
        _selectedSubKey = null;
        _selectedId = null;
        Render();
    }

    /// <summary>Sobe uma pasta um nivel: de dentro de outra pasta para o nivel acima (ou para a area de trabalho).</summary>
    private void MoveFolderUp(string key)
    {
        var path = _model.FindFolderPath(key);
        if (path is null || FolderPath.Depth(path) < 2)
        {
            return;
        }

        var grand = FolderPath.Parent(FolderPath.Parent(path));
        if (_model.MoveFolder(key, grand.Length == 0 ? null : FolderPath.Key(grand)))
        {
            Render();
        }
    }

    private void Edit_Click(object sender, RoutedEventArgs e) => EditSelected();

    private void Remove_Click(object sender, RoutedEventArgs e) => RemoveSelected();

    private void Arrange_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Por nome (coluna por coluna)", (_, _) => ArrangeIcons(ArrangeMode.NameByColumns)));
        menu.Items.Add(Item("Por nome (linha por linha)", (_, _) => ArrangeIcons(ArrangeMode.NameByRows)));
        menu.Items.Add(Item("Por categoria (uma coluna por categoria)", (_, _) => ArrangeIcons(ArrangeMode.CategoryByColumns)));
        menu.PlacementTarget = (UIElement)sender;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    private void ArrangeIcons(ArrangeMode mode)
    {
        _model.Arrange(mode);
        Render();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Delete:
                RemoveSelected();
                e.Handled = true;
                break;
            case Key.Enter:
                EditSelected();
                e.Handled = true;
                break;
            case Key.F2:
                if (_selectedKey is not null)
                {
                    RenameFolder(_selectedKey);
                }

                e.Handled = true;
                break;
        }
    }

    // ==== menus de contexto ======================================================================================

    private static MenuItem Item(string header, RoutedEventHandler click, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.Click += click;
        return item;
    }

    private ContextMenu BuildItemMenu(DesktopItem item)
    {
        var menu = new ContextMenu();
        if (item.IsFolder)
        {
            menu.Items.Add(Item("Abrir", (_, _) => OpenFolder(item.Key)));
            menu.Items.Add(Item("Renomear…", (_, _) => RenameFolder(item.Key)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Desfazer a pasta (programas ficam soltos)", (_, _) =>
            {
                _model.DissolveFolder(item.Key);
                Render();
            }));
            menu.Items.Add(Item("Remover a pasta e os programas…", (_, _) => RemoveFolderByKey(item.Key)));
            return menu;
        }

        var program = item.Program!;
        menu.Items.Add(Item("Editar…", (_, _) => EditProgram(program.Id)));
        menu.Items.Add(Item("Colocar em uma pasta nova…", (_, _) => PutInNewFolder(program.Id)));
        if (!string.IsNullOrEmpty(program.DesktopFolder))
        {
            menu.Items.Add(Item("Tirar da pasta", (_, _) =>
            {
                _model.TakeOutOfFolder(program.Id);
                Render();
            }));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Remover do WinPE", (_, _) =>
        {
            _model.Remove(program.Id);
            Render();
        }));
        return menu;
    }

    private ContextMenu BuildMemberMenu(ProgramEntry member)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Editar…", (_, _) => EditProgram(member.Id)));
        menu.Items.Add(Item("Colocar em uma subpasta nova…", (_, _) => PutInSubfolder(member.Id)));
        menu.Items.Add(Item("Tirar da pasta (sobe um nivel)", (_, _) =>
        {
            _model.MoveUpOneLevel(member.Id);
            Render();
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Remover do WinPE", (_, _) =>
        {
            _model.Remove(member.Id);
            Render();
        }));
        return menu;
    }

    private ContextMenu BuildSubfolderMenu(string key)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Abrir", (_, _) => OpenFolder(key)));
        menu.Items.Add(Item("Renomear…", (_, _) => RenameFolder(key)));
        menu.Items.Add(Item("Subir um nivel", (_, _) => MoveFolderUp(key)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Desfazer a pasta (o conteudo sobe um nivel)", (_, _) =>
        {
            _model.DissolveFolder(key);
            Render();
        }));
        menu.Items.Add(Item("Remover a pasta e os programas…", (_, _) => RemoveFolderByKey(key)));
        return menu;
    }

    private void PutInSubfolder(string programId)
    {
        if (_model.Find(programId) is not { } program)
        {
            return;
        }

        var name = InputWindow.Ask(this, "Nova subpasta", "Nome da nova subpasta (dentro da pasta atual):");
        if (name is null)
        {
            return;
        }

        var path = FolderPath.Normalize(FolderPath.Combine(program.DesktopFolder, name));
        if (name.Contains(FolderPath.Separator) || path is null || path.Length == 0)
        {
            MessageBox.Show(this, $"Nome invalido ou profundidade acima de {FolderPath.MaxDepth} niveis.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _model.MoveToFolderPath(programId, path);
        Render();
    }

    private void PutInNewFolder(string programId)
    {
        var name = InputWindow.Ask(this, "Nova pasta", "Nome da nova pasta na área de trabalho:");
        if (name is null || _model.Find(programId) is not { } program)
        {
            return;
        }

        var trimmed = name.Trim();
        if (trimmed.Length > 40 || trimmed.Any(char.IsControl))
        {
            MessageBox.Show(this, "O nome da pasta deve ter até 40 caracteres.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _model.Replace(program with { DesktopFolder = trimmed, ShowOnDesktop = false });
        _selectedKey = DesktopLayoutHelper.FolderKey(trimmed);
        _selectedId = null;
        Render();
    }


    // ==== papel de parede ========================================================================================

    private void ApplyWallpaper()
    {
        var image = WallpaperRenderer.Render(_model.Wallpaper, (int)DesktopCanvas.Width, (int)DesktopCanvas.Height);
        DesktopCanvas.Background = new ImageBrush(image);
    }

    private void Wallpaper_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WallpaperWindow(_model.Wallpaper) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is not null && _model.SetWallpaper(dialog.Result))
        {
            ApplyWallpaper();
            Render();
        }
    }

    // ==== ordem do menu Iniciar ===================================================================================

    private const string MenuFormat = "wpb-menu";
    private string? _menuSelectedKey;
    private string? _menuDragKey;
    private Point _menuDragStart;

    private void RefreshMenuTree()
    {
        MenuTree.Items.Clear();
        foreach (var group in _model.StartMenu)
        {
            var category = new TreeViewItem
            {
                Header = new TextBlock { Text = group.Category, FontWeight = FontWeights.SemiBold },
                Tag = group.Key,
                IsExpanded = true,
            };
            foreach (var program in group.Programs)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new Image { Source = IconFor(program), Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) });
                row.Children.Add(new TextBlock { Text = Incompatible(program) ? program.Name + "  ⚠" : program.Name, ToolTip = ProgramTooltip(program) });
                category.Items.Add(new TreeViewItem { Header = row, Tag = DesktopLayoutHelper.ProgramKey(program) });
            }

            MenuTree.Items.Add(category);
        }

        SelectMenuKey(_menuSelectedKey);
    }

    private void SelectMenuKey(string? key)
    {
        if (key is null)
        {
            return;
        }

        foreach (var category in MenuTree.Items.OfType<TreeViewItem>())
        {
            if ((string)category.Tag == key)
            {
                category.IsSelected = true;
                return;
            }

            foreach (var child in category.Items.OfType<TreeViewItem>().Where(c => (string)c.Tag == key))
            {
                child.IsSelected = true;
                return;
            }
        }
    }

    private void MenuTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        _menuSelectedKey = (e.NewValue as TreeViewItem)?.Tag as string ?? _menuSelectedKey;

    private void MenuUp_Click(object sender, RoutedEventArgs e) => MoveMenuSelected(-1);

    private void MenuDown_Click(object sender, RoutedEventArgs e) => MoveMenuSelected(+1);

    private void MoveMenuSelected(int delta)
    {
        if (_menuSelectedKey is not null && _model.MoveMenuEntry(_menuSelectedKey, delta))
        {
            Render();
        }
    }

    private static T? Ancestor<T>(DependencyObject? start) where T : DependencyObject
    {
        while (start is not null and not T)
        {
            start = start is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(start)
                : LogicalTreeHelper.GetParent(start);
        }

        return start as T;
    }

    private void MenuTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _menuDragKey = Ancestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.Tag as string;
        _menuDragStart = e.GetPosition(MenuTree);
    }

    private void MenuTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_menuDragKey is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var pos = e.GetPosition(MenuTree);
        if (Math.Abs(pos.X - _menuDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(pos.Y - _menuDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var key = _menuDragKey;
        _menuDragKey = null;
        DragDrop.DoDragDrop(MenuTree, new DataObject(MenuFormat, key), DragDropEffects.Move);
    }

    private void MenuTree_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(MenuFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void MenuTree_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(MenuFormat) is string source
            && Ancestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.Tag is string target
            && _model.DropMenuEntry(source, target))
        {
            _menuSelectedKey = source;
            Render();
        }

        e.Handled = true;
    }

    // ==== menu Iniciar (preview) =================================================================================

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = StartButton, Placement = PlacementMode.Top };
        var groups = _model.StartMenu;
        if (groups.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "(nenhum programa no menu)", IsEnabled = false });
        }
        else if (groups.Count == 1)
        {
            foreach (var program in groups[0].Programs)
            {
                menu.Items.Add(ProgramMenuItem(program));
            }
        }
        else
        {
            foreach (var group in groups)
            {
                var folder = new MenuItem { Header = group.Category };
                foreach (var program in group.Programs)
                {
                    folder.Items.Add(ProgramMenuItem(program));
                }

                menu.Items.Add(folder);
            }
        }

        var system32 = Environment.SystemDirectory;
        menu.Items.Add(new Separator());
        menu.Items.Add(SystemMenuItem("Prompt de comando", Path.Combine(system32, "cmd.exe")));
        menu.Items.Add(SystemMenuItem("PowerShell", Path.Combine(system32, "WindowsPowerShell", "v1.0", "powershell.exe")));
        menu.Items.Add(new Separator());
        menu.Items.Add(SystemMenuItem("Reiniciar", null));
        menu.Items.Add(SystemMenuItem("Desligar", null));
        menu.IsOpen = true;
    }

    private MenuItem ProgramMenuItem(ProgramEntry program)
    {
        var item = new MenuItem
        {
            Header = program.Name,
            Icon = new Image { Source = IconFor(program), Width = 16, Height = 16 },
            ToolTip = "Clique para editar (nada é executado no preview)",
        };
        item.Click += (_, _) => EditProgram(program.Id);
        return item;
    }

    private MenuItem SystemMenuItem(string header, string? iconFile)
    {
        var item = new MenuItem { Header = header, ToolTip = "Item fixo do WinPE (no preview não faz nada)" };
        if (iconFile is not null)
        {
            item.Icon = new Image { Source = ShellIcon.Get(iconFile), Width = 16, Height = 16 };
        }

        item.Click += (_, _) => MessageBox.Show(this, "Item fixo do menu Iniciar do WinPE. No preview nada é executado.", Title,
            MessageBoxButton.OK, MessageBoxImage.Information);
        return item;
    }

    // ==== gravar / descartar =====================================================================================

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Saved = true;
        _finishing = true;
        Close();
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (_model.Dirty && MessageBox.Show(this, "Descartar todas as alterações feitas nesta tela?", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        Saved = false;
        _finishing = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_finishing || !_model.Dirty)
        {
            return;
        }

        var answer = MessageBox.Show(this,
            "Há alterações não gravadas.\n\nSim = gravar\nNão = descartar\nCancelar = continuar editando",
            Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel)
        {
            e.Cancel = true;
            return;
        }

        Saved = answer == MessageBoxResult.Yes;
        _finishing = true;
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

public enum Tool { Select, Hand, EditText, Organize }

public sealed partial class MainWindow : Window
{
    private const double PointsToDip = 96.0 / 72.0;
    private static readonly double[] ZoomSteps = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, MostZoom];
    /// <summary>Los de la lista: con todos, «Ajustar ancho» quedaría muy abajo.</summary>
    private static readonly double[] ZoomChoices = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4, 8, 16, MostZoom];
    private const double MostZoom = 64;

    private DocumentSession? _session;
    private TextEditService? _editor;
    private readonly Task<TextEditService> _editorReady;
    private Tool _tool = Tool.Select;
    private double _zoom = 1;
    private bool _fitWidth = true;
    private readonly List<PageView> _pages = [];

    // Controles
    private readonly ScrollViewer _scroll;
    private readonly PagesPanel _pagesPanel;
    private readonly StackPanel _thumbs;
    private readonly ScrollViewer _thumbScroll;
    private readonly Label _status;
    private readonly Label _pageLabel;
    private readonly ComboBox _zoomBox;
    private readonly ContentControl _rightPanel;
    private readonly Border _leftPanel;
    private readonly Control _welcome;
    private readonly OrganizeView _organizer = new() { IsVisible = false };
    private readonly Dictionary<Tool, ToggleButton> _toolButtons = [];
    private Button _undoButton = null!, _redoButton = null!, _saveButton = null!;

    // Edición en curso
    private TextBox? _editorBox;
    private PageView? _editorPage;
    private EditableBlock? _editorBlock;
    private BlockStyle? _editorStyle;
    private bool _forceReflow;
    private bool _applying;
    private string? _lastError;

    // Mano
    private Point? _panStart;
    private Vector _panOffset;

    public MainWindow()
    {
        Title = Brand.Name;
        Width = 1280;
        Height = 820;
        MinWidth = 640;
        MinHeight = 400;
        Background = Paleta.Chrome;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetupPlacement(fixedSize: Environment.GetEnvironmentVariable("CALIOPDF_PRUEBA") is { Length: > 0 }
            && Environment.GetEnvironmentVariable("CALIOPDF_PRUEBA_VENTANA") != "1");
        try { Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://" + Brand.Id + "/Assets/app.ico"))); }
        catch (Exception) { }

        // Las fuentes del sistema se indexan en segundo plano nada más arrancar.
        _editorReady = Task.Run(() => new TextEditService(new FontResolver(
            SystemFontIndex.Build([.. SystemFontIndex.DefaultFolders(), Preferences.FontsFolder], Path.Combine(CrashLog.Folder, "fuentes.json")))));

        _pagesPanel = new PagesPanel { Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Stretch };
        _scroll = new ScrollViewer
        {
            // Lo que se escribe sobre la página va en claro también con la ventana oscura: el papel es blanco, y el cursor tiene que verse.
            Content = new ThemeVariantScope { RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light, Child = _pagesPanel },
            Background = Paleta.Workspace,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _scroll.ScrollChanged += (_, _) => { ScheduleVisibleWork(); ShowSeen(); UpdatePageLabel(); PlaceTextBar(); NoteView(); Follow(fromMain: true); };
        _scroll.SizeChanged += (_, _) => { if (_fitWidth) ApplyZoom(FitZoom(), keepFit: true); ScheduleVisibleWork(); };
        // Al pasar la ventana a otro monitor cambian los píxeles por DIP.
        ScalingChanged += (_, _) => { foreach (PageView page in _pages) page.SetScale(_zoom * PointsToDip, RenderScaling); if (_second is { } other) other.Density = RenderScaling; ShowPicked(); ScheduleVisibleWork(); };
        _scroll.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        // Pellizcar en el panel táctil del Mac: cada aviso trae cuánto ha crecido desde el anterior.
        _scroll.AddHandler(PointerTouchPadGestureMagnifyEvent, (_, e) => { if (_session is null) return; e.Handled = true; ApplyZoom(_zoom * (1 + Math.Clamp(e.Delta.X, -0.5, 0.5))); });
        _ = new WheelPan(_scroll, moving => { foreach (PageView page in _pages) SetCursor(page, moving || _spaceHand || _tool == Tool.Hand ? StandardCursorType.Hand : _tool == Tool.EditText ? StandardCursorType.Ibeam : StandardCursorType.Arrow); });
        _scroll.AddHandler(PointerPressedEvent, OnWorkspacePressed, RoutingStrategies.Tunnel);
        _scroll.AddHandler(PointerMovedEvent, OnWorkspaceMoved, RoutingStrategies.Tunnel);
        _scroll.AddHandler(PointerReleasedEvent, (_, _) => _panStart = null, RoutingStrategies.Tunnel);

        _welcome = BuildWelcome();
        SetupOrganizer();
        var center = new Panel { Children = { _scroll, _organizer, _welcome, BuildSearchBar(), BuildTextBar(), BuildLoupe(), _fullScreenHint } };
        _scroll.Focusable = true;
        _halves.Children.Add(center);

        _thumbs = new StackPanel { Spacing = 2, Margin = new Thickness(6) };
        _thumbScroll = new ScrollViewer { Content = _thumbs, Background = Paleta.ChromeAlt };
        _thumbScroll.ScrollChanged += (_, _) => ScheduleThumbs();
        _leftPanel = new Border
        {
            Width = 168,
            Background = Paleta.ChromeAlt,
            BorderBrush = Paleta.Divider,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = BuildSide(),
            IsVisible = false
        };

        _rightPanel = new ContentControl { Padding = new Thickness(16, 14) };
        Control right = BuildRight();

        _status = new Label { Foreground = Paleta.TextMuted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _pageLabel = new Label { Foreground = Paleta.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
        var statusBar = new Border
        {
            Height = 26,
            Background = Paleta.ChromeAlt,
            BorderBrush = Paleta.Divider,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 0),
            Child = new DockPanel
            {
                Children =
                {
                    Docked(_pageLabel, Dock.Right), _status
                }
            }
        };

        _zoomBox = new ComboBox { Width = Texts.Language == "es" ? 138 : 146, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        foreach (double z in ZoomChoices) _zoomBox.Items.Add(Texts.Percent(z));
        _zoomBox.Items.Add(T("Ajustar ancho"));
        _zoomBox.Items.Add(T("Ajustar página"));
        _zoomBox.SelectionChanged += (_, _) =>
        {
            if (_zoomBox.SelectedIndex < 0 || _syncingZoomBox) return;
            if (_zoomBox.SelectedIndex >= ZoomChoices.Length) FitTo(wholePage: _zoomBox.SelectedIndex > ZoomChoices.Length);
            else ApplyZoom(ZoomChoices[_zoomBox.SelectedIndex]);
        };

        var root = new DockPanel();
        Control menu = BuildMenu(), toolbar = BuildToolbar(), tabs = BuildTabBar();
        _chrome = [menu, toolbar, statusBar];
        _toolsView.Dismissed += HideTools;
        root.Children.Add(Docked(menu, Dock.Top));
        root.Children.Add(Docked(toolbar, Dock.Top));
        root.Children.Add(Docked(tabs, Dock.Top));
        root.Children.Add(Docked(statusBar, Dock.Bottom));
        root.Children.Add(Docked(_updateBar, Dock.Bottom));
        // «Todas las herramientas» tapa también los paneles de los lados.
        root.Children.Add(new Panel { Children = { new DockPanel { Children = { Docked(_leftPanel, Dock.Left), Docked(right, Dock.Right), _halves } }, _toolsView } });
        Content = root;

        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => { if (e.Key is Key.LeftShift or Key.RightShift) { _shiftHeld = false; EndPlacingMany(); } FrameKey(e.MainKey(), false); if (e.Key == Key.Space) ReleaseSpace(); }, RoutingStrategies.Tunnel);
        SetupShell();
        SetupMacMenu(menu);
        Closing += OnClosing;
        // Al irse a otra ventana, soltar la tecla ya no llega aquí.
        // Se mira al activarse y no aquí: en el constructor aún no se sabe si es una prueba.
        Activated += (_, _) => { if (!_testing) _ = LookOutsideAsync(); };
        Deactivated += (_, _) => { ReleaseSpace(); EndPlacingMany(); };
        WatchUpdates();
        OfferDefault();
        WatchCrash();
        PageView.Outlines = _prefs.ShowOutlines;
        SetTool(Tool.Select);
        UpdateChrome();
        SetStatus(T("Abre un PDF para empezar (Ctrl+O)."));
    }

    private static T Docked<T>(T control, Dock dock) where T : Control
    {
        DockPanel.SetDock(control, dock);
        return control;
    }

    // ───────────────────────── Construcción de la interfaz ─────────────────────────

    private static MenuItem MenuGroup(string header, params Control[] items)
    {
        var group = new MenuItem { Header = header };
        foreach (Control item in items) group.Items.Add(item);
        return group;
    }

    private static MenuItem Item(string header, string gesture, Action action)
    {
        var item = new MenuItem { Header = header };
        gesture = Keyboard.Native(gesture);
        if (gesture.Length > 0 && (Keyboard.Mac || gesture != "Ctrl++" && gesture != "Ctrl+-"))
        {
            item.InputGesture = Keyboard.Gesture(gesture);
            // Avalonia lo escribe en inglés («Shift», «Delete»).
            string shown = Keyboard.Local(gesture).Replace("Left", "←").Replace("Right", "→");
            shown = Keyboard.Say(shown);
            item.TemplateApplied += (_, e) => { if (e.NameScope.Find<Label>("PART_InputGestureText") is { } keys) keys.Text = shown; };
        }
        item.Click += (_, _) => action();
        return item;
    }

    private static Border Sep() => new() { Width = 1, Margin = new Thickness(6, 6), Background = Paleta.Divider };

    private static Button ToolButton(string icon, string tip, Action action)
    {
        var button = new Button
        {
            Content = Icons.Make(icon),
            Background = Brushes.Transparent,
            Padding = new Thickness(8, 6),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    private ToggleButton ToolToggle(Tool tool, string icon, string tip, string? label = null)
    {
        Label? caption = label is null ? null : new Label { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        // «Editar» lleva siempre su nombre, también en una ventana estrecha: es la puerta a lo principal.
        if (caption is not null && tool != Tool.EditText) _toolLabels.Add(caption);
        object content = caption is null
            ? Icons.Make(icon)
            : new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { Icons.Make(icon), caption }
            };
        var toggle = new ToggleButton
        {
            Content = content,
            Padding = new Thickness(8, 6),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(toggle, tip);
        // Pulsar «Editar» u «Organizar» otra vez vuelve a la lectura.
        toggle.Click += (_, _) => SetTool(tool is Tool.EditText or Tool.Organize && _tool == tool ? Tool.Select : tool);
        _toolButtons[tool] = toggle;
        return toggle;
    }

    // ───────────────────────── Documento ─────────────────────────


    private async void OpenFileDialog(IStorageFolder? from = null)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Abrir"),
            AllowMultiple = true,
            SuggestedStartLocation = from,
            FileTypeFilter = [new FilePickerFileType(T("Documentos PDF")) { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] },
                new FilePickerFileType(T("Todo lo que se puede pasar a PDF")) { Patterns = ["*.pdf", .. Importer.Extensions.Select(e => "*" + e)] }]
        });
        foreach (var file in files)
        {
            if (file.TryGetLocalPath() is { } path) await OpenFileAsync(path);
            else SetStatus(T("No se puede abrir un fichero que no está en el disco."), Paleta.Bad);
        }
    }

    public void LoadFile(string path) => LoadFile(path, null);

    private void LoadFile(string path, string? password)
    {
        if (Importer.Knows(path)) { _ = ImportAsync(path); return; }
        DocTab? same = _testing ? null : _tabs.FirstOrDefault(t => SafeFile.Same(t.Session.FilePath, path));
        if (same is not null && password is null) { _ = SwitchTabAsync(same); return; }
        CloseEditor();
        CloseOverlayText();
        DocumentSession session;
        try { session = DocumentSession.Open(path, password); }
        catch (UnauthorizedAccessException e) when (Reason.IsOurs(e))
        {
            SetStatus(password is null ? T("Este PDF pide una contraseña para abrirse.") : T("Esa contraseña no es la de este PDF."), Paleta.Bad);
            if (!Silent) _ = AskPasswordAsync(path, password is not null);
            return;
        }
        catch (Exception e)
        {
            // Lo previsto (dañado, en uso, sin permiso) solo se dice; lo demás se apunta también.
            if (e is not (IOException or InvalidDataException or UnauthorizedAccessException)) CrashLog.Write(e);
            SetStatus(T($"No se pudo abrir: {Reason.Of(e)}"), Paleta.Bad);
            return;
        }
        // El mismo fichero, abierto ahora con su contraseña de permisos: ocupa el sitio del que había.
        if (same is not null) CloseTabNow(same);
        OpenTab(session);
        if (_tab is { } opened && opened.Session == session) _ = OpenAsSaidAsync(opened);
        _prefs.AddRecent(path);
        RefreshRecent();
        // Un documento se abre para leerlo: el texto se selecciona, y se edita al pulsar «Editar».
        if (_tool is Tool.EditText or Tool.Organize) SetTool(Tool.Select);
        SetStatus(T($"Abierto: {session.DisplayName} · {Plural(session.PageCount, T("página"), T("páginas"))}") + (session.IsSigned ? T(" · lleva firma digital: editarlo la invalida") : "")
            + (!session.CanModify ? session.CanFill ? T(" · protegido: su autor solo permite rellenarlo") : T(" · protegido: su autor no permite modificarlo") : session.Limited ? T(" · su autor le puso límites, y al guardarlo los conserva") : session.HasPassword ? T(" · tiene contraseña: al guardar eliges si la conserva") : ""));
    }

    private void SetSession(DocumentSession? session, DocTab? tab = null)
    {
        // Lo elegido es del documento que se deja: en el nuevo tocaría lo que hubiera en el mismo sitio.
        _groupTimer?.Stop();
        _nudgeTimer?.Stop();
        _nudge = default;
        ClearGroup();
        _viewsOf = null;
        _view = null;
        _viewsBack.Clear();
        _viewsNext.Clear();
        _session = session;
        _items = [];
        _fields = _everyField = [];
        _focusField = null;
        _filling = null;
        _preparing = false;
        _itemsVersion = -1;
        _picked = null;
        _unprotectAccepted = false;
        _textAnchor = _textFocus = _pendingAnchor = null;
        _drag = null;
        StopPlacing();
        StopZone();
        HideSearch();
        _toolsView.IsVisible = false;
        BuildPageViews(session);
        _navLoading = LoadNavAsync();
        if (session is not null)
        {
            session.Changed += OnSessionChanged;
            _leftPanel.IsVisible = tab is { Thumbs: true } && _tool != Tool.Organize;
            bool again = tab is { Visited: true }, placed = again || tab is { Placed: true };
            Vector offset = again ? tab!.Offset : default;
            _fitWidth = !placed || tab!.FitWidth;
            _fitPage = _beforeFullScreen is not null || placed && tab!.FitPage;
            double zoom = tab?.Zoom ?? 1;
            double? start = tab?.StartAt;
            if (tab is not null) (tab.Visited, tab.StartAt) = (true, null);
            Dispatcher.UIThread.Post(() =>
            {
                if (_session != session) return;
                ApplyZoom(_fitWidth ? FitZoom() : zoom, keepFit: _fitWidth);
                Dispatcher.UIThread.Post(() => { if (start is { } at) { GoToPage((int)at); if (at % 1 > 0.02) MainPosition = at; } else _scroll.Offset = offset; ScheduleVisibleWork(); }, DispatcherPriority.Loaded);
                ScheduleThumbs();
            }, DispatcherPriority.Loaded);
        }
        _welcome.IsVisible = session is null;
        if (session is null) _leftPanel.IsVisible = false;
        if (_tool == Tool.Organize) ResetOrganizer([0]);
        if (session is not null) _ = LoadOverlaysAsync();
        UpdateChrome();
        UpdatePanel();
    }

    /// <summary>Una vista y una miniatura por página. Se rehace al abrir y cuando cambia el número de páginas.</summary>
    private void BuildPageViews(DocumentSession? session)
    {
        _pagesPanel.Children.Clear();
        _pages.Clear();
        _thumbs.Children.Clear();
        _selectedThumb = -1;
        if (session is null) return;
        session.MeasurePages();
        for (int i = 0; i < session.PageCount; i++)
        {
            PageGeometry geometry = session.Render.GetGeometry(i);
            var page = new PageView(i, geometry, _zoom * PointsToDip, RenderScaling) { HorizontalAlignment = HorizontalAlignment.Center };
            if (ViewTurn != 0) page.SetGeometry(geometry, ViewTurn);
            page.PointerMoved += OnPagePointerMoved;
            page.PointerMoved += (_, e) => _ = MoveLoupeAsync(page, e);
            page.PointerExited += (_, _) => { if (_loupe is not null) _loupe.IsVisible = false; if (_drag is null) page.Heat(-1); };
            page.PointerExited += (_, _) => { if (_placing is not null && _drag is null && _vertices is null && page.Preview is not null) { page.Preview = null; page.Redraw(); } };
            page.PointerPressed += OnPagePointerPressed;
            page.PointerReleased += OnPagePointerReleased;
            page.PointerExited += (_, _) => { if (page.Hover is not null || page.HoverImage is not null) { page.Hover = null; page.HoverImage = null; page.Redraw(); } };
            page.ShowBlocks = _tool == Tool.EditText;
            page.Guides = () => SeenGuides(page);
            _pages.Add(page);
            _pagesPanel.Children.Add(page);
            var thumb = new ThumbItem(i);
            int target = i;
            thumb.PointerPressed += (_, e) => { if (e.GetCurrentPoint(thumb).Properties.IsRightButtonPressed || !GoToSpot(target, thumb.PlaceOf(e))) GoToPage(target); };
            thumb.PointerMoved += (_, e) => { if (e.GetCurrentPoint(thumb).Properties.IsLeftButtonPressed) GoToSpot(target, thumb.PlaceOf(e)); };
            thumb.ContextRequested += (_, e) => { OpenMenu(thumb, null, () => target); e.Handled = true; };
            _thumbs.Children.Add(thumb);
        }
    }

    private void OnSessionChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(OnSessionChanged); return; }
        if (_session is null) return;
        if (_zone is not null && !_zonePages.SequenceEqual(_session.PageIds))
        {
            StopZone();
            // Después de lo que diga quien las ha movido («Deshecho.»), que si no lo tapa.
            Dispatcher.UIThread.Post(() => SetStatus(T("Las páginas han cambiado: vuelve a marcar las zonas."), Paleta.Warn), DispatcherPriority.Background);
        }
        _session.MeasurePages();
        if (_session.PageCount != _pages.Count)
        {
            // Se añadieron o quitaron páginas: se rehacen las vistas con el mismo zoom.
            StopZone();
            BuildPageViews(_session);
            if (_fitWidth) ApplyZoom(FitZoom(), keepFit: true);
        }
        foreach (PageView page in _pages)
        {
            page.Blocks = null;
            page.Hover = null;
            page.Images = page.Paths = [];
            page.ImagesLoaded = false;
            page.HoverImage = null;
            PageGeometry geometry = _session.Render.GetGeometry(page.PageIndex);
            if (geometry.Turned(ViewTurn) != page.Geometry) page.SetGeometry(geometry, ViewTurn);
        }
        // Si lo que cambia es el propio grupo, él mismo se vuelve a buscar al acabar.
        if (_picked?.Image is not null || _groupPage is not null && _groupWork.IsCompleted) { _picked = null; ClearGroup(); ShowPicked(); UpdatePanel(); }
        ClearTextSelection();
        _ = LoadOverlaysAsync();
        _ = LoadNavAsync();
        if (_searchBar?.IsVisible == true) _ = SearchAsync(keep: true);
        if (_tool == Tool.Organize) RefreshOrganizer();
        UpdateChrome();
        ScheduleVisibleWork();
        ScheduleThumbs();
    }

    private async Task<bool> ConfirmDiscardAsync()
    {
        if (_session is not { Dirty: true } session) return true;
        string answer = await Dialogs.AskAsync(this, T("Cambios sin guardar"),
            T($"«{session.DisplayName}» tiene cambios sin guardar. ¿Quieres guardarlos?"), T("Guardar"), T("No guardar"), T("Cancelar"));
        if (session != _session) return false;
        if (answer == T("Guardar")) return await SaveAsync(false);
        return answer == T("No guardar");
    }

    private async Task CloseDocumentAsync()
    {
        if (_tab is not null) await CloseTabAsync(_tab);
    }

    private bool _closingConfirmed;

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        bool writing = Unapplied;
        if (_closingConfirmed || !writing && !_tabs.Any(t => t.Session.Dirty)) return;
        e.Cancel = true;
        if (_closingAsked) return;
        _closingAsked = true;
        try { await CloseAfterAskingAsync(writing); }
        finally { _closingAsked = false; }
    }

    private bool _closingAsked;

    private async Task CloseAfterAskingAsync(bool writing)
    {
        if (writing)
        {
            // Lo que se está escribiendo aún no es un cambio del documento: primero entra, y luego se pregunta si se guarda.
            await SettledAsync();
            if (!await StruckAsync()) { _installer = null; return; }
            if (!await CommitAllAsync() && !await YesAsync(T("Hay un texto sin aplicar"), T("Lo que estabas escribiendo no se ha podido poner en la página. Si cierras ahora, se pierde."), T("Cerrar sin ese texto"), T("Seguir escribiendo"))) { _installer = null; return; }
            CloseEditor();
            CloseOverlayText();
            await _editGate.WaitAsync();
            _editGate.Release();
        }
        // De uno en uno, enseñando cada documento con cambios.
        foreach (DocTab tab in _tabs.Where(t => t.Session.Dirty).ToList())
        {
            if (tab != _tab) ShowTab(tab);
            if (!await ConfirmDiscardAsync()) { _installer = null; return; }
        }
        _closingConfirmed = true;
        Close();
    }

    private async Task<bool> SaveAsync(bool saveAs)
    {
        // Guardar a mitad de una frase no cierra lo que se escribe.
        if (!await CommitOutAsync(stay: !saveAs) || !await ConfirmUnprotectAsync()) return false;
        // El que se guarda es el de ahora, aunque al cerrar el diálogo haya otro delante.
        if (_session is not { } session) return false;
        string? path = session.FilePath;
        // Con un guardado a medias, lo que ha cambiado en el disco es suyo: dos Ctrl+S seguidos no preguntan por «otra persona».
        await _editGate.WaitAsync();
        _editGate.Release();
        if (!saveAs && path is not null && await Task.Run(session.ChangedOutside))
        {
            string another = T("Guardar con otro nombre"), over = T("Guardar encima");
            string answer = await Dialogs.AskAsync(this, T("El fichero ha cambiado"), T($"Desde que abriste «{session.DisplayName}», otro programa u otra persona ha guardado ahí otra versión. Si guardas encima, la suya se pierde."), another, over, T("Cancelar"));
            if (answer != another && answer != over || _session != session) return false;
            saveAs = answer == another;
        }
        if (saveAs || path is null)
        {
            var file = await StorageProvider.SaveFilePickerAsync(SaveOptions());
            if (file is null) return false;
            path = file.TryGetLocalPath();
            if (path is null) return await NotSavedAsync(session, T("Ahí no se puede guardar directamente. Elige una carpeta de este equipo."));
        }
        bool saved = false;
        try
        {
            bool clean;
            await _editGate.WaitAsync();
            // Guardar fija la firma dibujada a la página: la lista se pone al día antes de dejar tocar nada, o por un instante aún parece que se puede mover.
            try { if (_testSaveThrows) { _testSaveThrows = false; throw new InvalidOperationException(); } clean = await Task.Run(() => session.Save(path)); saved = true; await LoadOverlaysAsync(); }
            finally { _editGate.Release(); }
            // Su copia de rescate sobra desde ya: si el equipo se apaga ahora, no puede decir que no se guardó.
            if (!session.Dirty && _rescued.Remove(session, out var spare)) DropRescue(spare.File);
            SetStatus(clean
                ? T($"Guardado en {Path.GetFileName(path)}.")
                : session.NotCleanBecause is { } why && why != DocumentSession.KeepsSignature ? T($"Guardado en {Path.GetFileName(path)}, pero lo que has borrado o cambiado sigue dentro del fichero: no se ha podido rehacer limpio ({why})")
                : T($"Guardado en {Path.GetFileName(path)}") + (session.IsSigned ? T(" · añadido al final para no romper la firma: lo de antes sigue dentro del fichero.") : "."), clean || session.NotCleanBecause is null ? Paleta.Good : session.NotCleanBecause == DocumentSession.KeepsSignature ? Paleta.Warn : Paleta.Bad);
            UpdateChrome();
            return true;
        }
        catch (Exception e)
        {
            // Lo que nadie esperaba también se dice: creer que se ha guardado es lo peor que puede pasar aquí.
            if (e is not (IOException or UnauthorizedAccessException)) CrashLog.Write(e);
            if (saved) { SayFailure(e); UpdateChrome(); return true; }
            return await NotSavedAsync(session, Reason.Of(e));
        }
    }

    /// <summary>No se ha guardado. Se dice con una ventana, que la barra de estado se pasa por alto, y se ofrece otro sitio.</summary>
    private async Task<bool> NotSavedAsync(DocumentSession session, string why)
    {
        SetStatus(T($"No se pudo guardar: {why}"), Paleta.Bad);
        string another = T("Guardar con otro nombre");
        string answer = await Dialogs.AskAsync(this, T("No se ha guardado"), T($"«{session.DisplayName}» no se ha podido guardar. Tus cambios siguen aquí, en la ventana.") + "\n\n" + why, another, T("Cancelar"));
        return answer == another && _session == session && await SaveAsync(saveAs: true);
    }

    private FilePickerSaveOptions SaveOptions() => new()
    {
        Title = T("Guardar PDF"),
        SuggestedFileName = _session?.DisplayName ?? T("documento.pdf"),
        DefaultExtension = "pdf",
        ShowOverwritePrompt = true,
        FileTypeChoices = [new FilePickerFileType(T("Documento PDF")) { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] }]
    };

    private void Undo()
    {
        if (_editorBox is not null) { CloseEditor(); return; }
        if (_textEditor is not null) { CloseOverlayText(); ShowPicked(); return; }
        if (_filling is { } f) { bool typed = (f.Box.Text ?? "") != ShownIn(f.Field); StopFilling(); if (typed) return; }
        // A medio dibujar por puntos, o contando, Deshacer quita el último: si no, se iría lo guardado y sus marcas seguirían a la vista.
        if (_vertices is not null) { RemoveLastVertex(); return; }
        CancelDrag();
        _ = StepHistoryAsync(s => s.Undo(), T("Deshecho."));
    }

    private void Redo()
    {
        CancelDrag();
        _ = StepHistoryAsync(s => s.Redo(), T("Rehecho."));
    }

    /// <summary>Deshacer espera al cambio que esté en marcha: si se adelantara, ese cambio volvería a poner lo deshecho.</summary>
    private async Task StepHistoryAsync(Func<DocumentSession, bool> step, string done)
    {
        if (_session is not { } session) return;
        if (_nudge != default || _groupPage is { } page && page.PicksShift != default) await FlushNudgesAsync();
        if (_editGate.CurrentCount == 0) await _editGate.WaitAsync();
        else _editGate.Wait();
        try { if (session == _session && step(session)) SetStatus(done); }
        finally { _editGate.Release(); }
    }

    private void UpdateChrome()
    {
        string name = _session?.DisplayName ?? "";
        Title = _session is null ? Brand.Name : $"{(_session.Dirty ? "• " : "")}{name} — {Brand.Name}";
        Enable(_undoButton, _session?.CanUndo == true || _editorBox is not null || _textEditor is not null);
        Enable(_redoButton, _session?.CanRedo == true);
        Enable(_saveButton, _session is not null);
        RefreshTabs();
        UpdatePageLabel();
        // «/ 18» ensancha la barra: al abrir un PDF o cambiar su número de páginas se vuelve a repartir.
        int pages = _session?.PageCount ?? 0;
        if (pages != _barPages) { _barPages = pages; AdaptBar(); }
    }

    private static void Enable(Button button, bool enabled)
    {
        button.IsEnabled = enabled;
        button.Opacity = enabled ? 1 : 0.35;
    }

    // ───────────────────────── Zoom y páginas ─────────────────────────

    private bool _syncingZoomBox;

    private double FitWidthZoom()
    {
        if (_pages.Count == 0) return 1;
        int columns = Math.Min(_pagesPanel.Columns, _pages.Count);
        double widest = _pages.Max(p => p.Geometry.Displayed.Width) * columns;
        double available = Math.Max(200, _scroll.Bounds.Width - 48 - 20 - 14 * (columns - 1));
        return Math.Clamp(available / (widest * PointsToDip), 0.1, 4);
    }

    /// <summary>El ajuste elegido, al ancho o a la página entera. Vale mientras <see cref="_fitWidth"/>.</summary>
    private bool _fitPage;

    private double FitZoom()
    {
        if (!_fitPage || _pages.Count == 0) return FitWidthZoom();
        double tallest = _pages[CurrentPage()].Geometry.Displayed.Height;
        return Math.Min(FitWidthZoom(), Math.Clamp((_scroll.Bounds.Height - 18) / (tallest * PointsToDip), 0.1, 4));
    }

    private void FitTo(bool wholePage)
    {
        int page = CurrentPage();
        _fitPage = wholePage;
        ApplyZoom(FitZoom(), keepFit: true);
        // Entera se ve solo si además queda encajada en la ventana.
        if (wholePage) Dispatcher.UIThread.Post(() => GoToPage(page), DispatcherPriority.Loaded);
    }

    private void StepZoom(int direction, Point? at = null)
    {
        // A medio arrastrar, las medidas del arrastre son del zoom de antes: al soltar caería en otro sitio y con otro tamaño.
        if (_drag is { Moved: true }) return;
        double next = direction > 0 ? ZoomSteps.FirstOrDefault(z => z > _zoom + 0.001, MostZoom) : ZoomSteps.LastOrDefault(z => z < _zoom - 0.001, 0.25);
        ApplyZoom(next, at: at);
    }

    /// <param name="at">El punto de la ventana que no se mueve, el del puntero. Sin él, se queda el centro.</param>
    private void ApplyZoom(double zoom, bool keepFit = false, Point? at = null)
    {
        (PageView Page, Point Inside, Point Seen)? under = null;
        if (at is { } seen)
            foreach (PageView page in _pages)
                if (_scroll.TranslatePoint(seen, page) is { } inside && new Rect(page.Bounds.Size).Contains(inside)) { under = (page, inside / page.Scale, seen); break; }
        _fitWidth = keepFit;
        zoom = Math.Clamp(zoom, 0.1, MostZoom);
        double anchor = _scroll.Extent.Height > 0 ? (_scroll.Offset.Y + _scroll.Viewport.Height / 2) / _scroll.Extent.Height : 0;
        double across = _scroll.Extent.Width > 0 ? (_scroll.Offset.X + _scroll.Viewport.Width / 2) / _scroll.Extent.Width : 0.5;
        bool changed = Math.Abs(zoom - _zoom) > 0.0005;
        if (changed && (_nudge != default || _groupTimer is { IsEnabled: true })) _ = FlushNudgesAsync();
        _zoom = zoom;
        Dictionary<PageView, double> before = _pages.ToDictionary(p => p, p => p.Scale);
        foreach (PageView page in _pages) page.SetScale(_zoom * PointsToDip, RenderScaling);
        if (changed) RescaleWriting(page => before.GetValueOrDefault(page, page.Scale));
        RescaleVertices();
        ShowPicked();
        _syncingZoomBox = true;
        int index = keepFit ? ZoomChoices.Length + (_fitPage ? 1 : 0) : Array.FindIndex(ZoomChoices, z => Math.Abs(z - zoom) < 0.001);
        _zoomBox.SelectedIndex = index;
        if (index < 0) _zoomBox.PlaceholderText = Texts.Percent(zoom);
        _syncingZoomBox = false;
        if (changed)
            Dispatcher.UIThread.Post(() =>
            {
                if (under is { } u && u.Page.TranslatePoint(u.Inside * u.Page.Scale, _scroll) is { } now) _scroll.Offset += now - u.Seen;
                else if (_scroll.Extent.Height > 0)
                    _scroll.Offset = new Vector(Math.Max(0, across * _scroll.Extent.Width - _scroll.Viewport.Width / 2), Math.Max(0, anchor * _scroll.Extent.Height - _scroll.Viewport.Height / 2));
                ScheduleVisibleWork();
            }, DispatcherPriority.Loaded);
        UpdatePageLabel();
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if ((e.Held() & KeyModifiers.Control) == 0 || _session is null) return;
        e.Handled = true;
        StepZoom(e.Delta.Y > 0 ? +1 : -1, e.GetPosition(_scroll));
    }

    private int CurrentPage()
    {
        if (_pages.Count == 0) return 0;
        double middle = _scroll.Offset.Y + _scroll.Viewport.Height / 3;
        for (int i = 0; i < _pages.Count; i++)
        {
            double bottom = _pages[i].Bounds.Bottom + _pagesPanel.Margin.Top;
            if (bottom >= middle) return i;
        }
        return _pages.Count - 1;
    }

    private void GoToPage(int index)
    {
        if (_pages.Count == 0) return;
        index = Math.Clamp(index, 0, _pages.Count - 1);
        _scroll.Offset = new Vector(_scroll.Offset.X, _pages[index].Bounds.Top + _pagesPanel.Margin.Top - 8);
    }

    private void UpdatePageLabel()
    {
        WatchForm();
        _pageLabel.Text = _session is null ? "" : Texts.Percent(_zoom);
        _pageCount.Text = _session is null ? "" : Labels is null ? $"/ {_session.PageCount}" : $"({CurrentPage() + 1} / {_session.PageCount})";
        _pageBox.IsEnabled = _session is not null;
        if (!_pageBox.IsKeyboardFocusWithin) _pageBox.Text = _session is null ? "" : LabelOf(CurrentPage());
        if (_session is not null)
        {
            int current = CurrentPage();
            if (current != _selectedThumb && current < _thumbs.Children.Count)
            {
                if (_selectedThumb >= 0 && _selectedThumb < _thumbs.Children.Count) ((ThumbItem)_thumbs.Children[_selectedThumb]).Selected = false;
                var thumb = (ThumbItem)_thumbs.Children[current];
                thumb.Selected = true;
                _selectedThumb = current;
                thumb.BringIntoView();
            }
        }
    }

    private int _selectedThumb = -1;

    // ───────────────────────── Pintar páginas y miniaturas ─────────────────────────

    private bool _workScheduled;
    private bool _renderLoopRunning;

    private void ScheduleVisibleWork()
    {
        if (_workScheduled) return;
        _workScheduled = true;
        Dispatcher.UIThread.Post(() => { _workScheduled = false; _ = RenderVisibleAsync(); }, DispatcherPriority.Background);
    }

    private IEnumerable<PageView> VisiblePages(double margin)
    {
        double top = _scroll.Offset.Y - margin, bottom = _scroll.Offset.Y + _scroll.Viewport.Height + margin;
        foreach (PageView page in _pages)
        {
            double pageTop = page.Bounds.Top + _pagesPanel.Margin.Top, pageBottom = page.Bounds.Bottom + _pagesPanel.Margin.Top;
            if (pageBottom >= top && pageTop <= bottom) yield return page;
        }
    }

    /// <summary>Muy ampliada, pulsar en su miniatura lleva a ese punto. Falso si la página cabe entera a lo ancho: entonces se va a su principio.</summary>
    private bool GoToSpot(int index, Point? spot)
    {
        if (spot is not { } s || index >= _pages.Count || _pages[index] is not { } page || page.Bounds.Width <= _scroll.Viewport.Width * 1.05) return false;
        if (_pagesPanel.TranslatePoint(default, page) is not { } origin) return false;
        var at = new Point(s.X * page.Bounds.Width - origin.X, s.Y * page.Bounds.Height - origin.Y);
        _scroll.Offset = new Vector(Math.Clamp(at.X - _scroll.Viewport.Width / 2, 0, Math.Max(0, _scroll.Extent.Width - _scroll.Viewport.Width)), Math.Clamp(at.Y - _scroll.Viewport.Height / 2, 0, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height)));
        return true;
    }

    /// <summary>En las miniaturas, qué parte de la página se está viendo.</summary>
    private void ShowSeen()
    {
        if (!_leftPanel.IsVisible || _side != Side.Pages) return;
        bool big = _pages.Count > 0 && _pages.Any(p => p.Bounds.Width > _scroll.Viewport.Width * 1.05);
        for (int i = 0; i < _thumbs.Children.Count && i < _pages.Count; i++)
        {
            if (_thumbs.Children[i] is not ThumbItem thumb) continue;
            PageView page = _pages[i];
            Rect seen = big && page.Bounds.Width > 0 ? SeenOf(_scroll, page) : default;
            thumb.ShowView(seen.Width <= 0 || seen.Height <= 0 ? null : new Rect(seen.X / page.Bounds.Width, seen.Y / page.Bounds.Height, seen.Width / page.Bounds.Width, seen.Height / page.Bounds.Height));
        }
    }

    /// <summary>La parte de una página que se ve en la ventana, en los DIP de la página.</summary>
    internal static Rect SeenOf(ScrollViewer scroll, PageView page) =>
        scroll.TranslatePoint(default, page) is { } corner ? new Rect(corner, scroll.Viewport).Intersect(new Rect(page.Bounds.Size)) : default;

    private async Task RenderVisibleAsync()
    {
        if (_renderLoopRunning || _session is null) { if (_renderLoopRunning) _renderAgain = true; return; }
        _renderLoopRunning = true;
        try
        {
            do
            {
                _renderAgain = false;
                DocumentSession? session = _session;
                if (session is null) break;
                double renderScaling = RenderScaling;
                var visible = VisiblePages(_scroll.Viewport.Height * 0.6).ToList();
                // Se suelta la memoria de las páginas lejanas.
                foreach (PageView far in _pages.Except(VisiblePages(_scroll.Viewport.Height * 3)))
                    if (far.Bitmap is not null) far.DropBitmap();
                foreach (PageView page in visible)
                {
                    if (session != _session) break;
                    try { if (!await PagePainter.PaintAsync(page, session, renderScaling, () => SeenOf(_scroll, page), () => session == _session)) _renderAgain = true; }
                    catch (Exception e) when (e is InvalidDataException or ObjectDisposedException) { }
                }
                // Si mientras pintaba se ha abierto otro documento, estas páginas ya no son suyas.
                if (_tool == Tool.EditText && session == _session) await LoadBlocksAsync(visible);
            } while (_renderAgain);
        }
        finally { _renderLoopRunning = false; }
    }

    private bool _renderAgain;

    private async Task LoadBlocksAsync(IEnumerable<PageView> pages)
    {
        DocumentSession? session = _session;
        if (session is null) return;
        foreach (PageView page in pages)
        {
            if (page.Blocks is not null && page.ImagesLoaded) { page.ShowBlocks = true; continue; }
            int version = session.Version;
            try
            {
                IReadOnlyList<EditableBlock> blocks = await Task.Run(() => session.GetBlocks(page.PageIndex));
                if (session != _session || version != session.Version) return;
                page.Blocks = blocks;
                IReadOnlyList<PageObject> images = await Task.Run(() => session.GetImages(page.PageIndex));
                if (session != _session || version != session.Version) return;
                IReadOnlyList<PageObject> paths = await Task.Run(() => session.GetPaths(page.PageIndex));
                if (session != _session || version != session.Version) return;
                (page.Images, page.Paths) = (images, paths);
                page.ImagesLoaded = true;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Se cerró o cambió mientras leía: lo leído ya no sirve.
                if (session != _session || version != session.Version) return;
                CrashLog.Write(e);
                page.Blocks ??= [];
                page.ImagesLoaded = true;
            }
            page.ShowBlocks = _tool == Tool.EditText;
            page.Redraw();
        }
    }

    /// <summary>Los recuadros de una página, ya. Tras cada cambio se vuelven a leer en segundo plano, y un clic en ese rato
    /// no encontraba nada debajo y se perdía sin avisar.</summary>
    private void LoadBlocksNow(PageView page)
    {
        if (_session is not { } session || page.Blocks is not null && page.ImagesLoaded) return;
        try
        {
            page.Blocks ??= session.GetBlocks(page.PageIndex);
            page.Images = session.GetImages(page.PageIndex);
            page.Paths = session.GetPaths(page.PageIndex);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            CrashLog.Write(e);
            page.Blocks ??= [];
        }
        page.ImagesLoaded = true;
        page.ShowBlocks = true;
        page.Redraw();
    }

    private bool _thumbsRunning, _thumbsAgain;
    /// <summary>Las que se pintan sin que nadie las mire. Las demás, al llegar a ellas: miles de miniaturas no caben en la memoria.</summary>
    private const int ThumbsAhead = 500;

    private async void ScheduleThumbs()
    {
        if (_session is null || !_leftPanel.IsVisible) return;
        // Ya se está en ello: al acabar se da otra vuelta, que puede haber otro documento delante o haberse bajado por la lista.
        if (_thumbsRunning) { _thumbsAgain = true; return; }
        _thumbsRunning = true;
        try
        {
            do
            {
                _thumbsAgain = false;
                if (_session is { } session) await PaintThumbsAsync(session);
            }
            while (_thumbsAgain);
        }
        catch (Exception e) { CrashLog.Write(e); }
        finally { _thumbsRunning = false; }
    }

    private async Task PaintThumbsAsync(DocumentSession session)
    {
        var skip = new HashSet<int>();
        while (session == _session)
        {
            // Tras un cambio solo se repintan las que se ven: las demás, al llegar a ellas. Rehacerlas todas tenía a PDFium ocupado, y la página de un juego de planos tardaba en salir.
            int i = ThumbsInView().Where(Stale).Concat(Enumerable.Range(0, Math.Min(ThumbsAhead, _thumbs.Children.Count)).Where(n => Stale(n) && ((ThumbItem)_thumbs.Children[n]).Version < 0)).FirstOrDefault(-1);
            if (i < 0) return;
            var item = (ThumbItem)_thumbs.Children[i];
            int version = session.Version, look = session.Look;
            PageBitmap bitmap;
            try
            {
                PageGeometry g = session.Render.GetGeometry(i);
                // También por el alto: 500 páginas de un dedo de ancho y 40 metros de largo no caben en la memoria.
                double scale = Math.Min(120.0 / Math.Max(1, g.Displayed.Width), 900.0 / Math.Max(1, g.Displayed.Height)) * RenderScaling;
                bitmap = await Task.Run(() => session.View.Render(i, scale, annotations: true));
            }
            catch (Exception e) when (e is InvalidDataException or ObjectDisposedException or ArgumentOutOfRangeException) { skip.Add(i); continue; }
            if (session == _session && look == session.Look) item.SetBitmap(bitmap, version, RenderScaling);
        }

        bool Stale(int i) => !skip.Contains(i) && i < session.PageCount && _thumbs.Children.ElementAtOrDefault(i) is ThumbItem item && item.Version != session.Version;
    }

    /// <summary>Las miniaturas que se ven en la lista ahora mismo.</summary>
    private IEnumerable<int> ThumbsInView()
    {
        ScrollViewer list = _thumbScroll;
        for (int i = 0; i < _thumbs.Children.Count; i++)
        {
            Rect at = _thumbs.Children[i].Bounds;
            if (at.Bottom < list.Offset.Y) continue;
            if (at.Top > list.Offset.Y + list.Viewport.Height) yield break;
            yield return i;
        }
    }

    // ───────────────────────── Herramientas ─────────────────────────

    private void SetTool(Tool tool)
    {
        if (_session is { CanModify: false } && tool is Tool.EditText or Tool.Organize)
        {
            SetStatus(LockedMessage, Paleta.Bad);
            tool = Tool.Select;
        }
        if (_editorBox is not null && tool != Tool.EditText) _ = CommitEditAsync();
        if (_textEditor is not null) _ = CommitOverlayTextAsync();
        if (tool is not (Tool.Select or Tool.Hand)) Straighten();
        StopPlacing();
        StopZone();
        StopPreparing();
        if (_filling is not null) _ = CommitFieldAsync();
        if (HasTextSelection) SetStatus("");
        CancelDrag();
        ClearTextSelection();
        ClearGroup();
        if (_picked is not null) { _ = FlushNudgeAsync(); _picked = null; ShowPicked(); }
        bool wasOrganizing = _tool == Tool.Organize;
        _tool = tool;
        RefreshNight();
        foreach (var (t, button) in _toolButtons) button.IsChecked = t == tool;
        if (tool == Tool.Organize && !wasOrganizing) ShowOrganizer();
        else if (tool != Tool.Organize && wasOrganizing) HideOrganizer();
        foreach (PageView page in _pages)
        {
            page.ShowBlocks = tool == Tool.EditText;
            page.Cursor = tool switch
            {
                Tool.Hand => new Cursor(StandardCursorType.Hand),
                Tool.EditText => new Cursor(StandardCursorType.Ibeam),
                _ => Cursor.Default
            };
            page.Redraw();
        }
        if (tool == Tool.EditText) ScheduleVisibleWork();
        // Elegida con el teclado, lo siguiente es la página.
        if (FocusManager?.GetFocusedElement() is null or MenuItem or ToggleButton) _scroll.Focus();
        UpdatePanel();
    }

    private void OnWorkspacePressed(object? sender, PointerPressedEventArgs e)
    {
        // La rueda pulsada es de WheelPan, y no confirma lo que se escribe. Se mira aquí porque este aviso llega antes que el suyo.
        if (e.GetCurrentPoint(_scroll).Properties.IsMiddleButtonPressed) return;
        if ((_tool == Tool.Hand || _spaceHand) && e.GetCurrentPoint(_scroll).Properties.IsLeftButtonPressed)
        {
            _panStart = e.GetPosition(_scroll);
            _panOffset = _scroll.Offset;
            return;
        }
        if (_textEditor is { } writing && e.Source is Visual at && !IsInside(at, writing.Box)) _ = CommitOverlayTextAsync();
        // Un clic fuera del cuadro de edición lo confirma.
        if (_editorBox is not null && e.Source is Visual source && !IsInside(source, _editorBox))
            _ = CommitEditAsync();
    }

    private static bool IsInside(Visual visual, Visual container)
    {
        for (Visual? v = visual; v is not null; v = v.GetVisualParent())
            if (ReferenceEquals(v, container)) return true;
        return false;
    }

    private void OnWorkspaceMoved(object? sender, PointerEventArgs e)
    {
        if (_panStart is not { } start) return;
        Point now = e.GetPosition(_scroll);
        _scroll.Offset = _panOffset - (now - start);
    }

    private async Task OpenEditorAfterCommitAsync(PageView page, EditableBlock block)
    {
        if (_editorBox is not null)
        {
            if (!await CommitEditAsync()) return;
            // El documento cambió: el bloque se busca de nuevo en la página nueva.
            page.Blocks ??= await Task.Run(() => _session!.GetBlocks(page.PageIndex));
            block = page.Blocks.FirstOrDefault(b => Math.Abs(b.Bounds.Top - block.Bounds.Top) < 1 && Math.Abs(b.Bounds.Left - block.Bounds.Left) < 1) ?? block;
            if (!page.Blocks.Contains(block)) return;
        }
        OpenEditor(page, block);
    }

    private void SetStatus(string text, IBrush? brush = null)
    {
        _status.Text = text = Keyboard.Say(text);
        _status.Foreground = brush ?? Paleta.TextMuted;
        if (_placingHint is { } hint && _placing is not null) hint.Text = text;
    }

    private async Task ShowAboutAsync()
    {
        string answer = await Dialogs.AskAsync(this, T($"Acerca de {Brand.Name}"),
            $"{Brand.Name} {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}\n\n" +
            T("Se lee «Calío-pe-de-efe»: dentro está Calíope, la musa griega de la poesía épica, a la que se representa con una tablilla y un punzón para escribir.\n\n") +
            T("© 2026 yonaesp. Es un programa libre, con licencia GPL-3.0: puedes usarlo, copiarlo y cambiarlo. Se ofrece sin ninguna garantía.\n\n") +
            T("Edita con KillerPdf.Engine (MPL-2.0), dibuja las páginas con PDFium (BSD-3 y Apache-2.0), reconoce el texto con Tesseract (Apache-2.0) y se maneja con Avalonia (MIT). ") +
            (OperatingSystem.IsMacOS() ? T("Las licencias completas van dentro de la app.") : T("Las licencias completas están en la carpeta «licencias» del programa.")), [.. OperatingSystem.IsMacOS() ? (string[])[T("Licencias")] : [], T("Código fuente"), T("Web"), T("Cerrar")]);
        if (answer == T("Licencias") && OperatingSystem.IsMacOS()) Mac.MacServices.OpenFolder(Path.Combine(AppContext.BaseDirectory, "../Resources/licencias"));
        string? to = answer == T("Código fuente") ? Brand.Source : answer == T("Web") ? Brand.Site : null;
        if (to is not null && !await Launcher.LaunchUriAsync(new Uri(to))) SetStatus(T($"{Brand.System} no ha podido abrir el enlace."), Paleta.Bad);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        bool ctrl = (e.Held() & KeyModifiers.Control) != 0;
        bool shift = (e.Held() & KeyModifiers.Shift) != 0;
        _shiftHeld = shift || e.Key is Key.LeftShift or Key.RightShift;
        // Con el menú abierto, las flechas, las letras e Intro son suyas. Si el foco ya no está en él, es que se quedó abierto detrás.
        if (_menuBar is { IsOpen: true } bar)
        {
            if (!ctrl && FocusManager?.GetFocusedElement() is null or MenuItem or Menu) { e.Handled = MenuLetter(bar, e); return; }
            bar.Close();
        }
        FrameKey(e.MainKey(), true);
        if (SecondKey(e, ctrl)) { e.Handled = true; return; }
        if (_editorBox is not null && _editorBox.IsKeyboardFocusWithin)
        {
            if (e.Key == Key.Escape) { CloseEditor(); SetStatus(T("Edición cancelada.")); e.Handled = true; }
            else if (ctrl && e.Key is Key.Enter or Key.Return) { _ = CommitEditAsync(); e.Handled = true; }
            else if (ctrl && e.Key == Key.S) { _ = SaveAsync(shift); e.Handled = true; }
            else if (ctrl && FormatKey(e.Key)) e.Handled = true;
            return; // el resto de teclas son del cuadro de texto
        }
        if (_textEditor is { } writing && writing.Box.IsKeyboardFocusWithin)
        {
            if (e.Key == Key.Escape) { CloseOverlayText(); ShowPicked(); SetStatus(T("Cancelado.")); e.Handled = true; }
            else if (ctrl && e.Key is Key.Enter or Key.Return) { _ = CommitOverlayTextAsync(); e.Handled = true; }
            else if (ctrl && e.Key == Key.S) { _ = SaveAsync(shift); e.Handled = true; }
            return;
        }
        if (VertexKey(e.Key, ctrl)) { e.Handled = true; return; }
        if (_erasing && e.Key == Key.Escape) { StopErasing(); SetStatus(""); e.Handled = true; return; }
        if (_loupeItem.IsChecked && e.Key == Key.Escape) { SetLoupe(false); e.Handled = true; return; }
        if (_job is not null && e.Key == Key.Escape) { _job.Cancel(); SetStatus(T("Parando…")); e.Handled = true; return; }
        if (_speaking is not null && e.Key == Key.Escape) { _speaking.Cancel(); e.Handled = true; return; }
        if (_toolsView.IsVisible && e.Key == Key.Escape) { HideTools(); e.Handled = true; return; }
        // Escribiendo en el panel o en el buscador, las teclas sueltas y Ctrl+C/V/Z son de ese cuadro.
        bool typing = FocusManager?.GetFocusedElement() is TextBox;
        if (typing && !(ctrl && e.Key is Key.S or Key.O or Key.P or Key.F || e.Key == Key.F1)) return;
        if (Keyboard.Mac && MacKey(e.Key, e.Held())) { e.Handled = true; return; }
        if (ctrl && e.Key == Key.Tab) { StepTab(shift ? -1 : 1); e.Handled = true; return; }
        if (e.Key == Key.F1) { ShowGuide(); e.Handled = true; return; }
        if (e.Key == Key.F11 || e.Key == Key.Escape && _beforeFullScreen is not null) { ToggleFullScreen(); e.Handled = true; return; }
        if (_beforeFullScreen is not null && !ctrl && FullScreenKey(e.Key)) { e.Handled = true; return; }
        if (_tool == Tool.Organize && _session is not null && OrganizeKey(e.Key, ctrl)) { e.Handled = true; return; }
        // Con el foco en un botón del panel, el cuadro de la página sigue abierto.
        if (WritingOnPage && !ctrl && e.Key == Key.Escape) { Undo(); SetStatus(T("Cancelado.")); e.Handled = true; return; }
        // Alt y las flechas vuelven a la vista de antes, aunque haya algo elegido.
        if (e.Held() == KeyModifiers.Alt && e.Key is Key.Left or Key.Right && _session is not null && _tool != Tool.Organize) { StepView(e.Key == Key.Left); e.Handled = true; return; }
        if (_tool != Tool.Organize && _session is not null && ObjectKey(e.Key, ctrl, shift)) { e.Handled = true; return; }
        if (ShortcutKey(e.Key, e.Held())) { e.Handled = true; return; }
        if (!ctrl)
        {
            if (e.Key == Key.F4) { ToggleSide(); e.Handled = true; }
            else if (e.Key == Key.F3 && _hits.Count > 0) { StepHit(shift ? -1 : 1); e.Handled = true; }
            return;
        }
        switch (e.Key)
        {
            case Key.O: OpenFileDialog(); break;
            case Key.S: _ = SaveAsync(shift); break;
            case Key.W: _ = CloseDocumentAsync(); break;
            case Key.P: _ = PrintAsync(); break;
            case Key.F when shift: _ = SearchFolderAsync(); break;
            case Key.F: ShowSearch(); break;
            case Key.H: ShowReplace(true); break;
            case Key.C when HasTextSelection: _ = CopySelectionAsync(); break;
            case Key.A when _tool == Tool.EditText && _pages.Count > 0: PickAll(); break;
            case Key.A when _pages.Count > 0: SetTool(Tool.Select); _ = SelectPageTextAsync(_pages[CurrentPage()]); break;
            case Key.Z: if (shift) Redo(); else Undo(); break;
            case Key.Y: Redo(); break;
            case Key.OemPlus or Key.Add: StepZoom(+1); break;
            case Key.OemMinus or Key.Subtract: StepZoom(-1); break;
            case Key.D1 or Key.NumPad1: ApplyZoom(1); break;
            case Key.D2 or Key.NumPad2: FitTo(wholePage: false); break;
            case Key.D0 or Key.NumPad0: FitTo(wholePage: true); break;
            case Key.G: FocusPageBox(); break;
            case Key.T: ShowTools(); break;
            case Key.K: _ = ShowPreferencesAsync(); break;
            case Key.B: _ = AddBookmarkAsync(); break;
            default: return;
        }
        e.Handled = true;
    }
}

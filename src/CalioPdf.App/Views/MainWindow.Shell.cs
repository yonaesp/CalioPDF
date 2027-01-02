using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Tools;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>El marco de la ventana: menú, barra, bienvenida, lista de herramientas, recientes, contraseña y propiedades.</summary>
public sealed partial class MainWindow
{
    private static string LockedMessage => T("El autor de este PDF no permite modificarlo. Hace falta su contraseña de permisos.");
    private bool _testing, _testAsks;
    /// <summary>En las pruebas no se pregunta por la contraseña, salvo en la que mira justo eso.</summary>
    private bool Silent => _testing && !_testAsks;
    private bool _unprotectAccepted;
    private string? _signTo;
    private readonly MenuItem _recentMenu = new() { Header = T("Abrir _reciente") };
    private readonly StackPanel _recentList = new() { Spacing = 2 };
    private readonly List<Label> _toolLabels = [];

    private void SetupShell()
    {
        RefreshRecent();
        SetupLayout();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DragEnterEvent, (_, e) => HighlightDrop(e.DataTransfer.Contains(DataFormat.File)));
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => HighlightDrop(false));
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            HighlightDrop(false);
            foreach (string path in (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>())
            {
                // Con un documento abierto, una imagen se pone en la página; lo demás se abre aparte.
                if (_session is not null && CalioPdf.Core.Creation.PictureReader.Extensions.Contains(Path.GetExtension(path).ToLowerInvariant())) { _ = AddImageAsync(path); break; }
                _ = OpenPathAsync(path);
            }
        });
    }

    private async Task OpenPathAsync(string path)
    {
        if (!File.Exists(path))
        {
            _prefs.Recent.Remove(path);
            _prefs.Save();
            RefreshRecent();
            SetStatus(T($"«{Path.GetFileName(path)}» ya no está donde estaba."), Paleta.Bad);
            return;
        }
        await OpenFileAsync(path);
        await Task.CompletedTask;
    }

    private void RefreshRecent()
    {
        _recentMenu.Items.Clear();
        _recentList.Children.Clear();
        // Los fijados, arriba y siempre; los demás, por el último uso.
        string[] all = [.. _prefs.Pinned, .. _prefs.Recent.Where(r => !_prefs.Pinned.Contains(r, StringComparer.OrdinalIgnoreCase))];
        foreach (string path in all)
        {
            string target = path;
            var item = Item(Path.GetFileName(path).Replace("_", "__"), "", () => _ = OpenPathAsync(target));
            ToolTip.SetTip(item, path);
            if (_prefs.Pinned.Contains(path)) item.Icon = Icons.Make(Icons.Pin, 14);
            _recentMenu.Items.Add(item);
            if (_recentList.Children.Count < Math.Max(6, _prefs.Pinned.Count + 3)) _recentList.Children.Add(RecentRow(target));
        }
        _recentTitle.IsVisible = _recentMenu.IsEnabled = all.Length > 0;
    }

    // ───────────────────────── Menú y barra ─────────────────────────

    private Control BuildMenu()
    {
        var menu = _menuBar = new Menu { Background = Paleta.Chrome, Padding = new Thickness(4, 0), FontSize = 13 };
        menu.Items.Add(MenuGroup(T("_Archivo"),
            MenuGroup(T("_Nuevo"), [.. ToolItems(T("Crear")), Item(T("Desde lo copiado"), "", () => _ = NewFromClipboardAsync())]),
            Item(T("_Abrir…"), "Ctrl+O", () => OpenFileDialog()),
            _recentMenu,
            Item(T("_Guardar"), "Ctrl+S", () => _ = SaveAsync(false)),
            Item(T("Guardar _como…"), "Ctrl+Shift+S", () => _ = SaveAsync(true)),
            new Separator(),
            Item(T("Co_mbinar archivos…"), "", () => _ = CombineFilesAsync()),
            MenuGroup(T("Con_vertir"), ToolItems(T("Convertir"))),
            Item(T("_Varias acciones seguidas…"), "", () => _ = RunBatchAsync()),
            Item(T("Carpeta _vigilada…"), "", () => _ = WatchFormAsync()),
            new Separator(),
            Item(T("_Imprimir…"), "Ctrl+P", () => _ = PrintAsync()),
            Item(T("Imprimir varios PDF…"), "", () => _ = PrintManyAsync()),
            Item(T("_Escanear…"), "", () => _ = ScanAsync()),
            Item(T("Enviar por co_rreo…"), "", () => _ = SendByMailAsync()),
            new Separator(),
            Item(T("_Propiedades…"), "", () => _ = ShowPropertiesAsync()),
            Item(T("_Cerrar documento"), "Ctrl+W", () => _ = CloseDocumentAsync()),
            Item(T("_Salir"), "Alt+F4", Close)));
        menu.Items.Add(MenuGroup(T("_Edición"),
            Item(T("_Deshacer"), "Ctrl+Z", Undo),
            Item(T("_Rehacer"), "Ctrl+Y", Redo),
            new Separator(),
            Item(T("_Buscar…"), "Ctrl+F", ShowSearch),
            Item(T("_Reemplazar…"), "Ctrl+H", () => ShowReplace(true)),
            Item(T("Buscar en _varios PDF…"), "Ctrl+Shift+F", () => _ = SearchFolderAsync()),
            Item(T("_Seleccionar todo el texto de la página"), "Ctrl+A", () => { if (_pages.Count > 0) { SetTool(Tool.Select); _ = SelectPageTextAsync(_pages[CurrentPage()]); } }),
            new Separator(),
            Item(T("_Instantánea: copiar una zona como imagen"), "", () => _ = SnapshotAsync(SnapshotKind.Picture)),
            Item(T("Copiar una _tabla para Excel"), "", () => _ = SnapshotAsync(SnapshotKind.Table)),
            Item(T("Copiar el te_xto de una zona"), "", () => _ = SnapshotAsync(SnapshotKind.Text)),
            new Separator(),
            Item(T("_Editar texto e imágenes"), "", () => SetTool(Tool.EditText)),
            Item(T("_Organizar páginas"), "", () => SetTool(Tool.Organize)),
            new Separator(),
            Item(T("_Preferencias…"), "Ctrl+K", () => _ = ShowPreferencesAsync())));
        menu.Items.Add(MenuGroup(T("_Página"), [.. PageItems(CurrentPage, null)]));
        menu.Items.Add(MenuGroup(T("A_ñadir"), AddItems()));
        menu.Items.Add(MenuGroup(T("_Comentar"), CommentItems()));
        menu.Items.Add(MenuGroup(T("_Medir"), MeasureItems()));
        menu.Items.Add(MenuGroup(T("_Herramientas"),
            Item(T("_Todas las herramientas…"), "Ctrl+T", ShowTools), new Separator(),
            ToolGroupMenu(T("Marcas y numeración")), ToolGroupMenu(T("Páginas")), ToolGroupMenu(T("Proteger")), ToolGroupMenu(T("Optimizar")), ToolGroupMenu(T("Documento"))));
        menu.Items.Add(MenuGroup(T("_Firmar"),
            Item(T("_Firma manuscrita nueva…"), "", () => _ = NewSignatureAsync()),
            Item(T("Firmar con _certificado…"), "", () => _ = SignWithCertificateAsync()),
            Item(T("Firmar _varios PDF…"), "", () => _ = SignWithCertificateAsync(many: _session?.FilePath is { } open && !_session.Dirty ? [open] : [])),
            Item(T("Comprobar las firmas del documento"), "", () => _ = CheckSignaturesAsync())));
        menu.Items.Add(MenuGroup(T("_Ver"),
            Item(T("_Acercar"), "Ctrl++", () => StepZoom(+1)),
            Item(T("A_lejar"), "Ctrl+-", () => StepZoom(-1)),
            Item(T("_Tamaño real"), "Ctrl+1", () => ApplyZoom(1)),
            Item(T("Ajustar al _ancho"), "Ctrl+2", () => FitTo(wholePage: false)),
            Item(T("Ajustar la _página entera"), "Ctrl+0", () => FitTo(wholePage: true)),
            Item(T("Ampliar _una zona"), "", () => _ = ZoomZoneAsync()),
            new Separator(),
            TwoPagesItem(), _secondMenu,
            Item(T("_Panel lateral"), "F4", ToggleSide),
            Item(T("_Marcadores"), "", () => ShowSide(Side.Bookmarks)),
            Item(T("_Ir a la página…"), "Ctrl+G", FocusPageBox),
            Item(T("Vista an_terior"), "Alt+Left", () => StepView(back: true)),
            Item(T("Vista si_guiente"), "Alt+Right", () => StepView(back: false)),
            Item(T("Girar la vista a la _derecha"), "", () => _ = TurnViewAsync(1)),
            Item(T("Girar la vista a la i_zquierda"), "", () => _ = TurnViewAsync(-1)),
            new Separator(),
            OutlinesItem(), RulersItem(), GridItem(), GridStepItem(), SnapItem(), MagnetItem(), LoupeItem(), NightItem(),
            Item(T("Leer en _voz alta"), "", () => _ = ReadAloudAsync()),
            Item(T("Pantalla _completa"), "F11", ToggleFullScreen)));
        MenuItem help = MenuGroup(T("Ay_uda"), Item(T("_Guía"), "F1", () => ShowGuide()), Item(T("A_tajos de teclado"), "", ShowKeys), new Separator(), Item(T($"_Acerca de {Brand.Name}"), "", () => _ = ShowAboutAsync()));
        if (CalioPdf.App.Windows.VirtualPrinter.Available) help.Items.Insert(3, Item(T($"Impresora «{Brand.Name}»…"), "", () => _ = SetPrinterAsync()));
        // Encima de «Acerca de», que va siempre la última.
        help.Items.Insert(help.Items.Count - 1, Item(T("_Sugerencias y fallos…"), "", () => _ = ShowReportAsync()));
        help.Items.Insert(help.Items.Count - 1, Item(T("Abrir siempre los PDF con este _programa…"), "", () => _ = BecomeDefaultAsync()));
        foreach (Control item in UpdateItems()) help.Items.Insert(help.Items.Count - 1, item);
        menu.Items.Add(help);
        foreach (MenuItem group in menu.Items.OfType<MenuItem>()) GiveLetters(group);
        // Al menú se llega con Alt, no con Tab. Al cerrarlo, las teclas vuelven a la página.
        KeyboardNavigation.SetTabNavigation(menu, KeyboardNavigationMode.None);
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!menu.IsOpen && IsActive && FocusManager?.GetFocusedElement() is null or MenuItem or Menu && _session is not null) _scroll.Focus();
        }, DispatcherPriority.Input);
        return new Border { Child = menu, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    /// <summary>Cada orden, con una letra subrayada que no tenga otra de su menú, en cualquier idioma: si no la trae, o la trae repetida, se le busca.</summary>
    private static void GiveLetters(MenuItem group)
    {
        var taken = new HashSet<char>();
        List<(MenuItem Item, string Text)> without = [];
        foreach (MenuItem item in group.Items.OfType<MenuItem>())
        {
            if (item.Header is string text && !(LetterOf(text) is { } own && taken.Add(own))) without.Add((item, text.Replace("_", "")));
            GiveLetters(item);
        }
        foreach (var (item, text) in without)
        {
            // Antes, el principio de una palabra.
            int[] order = [.. Enumerable.Range(0, text.Length).Where(i => char.IsLetterOrDigit(text[i])).OrderBy(i => i == 0 || text[i - 1] is ' ' or '(' ? 0 : 1)];
            int at = Array.FindIndex(order, i => taken.Add(Plain(text[i])));
            item.Header = at >= 0 ? text.Insert(order[at], "_") : text;
        }
    }

    private static char Plain(char c) => char.ToUpperInvariant(c.ToString().Normalize(System.Text.NormalizationForm.FormD)[0]);

    private static char? LetterOf(string? header) => header?.IndexOf('_') is >= 0 and var at && at < header.Length - 1 ? Plain(header[at + 1]) : null;

    /// <summary>La letra de una orden del menú abierto. Avalonia la busca también en la barra, y con «Edición › Editar» no hacía ninguna de las dos.</summary>
    private static bool MenuLetter(Menu bar, KeyEventArgs e)
    {
        char typed = e.KeySymbol is { Length: 1 } symbol && char.IsLetterOrDigit(symbol[0]) ? Plain(symbol[0]) : e.Key is >= Key.A and <= Key.Z ? (char)('A' + (e.Key - Key.A)) : '\0';
        MenuItem? open = bar.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsSubMenuOpen);
        while (open?.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsSubMenuOpen) is { } deeper) open = deeper;
        if (typed == '\0' || open?.Items.OfType<MenuItem>().FirstOrDefault(i => i is { IsEffectivelyEnabled: true, IsVisible: true } && LetterOf(i.Header as string) == typed) is not { } item) return false;
        if (item.Items.Count > 0)
        {
            item.IsSubMenuOpen = true;
            Dispatcher.UIThread.Post(() => item.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsEffectivelyEnabled)?.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
            return true;
        }
        bar.Close();
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        return true;
    }

    private MenuItem ToolGroupMenu(string group) => MenuGroup(group, ToolItems(group));

    private Control[] ToolItems(string group) =>
        [.. CalioPdf.Core.Tools.ToolCatalog.All.Where(t => t.Group == group)
            .Select(t => (Control)IconItem(Icons.Find(t.Icon), t.Name + (t.Fields.Count > 0 ? "…" : ""), () => { if (_session is null && !t.Creates) SetStatus(T("Abre antes un PDF.")); else _ = OpenToolAsync(t); }))];

    private Control[] AddItems() =>
    [
        IconItem(Icons.Text, T("Texto"), () => _ = PlaceAsync(OverlayKind.Text)),
        IconItem(Icons.Image, T("Imagen…"), () => _ = AddImageAsync()),
        new Separator(),
        IconItem(Icons.Rectangle, T("Rectángulo"), () => _ = PlaceAsync(OverlayKind.Rectangle)),
        IconItem(Icons.Ellipse, T("Elipse"), () => _ = PlaceAsync(OverlayKind.Ellipse)),
        IconItem(Icons.Line, T("Línea"), () => _ = PlaceAsync(OverlayKind.Line)),
        IconItem(Icons.Arrow, T("Flecha"), () => _ = PlaceAsync(OverlayKind.Arrow)),
        new Separator(),
        IconItem(Icons.Check, T("Marca de verificación"), () => _ = PlaceAsync(OverlayKind.Check)),
        IconItem(Icons.Cross, T("Cruz"), () => _ = PlaceAsync(OverlayKind.Cross)),
        IconItem(Icons.Dot, T("Punto"), () => _ = PlaceAsync(OverlayKind.Dot)),
        new Separator(),
        IconItem(Icons.Calendar, T("Fecha de hoy"), () => _ = AddDateAsync()),
        IconItem(Icons.Stamp, T("Sello…"), () => _ = AddStampAsync())
    ];

    private Control[] CommentItems() =>
    [
        IconItem(Icons.Highlight, T("Resaltar"), () => _ = PlaceAsync(OverlayKind.Highlight)),
        IconItem(Icons.Underline, T("Subrayar"), () => _ = PlaceAsync(OverlayKind.Underline)),
        IconItem(Icons.Strike, T("Tachar", "texto"), () => _ = PlaceAsync(OverlayKind.StrikeOut)),
        IconItem(Icons.Squiggle, T("Subrayado ondulado"), () => _ = PlaceAsync(OverlayKind.Squiggly)),
        new Separator(),
        IconItem(Icons.Note, T("Nota"), () => _ = PlaceAsync(OverlayKind.Note)),
        IconItem(Icons.Callout, T("Llamada"), () => _ = PlaceAsync(OverlayKind.Callout)),
        IconItem(Icons.Attach, T("Fichero adjunto…"), () => _ = AttachHereAsync()),
        new Separator(),
        IconItem(Icons.Ink, T("Dibujar a mano"), () => _ = PlaceAsync(OverlayKind.Ink)),
        IconItem(Icons.Eraser, T("Goma"), () => _ = StartErasingAsync()),
        IconItem(Icons.Cloud, T("Nube"), () => _ = PlaceAsync(OverlayKind.Cloud)),
        IconItem(Icons.Polygon, T("Polígono"), () => _ = PlaceAsync(OverlayKind.Polygon)),
        IconItem(Icons.PolyLine, T("Línea quebrada"), () => _ = PlaceAsync(OverlayKind.PolyLine)),
        IconItem(Icons.Number, T("Marca numerada"), () => _ = PlaceAsync(OverlayKind.Number)),
        new Separator(),
        IconItem(Icons.Import, T("Añadir comentarios de otra copia…"), () => _ = ImportCommentsAsync()),
        IconItem(Icons.Download, T("Exportar los comentarios…"), () => _ = ExportCommentsAsync())
    ];

    private Control[] MeasureItems() =>
    [
        IconItem(Icons.Tools, T("Escala del plano…"), () => _ = AskScaleAsync()),
        new Separator(),
        IconItem(Icons.Ruler, T("Medir una distancia"), () => _ = PlaceAsync(OverlayKind.Distance)),
        IconItem(Icons.PolyLine, T("Medir un perímetro"), () => _ = PlaceAsync(OverlayKind.Perimeter)),
        IconItem(Icons.Polygon, T("Medir un área"), () => _ = PlaceAsync(OverlayKind.Area)),
        IconItem(Icons.Circle, T("Medir un círculo"), () => _ = PlaceAsync(OverlayKind.Circle)),
        IconItem(Icons.Count, T("Contar"), () => _ = PlaceAsync(OverlayKind.Count)),
        IconItem(Icons.Angle, T("Medir un ángulo"), () => _ = PlaceAsync(OverlayKind.Angle)),
        new Separator(),
        IconItem(Icons.Download, T("Exportar las medidas a Excel…"), () => _ = ExportMeasuresAsync())
    ];

    private static MenuItem IconItem(string icon, string text, Action action)
    {
        var item = new MenuItem { Header = text, Icon = Icons.Make(icon, 16) };
        item.Click += (_, _) => action();
        return item;
    }

    private Control BuildToolbar()
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        bar.Children.Add(ToolButton(Icons.Open, T("Abrir (Ctrl+O)"), () => OpenFileDialog()));
        _saveButton = ToolButton(Icons.Save, T("Guardar (Ctrl+S)"), () => _ = SaveAsync(false));
        bar.Children.Add(_saveButton);
        bar.Children.Add(Sep());
        _undoButton = ToolButton(Icons.Undo, T("Deshacer (Ctrl+Z)"), Undo);
        _redoButton = ToolButton(Icons.Redo, T("Rehacer (Ctrl+Y)"), Redo);
        bar.Children.Add(_undoButton);
        bar.Children.Add(_redoButton);
        Border afterUndo = Sep(), afterPage = Sep(), afterZoom = Sep();
        bar.Children.Add(afterUndo);
        bar.Children.Add(ToolButton(Icons.Sidebar, T("Páginas y marcadores (F4)"), ToggleSide));
        var pageBox = BuildPageBox();
        bar.Children.Add(pageBox);
        bar.Children.Add(afterPage);
        Button zoomOut = ToolButton(Icons.ZoomOut, T("Alejar (Ctrl+-)"), () => StepZoom(-1)), zoomIn = ToolButton(Icons.ZoomIn, T("Acercar (Ctrl++)"), () => StepZoom(+1));
        bar.Children.Add(zoomOut);
        bar.Children.Add(_zoomBox);
        bar.Children.Add(zoomIn);
        bar.Children.Add(afterZoom);
        var pointer = ToolToggle(Tool.Select, Icons.Pointer, T("Seleccionar texto y objetos"));
        var hand = ToolToggle(Tool.Hand, Icons.Hand, T("Mano: arrastra para moverte. Con otra herramienta, arrastra con la rueda pulsada"));
        bar.Children.Add(pointer);
        bar.Children.Add(hand);
        bar.Children.Add(ToolToggle(Tool.EditText, Icons.EditText, T("Editar el texto y las imágenes de la página"), T("Editar")));
        bar.Children.Add(DropButton(Icons.Text, T("Añadir"), T("Añadir texto, imágenes, formas y marcas"), AddItems));
        bar.Children.Add(DropButton(Icons.Note, T("Comentar"), T("Resaltar, subrayar, notas, dibujo y medidas"), () => [.. CommentItems(), new Separator(), MenuGroup(T("Medir"), MeasureItems())]));
        bar.Children.Add(DropButton(Icons.Signature, T("Firmar"), T("Firma manuscrita o con certificado"), SignItems));
        var organize = ToolToggle(Tool.Organize, Icons.Pages, T("Organizar páginas: girar, eliminar, mover, insertar, extraer y dividir"), T("Organizar"));
        bar.Children.Add(organize);
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 2,
            Children =
            {
                DropButton(Icons.Export, "", T("Convertir a Word, Excel, imagen, texto…"), () => ToolItems(T("Convertir"))),
                ToolButton(Icons.Search, T("Buscar (Ctrl+F)"), ShowSearch),
                ToolButton(Icons.Print, T("Imprimir (Ctrl+P)"), () => _ = PrintAsync()),
                AllToolsButton()
            }
        };
        (_barLeft, _barRight) = (bar, right);
        Control[] Name(string text) => [.. _toolLabels.Where(l => l.Text == text)];
        _barSteps.AddRange([Name(T("Herramientas")), Name(T("Organizar")), [zoomOut, zoomIn], [.. _toolLabels], [hand], [afterUndo, afterPage, afterZoom], [_redoButton], [organize], [_zoomBox], [pageBox], [pointer], [_undoButton]]);
        return new Border
        {
            Child = new DockPanel { Margin = new Thickness(8, 4), LastChildFill = false, Children = { Docked(right, Dock.Right), Docked(bar, Dock.Left) } },
            Background = Paleta.Chrome, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(0, 0, 0, 1)
        };
    }

    private Button AllToolsButton()
    {
        var label = new Label { Text = T("Herramientas"), VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        _toolLabels.Add(label);
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Icons.Make(Icons.Tools), label } },
            Background = Brushes.Transparent, Padding = new Thickness(8, 6), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(button, T("Todas las herramientas (Ctrl+T)"));
        button.Click += (_, _) => ShowTools();
        return button;
    }

    private readonly Dictionary<string, Button> _dropButtons = [];

    /// <summary>La barra enseña lo que se tiene en la mano: la flecha de elegir no va marcada mientras se pone un texto o se mide.</summary>
    private void MarkToolbar()
    {
        string? from = _erasing ? Icons.Note : _placing switch
        {
            null => null,
            OverlayKind.Signature or OverlayKind.Seal => Icons.Signature,
            OverlayKind.Text or OverlayKind.Image or OverlayKind.Rectangle or OverlayKind.Ellipse or OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Check or OverlayKind.Cross or OverlayKind.Dot or OverlayKind.Stamp => Icons.Text,
            _ => Icons.Note
        };
        foreach (var (tool, button) in _toolButtons) button.IsChecked = tool == _tool && from is null;
        foreach (var (icon, button) in _dropButtons) button.Background = icon == from ? Paleta.Checked : Brushes.Transparent;
    }

    private Button DropButton(string icon, string text, string tip, Func<Control[]> items)
    {
        var label = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        _toolLabels.Add(label);
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Icons.Make(icon), label, Icons.Make("M7 10L12 15L17 10", 9, Paleta.TextMuted, 2) } },
            Background = Brushes.Transparent, Padding = new Thickness(8, 6), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) =>
        {
            var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
            foreach (Control item in items()) flyout.Items.Add(item);
            flyout.ShowAt(button);
        };
        _dropButtons[icon] = button;
        return button;
    }

    private Control[] SignItems()
    {
        var items = new List<Control>();
        foreach (SavedSignature s in _prefs.Signatures.Take(5))
        {
            var item = new MenuItem { Header = SignatureThumb(s, 170, 46) };
            item.Click += (_, _) => _ = PlaceSignatureAsync(s);
            items.Add(item);
        }
        if (items.Count > 0) items.Add(new Separator());
        items.Add(IconItem(Icons.Signature, T("Firma manuscrita nueva…"), () => _ = NewSignatureAsync()));
        items.Add(new Separator());
        items.Add(IconItem(Icons.Certificate, T("Firmar con certificado…"), () => _ = SignWithCertificateAsync()));
        items.Add(IconItem(Icons.Info, T("Comprobar las firmas"), () => _ = CheckSignaturesAsync()));
        return [.. items];
    }

    private static Button StatusButton(string icon, string tip, Action action)
    {
        var button = new Button { Content = Icons.Make(icon, 12), Background = Brushes.Transparent, Padding = new Thickness(8, 3), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    // ───────────────────────── Lista de herramientas ─────────────────────────

    private MenuItem? _outlinesItem;

    private MenuItem OutlinesItem()
    {
        _outlinesItem = new MenuItem { Header = T("_Recuadros al editar"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = _prefs.ShowOutlines };
        _outlinesItem.Click += (_, _) => { ShowOutlines(_outlinesItem.IsChecked); UpdatePanel(); };
        return _outlinesItem;
    }

    private void ShowOutlines(bool show)
    {
        if (PageView.Outlines == show) return;
        PageView.Outlines = _prefs.ShowOutlines = show;
        _prefs.Save();
        if (_outlinesItem is not null) _outlinesItem.IsChecked = show;
        foreach (PageView page in _pages) page.Redraw();
    }

    private (DocumentSession Session, int Version, bool Scan)? _scan;

    /// <summary>En un escaneo no hay texto que editar ni buscar: se ofrece reconocerlo. En los demás documentos no sale nada.</summary>
    private void AddScanNotice(StackPanel panel)
    {
        if (_session is not { CanModify: true } session || ToolCatalog.Find("ocr") is not { } tool) return;
        if (_scan is { } known && known.Session == session && (!known.Scan || known.Version == session.Version))
        {
            if (!known.Scan) return;
            panel.Children.Add(Heading(T("Es un escaneo")));
            panel.Children.Add(Muted(T("Sus páginas son fotos. Reconoce el texto para buscarlo, copiarlo o editarlo.")));
            panel.Children.Add(WideButton(Icons.Find(tool.Icon), T("Reconocer texto…"), () => _ = OpenToolAsync(tool)));
            return;
        }
        int version = session.Version;
        _ = LookAsync();

        async Task LookAsync()
        {
            bool scan;
            try
            {
                scan = await Task.Run(() => Enumerable.Range(0, Math.Min(10, session.PageCount))
                    .Any(p => session.Render.GetText(p).Letters.Count == 0 && Core.Ocr.OcrService.ImageCover(session.Render, p) > 0.5));
            }
            catch (Exception e) when (e is ObjectDisposedException or InvalidDataException) { return; }
            if (session != _session || version != session.Version) return;
            _scan = (session, version, scan);
            if (scan) UpdatePanel();
        }
    }

    private void BuildToolsPanel(StackPanel panel)
    {
        AddScanNotice(panel);
        if (_tool == Tool.EditText)
        {
            panel.Children.Add(Heading(T("Editar la página")));
            panel.Children.Add(Muted(T("Clic en un texto para cambiarlo. Arrastra por un hueco para elegir varios textos; con Ctrl, también recuadros, líneas e imágenes.")));
            var outlines = new CheckBox { Content = T("Mostrar los recuadros"), IsChecked = PageView.Outlines, FontSize = 13 };
            ToolTip.SetTip(outlines, T("Sin ellos se lee mejor y se edita igual: se marca lo que hay bajo el ratón"));
            outlines.IsCheckedChanged += (_, _) => ShowOutlines(outlines.IsChecked == true);
            panel.Children.Add(outlines);
        }
        else if (_session is { CanModify: true }) panel.Children.Add(WideButton(Icons.EditText, T("Editar texto e imágenes"), () => SetTool(Tool.EditText)));
        if (_fields.Any(f => f.Fillable) && _tool != Tool.EditText)
        {
            panel.Children.Add(Heading(T("Formulario")));
            panel.Children.Add(Muted(T("Clic en una casilla para rellenarla; Tab pasa a la siguiente.")));
            var tint = new CheckBox { Content = T("Resaltar las casillas"), IsChecked = _prefs.FieldHighlight, FontSize = 13 };
            tint.IsCheckedChanged += (_, _) => { _prefs.FieldHighlight = tint.IsChecked == true; _prefs.Save(); foreach (PageView page in _pages) page.Redraw(); };
            panel.Children.Add(tint);
        }
        BuildKeptSection(panel);
        panel.Children.Add(Heading(T("Añadir")));
        if (_tickForm) panel.Children.Add(WideButton(Icons.Check, T("Marcar los cuadritos"), () => _ = PlaceAsync(OverlayKind.Check)));
        panel.Children.Add(ToolGrid(
            Put(Icons.Text, T("Texto"), OverlayKind.Text, Key.X), (Icons.Image, T("Imagen"), HintOf(OverlayKind.Image), Key.None, () => _ = AddImageAsync()), (Icons.Calendar, T("Fecha"), T("Escribe la fecha de hoy donde hagas clic."), Key.None, () => _ = AddDateAsync()),
            Put(Icons.Check, T("Sí"), OverlayKind.Check), Put(Icons.Cross, T("No"), OverlayKind.Cross), Put(Icons.Dot, T("Punto"), OverlayKind.Dot),
            Put(Icons.Rectangle, T("Rectángulo"), OverlayKind.Rectangle), Put(Icons.Ellipse, T("Elipse"), OverlayKind.Ellipse), (Icons.Stamp, T("Sello"), HintOf(OverlayKind.Stamp), Key.K, () => _ = AddStampAsync()),
            Put(Icons.Line, T("Línea"), OverlayKind.Line), Put(Icons.Arrow, T("Flecha"), OverlayKind.Arrow), Put(Icons.Ink, T("Dibujo"), OverlayKind.Ink)));
        panel.Children.Add(Heading(T("Comentar")));
        panel.Children.Add(ToolGrid(
            Put(Icons.Highlight, T("Resaltar"), OverlayKind.Highlight, Key.U), Put(Icons.Underline, T("Subrayar"), OverlayKind.Underline),
            Put(Icons.Strike, T("Tachar", "texto"), OverlayKind.StrikeOut), Put(Icons.Note, T("Nota"), OverlayKind.Note, Key.S)));
        panel.Children.Add(Heading(T("Firmar")));
        foreach (SavedSignature s in _prefs.Signatures.Take(3))
        {
            var use = new Button { Content = SignatureThumb(s, 170, 44), Background = Paleta.ChromeAlt, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            ToolTip.SetTip(use, T("Poner esta firma en la página"));
            use.Click += (_, _) => _ = PlaceSignatureAsync(s);
            panel.Children.Add(new DockPanel { Children = { Docked(ToolButton(Icons.Close, T("Olvidar esta firma"), () => _ = ForgetSignatureAsync(s)), Dock.Left), use } });
        }
        panel.Children.Add(WideButton(Icons.Signature, _prefs.Signatures.Count > 0 ? T("Otra firma manuscrita…") : T("Firma manuscrita…"), () => _ = NewSignatureAsync()));
        panel.Children.Add(WideButton(Icons.Certificate, T("Firmar con certificado…"), () => _ = SignWithCertificateAsync()));
        if (_session is { IsSigned: true }) panel.Children.Add(WideButton(Icons.Info, T("Comprobar las firmas"), () => _ = CheckSignaturesAsync()));

        var comments = _items.Where(IsComment).ToList();
        if (comments.Count == 0) return;
        panel.Children.Add(Heading(T($"Comentarios ({comments.Count})")));
        foreach (OverlayItem item in comments.Take(FewComments))
        {
            var button = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Background = Paleta.ChromeAlt, Padding = new Thickness(10, 6), Content = CommentCard(item) };
            button.Click += (_, _) => GoToItem(item);
            panel.Children.Add(button);
        }
        if (comments.Count > FewComments) panel.Children.Add(WideButton(Icons.Note, T($"Ver los {comments.Count} en la lista"), () => ShowSide(Side.Comments)));
    }

    private static bool IsComment(OverlayItem i) => i.Spec is { IsComment: true } || i.Subtype is "Text" or "Highlight" or "Underline" or "StrikeOut" or "Squiggly" or "FileAttachment" || i.Contents.Length > 0 && i.Spec is { IsMeasure: false, Kind: not (OverlayKind.Text or OverlayKind.Stamp or OverlayKind.Number or OverlayKind.Image) };

    /// <summary>Lo que hay debajo de una marca sin comentario, para reconocerla en la lista.</summary>
    private string MarkedText(OverlayItem item)
    {
        if (_session?.TextIfLoaded(item.PageIndex) is not { } text) return T("(sin comentario)");
        PdfContentBounds b = item.Bounds;
        string inside = string.Concat(text.Letters.Where(l => l.HasBox && (l.Left + l.Right) / 2 >= b.Left && (l.Left + l.Right) / 2 <= b.Right && (l.Bottom + l.Top) / 2 >= b.Bottom && (l.Bottom + l.Top) / 2 <= b.Top).Take(120).Select(l => l.Text));
        return inside.Trim().Length > 0 ? $"«{inside.Trim()}»" : T("(sin comentario)");
    }

    /// <summary>Tres botones por fila. Un nombre largo («Unterstreichen») se encoge hasta que cabe.</summary>
    private Control ToolGrid(params (string Icon, string Text, Action Action)[] tools) => ToolGrid([.. tools.Select(t => (t.Icon, t.Text, "", Key.None, t.Action))]);

    private Control ToolGrid(params (string Icon, string Text, string Hint, Key Letter, Action Action)[] tools)
    {
        var grid = new UniformGrid { Columns = 3 };
        foreach (var (icon, text, hint, letter, action) in tools)
        {
            var button = new Button
            {
                Content = new StackPanel { Spacing = 4, Children = { Icons.Make(icon, 18), new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = new Label { Text = text, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Paleta.TextMain } } } },
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Background = Paleta.ChromeAlt, Padding = new Thickness(2, 7), Margin = new Thickness(2)
            };
            button.Click += (_, _) => action();
            // A la izquierda del panel: encima taparía los botones de al lado.
            if (hint.Length > 0)
            {
                ToolTip.SetTip(button, HintBox(letter != Key.None && _prefs.LetterTools ? $"{text} · {letter}" : text, hint));
                ToolTip.SetPlacement(button, PlacementMode.Left);
                // Desde el borde del panel, no desde el botón: los de las otras columnas siguen a la vista.
                button.PointerEntered += (_, _) => ToolTip.SetHorizontalOffset(button, -button.Bounds.X - 14);
                Avalonia.Automation.AutomationProperties.SetHelpText(button, Keyboard.Say(hint));
            }
            Avalonia.Automation.AutomationProperties.SetName(button, text);
            grid.Children.Add(button);
        }
        return grid;
    }

    private void BuildLockedPanel(StackPanel panel, DocumentSession session)
    {
        panel.Children.Add(Heading(T("PDF protegido")));
        panel.Children.Add(Muted((session.CanFill ? T("Su autor no permite modificarlo, pero sí rellenar sus casillas. Se puede leer") : T("Su autor no permite modificarlo. Se puede leer")) + (session.CanCopy ? T(", copiar su texto") : "") + (session.CanPrint ? T(" e imprimir.") : ".")));
        panel.Children.Add(WideButton(Icons.Tools, T("Escribir la contraseña…"), () => _ = UnlockAsync(session)));
    }

    /// <summary>Con la contraseña de permisos se quitan los límites. Si se podía rellenar, sin volver a abrirlo: lo rellenado se queda como está.</summary>
    private async Task UnlockAsync(DocumentSession session)
    {
        if (!session.CanFill) { if (session.FilePath is { } path) await AskPasswordAsync(path, false); return; }
        if (!await CommitAllAsync() || session != _session) return;
        for (bool again = false; ; again = true)
        {
            string? password = await PasswordForAsync(session.DisplayName, again);
            if (password is null || session != _session) return;
            if (session.Unlock(password)) break;
        }
        SetStatus(T("Ya no tiene límites: se puede modificar."));
    }

    // ───────────────────────── Acciones sueltas ─────────────────────────

    /// <param name="below">Lo que se escribe debajo de la imagen.</param>
    private async Task AddImageAsync(string? path = null, string below = "")
    {
        if (_session is null) { SetStatus(T("Abre antes un PDF.")); return; }
        if (path is null)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Añadir una imagen"), FileTypeFilter = [ImageFiles] });
            if (files.Count == 0 || (path = files[0].TryGetLocalPath()) is null) return;
        }
        try
        {
            string file = path;
            var (image, aspect) = await Task.Run(() => Pictures.ForPdf(file));
            await PlaceAsync(OverlayKind.Image, new OverlaySpec { Kind = OverlayKind.Image, Text = below }, image, aspect / OverlayService.CaptionGrowth(below));
            if (_placing != OverlayKind.Image || below.Length > 0) return;
            var small = await Task.Run(() => Pictures.Small(file));
            // Entretanto se ha podido coger otra herramienta: la miniatura no es suya.
            if (_placing == OverlayKind.Image && _placingImage == image) _ghost = small is null ? null : new Image { Source = small };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { SetStatus(T($"No se pudo abrir la imagen: {Reason.Of(e)}"), Paleta.Bad); }
    }

    /// <summary>La fecha se coloca de un clic, con el estilo del texto.</summary>
    private Task AddDateAsync() => PlaceTextAsync(Day(DateTime.Now));

    private async Task PlaceTextAsync(string text)
    {
        OverlaySpec spec = _prefs.Default(OverlayKind.Text) with { Text = text };
        await PlaceAsync(OverlayKind.Text, spec);
        SetStatus(T($"Haz clic donde quieras poner «{text}»."));
    }

    private static readonly string[] StampTexts = ["APROBADO", "REVISADO", "PAGADO", "BORRADOR", "CONFIDENCIAL", "COPIA", "RECIBIDO", "URGENTE", "NO VÁLIDO"];

    private async Task AddStampAsync()
    {
        if (_session is null) { SetStatus(T("Abre antes un PDF.")); return; }
        // Los propios, los primeros. Una imagen se reconoce por estar en la carpeta de los sellos.
        List<string> all = [.. _prefs.Stamps, .. StampTexts];
        static string? Picture(string stamp) => Path.Combine(Preferences.StampsFolder, Path.GetFileName(stamp)) is var file && stamp.EndsWith(".png", StringComparison.Ordinal) && File.Exists(file) ? file : null;
        var list = new ListBox { Height = Dialogs.Room(this, 230, 330), SelectedIndex = 0 };
        var forget = new Button { Content = T("Quitar de la lista"), IsEnabled = false };
        void Fill(int chosen)
        {
            list.Items.Clear();
            foreach (string stamp in all)
                list.Items.Add(new ListBoxItem { Tag = stamp, Content = Picture(stamp) is { } file
                    ? new Image { Source = new Avalonia.Media.Imaging.Bitmap(file), Height = 34, HorizontalAlignment = HorizontalAlignment.Left } : new TextBlock { Text = stamp } });
            list.SelectedIndex = Math.Clamp(chosen, 0, all.Count - 1);
        }
        list.SelectionChanged += (_, _) => forget.IsEnabled = list.SelectedIndex >= 0 && list.SelectedIndex < _prefs.Stamps.Count;
        forget.Click += (_, _) =>
        {
            int at = list.SelectedIndex;
            if (at < 0 || at >= _prefs.Stamps.Count) return;
            _prefs.Stamps.RemoveAt(at);
            _prefs.Save();
            all.RemoveAt(at);
            Fill(at);
        };
        var add = new Button { Content = T("Añadir una imagen…") };
        add.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Imagen del sello"), FileTypeFilter = [ImageFiles] });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path && KeepStampPicture(path) is { } kept) { all.Insert(0, kept); Fill(0); }
        };
        Fill(0);
        var own = new TextBox { PlaceholderText = T("O escribe el tuyo: se guarda para otra vez"), MaxLength = 60 };
        CheckBox Below(char what, string text) => new() { Content = text, IsChecked = _prefs.StampBelow.Contains(what), FontSize = 13, MinHeight = 28 };
        CheckBox name = Below('n', T("Mi nombre")), date = Below('f', T("La fecha")), hour = Below('h', T("La hora")), file = Below('d', T("El nombre del fichero"));
        var form = new StackPanel { Spacing = 10, Children = { list, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, forget } }, own,
            new TextBlock { Text = T("Debajo, en pequeño:"), FontSize = 12.5, Foreground = Paleta.TextMain }, new WrapPanel { ItemSpacing = 14, Children = { name, date, hour, file } } } };
        if (!await Dialogs.FormAsync(this, T("Sello"), 380, form, T("Poner sello"))) return;
        string text = own.Text?.Trim() ?? "";
        if (text.Length > 0) { if (!all.Contains(text)) KeepStamp(text); }
        else text = (list.SelectedItem as ListBoxItem)?.Tag as string ?? StampTexts[0];
        string kept = string.Concat(new[] { (name, "n"), (date, "f"), (hour, "h"), (file, "d") }.Where(c => c.Item1.IsChecked == true).Select(c => c.Item2));
        if (kept != _prefs.StampBelow) { _prefs.StampBelow = kept; _prefs.Save(); }
        DateTime now = DateTime.Now;
        string when = string.Join(" ", new[] { kept.Contains('f') ? Day(now) : "", kept.Contains('h') ? now.ToString("t", Texts.Culture) : "" }.Where(s => s.Length > 0));
        string below = string.Join("\n", new[] { string.Join(" · ", new[] { kept.Contains('n') ? AuthorName : "", when }.Where(s => s.Length > 0)), kept.Contains('d') && _session?.FilePath is { } path ? Path.GetFileName(path) : "" }.Where(s => s.Length > 0));
        if (Picture(text) is { } image) { await AddImageAsync(image, below); return; }
        if (below.Length > 0) text += "\n" + below;
        await PlaceAsync(OverlayKind.Stamp, _prefs.Default(OverlayKind.Stamp) with { Text = text });
    }

    private void KeepStamp(string stamp)
    {
        _prefs.Stamps.Insert(0, stamp);
        if (_prefs.Stamps.Count > 30) _prefs.Stamps.RemoveRange(30, _prefs.Stamps.Count - 30);
        _prefs.Save();
    }

    /// <summary>Guarda una copia de la imagen con los datos de la app: el original puede moverse o borrarse.</summary>
    private string? KeepStampPicture(string path)
    {
        try
        {
            using SkiaSharp.SKBitmap picture = Pictures.Load(path);
            Directory.CreateDirectory(Preferences.StampsFolder);
            string name = $"{Guid.NewGuid():N}.png";
            using (FileStream file = File.Create(Path.Combine(Preferences.StampsFolder, name))) picture.Encode(file, SkiaSharp.SKEncodedImageFormat.Png, 100);
            KeepStamp(name);
            return name;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { SetStatus(T($"No se puede usar esa imagen: {Reason.Of(e)}"), Paleta.Bad); return null; }
    }

    private async Task ForgetSignatureAsync(SavedSignature s)
    {
        if (await Dialogs.AskAsync(this, T("Olvidar la firma"), T("Se borra de este equipo. Los PDF donde ya la hayas puesto no cambian."), T("Olvidarla"), T("Cancelar")) == T("Olvidarla")) DeleteSignature(s);
    }

    private async Task AskPasswordAsync(string path, bool again)
    {
        if (await PasswordForAsync(Path.GetFileName(path), again) is { } password) LoadFile(path, password);
    }

    private Task<string?> PasswordForAsync(string name, bool again) =>
        Dialogs.AskTextAsync(this, T("PDF protegido"), (again ? T("Esa contraseña no es correcta. ") : "") + T($"Escribe la contraseña de «{name}»."), secret: true);

    /// <summary>Guardar un PDF que tenía contraseña lo deja sin ella: se avisa una vez.</summary>
    private async Task<bool> ConfirmUnprotectAsync()
    {
        if (_session is { Limited: true } limited) return await KeepLimitsAsync(limited);
        if (_session is not { LosesPassword: true } || _unprotectAccepted || Silent) return true;
        return await KeepPasswordAsync(_session);
    }

    /// <summary>Lo normal es que siga con su contraseña; quitársela es lo que hay que pedir. Se pregunta una vez.</summary>
    private async Task<bool> KeepPasswordAsync(DocumentSession session)
    {
        string same = T("Con la misma contraseña"), none = T("Sin contraseña");
        string answer = await Dialogs.AskAsync(this, T("Este PDF tiene contraseña"), T("Puede seguir con la que has escrito para abrirlo, o quedarse sin ninguna: entonces podrá abrirlo cualquiera.")
            + (session.OtherMayOpen ? "\n\n" + T("Si tenía otra contraseña solo para abrirlo, esa dejará de valer: se abrirá con la que has escrito.") : ""), same, none, T("Cancelar"));
        if (answer == same) session.KeepPassword();
        else if (answer == none) _unprotectAccepted = true;
        return answer == same || answer == none;
    }

    /// <summary>Su autor le puso límites y no se ha dado su contraseña: lo que se guarde los lleva también. Se dice una vez.</summary>
    private async Task<bool> KeepLimitsAsync(DocumentSession session)
    {
        if (!Silent && !await YesAsync(T("Se guarda con sus límites"), T("El autor de este PDF limitó lo que se puede hacer con él, y lo que guardes llevará los mismos límites. Su contraseña de permisos dejará de valer en el fichero nuevo: si la sabes, quítaselos antes en Herramientas › Quitar la contraseña."), T("Guardar con sus límites"), T("Cancelar"))) return false;
        session.KeepLimits();
        return true;
    }

    /// <summary>Lo mismo para lo que se saca del documento: páginas sueltas, una copia, el correo o el firmado.</summary>
    private async Task<bool> UnprotectedOutAsync(DocumentSession session, string what) => session.Limited ? await KeepLimitsAsync(session) : !session.LosesPassword || _unprotectAccepted || Silent
        || await KeepPasswordAsync(session);

    /// <summary>Si no se ha podido rehacer limpio, lo borrado sigue dentro: quien lo recibe podría recuperarlo.</summary>
    private async Task<bool> StillInsideAsync(DocumentSession session, string yes) => session.NotCleanBecause is not { } why || Silent
        || await YesAsync(T("Lo borrado sigue dentro"), T($"No se ha podido rehacer el fichero limpio ({why}), así que lo que has borrado o cambiado sigue dentro, aunque no se vea."), yes, T("Cancelar"));

    private async Task ShowPropertiesAsync()
    {
        if (_session is not { } session) { SetStatus(T("Abre antes un PDF.")); return; }
        await ShowRowsAsync(T("Propiedades del documento"), await Task.Run(() => DocumentProperties(session)));
    }

    private Task ShowRowsAsync(string title, IReadOnlyList<(string Name, string Value)> rows) => Dialogs.FormAsync(this, title, 520, Rows(rows), T("Cerrar"));

    private static Grid Rows(IReadOnlyList<(string Name, string Value)> rows)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        foreach (var (name, value) in rows)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new Label { Text = name, Foreground = Paleta.TextMuted, Margin = new Thickness(0, 4, 18, 4) };
            var text = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMain, Margin = new Thickness(0, 4) };
            Grid.SetRow(label, row);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            grid.Children.Add(label);
            grid.Children.Add(text);
        }
        return grid;
    }

    private static List<(string Name, string Value)> DocumentProperties(DocumentSession session)
    {
        var rows = new List<(string, string)> { (T("Fichero"), session.FilePath ?? session.DisplayName) };
        long size = session.FilePath is { } path && File.Exists(path) ? new FileInfo(path).Length : session.Bytes.Length;
        rows.Add((T("Tamaño"), size > 1 << 20 ? $"{size / 1048576.0:0.0} MB" : $"{size / 1024.0:0} KB"));
        var (w, h) = session.Render.GetGeometry(0).Displayed;
        rows.Add((T("Páginas"), T($"{session.PageCount} · la primera, de {PageInfo.Size(w, h)}")));
        if (session.PageCount <= 400)
        {
            var all = Enumerable.Range(0, session.PageCount).Select(p => session.Render.GetText(p)).Select(t => t.Copy(0, t.Letters.Count - 1)).ToList();
            rows.Add((T("Palabras"), T($"{all.Sum(t => t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit))):N0} · {all.Sum(t => t.Count(c => !char.IsWhiteSpace(c))):N0} caracteres sin espacios")));
        }
        rows.Add((T("Versión"), "PDF " + System.Text.Encoding.ASCII.GetString(session.Bytes, 5, 3)));
        rows.Add((T("Firma digital"), session.IsSigned ? T("Sí (sin comprobar: Firmar › Comprobar las firmas del documento)") : T("No")));
        rows.Add((T("Contraseña"), session.HasPassword ? session.CanModify ? T("Sí") : T("Sí, y no permite modificarlo") : T("No")));
        if (!session.CanModify) return rows;
        try
        {
            // Las letras: las que no van dentro se ven con otra en un equipo que no las tenga.
            var fonts = new SortedDictionary<string, bool>(StringComparer.CurrentCultureIgnoreCase);
            for (int page = 0; page < Math.Min(session.PageCount, 200); page++)
                lock (session.EngineLock)
                    foreach (var (name, inside) in CalioPdf.Core.Documents.PageInfo.Fonts(session.Engine, page)) fonts[name] = inside && fonts.GetValueOrDefault(name, true);
            if (fonts.Count > 0) rows.Add((T("Letras"), string.Join("\n", fonts.Take(30).Select(f => (Name: f.Key.Length > 100 ? f.Key[..100] + "…" : f.Key, f.Value)).Select(f => f.Value ? f.Name : T($"{f.Name} (no va dentro)"))) + (fonts.Count > 30 ? T($"\n… y {fonts.Count - 30} más") : "")));
            lock (session.EngineLock)
            {
                PdfDocument document = session.Engine;
                if (PdfAccess.Get(document, document.Trailer, "Info") is PdfDictionary info)
                    foreach (var (key, name) in new[] { ("Title", T("Título")), ("Author", T("Autor")), ("Subject", T("Asunto")), ("Keywords", T("Palabras clave")), ("Creator", T("Creado con")), ("Producer", T("Generado por")), ("CreationDate", T("Creado")), ("ModDate", T("Modificado")) })
                        if (PdfAccess.ReadText(PdfAccess.Get(document, info, key)) is { Length: > 0 } whole && (whole.Length > 2000 ? whole[..2000] + "…" : whole) is var value)
                            rows.Add((name, key.EndsWith("Date", StringComparison.Ordinal) ? OverlayService.ReadDate(value) is { } at ? DayAndTime(at) : value : value));
            }
        }
        catch (Exception e) when (CalioPdf.Core.Editing.TextEditService.IsEngineRefusal(e)) { }
        return rows;
    }
}

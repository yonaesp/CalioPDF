using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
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
    private const string LockedMessage = "El autor de este PDF no permite modificarlo. Hace falta su contraseña de permisos.";
    private bool _testing;
    private bool _unprotectAccepted;
    private string? _signTo;
    private readonly MenuItem _recentMenu = new() { Header = "Abrir _reciente" };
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
            SetStatus($"«{Path.GetFileName(path)}» ya no está donde estaba.", Paleta.Bad);
            return;
        }
        await OpenFileAsync(path);
        await Task.CompletedTask;
    }

    private void RefreshRecent()
    {
        _recentMenu.Items.Clear();
        _recentList.Children.Clear();
        foreach (string path in _prefs.Recent)
        {
            string target = path;
            var item = Item(Path.GetFileName(path).Replace("_", "__"), "", () => _ = OpenPathAsync(target));
            ToolTip.SetTip(item, path);
            _recentMenu.Items.Add(item);
            if (_recentList.Children.Count < 6) _recentList.Children.Add(RecentRow(target));
        }
        _recentTitle.IsVisible = _recentMenu.IsEnabled = _prefs.Recent.Count > 0;
    }

    // ───────────────────────── Menú y barra ─────────────────────────

    private Control BuildMenu()
    {
        var menu = _menuBar = new Menu { Background = Paleta.Chrome, Padding = new Thickness(4, 0), FontSize = 13 };
        menu.Items.Add(MenuGroup("_Archivo",
            MenuGroup("_Nuevo", [.. ToolItems("Crear"), Item("Desde lo copiado", "", () => _ = NewFromClipboardAsync())]),
            Item("_Abrir…", "Ctrl+O", OpenFileDialog),
            _recentMenu,
            Item("_Guardar", "Ctrl+S", () => _ = SaveAsync(false)),
            Item("Guardar _como…", "Ctrl+Shift+S", () => _ = SaveAsync(true)),
            new Separator(),
            Item("Co_mbinar archivos…", "", () => _ = CombineFilesAsync()),
            MenuGroup("Con_vertir", ToolItems("Convertir")),
            Item("_Varias acciones seguidas…", "", () => _ = RunBatchAsync()),
            Item(T("Carpeta _vigilada…"), "", () => _ = WatchFormAsync()),
            new Separator(),
            Item("_Imprimir…", "Ctrl+P", () => _ = PrintAsync()),
            Item("_Escanear…", "", () => _ = ScanAsync()),
            Item("Enviar por co_rreo…", "", () => _ = SendByMailAsync()),
            new Separator(),
            Item("_Propiedades…", "", () => _ = ShowPropertiesAsync()),
            Item("_Cerrar documento", "Ctrl+W", () => _ = CloseDocumentAsync()),
            Item("_Salir", "Alt+F4", Close)));
        menu.Items.Add(MenuGroup("_Edición",
            Item("_Deshacer", "Ctrl+Z", Undo),
            Item("_Rehacer", "Ctrl+Y", Redo),
            new Separator(),
            Item("_Buscar…", "Ctrl+F", ShowSearch),
            Item("_Reemplazar…", "Ctrl+H", () => ShowReplace(true)),
            Item("Buscar en _varios PDF…", "Ctrl+Shift+F", () => _ = SearchFolderAsync()),
            Item("_Seleccionar todo el texto de la página", "Ctrl+A", () => { if (_pages.Count > 0) { SetTool(Tool.Select); _ = SelectPageTextAsync(_pages[CurrentPage()]); } }),
            new Separator(),
            Item("_Instantánea: copiar una zona como imagen", "", () => _ = SnapshotAsync(false)),
            Item(T("Copiar el te_xto de una zona"), "", () => _ = SnapshotAsync(true)),
            new Separator(),
            Item("_Editar texto e imágenes", "", () => SetTool(Tool.EditText)),
            Item("_Organizar páginas", "", () => SetTool(Tool.Organize)),
            new Separator(),
            Item("_Preferencias…", "Ctrl+K", () => _ = ShowPreferencesAsync())));
        menu.Items.Add(MenuGroup("_Página", [.. PageItems(CurrentPage, null)]));
        menu.Items.Add(MenuGroup("A_ñadir", AddItems()));
        menu.Items.Add(MenuGroup("_Comentar", CommentItems()));
        menu.Items.Add(MenuGroup("_Herramientas",
            Item("_Todas las herramientas…", "Ctrl+T", ShowTools), new Separator(),
            ToolGroupMenu("Marcas y numeración"), ToolGroupMenu("Páginas"), ToolGroupMenu("Proteger"), ToolGroupMenu("Optimizar"), ToolGroupMenu("Documento")));
        menu.Items.Add(MenuGroup("_Firmar",
            Item("_Firma manuscrita nueva…", "", () => _ = NewSignatureAsync()),
            Item("Firmar con _certificado…", "", () => _ = SignWithCertificateAsync()),
            Item("Comprobar las firmas del documento", "", () => _ = CheckSignaturesAsync())));
        menu.Items.Add(MenuGroup("_Ver",
            Item("_Acercar", "Ctrl++", () => StepZoom(+1)),
            Item("A_lejar", "Ctrl+-", () => StepZoom(-1)),
            Item("_Tamaño real", "Ctrl+1", () => ApplyZoom(1)),
            Item("Ajustar al _ancho", "Ctrl+2", () => FitTo(wholePage: false)),
            Item("Ajustar la _página entera", "Ctrl+0", () => FitTo(wholePage: true)),
            new Separator(),
            TwoPagesItem(), _secondMenu,
            Item("_Panel lateral", "F4", ToggleSide),
            Item("_Marcadores", "", () => ShowSide(Side.Bookmarks)),
            Item("_Ir a la página…", "Ctrl+G", FocusPageBox),
            Item("Vista an_terior", "Alt+Left", () => StepView(back: true)),
            Item("Vista si_guiente", "Alt+Right", () => StepView(back: false)),
            new Separator(),
            OutlinesItem(), RulersItem(), GridItem(), LoupeItem(), NightItem(),
            Item("Leer en _voz alta", "", () => _ = ReadAloudAsync()),
            Item("Pantalla _completa", "F11", ToggleFullScreen)));
        MenuItem help = MenuGroup("Ay_uda", Item("_Guía", "F1", () => ShowGuide()), Item("A_tajos de teclado", "", ShowKeys), new Separator(), Item($"_Acerca de {Brand.Name}", "", () => _ = ShowAboutAsync()));
        if (CalioPdf.App.Windows.VirtualPrinter.Available) help.Items.Insert(3, Item($"Impresora «{Brand.Name}»…", "", () => _ = SetPrinterAsync()));
        // Encima de «Acerca de», que va siempre la última.
        help.Items.Insert(help.Items.Count - 1, Item("_Sugerencias y fallos…", "", () => _ = ShowReportAsync()));
        foreach (Control item in UpdateItems()) help.Items.Insert(help.Items.Count - 1, item);
        menu.Items.Add(help);
        return new Border { Child = menu, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    private MenuItem ToolGroupMenu(string group) => MenuGroup(group, ToolItems(group));

    private Control[] ToolItems(string group) =>
        [.. CalioPdf.Core.Tools.ToolCatalog.All.Where(t => t.Group == group)
            .Select(t => (Control)IconItem(Icons.Find(t.Icon), t.Name + (t.Fields.Count > 0 ? "…" : ""), () => { if (_session is null && !t.Creates) SetStatus("Abre antes un PDF."); else _ = OpenToolAsync(t); }))];

    private Control[] AddItems() =>
    [
        IconItem(Icons.Text, "Texto", () => _ = PlaceAsync(OverlayKind.Text)),
        IconItem(Icons.Image, "Imagen…", () => _ = AddImageAsync()),
        new Separator(),
        IconItem(Icons.Rectangle, "Rectángulo", () => _ = PlaceAsync(OverlayKind.Rectangle)),
        IconItem(Icons.Ellipse, "Elipse", () => _ = PlaceAsync(OverlayKind.Ellipse)),
        IconItem(Icons.Line, "Línea", () => _ = PlaceAsync(OverlayKind.Line)),
        IconItem(Icons.Arrow, "Flecha", () => _ = PlaceAsync(OverlayKind.Arrow)),
        new Separator(),
        IconItem(Icons.Check, "Marca de verificación", () => _ = PlaceAsync(OverlayKind.Check)),
        IconItem(Icons.Cross, "Cruz", () => _ = PlaceAsync(OverlayKind.Cross)),
        IconItem(Icons.Dot, "Punto", () => _ = PlaceAsync(OverlayKind.Dot)),
        new Separator(),
        IconItem(Icons.Calendar, "Fecha de hoy", () => _ = AddDateAsync()),
        IconItem(Icons.Stamp, "Sello…", () => _ = AddStampAsync())
    ];

    private Control[] CommentItems() =>
    [
        IconItem(Icons.Highlight, "Resaltar", () => _ = PlaceAsync(OverlayKind.Highlight)),
        IconItem(Icons.Underline, "Subrayar", () => _ = PlaceAsync(OverlayKind.Underline)),
        IconItem(Icons.Strike, "Tachar", () => _ = PlaceAsync(OverlayKind.StrikeOut)),
        IconItem(Icons.Squiggle, "Subrayado ondulado", () => _ = PlaceAsync(OverlayKind.Squiggly)),
        new Separator(),
        IconItem(Icons.Note, "Nota", () => _ = PlaceAsync(OverlayKind.Note)),
        IconItem(Icons.Callout, "Llamada", () => _ = PlaceAsync(OverlayKind.Callout)),
        IconItem(Icons.Attach, "Fichero adjunto…", () => _ = AttachHereAsync()),
        new Separator(),
        IconItem(Icons.Ink, "Dibujar a mano", () => _ = PlaceAsync(OverlayKind.Ink)),
        IconItem(Icons.Eraser, "Goma", () => _ = StartErasingAsync()),
        IconItem(Icons.Cloud, "Nube", () => _ = PlaceAsync(OverlayKind.Cloud)),
        IconItem(Icons.Polygon, "Polígono", () => _ = PlaceAsync(OverlayKind.Polygon)),
        IconItem(Icons.PolyLine, "Línea quebrada", () => _ = PlaceAsync(OverlayKind.PolyLine)),
        new Separator(),
        IconItem(Icons.Ruler, "Medir una distancia", () => _ = PlaceAsync(OverlayKind.Distance)),
        IconItem(Icons.PolyLine, "Medir un perímetro", () => _ = PlaceAsync(OverlayKind.Perimeter)),
        IconItem(Icons.Polygon, "Medir un área", () => _ = PlaceAsync(OverlayKind.Area)),
        IconItem(Icons.Angle, T("Medir un ángulo"), () => _ = PlaceAsync(OverlayKind.Angle)),
        IconItem(Icons.Tools, "Escala para medir…", () => _ = AskScaleAsync()),
        new Separator(),
        IconItem(Icons.Import, "Añadir comentarios de otra copia…", () => _ = ImportCommentsAsync()),
        IconItem(Icons.Download, "Exportar los comentarios…", () => _ = ExportCommentsAsync())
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
        bar.Children.Add(ToolButton(Icons.Open, "Abrir (Ctrl+O)", OpenFileDialog));
        _saveButton = ToolButton(Icons.Save, "Guardar (Ctrl+S)", () => _ = SaveAsync(false));
        bar.Children.Add(_saveButton);
        bar.Children.Add(Sep());
        _undoButton = ToolButton(Icons.Undo, "Deshacer (Ctrl+Z)", Undo);
        _redoButton = ToolButton(Icons.Redo, "Rehacer (Ctrl+Y)", Redo);
        bar.Children.Add(_undoButton);
        bar.Children.Add(_redoButton);
        Border afterUndo = Sep(), afterPage = Sep(), afterZoom = Sep();
        bar.Children.Add(afterUndo);
        bar.Children.Add(ToolButton(Icons.Sidebar, "Páginas y marcadores (F4)", ToggleSide));
        var pageBox = BuildPageBox();
        bar.Children.Add(pageBox);
        bar.Children.Add(afterPage);
        Button zoomOut = ToolButton(Icons.ZoomOut, "Alejar (Ctrl+-)", () => StepZoom(-1)), zoomIn = ToolButton(Icons.ZoomIn, "Acercar (Ctrl++)", () => StepZoom(+1));
        bar.Children.Add(zoomOut);
        bar.Children.Add(_zoomBox);
        bar.Children.Add(zoomIn);
        bar.Children.Add(afterZoom);
        var pointer = ToolToggle(Tool.Select, Icons.Pointer, "Seleccionar texto y objetos");
        var hand = ToolToggle(Tool.Hand, Icons.Hand, "Mano: arrastra para moverte. Con otra herramienta, arrastra con la rueda pulsada");
        bar.Children.Add(pointer);
        bar.Children.Add(hand);
        bar.Children.Add(ToolToggle(Tool.EditText, Icons.EditText, "Editar el texto y las imágenes de la página", "Editar"));
        bar.Children.Add(DropButton(Icons.Text, "Añadir", "Añadir texto, imágenes, formas y marcas", AddItems));
        bar.Children.Add(DropButton(Icons.Note, "Comentar", "Resaltar, subrayar, notas y dibujo", CommentItems));
        bar.Children.Add(DropButton(Icons.Signature, "Firmar", "Firma manuscrita o con certificado", SignItems));
        var organize = ToolToggle(Tool.Organize, Icons.Pages, "Organizar páginas: girar, eliminar, mover, insertar, extraer y dividir", "Organizar");
        bar.Children.Add(organize);
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 2,
            Children =
            {
                DropButton(Icons.Export, "", "Convertir a Word, Excel, imagen, texto…", () => ToolItems("Convertir")),
                ToolButton(Icons.Search, "Buscar (Ctrl+F)", ShowSearch),
                ToolButton(Icons.Print, "Imprimir (Ctrl+P)", () => _ = PrintAsync()),
                AllToolsButton()
            }
        };
        (_barLeft, _barRight) = (bar, right);
        Control[] Name(string text) => [.. _toolLabels.Where(l => l.Text == text)];
        _barSteps.AddRange([Name("Herramientas"), Name("Organizar"), [zoomOut, zoomIn], [.. _toolLabels], [hand], [afterUndo, afterPage, afterZoom], [_redoButton], [organize], [_zoomBox], [pageBox], [pointer], [_undoButton]]);
        return new Border
        {
            Child = new DockPanel { Margin = new Thickness(8, 4), LastChildFill = false, Children = { Docked(right, Dock.Right), Docked(bar, Dock.Left) } },
            Background = Paleta.Chrome, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(0, 0, 0, 1)
        };
    }

    private Button AllToolsButton()
    {
        var label = new Label { Text = "Herramientas", VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        _toolLabels.Add(label);
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Icons.Make(Icons.Tools), label } },
            Background = Brushes.Transparent, Padding = new Thickness(8, 6), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(button, "Todas las herramientas (Ctrl+T)");
        button.Click += (_, _) => ShowTools();
        return button;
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
        items.Add(IconItem(Icons.Signature, "Firma manuscrita nueva…", () => _ = NewSignatureAsync()));
        items.Add(new Separator());
        items.Add(IconItem(Icons.Certificate, "Firmar con certificado…", () => _ = SignWithCertificateAsync()));
        items.Add(IconItem(Icons.Info, "Comprobar las firmas", () => _ = CheckSignaturesAsync()));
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
        _outlinesItem = new MenuItem { Header = "_Recuadros al editar", ToggleType = MenuItemToggleType.CheckBox, IsChecked = _prefs.ShowOutlines };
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
            panel.Children.Add(Heading("Es un escaneo"));
            panel.Children.Add(Muted("Sus páginas son fotos. Reconoce el texto para buscarlo, copiarlo o editarlo."));
            panel.Children.Add(WideButton(Icons.Find(tool.Icon), "Reconocer texto…", () => _ = OpenToolAsync(tool)));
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
            panel.Children.Add(Heading("Editar la página"));
            panel.Children.Add(Muted("Clic en un texto para cambiarlo. Arrastra por un hueco para elegir varios textos; con Ctrl, también recuadros, líneas e imágenes."));
            var outlines = new CheckBox { Content = "Mostrar los recuadros", IsChecked = PageView.Outlines, FontSize = 13 };
            ToolTip.SetTip(outlines, "Sin ellos se lee mejor y se edita igual: se marca lo que hay bajo el ratón");
            outlines.IsCheckedChanged += (_, _) => ShowOutlines(outlines.IsChecked == true);
            panel.Children.Add(outlines);
        }
        else if (_session is { CanModify: true }) panel.Children.Add(WideButton(Icons.EditText, "Editar texto e imágenes", () => SetTool(Tool.EditText)));
        if (_fields.Any(f => f.Fillable) && _tool != Tool.EditText)
        {
            panel.Children.Add(Heading("Formulario"));
            panel.Children.Add(Muted("Clic en una casilla para rellenarla; Tab pasa a la siguiente."));
            var tint = new CheckBox { Content = "Resaltar las casillas", IsChecked = _prefs.FieldHighlight, FontSize = 13 };
            tint.IsCheckedChanged += (_, _) => { _prefs.FieldHighlight = tint.IsChecked == true; _prefs.Save(); foreach (PageView page in _pages) page.Redraw(); };
            panel.Children.Add(tint);
        }
        panel.Children.Add(Heading("Añadir"));
        panel.Children.Add(ToolGrid(
            (Icons.Text, "Texto", () => _ = PlaceAsync(OverlayKind.Text)), (Icons.Image, "Imagen", () => _ = AddImageAsync()), (Icons.Calendar, "Fecha", () => _ = AddDateAsync()),
            (Icons.Check, "Sí", () => _ = PlaceAsync(OverlayKind.Check)), (Icons.Cross, "No", () => _ = PlaceAsync(OverlayKind.Cross)), (Icons.Dot, "Punto", () => _ = PlaceAsync(OverlayKind.Dot)),
            (Icons.Rectangle, "Rectángulo", () => _ = PlaceAsync(OverlayKind.Rectangle)), (Icons.Ellipse, "Elipse", () => _ = PlaceAsync(OverlayKind.Ellipse)), (Icons.Stamp, "Sello", () => _ = AddStampAsync()),
            (Icons.Line, "Línea", () => _ = PlaceAsync(OverlayKind.Line)), (Icons.Arrow, "Flecha", () => _ = PlaceAsync(OverlayKind.Arrow)), (Icons.Ink, "Dibujo", () => _ = PlaceAsync(OverlayKind.Ink))));
        panel.Children.Add(Heading("Comentar"));
        panel.Children.Add(ToolGrid(
            (Icons.Highlight, "Resaltar", () => _ = PlaceAsync(OverlayKind.Highlight)), (Icons.Underline, "Subrayar", () => _ = PlaceAsync(OverlayKind.Underline)),
            (Icons.Strike, "Tachar", () => _ = PlaceAsync(OverlayKind.StrikeOut)), (Icons.Note, "Nota", () => _ = PlaceAsync(OverlayKind.Note))));
        panel.Children.Add(Heading("Firmar"));
        foreach (SavedSignature s in _prefs.Signatures.Take(3))
        {
            var use = new Button { Content = SignatureThumb(s, 170, 44), Background = Paleta.ChromeAlt, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            ToolTip.SetTip(use, "Poner esta firma en la página");
            use.Click += (_, _) => _ = PlaceSignatureAsync(s);
            panel.Children.Add(new DockPanel { Children = { Docked(ToolButton(Icons.Close, "Olvidar esta firma", () => _ = ForgetSignatureAsync(s)), Dock.Left), use } });
        }
        panel.Children.Add(WideButton(Icons.Signature, _prefs.Signatures.Count > 0 ? "Otra firma manuscrita…" : "Firma manuscrita…", () => _ = NewSignatureAsync()));
        panel.Children.Add(WideButton(Icons.Certificate, "Firmar con certificado…", () => _ = SignWithCertificateAsync()));
        if (_session is { IsSigned: true }) panel.Children.Add(WideButton(Icons.Info, "Comprobar las firmas", () => _ = CheckSignaturesAsync()));

        var comments = _items.Where(IsComment).ToList();
        if (comments.Count == 0) return;
        panel.Children.Add(Heading($"Comentarios ({comments.Count})"));
        foreach (OverlayItem item in comments.Take(100))
        {
            string text = item.Contents.Trim();
            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Background = Paleta.ChromeAlt, Padding = new Thickness(10, 6),
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new Label { Text = $"{item.Label} · pág. {item.PageIndex + 1}" + (item.Author.Length > 0 ? $" · {item.Author}" : "") + (item.State != ReviewState.None ? $" · {StateName(item.State)}" : "") + (item.Replies.Count(r => r.State is null) is > 0 and var n ? n == 1 ? " · 1 respuesta" : $" · {n} respuestas" : ""), FontSize = 11, Foreground = Paleta.TextMuted, TextWrapping = TextWrapping.Wrap },
                        new Label { Text = text.Length > 0 ? text : MarkedText(item), FontSize = 12.5, Foreground = Paleta.TextMain, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis }
                    }
                }
            };
            button.Click += (_, _) => { PageView page = _pages[item.PageIndex]; ScrollTo(page, item.Bounds); if (_tool == Tool.Hand) SetTool(Tool.Select); Pick(page, item); };
            panel.Children.Add(button);
        }
    }

    private static bool IsComment(OverlayItem i) => i.Spec is { IsComment: true } || i.Subtype is "Text" or "Highlight" or "Underline" or "StrikeOut" or "Squiggly" or "FileAttachment" || i.Contents.Length > 0 && i.Spec is { IsMeasure: false, Kind: not (OverlayKind.Text or OverlayKind.Stamp) };

    /// <summary>Lo que hay debajo de una marca sin comentario, para reconocerla en la lista.</summary>
    private string MarkedText(OverlayItem item)
    {
        if (_session?.TextIfLoaded(item.PageIndex) is not { } text) return "(sin comentario)";
        PdfContentBounds b = item.Bounds;
        string inside = string.Concat(text.Letters.Where(l => l.HasBox && (l.Left + l.Right) / 2 >= b.Left && (l.Left + l.Right) / 2 <= b.Right && (l.Bottom + l.Top) / 2 >= b.Bottom && (l.Bottom + l.Top) / 2 <= b.Top).Take(120).Select(l => l.Text));
        return inside.Trim().Length > 0 ? $"«{inside.Trim()}»" : "(sin comentario)";
    }

    private static Control ToolGrid(params (string Icon, string Text, Action Action)[] tools)
    {
        var grid = new UniformGrid { Columns = 3 };
        foreach (var (icon, text, action) in tools)
        {
            var button = new Button
            {
                Content = new StackPanel { Spacing = 4, Children = { Icons.Make(icon, 18), new Label { Text = text, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Paleta.TextMain } } },
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Background = Paleta.ChromeAlt, Padding = new Thickness(2, 7), Margin = new Thickness(2)
            };
            button.Click += (_, _) => action();
            grid.Children.Add(button);
        }
        return grid;
    }

    private void BuildLockedPanel(StackPanel panel, DocumentSession session)
    {
        panel.Children.Add(Heading("PDF protegido"));
        panel.Children.Add(Muted("Su autor no permite modificarlo. Se puede leer" + (session.CanCopy ? ", copiar su texto" : "") + (session.CanPrint ? " e imprimir." : ".")));
        panel.Children.Add(WideButton(Icons.Tools, "Escribir la contraseña…", () => { if (session.FilePath is { } path) _ = AskPasswordAsync(path, false); }));
    }

    // ───────────────────────── Acciones sueltas ─────────────────────────

    private async Task AddImageAsync(string? path = null)
    {
        if (_session is null) { SetStatus("Abre antes un PDF."); return; }
        if (path is null)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Añadir una imagen", FileTypeFilter = [ImageFiles] });
            if (files.Count == 0 || (path = files[0].TryGetLocalPath()) is null) return;
        }
        try
        {
            string file = path;
            var (image, aspect) = await Task.Run(() => Pictures.ForPdf(file));
            await PlaceAsync(OverlayKind.Image, new OverlaySpec { Kind = OverlayKind.Image }, image, aspect);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { SetStatus($"No se pudo abrir la imagen: {Reason.Of(e)}", Paleta.Bad); }
    }

    /// <summary>La fecha se coloca de un clic, con el estilo del texto.</summary>
    private Task AddDateAsync() => PlaceTextAsync(DateTime.Now.ToString("dd/MM/yyyy"));

    private async Task PlaceTextAsync(string text)
    {
        OverlaySpec spec = _prefs.Default(OverlayKind.Text) with { Text = text };
        await PlaceAsync(OverlayKind.Text, spec);
        SetStatus($"Haz clic donde quieras poner «{text}».");
    }

    private static readonly string[] StampTexts = ["APROBADO", "REVISADO", "PAGADO", "BORRADOR", "CONFIDENCIAL", "COPIA", "RECIBIDO", "URGENTE", "NO VÁLIDO"];

    private async Task AddStampAsync()
    {
        if (_session is null) { SetStatus("Abre antes un PDF."); return; }
        // Los propios, los primeros. Una imagen se reconoce por estar en la carpeta de los sellos.
        List<string> all = [.. _prefs.Stamps, .. StampTexts];
        static string? Picture(string stamp) => Path.Combine(Preferences.StampsFolder, Path.GetFileName(stamp)) is var file && stamp.EndsWith(".png", StringComparison.Ordinal) && File.Exists(file) ? file : null;
        var list = new ListBox { Height = Dialogs.Room(this, 230, 330), SelectedIndex = 0 };
        var forget = new Button { Content = "Quitar de la lista", IsEnabled = false };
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
        var add = new Button { Content = "Añadir una imagen…" };
        add.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Imagen del sello", FileTypeFilter = [ImageFiles] });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path && KeepStampPicture(path) is { } kept) { all.Insert(0, kept); Fill(0); }
        };
        Fill(0);
        var own = new TextBox { PlaceholderText = "O escribe el tuyo: se guarda para otra vez", MaxLength = 60 };
        var date = new CheckBox { Content = "Con la fecha de hoy debajo" };
        var name = new CheckBox { Content = "Con mi nombre debajo" };
        var form = new StackPanel { Spacing = 10, Children = { list, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, forget } }, own, date, name } };
        if (!await Dialogs.FormAsync(this, "Sello", 380, form, "Poner sello")) return;
        string text = own.Text?.Trim() ?? "";
        if (text.Length > 0) { if (!all.Contains(text)) KeepStamp(text); }
        else text = (list.SelectedItem as ListBoxItem)?.Tag as string ?? StampTexts[0];
        if (Picture(text) is { } image) { await AddImageAsync(image); return; }
        string below = string.Join(" · ", new[] { name.IsChecked == true ? Environment.UserName : "", date.IsChecked == true ? DateTime.Now.ToString("dd/MM/yyyy") : "" }.Where(s => s.Length > 0));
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
        catch (Exception e) when (e is not OutOfMemoryException) { SetStatus($"No se puede usar esa imagen: {Reason.Of(e)}", Paleta.Bad); return null; }
    }

    private async Task ForgetSignatureAsync(SavedSignature s)
    {
        if (await Dialogs.AskAsync(this, "Olvidar la firma", "Se borra de este equipo. Los PDF donde ya la hayas puesto no cambian.", "Olvidarla", "Cancelar") == "Olvidarla") DeleteSignature(s);
    }

    private async Task AskPasswordAsync(string path, bool again)
    {
        string? password = await Dialogs.AskTextAsync(this, "PDF protegido", (again ? "Esa contraseña no es correcta. " : "") + $"Escribe la contraseña de «{Path.GetFileName(path)}».", secret: true);
        if (password is not null) LoadFile(path, password);
    }

    /// <summary>Guardar un PDF que tenía contraseña lo deja sin ella: se avisa una vez.</summary>
    private async Task<bool> ConfirmUnprotectAsync()
    {
        if (_session is not { LosesPassword: true } || _unprotectAccepted || _testing) return true;
        if (await Dialogs.AskAsync(this, "Guardar sin contraseña", "Este PDF tenía contraseña. Al guardarlo quedará sin ella y cualquiera podrá abrirlo.", "Guardar sin contraseña", "Cancelar") != "Guardar sin contraseña") return false;
        return _unprotectAccepted = true;
    }

    /// <summary>Lo mismo para lo que se saca del documento: páginas sueltas, una copia, el correo o el firmado.</summary>
    private async Task<bool> UnprotectedOutAsync(DocumentSession session, string what) => !session.LosesPassword || _unprotectAccepted || _testing
        || await YesAsync("Irá sin contraseña", $"Este PDF tenía contraseña, y {what} no la llevará: cualquiera podrá abrirlo. Para que la lleve, ponle una antes en Herramientas › Proteger.", "Seguir sin contraseña", "Cancelar");

    /// <summary>Si no se ha podido rehacer limpio, lo borrado sigue dentro: quien lo recibe podría recuperarlo.</summary>
    private async Task<bool> StillInsideAsync(DocumentSession session, string yes) => session.NotCleanBecause is not { } why || _testing
        || await YesAsync("Lo borrado sigue dentro", $"No se ha podido rehacer el fichero limpio ({why}), así que lo que has borrado o cambiado sigue dentro, aunque no se vea.", yes, "Cancelar");

    private async Task ShowPropertiesAsync()
    {
        if (_session is not { } session) { SetStatus("Abre antes un PDF."); return; }
        await ShowRowsAsync("Propiedades del documento", await Task.Run(() => DocumentProperties(session)));
    }

    private Task ShowRowsAsync(string title, IReadOnlyList<(string Name, string Value)> rows) => Dialogs.FormAsync(this, title, 520, Rows(rows), "Cerrar");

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
        var rows = new List<(string, string)> { ("Fichero", session.FilePath ?? session.DisplayName) };
        long size = session.FilePath is { } path && File.Exists(path) ? new FileInfo(path).Length : session.Bytes.Length;
        rows.Add(("Tamaño", size > 1 << 20 ? $"{size / 1048576.0:0.0} MB" : $"{size / 1024.0:0} KB"));
        var (w, h) = session.Render.GetGeometry(0).Displayed;
        rows.Add(("Páginas", $"{session.PageCount} · la primera, de {PageInfo.Size(w, h)}"));
        if (session.PageCount <= 400)
        {
            var all = Enumerable.Range(0, session.PageCount).Select(p => session.Render.GetText(p)).Select(t => t.Copy(0, t.Letters.Count - 1)).ToList();
            rows.Add(("Palabras", $"{all.Sum(t => t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit))):N0} · {all.Sum(t => t.Count(c => !char.IsWhiteSpace(c))):N0} caracteres sin espacios"));
        }
        rows.Add(("Versión", "PDF " + System.Text.Encoding.ASCII.GetString(session.Bytes, 5, 3)));
        rows.Add(("Firma digital", session.IsSigned ? "Sí (sin comprobar: Firmar › Comprobar las firmas del documento)" : "No"));
        rows.Add(("Contraseña", session.WasProtected ? session.CanModify ? "Sí" : "Sí, y no permite modificarlo" : "No"));
        if (!session.CanModify) return rows;
        try
        {
            lock (session.EngineLock)
            {
                PdfDocument document = session.Engine;
                if (PdfAccess.Get(document, document.Trailer, "Info") is PdfDictionary info)
                    foreach (var (key, name) in new[] { ("Title", "Título"), ("Author", "Autor"), ("Subject", "Asunto"), ("Keywords", "Palabras clave"), ("Creator", "Creado con"), ("Producer", "Generado por"), ("CreationDate", "Creado"), ("ModDate", "Modificado") })
                        if (PdfAccess.ReadText(PdfAccess.Get(document, info, key)) is { Length: > 0 } value)
                            rows.Add((name, key.EndsWith("Date") ? OverlayService.ReadDate(value)?.ToString("dd/MM/yyyy HH:mm") ?? value : value));
            }
        }
        catch (Exception e) when (CalioPdf.Core.Editing.TextEditService.IsEngineRefusal(e)) { }
        return rows;
    }
}

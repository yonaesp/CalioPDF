using CalioPdf.Core.Documents;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Tools;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Cómo se reparte el sitio según el tamaño de la ventana: la barra se recoge por orden de importancia, el panel derecho se pliega y la portada se coloca.</summary>
public sealed partial class MainWindow
{
    /// <summary>Con menos ancho, el panel derecho empieza plegado: el documento se queda con el sitio.</summary>
    /// <remarks>Un portátil de 1366×768 al 125 % se queda en 1093: ahí se comía la cuarta parte (user, 2-ene-2027: «Plegado en pequeños»).</remarks>
    private const double RoomForPanel = 1100;

    private Border _rightBorder = null!;
    private Button _panelHandle = null!;
    private Menu? _menuBar;
    private Control _barLeft = null!, _barRight = null!;
    /// <summary>Lo que se quita de la barra cuando no cabe, de lo que menos falta hace a lo que más. Todo está también en los menús.</summary>
    private readonly List<Control[]> _barSteps = [];
    private bool? _panelOpen;
    private bool _panelWide, _panelNeeded;
    private int _barPages;

    private void SetupLayout()
    {
        SizeChanged += (_, _) => AdaptLayout();
        Opened += (_, _) => AdaptLayout();
        // La barra de buscar flota sobre el documento: con los paneles abiertos en una ventana pequeña, se acorta la casilla.
        _scroll.SizeChanged += (_, e) => _searchBox.Width = _replaceBox.Width = Math.Clamp(e.NewSize.Width - 385, 80, 220);
    }

    private void AdaptLayout()
    {
        AdaptBar();
        ShowPanel();
        AdaptSide();
    }

    /// <summary>Con menos ancho, las miniaturas se esconden al estrechar la ventana y vuelven al ensancharla. Si se abren a mano (F4), se quedan.</summary>
    private const double RoomForSide = 900;
    private bool _sideWasRoomy = true, _sideHidden;

    private void AdaptSide()
    {
        if (Bounds.Width < 1 || _beforeFullScreen is not null) return;
        bool roomy = Bounds.Width >= RoomForSide;
        if (roomy == _sideWasRoomy) return;
        _sideWasRoomy = roomy;
        if (!roomy) { _sideHidden = _leftPanel.IsVisible; _leftPanel.IsVisible = false; }
        else if (_sideHidden && _session is not null && _tool != Tool.Organize) { _sideHidden = false; _leftPanel.IsVisible = true; ScheduleThumbs(); }
    }

    /// <summary>Quita piezas de la barra hasta que lo de la izquierda no pise lo de la derecha.</summary>
    private void AdaptBar()
    {
        // Si los nombres del menú no caben, se juntan lo justo, sea cual sea el idioma. Contado a mano, el décimo dejaba «Ayuda» cortado y «Hilfe» fuera (2-ene-2027).
        MenuItem[] names = [.. _menuBar?.Items.OfType<MenuItem>() ?? []];
        foreach (MenuItem name in names) { name.ClearValue(PaddingProperty); name.InvalidateMeasure(); name.Measure(Size.Infinity); }
        double spare = Bounds.Width - 8 - names.Sum(n => n.DesiredSize.Width);
        if (spare < 0 && Bounds.Width > 1)
            foreach (MenuItem name in names)
            {
                double air = Math.Max(2, Math.Floor(name.Padding.Left + spare / (2 * names.Length)));
                name.Padding = new Thickness(air, name.Padding.Top, air, name.Padding.Bottom);
            }
        foreach (Control part in _barSteps.SelectMany(s => s)) Show(part, true);
        double room = Bounds.Width - 16 - 12;
        foreach (Control[] step in _barSteps)
        {
            _barLeft.Measure(Size.Infinity);
            _barRight.Measure(Size.Infinity);
            if (_barLeft.DesiredSize.Width + _barRight.DesiredSize.Width <= room) return;
            foreach (Control part in step) Show(part, false);
        }

        // Al esconder algo, quien lo contiene no se entera hasta la siguiente vuelta de colocación: sin esto se medía lo de antes y se escondía de más.
        void Show(Control part, bool on)
        {
            part.IsVisible = on;
            for (Visual? v = part; v is Layoutable box; v = v.GetVisualParent())
            {
                box.InvalidateMeasure();
                if (v == _barLeft || v == _barRight) break;
            }
        }
    }

    /// <summary>Algo ha fallado sin que nadie lo esperase: el documento sigue abierto, pero que no parezca que el botón no hace nada.</summary>
    internal void SayFailure(Exception e)
    {
        try { SetStatus(T($"Eso no ha salido bien: {Reason.Of(e)} El documento sigue abierto."), Paleta.Bad); OfferReport(T("Algo ha fallado. Puedes contarlo para que se arregle.")); }
        catch (Exception) { }
    }

    // ───────────────────────── Panel derecho ─────────────────────────

    /// <summary>Lo que se está haciendo se maneja desde el panel: editar, organizar, poner o cambiar algo.</summary>
    private bool PanelNeeded => _session is not null && (_tool is Tool.EditText or Tool.Organize || _preparing || _textEditor is not null || _zone is not null || _placing is not null || _picked is not null);

    /// <summary>En una ventana ancha está abierto, salvo que el usuario lo pliegue (y se recuerda). En una estrecha empieza plegado, salvo que lo dejase abierto; se abre solo cuando hace falta, y ya no se
    /// cierra por su cuenta: abrirlo y cerrarlo con cada clic movería la página.</summary>
    private void ShowPanel()
    {
        bool wide = Bounds.Width >= RoomForPanel || Bounds.Width < 1, needed = PanelNeeded;
        if (_panelOpen is null || wide != _panelWide) _panelOpen = needed || (wide ? _prefs.ToolsPanel : _prefs.ToolsPanelSmall);
        else if (needed && !_panelNeeded) _panelOpen = true;
        (_panelWide, _panelNeeded) = (wide, needed);
        bool place = _session is not null && _beforeFullScreen is null;
        _rightBorder.IsVisible = place && _panelOpen == true;
        _panelHandle.IsVisible = place;
        _panelHandle.Content = Icons.Make(_panelOpen == true ? Icons.Next : Icons.Prev, 10, Paleta.TextMuted, 2);
        ToolTip.SetTip(_panelHandle, _panelOpen == true ? T("Plegar el panel") : T("Abrir el panel de herramientas"));
    }

    private void TogglePanel()
    {
        _panelOpen = _panelOpen != true;
        if (_panelWide) _prefs.ToolsPanel = _panelOpen == true; else _prefs.ToolsPanelSmall = _panelOpen == true;
        _prefs.Save();
        ShowPanel();
    }

    private Control BuildRight()
    {
        _rightBorder = new Border
        {
            Width = 280, Background = Paleta.Chrome, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(1, 0, 0, 0), Child = new ScrollViewer { Content = _rightPanel }
        };
        _panelHandle = new Button
        {
            Width = 14, Padding = new Thickness(0), CornerRadius = new CornerRadius(0), Background = Paleta.ChromeAlt, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(1, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Focusable = false
        };
        _panelHandle.Click += (_, _) => TogglePanel();
        return new DockPanel { Children = { Docked(_rightBorder, Dock.Right), _panelHandle } };
    }

    // ───────────────────────── Portada ─────────────────────────

    private Border? _dropFrame;

    private Control BuildWelcome()
    {
        var open = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { Icons.Make(Icons.Open, 18, Brushes.White), new Label { Text = T("Abrir un PDF"), Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } }
            },
            Background = Paleta.AccentBrush, Padding = new Thickness(20, 11), CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center
        };
        open.Classes.Add("accent");
        open.Click += (_, _) => OpenFileDialog();

        var cards = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, -12, -12) };
        void Add(string icon, string color, string name, string text, Action run) => cards.Children.Add(StartCard(icon, color, name, text, run));
        Add(Icons.EditText, "#1473E6", T("Editar"), T("Textos e imágenes"), () => _ = OpenThenAsync(() => { SetTool(Tool.EditText); return Task.CompletedTask; }));
        Add(Icons.Signature, "#8A4FD3", T("Firmar"), T("Con certificado o a mano"), () => { });
        // Son dos cosas distintas, y se elige antes de buscar el PDF.
        ((Button)cards.Children[^1]).Flyout = new MenuFlyout
        {
            Placement = PlacementMode.Bottom,
            Items =
            {
                Item(T("A _mano: dibujada, escrita o de una foto…"), "", () => _ = OpenThenAsync(() => _prefs.Signatures.Count > 0 ? PlaceSignatureAsync(_prefs.Signatures[0]) : NewSignatureAsync())),
                Item(T("Con _certificado digital: FNMT, DNIe…"), "", () => _ = OpenThenAsync(() => SignWithCertificateAsync()))
            }
        };
        Add(Icons.Combine, "#D9730D", T("Combinar"), T("Varios en un solo PDF"), () => _ = CombineFilesAsync());
        Add(Icons.Compress, "#C4314B", T("Comprimir"), T("Para que ocupe menos"), () => OpenThenTool("comprimir"));
        Add(Icons.Word, "#2B5FB4", T("Pasar a Word"), T("Para seguir escribiendo"), () => OpenThenTool("a-word"));
        Add(Icons.Ocr, "#0F8A6C", T("Reconocer texto"), T("En escaneos y fotos"), () => OpenThenTool("ocr"));
        Add(Icons.Add, "#5B6B7B", T("Crear PDF"), T("De Word, fotos…"), () => _ = CreateFromFileAsync());
        Add(Icons.Grid, "#5B6B7B", T("Ver todas"), T("Las demás herramientas"), ShowTools);

        var head = new DockPanel
        {
            Children =
            {
                Docked(open, Dock.Right),
                new StackPanel
                {
                    Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new Label { Text = T("¿Qué quieres hacer?"), FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = Paleta.TextMain, TextWrapping = TextWrapping.Wrap },
                        new Label { Text = T("Elige una tarea, o arrastra aquí un archivo."), FontSize = 13.5, Foreground = Paleta.TextMuted, TextWrapping = TextWrapping.Wrap }
                    }
                }
            }
        };
        _recentTitle = new Label { Text = T("Recientes"), FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Paleta.TextMain, Margin = new Thickness(0, 10, 0, 0) };
        // 788: cuatro tarjetas de 188 y tres huecos de 12, para que acaben donde el botón de abrir.
        var page = new StackPanel { Spacing = 22, MaxWidth = 788, Margin = new Thickness(28, 32, 28, 28), VerticalAlignment = VerticalAlignment.Top, Children = { head, cards, _clouds, new StackPanel { Spacing = 8, Children = { _recentTitle, _recentList } } } };
        _dropFrame = new Border { Background = Paleta.ChromeAlt, BorderBrush = Paleta.ChromeAlt, BorderThickness = new Thickness(3), Child = new ScrollViewer { Content = page } };
        return _dropFrame;
    }

    private Label _recentTitle = new();

    private static Control StartCard(string icon, string color, string name, string text, Action run)
    {
        var (tone, soft) = Paleta.Tone(color);
        var badge = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = soft, HorizontalAlignment = HorizontalAlignment.Left,
            Child = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = Icons.Make(icon, 22, tone) }
        };
        var button = new Button
        {
            Width = 188, Height = 126, Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(16, 14), Background = Paleta.Chrome, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
            Content = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    badge,
                    // «Reconnaître le texte» no cabe a este tamaño: se encoge lo justo.
                    new Viewbox
                    {
                        StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 9, 0, 0),
                        Child = new Label { Text = name, FontSize = 14.5, FontWeight = FontWeight.SemiBold, Foreground = Paleta.TextMain }
                    },
                    new Label { Text = text, FontSize = 12, Foreground = Paleta.TextMuted, TextTrimming = TextTrimming.CharacterEllipsis }
                }
            }
        };
        button.Classes.Add("card");

        button.Click += (_, _) => run();
        return button;
    }

    /// <summary>Una fila de «Recientes»: el nombre y la carpeta. No se toca el disco, que un recurso de red apagado dejaría la portada parada.</summary>
    private Control RecentRow(string path)
    {
        var forget = new Button { Content = Icons.Make(Icons.Close, 10, Paleta.TextMuted), Background = Brushes.Transparent, Padding = new Thickness(7), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(forget, T("Quitar de la lista"));
        forget.Click += (_, e) => { e.Handled = true; _prefs.Recent.Remove(path); _prefs.Pinned.Remove(path); _prefs.Save(); RefreshRecent(); };
        bool kept = _prefs.Pinned.Contains(path);
        var pin = new Button { Content = Icons.Make(Icons.Pin, 13, kept ? Paleta.AccentInk : Paleta.TextMuted), Background = Brushes.Transparent, Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(pin, kept ? T("Dejar de fijarlo") : T("Fijarlo arriba"));
        pin.Click += (_, e) => { e.Handled = true; if (!_prefs.Pinned.Remove(path)) _prefs.Pinned.Add(path); _prefs.Save(); RefreshRecent(); };
        var row = new Button
        {
            Background = Brushes.Transparent, Padding = new Thickness(10, 7), CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new DockPanel
            {
                Children =
                {
                    Docked(new Border
                    {
                        Width = 30, Height = 36, CornerRadius = new CornerRadius(4), Background = Paleta.Chrome, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 12, 0),
                        Child = new Label { Text = "PDF", FontSize = 9, FontWeight = FontWeight.Bold, Foreground = Paleta.Bad, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    }, Dock.Left),
                    new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new Label { Text = Path.GetFileName(path), FontSize = 13.5, Foreground = Paleta.TextMain, TextTrimming = TextTrimming.CharacterEllipsis },
                            new Label { Text = Path.GetDirectoryName(path) ?? "", FontSize = 11.5, Foreground = Paleta.TextMuted, TextTrimming = TextTrimming.PrefixCharacterEllipsis }
                        }
                    }
                }
            }
        };
        row.Classes.Add("row");
        ToolTip.SetTip(row, path);
        row.Click += (_, _) => _ = OpenPathAsync(path);
        return new DockPanel { Children = { Docked(forget, Dock.Right), Docked(pin, Dock.Right), row } };
    }

    /// <summary>Desde la portada: primero se elige el documento y luego se abre la herramienta.</summary>
    private async Task OpenThenAsync(Func<Task> next)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Elige el PDF"), FileTypeFilter = [new FilePickerFileType(T("Documentos PDF")) { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] }]
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        // Con contraseña o dañado, no se ha abierto: el aviso ya está en la barra de estado, y la herramienta iría a parar a otro documento.
        if (!await OpenFileAsync(path)) return;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        while (Busy) await Task.Delay(100);
        // Entretanto ha podido llegar otro del Explorador y ponerse delante: se firmaría el que no es.
        if (_session is not { } now || !IsAt(now, path)) return;
        await next();
    }

    private void OpenThenTool(string id) => _ = OpenThenAsync(() => ToolCatalog.Find(id) is { } tool ? OpenToolAsync(tool) : Task.CompletedTask);

    private async Task CreateFromFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Elige lo que quieres pasar a PDF"), FileTypeFilter = [new FilePickerFileType(T("Word, Excel, imágenes, texto…")) { Patterns = [.. Importer.Extensions.Select(e => "*" + e)] }]
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await OpenFileAsync(path);
    }

    private void HighlightDrop(bool on)
    {
        if (_dropFrame is not null) _dropFrame.BorderBrush = on ? Paleta.AccentBrush : Paleta.ChromeAlt;
    }
}

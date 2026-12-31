using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>El panel de la izquierda (miniaturas, marcadores, ficheros adjuntos y capas) y los enlaces de la página. Los adjuntos y las capas solo salen
/// si el documento los tiene.</summary>
public sealed partial class MainWindow
{
    private enum Side { Pages, Bookmarks, Files, Layers }

    private sealed record NavInfo(IReadOnlyList<PdfBookmarkOutlineItem> Bookmarks, bool HasFiles, IReadOnlyList<PdfOptionalContentGroupInfo> Layers,
        IReadOnlyDictionary<int, IReadOnlyList<PdfLinkInfo>> Links)
    {
        public static readonly NavInfo Empty = new([], false, [], new Dictionary<int, IReadOnlyList<PdfLinkInfo>>());
    }

    private Side _side = Side.Pages;
    private NavInfo _nav = NavInfo.Empty;
    private (DocumentSession? Session, int Version) _navOf = (null, -1);
    private readonly StackPanel _sideTabs = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly Label _sideTitle = new() { FontWeight = FontWeight.SemiBold, Foreground = Paleta.TextMain, FontSize = 12, Margin = new Thickness(12, 4, 8, 6) };
    private readonly DockPanel _sideContent = new() { IsVisible = false };
    private TreeView? _bookmarkTree;
    /// <summary>Los marcadores que están abiertos en el panel, por su número: rehacerlo no los cierra.</summary>
    private readonly HashSet<int> _openBookmarks = [];

    private Control BuildSide() => new DockPanel
    {
        Children =
        {
            Docked(new Border { Child = _sideTabs, Padding = new Thickness(8, 8, 8, 2) }, Dock.Top),
            Docked(_sideTitle, Dock.Top),
            new Panel { Children = { _thumbScroll, _sideContent } }
        }
    };

    private void ShowSide(Side side, bool open = true)
    {
        _side = side;
        if (open && _session is not null && _tool != Tool.Organize) _leftPanel.IsVisible = true;
        RefreshSide();
        if (side == Side.Pages) ScheduleThumbs();
    }

    /// <summary>F4: si ya se ve, se cierra.</summary>
    private void ToggleSide()
    {
        _leftPanel.IsVisible = !_leftPanel.IsVisible;
        RefreshSide();
        ScheduleThumbs();
    }

    private void RefreshSide()
    {
        if (_side == Side.Files && !_nav.HasFiles || _side == Side.Layers && _nav.Layers.Count == 0) _side = Side.Pages;
        _sideTabs.Children.Clear();
        void Tab(Side side, string icon, string tip)
        {
            var button = ToolButton(icon, tip, () => ShowSide(side));
            if (side == _side) button.Background = Paleta.Divider;
            _sideTabs.Children.Add(button);
        }
        Tab(Side.Pages, Icons.Pages, T("Miniaturas de página"));
        Tab(Side.Bookmarks, Icons.Bookmark, T("Marcadores"));
        if (_nav.HasFiles) Tab(Side.Files, Icons.Attach, T("Ficheros adjuntos"));
        if (_nav.Layers.Count > 0) Tab(Side.Layers, Icons.Layers, T("Capas"));
        _leftPanel.Width = _side == Side.Pages ? 168 : 264;
        _thumbScroll.IsVisible = _side == Side.Pages;
        _sideContent.IsVisible = _side != Side.Pages;
        _sideTitle.Text = _side switch { Side.Bookmarks => T("Marcadores"), Side.Files => T("Ficheros adjuntos"), Side.Layers => T("Capas"), _ => T("Miniaturas de página") };
        _sideContent.Children.Clear();
        _bookmarkTree = null;
        if (_side == Side.Bookmarks) BuildBookmarks();
        else if (_side == Side.Files) BuildFiles();
        else if (_side == Side.Layers) BuildLayers();
    }

    /// <summary>Marcadores, adjuntos, capas y enlaces de esta versión del documento, leídos aparte para no frenar nada.</summary>
    private Task LoadNavAsync()
    {
        // Si ya se está leyendo esta versión, se espera a esa lectura.
        if (_session is { } session && _navOf == (session, session.Version)) return _navLoad;
        return _navLoad = LoadNavNowAsync();
    }

    private Task _navLoad = Task.CompletedTask;

    private async Task LoadNavNowAsync()
    {
        if (_session is not { } session) { _nav = NavInfo.Empty; _navOf = (null, -1); return; }
        int version = session.Version;
        if (_navOf.Session != session) { _nav = NavInfo.Empty; _openBookmarks.Clear(); RefreshSide(); }
        _navOf = (session, version);
        NavInfo nav;
        try { nav = await Task.Run(() => ReadNav(session)); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is ObjectDisposedException) { return; }
        if (session != _session || version != session.Version) return;
        bool first = _nav == NavInfo.Empty;
        _nav = nav;
        if (first) foreach (PdfBookmarkOutlineItem item in nav.Bookmarks) if (item is { IsOpen: true, SourceObjectNumber: { } id }) _openBookmarks.Add(id);
        RefreshSide();
    }

    private static NavInfo ReadNav(DocumentSession session)
    {
        lock (session.EngineLock)
        {
            PdfDocument document = session.Engine;
            // Cada parte por su lado: un árbol de marcadores roto no debe dejar sin enlaces.
            static T Try<T>(Func<T> read, T fallback)
            {
                try { return read(); } catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return fallback; }
            }
            var links = new Dictionary<int, IReadOnlyList<PdfLinkInfo>>();
            if (Try(() => new PdfLinkReader(document), null!) is { } reader)
                for (int p = 0; p < session.PageCount; p++)
                    if (Try(() => reader.ReadPage(p), []) is { Count: > 0 } found) links[p] = found;
            return new NavInfo(Try(() => InfoTools.ReadBookmarks(document), []), Try(() => InfoTools.HasAttachments(document), false), Try(() => PdfOptionalContentReader.Read(document).Groups, []), links);
        }
    }

    // ───────────────────────── Marcadores ─────────────────────────

    private void BuildBookmarks()
    {
        if (_session is not { } session) return;
        if (session.CanModify)
        {
            var add = ToolButton(Icons.Add, T("Marcador nuevo en esta página (Ctrl+B)"), () => _ = AddBookmarkAsync());
            var generate = ToolButton(Icons.Magic, T("Generarlos con los títulos del documento"), () => { if (ToolCatalog.Find("marcadores") is { } tool) _ = OpenToolAsync(tool); });
            _sideContent.Children.Add(Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(8, 0, 8, 4), Children = { add, generate } }, Dock.Top));
        }
        if (_nav.Bookmarks.Count == 0)
        {
            _sideContent.Children.Add(new Border { Padding = new Thickness(12, 4), Child = Muted(T("Este documento no tiene marcadores.")) });
            return;
        }
        var tree = _bookmarkTree = new TreeView { Background = Brushes.Transparent, Margin = new Thickness(0, 0, 4, 0) };
        // Los títulos largos, en varias líneas: a lo ancho no se leen.
        ScrollViewer.SetHorizontalScrollBarVisibility(tree, ScrollBarVisibility.Disabled);
        var parents = new List<ItemsControl> { tree };
        for (int i = 0; i < _nav.Bookmarks.Count; i++)
        {
            PdfBookmarkOutlineItem mark = _nav.Bookmarks[i];
            int at = i;
            var text = new Label { Text = mark.Title, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, FontWeight = mark.Style.HasFlag(PdfBookmarkStyle.Bold) ? FontWeight.SemiBold : FontWeight.Normal, FontStyle = mark.Style.HasFlag(PdfBookmarkStyle.Italic) ? FontStyle.Italic : FontStyle.Normal };
            var node = new TreeViewItem { Header = text, Tag = at, IsExpanded = mark.SourceObjectNumber is { } id && _openBookmarks.Contains(id) };
            node.PropertyChanged += (_, e) =>
            {
                if (e.Property != TreeViewItem.IsExpandedProperty || mark.SourceObjectNumber is not { } own) return;
                if (node.IsExpanded) _openBookmarks.Add(own); else _openBookmarks.Remove(own);
            };
            text.PointerPressed += (_, e) => { if (e.GetCurrentPoint(text).Properties.IsLeftButtonPressed) GoToBookmark(at); };
            node.ContextRequested += (_, e) => { e.Handled = true; tree.SelectedItem = node; BookmarkMenu(at).Open(node); };
            parents.RemoveRange(Math.Min(parents.Count, mark.Level + 1), Math.Max(0, parents.Count - mark.Level - 1));
            parents[^1].Items.Add(node);
            parents.Add(node);
        }
        tree.KeyDown += (_, e) =>
        {
            if (tree.SelectedItem is not TreeViewItem { Tag: int at }) return;
            if (e.Key == Key.Enter) { GoToBookmark(at); e.Handled = true; }
            else if (e.Key == Key.F2) { _ = RenameBookmarkAsync(at); e.Handled = true; }
            else if (Keyboard.Deletes(e.Key)) { _ = DeleteBookmarkAsync(at); e.Handled = true; }
        };
        _sideContent.Children.Add(tree);
    }

    private ContextMenu BookmarkMenu(int at)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item(T("Ir"), "Enter", () => GoToBookmark(at)));
        if (_session is not { CanModify: true }) return menu;
        int end = SubtreeEnd(at), level = _nav.Bookmarks[at].Level;
        int above = Enumerable.Range(0, at).Reverse().TakeWhile(i => _nav.Bookmarks[i].Level >= level).FirstOrDefault(i => _nav.Bookmarks[i].Level == level, -1);
        bool below = end < _nav.Bookmarks.Count && _nav.Bookmarks[end].Level == level;
        menu.Items.Add(Item(T("Cambiar el nombre…"), "F2", () => _ = RenameBookmarkAsync(at)));
        menu.Items.Add(Item(T("Que apunte a lo que se ve"), "", () => _ = ChangeBookmarksAsync(list => list[at] = list[at] with { PageIndex = CurrentPage(), NamedDestination = null, Destination = Here() }, T("Destino cambiado."))));
        menu.Items.Add(new Separator());
        MenuItem Move(string name, bool can, Action<List<PdfBookmarkOutlineItem>> change) { var item = Item(name, "", () => _ = ChangeBookmarksAsync(change, T("Marcador movido."))); item.IsEnabled = can; return item; }
        menu.Items.Add(Move(T("Subir"), above >= 0, list => { var own = list.GetRange(at, end - at); list.RemoveRange(at, own.Count); list.InsertRange(above, own); }));
        menu.Items.Add(Move(T("Bajar"), below, list => { var own = list.GetRange(at, end - at); int next = SubtreeEnd(end) - own.Count; list.RemoveRange(at, own.Count); list.InsertRange(next, own); }));
        menu.Items.Add(Move(T("Meter dentro del de arriba"), above >= 0, list => Shift(list, at, end, +1)));
        menu.Items.Add(Move(T("Sacar un nivel"), level > 0, list =>
        {
            // Sale detrás de todo lo que cuelga de su padre: si no, se llevaría a los hermanos que tiene debajo.
            int parentEnd = end;
            while (parentEnd < list.Count && list[parentEnd].Level >= level) parentEnd++;
            Shift(list, at, end, -1);
            var own = list.GetRange(at, end - at);
            list.RemoveRange(at, own.Count);
            list.InsertRange(parentEnd - own.Count, own);
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(T("Borrar"), "Delete", () => _ = DeleteBookmarkAsync(at)));
        return menu;
    }

    private static void Shift(List<PdfBookmarkOutlineItem> list, int from, int to, int by)
    {
        for (int i = from; i < to; i++) list[i] = list[i] with { Level = list[i].Level + by };
    }

    /// <summary>Dónde acaba lo que cuelga de un marcador.</summary>
    private int SubtreeEnd(int at)
    {
        int end = at + 1;
        while (end < _nav.Bookmarks.Count && _nav.Bookmarks[end].Level > _nav.Bookmarks[at].Level) end++;
        return end;
    }

    private void GoToBookmark(int at)
    {
        PdfBookmarkOutlineItem mark = _nav.Bookmarks[at];
        if (mark.PageIndex is { } page) GoToDestination(page, mark.Destination);
        else SetStatus(T("Este marcador no lleva a ninguna página."));
    }

    private void GoToDestination(int page, PdfDestination? destination)
    {
        if (page < 0 || page >= _pages.Count) return;
        GoToPage(page);
        double? top = destination?.Kind switch { PdfDestinationKind.Xyz => destination.Values.ElementAtOrDefault(1), PdfDestinationKind.FitH or PdfDestinationKind.FitBH => destination.Values.ElementAtOrDefault(0), _ => null };
        if (top is not { } y) return;
        PageView view = _pages[page];
        double down = view.Geometry.ToDevice(view.Geometry.CropLeft, y, view.Scale).Y;
        if (down > 0 && down < view.Height) _scroll.Offset = new Vector(_scroll.Offset.X, _scroll.Offset.Y + down);
    }

    /// <summary>La altura de la página que se ve arriba del todo.</summary>
    private PdfDestination Here()
    {
        PageView page = _pages[CurrentPage()];
        double hidden = _scroll.Offset.Y - page.Bounds.Top - _pagesPanel.Margin.Top;
        return PdfDestination.At(null, page.Geometry.ToUser(0, Math.Clamp(hidden, 0, page.Height), page.Scale).Y);
    }

    private async Task ChangeBookmarksAsync(Action<List<PdfBookmarkOutlineItem>> change, string done)
    {
        List<PdfBookmarkOutlineItem> list = [.. _nav.Bookmarks];
        change(list);
        // El primero no puede colgar de nadie, ni saltarse un nivel los demás.
        for (int i = 0; i < list.Count; i++)
        {
            int most = i == 0 ? 0 : list[i - 1].Level + 1;
            if (list[i].Level > most || list[i].Level < 0) list[i] = list[i] with { Level = Math.Clamp(list[i].Level, 0, most) };
        }
        await RunEditAsync(bytes => InfoTools.SetBookmarks(bytes, list), done);
        await LoadNavAsync();
    }

    private async Task AddBookmarkAsync(string? title = null)
    {
        if (_session is null) return;
        if (!_session.CanModify) { SetStatus(LockedMessage, Paleta.Bad); return; }
        // Si hay texto elegido, es el título; si no, se pregunta.
        string text = HasTextSelection ? string.Join(' ', SelectedText().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) : "";
        int page = HasTextSelection ? _pages.First(p => p.SelectedText.Count > 0).PageIndex : CurrentPage();
        PdfDestination where = HasTextSelection ? PdfDestination.At(null, _pages[page].SelectedText.Max(b => b.Top) + 8) : Here();
        title ??= await Dialogs.AskTextAsync(this, T("Marcador nuevo"), T("Nombre"), value: text.Length > 0 ? text[..Math.Min(text.Length, 120)] : T($"Página {page + 1}"));
        if (string.IsNullOrWhiteSpace(title)) return;
        int at = _nav.Bookmarks.Count, level = 0;
        if (_bookmarkTree?.SelectedItem is TreeViewItem { Tag: int chosen }) (at, level) = (SubtreeEnd(chosen), _nav.Bookmarks[chosen].Level);
        await ChangeBookmarksAsync(list => list.Insert(Math.Min(at, list.Count), new PdfBookmarkOutlineItem { Title = title.Trim(), Level = level, PageIndex = page, Destination = where }), T("Marcador añadido."));
        ShowSide(Side.Bookmarks);
    }

    private async Task RenameBookmarkAsync(int at)
    {
        if (_session is not { CanModify: true }) return;
        if (await Dialogs.AskTextAsync(this, T("Cambiar el nombre"), T("Nombre"), value: _nav.Bookmarks[at].Title) is not { } name || name.Trim().Length == 0) return;
        await ChangeBookmarksAsync(list => list[at] = list[at] with { Title = name.Trim() }, T("Nombre cambiado."));
    }

    private Task DeleteBookmarkAsync(int at)
    {
        int count = SubtreeEnd(at) - at;
        return _session is { CanModify: true } ? ChangeBookmarksAsync(list => list.RemoveRange(at, count), count == 1 ? T("Marcador borrado.") : T($"{count} marcadores borrados.")) : Task.CompletedTask;
    }

    // ───────────────────────── Adjuntos ─────────────────────────

    /// <summary>Los ficheros que lleva dentro. Se descomprimen al pedirlos y no al abrir el documento: pueden ocupar muchísimo.</summary>
    private static IReadOnlyList<PdfAttachmentInfo> ReadFiles(DocumentSession session)
    {
        lock (session.EngineLock)
            try { return PdfAttachmentReader.Read(session.Engine); }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return []; }
    }

    private async void BuildFiles()
    {
        if (_session is not { } session) return;
        int version = session.Version;
        var reading = new Border { Padding = new Thickness(12, 4), Child = Muted(T("Leyendo…")) };
        _sideContent.Children.Add(reading);
        IReadOnlyList<PdfAttachmentInfo> files;
        try { files = await Task.Run(() => ReadFiles(session)); }
        catch (Exception e) when (e is ObjectDisposedException or OutOfMemoryException) { files = []; }
        // Mientras tanto se ha podido cambiar de panel, de documento o de versión.
        if (session != _session || version != session.Version || _side != Side.Files || !_sideContent.Children.Contains(reading)) return;
        _sideContent.Children.Clear();
        if (files.Count == 0) { _sideContent.Children.Add(new Border { Padding = new Thickness(12, 4), Child = Muted(T("No se pueden leer los ficheros adjuntos.")) }); return; }
        var list = new StackPanel { Spacing = 2, Margin = new Thickness(8, 0) };
        foreach (PdfAttachmentInfo file in files)
        {
            PdfAttachmentInfo own = file;
            // El nombre lo pone quien hizo el PDF: sin letras que se lean al revés ni rutas.
            string named = ForeignFile.SafeName(own.FileName);
            var save = ToolButton(Icons.Save, T("Guardar en el disco"), () => _ = SaveForeignAsync(own.FileName, own.Data.ToArray()));
            var row = new DockPanel { Children = { Docked(save, Dock.Right) } };
            if (_session is { CanModify: true })
                row.Children.Add(Docked(ToolButton(Icons.Trash, T("Quitar del documento"), () => _ = RemoveFileAsync(own)), Dock.Right));
            row.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new Label { Text = named, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis },
                    new Label { Text = own.Data.Length > 1 << 20 ? $"{own.Data.Length / 1048576.0:0.0} MB" : $"{Math.Max(1, own.Data.Length / 1024.0):0} KB", FontSize = 11, Foreground = Paleta.TextMuted }
                }
            });
            ToolTip.SetTip(row, own.Description is { Length: > 0 } note ? $"{named}\n{note}" : named);
            row.DoubleTapped += (_, _) =>
            {
                // Un PDF adjunto se abre aquí mismo. Lo demás se guarda: un adjunto puede ser un programa.
                if (Path.GetExtension(own.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                    try { _ = ShowNewAsync(DocumentSession.Unsaved(own.Data.ToArray(), named)); }
                    catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException) { SetStatus(T("No se puede abrir ese adjunto."), Paleta.Bad); }
                else _ = SaveForeignAsync(own.FileName, own.Data.ToArray());
            };
            list.Children.Add(row);
        }
        _sideContent.Children.Add(new ScrollViewer { Content = list });
    }

    /// <summary>Guarda fuera un fichero que venía dentro del PDF. Si es de los que se ejecutan, se avisa antes.</summary>
    private async Task SaveForeignAsync(string named, byte[] data)
    {
        string name = ForeignFile.SafeName(named);
        if (ForeignFile.CanRun(name) && !await YesAsync(T("Este adjunto puede ser peligroso"), T($"«{name}» puede ejecutar cosas en tu ordenador al abrirlo. Guárdalo solo si sabes quién lo manda y lo esperabas."), T("Guardarlo de todas formas"), T("Cancelar"))) { SetStatus(T("Sin guardar.")); return; }
        await SaveFilesAsync([(name, data)], T("Adjunto guardado."), foreign: true);
    }

    private async Task RemoveFileAsync(PdfAttachmentInfo file)
    {
        string? key = file.AttachmentKey;
        string name = file.FileName;
        await RunEditAsync(bytes =>
        {
            var editor = new PdfIncrementalPageEditor(TextEditService.OpenDocument(bytes));
            return (key is null ? editor.RemoveAttachment(name) : editor.RemoveAttachmentByKey(key)).Build();
        }, T("Adjunto quitado."));
        await LoadNavAsync();
    }

    // ───────────────────────── Capas ─────────────────────────

    private void BuildLayers()
    {
        var list = new StackPanel { Spacing = 2, Margin = new Thickness(12, 0) };
        foreach (PdfOptionalContentGroupInfo layer in _nav.Layers)
        {
            PdfOptionalContentGroupInfo own = layer;
            var box = new CheckBox { Content = new Label { Text = own.Name, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 }, IsChecked = own.IsInitiallyVisible, IsEnabled = !own.IsLocked && _session is { CanModify: true } };
            box.IsCheckedChanged += async (_, _) =>
            {
                bool visible = box.IsChecked == true;
                await RunEditAsync(bytes => PdfOptionalContentEditor.SetInitialVisibility(TextEditService.OpenDocument(bytes), own.ObjectNumber, visible), visible ? T("Capa a la vista.") : T("Capa oculta."));
                await LoadNavAsync();
            };
            list.Children.Add(box);
        }
        _sideContent.Children.Add(new ScrollViewer { Content = list });
    }

    // ───────────────────────── Enlaces ─────────────────────────

    private PdfLinkInfo? LinkAt(PageView page, Point point)
    {
        if (_navOf.Session != _session || !_nav.Links.TryGetValue(page.PageIndex, out var links)) return null;
        var (x, y) = page.Geometry.ToUser(point.X, point.Y, page.Scale);
        return links.FirstOrDefault(l => x >= l.Left - 1 && x <= l.Right + 1 && y >= l.Bottom - 1 && y <= l.Top + 1 && (l.Uri is not null || l.DestinationPageIndex is not null));
    }

    private static string LinkText(PdfLinkInfo link) => link.Uri ?? T($"Ir a la página {link.DestinationPageIndex + 1}");

    private readonly HashSet<string> _trustedSites = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Dentro del documento, se va sin más. A una web, la primera vez de cada sitio se pregunta enseñando la dirección entera: lo que se ve escrito
    /// puede no ser adonde lleva.</summary>
    private async Task FollowAsync(PdfLinkInfo link)
    {
        if (link.DestinationPageIndex is { } page) { GoToPage(page); return; }
        if (link.Uri is not { } text || !Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https" or "mailto"))
        {
            SetStatus(T($"Este enlace no se abre: {link.Uri}"), Paleta.Bad);
            return;
        }
        string site = uri.Scheme == "mailto" ? uri.OriginalString : uri.Host;
        if (!_trustedSites.Contains(site))
        {
            // El sitio de verdad, aparte: con «https://banco.es», una arroba y «otro.com», se va a otro.com.
            string where = uri.Scheme == "mailto" ? "" : T($"Sitio: {uri.IdnHost}\n\n"), whole = uri.AbsoluteUri is { Length: > 400 } far ? far[..400] + "…" : uri.AbsoluteUri;
            string odd = uri.Scheme != "mailto" && uri.UserInfo.Length > 0 ? T("\n\nCuidado: la dirección está escrita para que parezca de otro sitio.") : "";
            if (await Dialogs.AskAsync(this, T("Abrir un enlace"), T($"Se va a abrir fuera del programa:\n\n{where}{whole}{odd}"), T("Abrir"), T("Cancelar")) != T("Abrir")) return;
            _trustedSites.Add(site);
        }
        if (_testing) { SetStatus(T($"Se abriría {uri}")); return; }
        if (!await Launcher.LaunchUriAsync(uri)) SetStatus(T($"{Brand.System} no ha podido abrir el enlace."), Paleta.Bad);
    }

    private async Task AddLinkAsync()
    {
        int kind = 0;
        string address = "";
        int target = 1;
        await StartZoneAsync(new ZoneMode(T("Enlace nuevo"), T("Escribe adónde lleva y arrastra sobre la zona que se podrá pulsar."), T("Crear"))
        {
            Options = panel =>
            {
                var kinds = new ComboBox { ItemsSource = new[] { T("A una dirección web"), T("A una página") }, SelectedIndex = kind, HorizontalAlignment = HorizontalAlignment.Stretch };
                var web = new TextBox { Text = address, PlaceholderText = T("https://…"), IsVisible = kind == 0 };
                var page = new NumericUpDown { Value = target, Minimum = 1, Maximum = Math.Max(1, _pages.Count), FormatString = "0", IsVisible = kind == 1 };
                kinds.SelectionChanged += (_, _) => { kind = Math.Max(0, kinds.SelectedIndex); web.IsVisible = kind == 0; page.IsVisible = kind == 1; };
                web.TextChanged += (_, _) => address = web.Text ?? "";
                page.ValueChanged += (_, _) => target = (int)(page.Value ?? 1);
                panel.Children.Add(kinds);
                panel.Children.Add(web);
                panel.Children.Add(page);
            },
            Run = async zones =>
            {
                string to = address.Trim();
                if (kind == 0)
                {
                    if (to.Length > 0 && !to.Contains(':')) to = to.Contains('@') ? "mailto:" + to : "https://" + to;
                    if (!Uri.TryCreate(to, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https" or "mailto")) { SetStatus(T("Escribe antes la dirección, por ejemplo https://ejemplo.es"), Paleta.Bad); return false; }
                    to = uri.AbsoluteUri;
                }
                int page = zones[0].Page;
                PdfContentBounds zone = zones[0].Area;
                int? inside = kind == 1 ? Math.Clamp(target, 1, _pages.Count) - 1 : null;
                bool done = await RunEditAsync(b => InfoTools.AddLink(b, page, zone, inside is null ? to : null, inside), T("Enlace creado. Se pulsa con la herramienta Seleccionar."));
                if (done) await LoadNavAsync();
                return done;
            }
        });
    }

    private async Task RemoveLinkAsync(PdfLinkInfo link)
    {
        int page = link.PageIndex, index = link.AnnotationIndex;
        await RunEditAsync(b => InfoTools.RemoveLink(b, page, index), T("Enlace quitado."));
        await LoadNavAsync();
    }
}

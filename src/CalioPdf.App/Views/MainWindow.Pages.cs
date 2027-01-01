using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Lo que se hace con una página entera: su menú, el portapapeles, su información y moverse entre páginas.</summary>
public sealed partial class MainWindow
{
    // ───────────────────────── Menú ─────────────────────────

    private ContextMenu? _openMenu;

    private void Open(ContextMenu menu, Control at)
    {
        _openMenu = menu;
        menu.Open(at);
    }

    /// <summary>El menú de una página. <paramref name="first"/> va delante; <paramref name="items"/> lo sustituye entero.</summary>
    private async void OpenMenu(Control at, IEnumerable<Control>? items, Func<int> page, IEnumerable<Control>? first = null, Func<Rect?>? view = null)
    {
        if (_session is not { } session) return;
        IReadOnlyList<string> copied = session.CanModify ? await CopiedPdfsAsync() : [];
        if (session != _session) return;
        var menu = new ContextMenu();
        foreach (Control item in (first ?? []).Concat(items ?? PageItems(page, session, copied, view))) menu.Items.Add(item);
        Open(menu, at);
    }

    /// <param name="session">Null en la barra de menús, que se construye sin documento: entonces no se desactiva nada y cada
    /// operación comprueba lo suyo al pulsarla.</param>
    /// <param name="copied">Los PDF que hay en el portapapeles, si los hay.</param>
    /// <param name="view">La parte de la página que se ve, si el menú sale sobre ella.</param>
    private List<Control> PageItems(Func<int> page, DocumentSession? session, IReadOnlyList<string>? copied = null, Func<Rect?>? view = null)
    {
        bool edit = session?.CanModify != false, copy = session?.CanCopy != false, print = session?.CanPrint != false;
        MenuItem On(bool enabled, string icon, string text, Action action)
        {
            MenuItem item = IconItem(icon, text, action);
            item.IsEnabled = enabled;
            return item;
        }
        var items = new List<Control>
        {
            On(copy, Icons.Copy, T("Copiar página como imagen"), () => _ = CopyPageImageAsync(page())),
            On(copy, Icons.Image, T("Guardar página como imagen…"), () => _ = SavePageImageAsync(page())),
            new Separator(),
            On(print, Icons.Print, T("Imprimir esta página…"), () => _ = PrintAsync(page())),
            On(print, Icons.PrintView, T("Imprimir la vista actual…"), () => _ = PrintAsync(page(), view is null ? VisiblePart(_pages.ElementAtOrDefault(page())) : view()))
        };
        // Desde una miniatura no hay «vista»: lo que se ve es la página entera.
        if (session is not null && view is null) items.RemoveAt(items.Count - 1);
        items.Add(new Separator());
        items.Add(On(edit && copy, Icons.CopyPage, T("Copiar página"), () => _ = CopyPagesAsync([page()])));
        if (copied is { Count: > 0 })
            items.Add(BeforeAfter(Icons.Paste, copied.Count > 1 ? T($"Pegar {copied.Count} PDF copiados") : IsOwnCopy(copied[0]) ? T("Pegar la página copiada") : T($"Pegar «{Path.GetFileName(copied[0])}»"),
                at => _ = PasteFilesAsync(copied, at)));
        items.Add(On(edit && session?.PageCount != 1, Icons.Trash, T("Eliminar página"), () => _ = PageOperationAsync(page(), (b, p) => PageOperations.Delete(b, [p]), T("Página eliminada. Deshacer la recupera."))));
        items.Add(On(edit && copy, Icons.Extract, T("Extraer página…"), () => _ = ExtractAsync([page()])));
        items.Add(On(edit && copy && session?.PageCount != 1, Icons.Extract, T("Extraer la página y quitarla…"), () => _ = ExtractAsync([page()], remove: true)));
        items.Add(BeforeAfter(Icons.BlankPage, T("Insertar página en blanco"), at =>
        {
            int like = page();
            _ = PageOperationAsync(at, (b, p) => PageOperations.InsertBlank(b, p, like), T("Página en blanco insertada."), goTo: at);
        }));
        items.Add(new Separator());
        items.Add(On(edit, Icons.RotateLeft, T("Girar a la izquierda"), () => _ = PageOperationAsync(page(), (b, p) => PageOperations.Rotate(b, [p], false), T("Página girada."))));
        items.Add(On(edit, Icons.Rotate, T("Girar a la derecha"), () => _ = PageOperationAsync(page(), (b, p) => PageOperations.Rotate(b, [p], true), T("Página girada."))));
        items.Add(new Separator());
        items.Add(On(edit, Icons.PageNumbers, T("Etiqueta de la página…"), () => _ = RenameLabelAsync(page())));
        items.Add(On(true, Icons.Info, T("Información de la página…"), () => _ = ShowPageInfoAsync(page())));
        return items;

        MenuItem BeforeAfter(string icon, string text, Action<int> insertAt)
        {
            var group = new MenuItem { Header = text, Icon = Icons.Make(icon, 16), IsEnabled = edit };
            group.Items.Add(Item(T("Antes de esta"), "", () => insertAt(page())));
            group.Items.Add(Item(T("Después de esta"), "", () => insertAt(page() + 1)));
            return group;
        }
    }

    /// <summary>En Organizar, con varias páginas elegidas.</summary>
    private List<Control> SelectedPagesItems()
    {
        var pages = Selection;
        static MenuItem When(bool on, MenuItem item) { item.IsEnabled = on; return item; }
        bool copy = _session is { CanCopy: true };
        return
        [
            IconItem(Icons.CopyPage, T($"Copiar {pages.Count} páginas"), () => _ = CopyPagesAsync(pages)),
            IconItem(Icons.Extract, T($"Extraer {pages.Count} páginas…"), () => _ = ExtractAsync(pages)),
            When(copy && _session is { CanModify: true } && pages.Count < _pages.Count, IconItem(Icons.Extract, T("Extraerlas y quitarlas de aquí…"), () => _ = ExtractAsync(pages, remove: true))),
            When(copy, IconItem(Icons.Extract, T("Extraer cada una en su PDF…"), () => _ = ExtractEachAsync(pages))),
            IconItem(Icons.Trash, T($"Eliminar {pages.Count} páginas"), () => _ = DeleteSelectedAsync()),
            new Separator(),
            IconItem(Icons.RotateLeft, T("Girar a la izquierda"), () => _ = RotateSelectedAsync(false)),
            IconItem(Icons.Rotate, T("Girar a la derecha"), () => _ = RotateSelectedAsync(true))
        ];
    }

    private async Task<bool> PageOperationAsync(int page, Func<byte[], int, byte[]> operation, string done, int? goTo = null)
    {
        if (_session is null) { SetStatus(T("Abre antes un PDF.")); return false; }
        if (!await CommitAllAsync() || !await RunPageOperationAsync(b => operation(b, page), done, [goTo ?? page])) return false;
        if (goTo is { } target) ShowPage(target);
        return true;
    }

    /// <summary>Va a una página que acaba de aparecer: hay que esperar a que esté colocada.</summary>
    private void ShowPage(int page)
    {
        if (_tool != Tool.Organize) Dispatcher.UIThread.Post(() => GoToPage(page), DispatcherPriority.Loaded);
    }

    // ───────────────────────── Portapapeles y ficheros ─────────────────────────

    /// <summary>Dónde guardar; null si se cancela. En las pruebas con guion, <see cref="_testTarget"/>.</summary>
    private async Task<string?> PickSaveAsync(string title, string name, params (string Label, string Extension)[] types)
    {
        if (_testing) return _testTarget;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, SuggestedFileName = name, DefaultExtension = types[0].Extension, ShowOverwritePrompt = true,
            FileTypeChoices = [.. types.Select(t => new FilePickerFileType(t.Label) { Patterns = ["*." + t.Extension] })]
        });
        return file?.TryGetLocalPath();
    }

    private string? _testTarget;
    private WriteableBitmap? _copiedImage;

    private async Task CopyPageImageAsync(int page)
    {
        if (_session is not { } session) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!session.CanCopy) { SetStatus(T("El autor de este PDF no permite copiar su contenido."), Paleta.Bad); return; }
        if (Clipboard is null || !await CommitAllAsync()) return;
        try
        {
            var (w, h) = session.Render.GetGeometry(page).Displayed;
            // 200 ppp se leen bien ampliados; un plano grande se queda en 20 megapíxeles para que otros programas lo admitan.
            double scale = Math.Min(200 / 72.0, Math.Sqrt(20e6 / (w * h)));
            PageBitmap pixels = await Task.Run(() => session.View.Render(page, scale));
            await ToClipboardAsync(pixels, AlphaFormat.Opaque);
            SetStatus(T($"Página {page + 1} copiada como imagen ({pixels.Width} × {pixels.Height}). Pégala con Ctrl+V donde quieras."), Paleta.Good);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); SetStatus(T($"No se pudo copiar: {Reason.Of(e)}"), Paleta.Bad); }
    }

    private async Task SavePageImageAsync(int page)
    {
        if (_session is not { } session) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!session.CanCopy) { SetStatus(T("El autor de este PDF no permite copiar ni exportar su contenido."), Paleta.Bad); return; }
        if (!await CommitAllAsync()) return;
        if (await PickSaveAsync(T("Guardar la página como imagen"), T($"{Path.GetFileNameWithoutExtension(session.DisplayName)}_pág{page + 1}.png"), (T("Imagen PNG"), "png"), (T("Imagen JPG"), "jpg")) is not { } path) return;
        bool jpg = Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg";
        try
        {
            await Task.Run(() =>
            {
                PageBitmap bitmap = session.View.Render(page, 300 / 72.0);
                // Una página enorme no cabe a 300 ppp: se apuntan los que de verdad lleva.
                double real = bitmap.Width / session.Render.GetGeometry(page).Displayed.Width * 72;
                File.WriteAllBytes(path, Pictures.Encode(bitmap, jpg, 90, (int)Math.Round(real), false));
            });
            SetStatus(T($"Página {page + 1} guardada en {Path.GetFileName(path)}."), Paleta.Good);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { SetStatus(T($"No se pudo guardar: {Reason.Of(e)}"), Paleta.Bad); }
    }

    private static string CopiesFolder => Path.Combine(Brand.TempFolder, "copiadas");
    private static bool IsOwnCopy(string path) => Path.GetFullPath(path).StartsWith(Path.GetFullPath(CopiesFolder), StringComparison.OrdinalIgnoreCase);

    /// <summary>Copia páginas como un PDF: se pega aquí, en otra ventana del programa, en un correo o en una carpeta.</summary>
    private async Task CopyPagesAsync(IReadOnlyList<int> pages)
    {
        if (_session is not { } session) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!session.CanModify || !session.CanCopy) { SetStatus(T("El autor de este PDF no permite copiar su contenido."), Paleta.Bad); return; }
        if (Clipboard is not { } clipboard || !await CommitAllAsync() || !await UnprotectedOutAsync(session, T("la copia"))) return;
        byte[] source = session.BytesToShare();
        string name = $"{Path.GetFileNameWithoutExtension(session.DisplayName)}_{PageRange(pages)}.pdf";
        try
        {
            string path = await Task.Run(() =>
            {
                byte[] copy = session.Locked(PageOperations.Extract(source, pages));
                ForgetOldCopies();
                // Cada copia, en su carpeta: la anterior puede seguir abierta en otro programa.
                string folder = Path.Combine(CopiesFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                Brand.PrivateFolder(CopiesFolder);
                Brand.PrivateFolder(folder);
                string target = Path.Combine(folder, name);
                File.WriteAllBytes(target, copy);
                return target;
            });
            if (await StorageProvider.TryGetFileFromPathAsync(path) is not { } file) throw new IOException(T("no se encuentra la copia."));
            await clipboard.SetFileAsync(file);
            await clipboard.FlushAsync();
            SetStatus(pages.Count == 1 ? T($"Página {pages[0] + 1} copiada. Pégala con el botón derecho en este PDF o en otro, o con Ctrl+V en un correo o una carpeta.")
                : T($"{pages.Count} páginas copiadas. Pégalas con el botón derecho en este PDF o en otro, o con Ctrl+V en un correo o una carpeta."), Paleta.Good);
        }
        catch (Exception e) when (e is not OutOfMemoryException) // también si otro programa tiene cogido el portapapeles
        {
            SetStatus(T($"No se pudo copiar: {Reason.Of(e)}"), Paleta.Bad);
        }
    }

    /// <summary>Las copias (páginas copiadas, el PDF que va a un correo, lo escaneado) llevan cosas del usuario: no se quedan en el equipo más de un día.</summary>
    private static void ForgetOldCopies()
    {
        try
        {
            string all = Path.GetDirectoryName(CopiesFolder)!;
            if (!Directory.Exists(all)) return;
            foreach (string folder in Directory.GetDirectories(all).Where(d => d != CopiesFolder).Concat(Directory.Exists(CopiesFolder) ? Directory.GetDirectories(CopiesFolder) : []))
                if (Directory.GetCreationTimeUtc(folder) < DateTime.UtcNow.AddDays(-1)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private async Task<IReadOnlyList<string>> CopiedPdfsAsync()
    {
        if (Clipboard is not { } clipboard) return [];
        try
        {
            // El menú no puede esperar a un programa colgado que tenga el portapapeles.
            var files = await clipboard.TryGetFilesAsync().WaitAsync(TimeSpan.FromMilliseconds(400));
            return files?.Select(f => f.TryGetLocalPath()).OfType<string>().Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && File.Exists(p)).ToList() ?? [];
        }
        catch (Exception) { return []; }
    }

    private async Task PasteFilesAsync(IReadOnlyList<string> paths, int at)
    {
        if (_session is null || !await CommitAllAsync()) return;
        int first = at;
        foreach (string path in paths)
        {
            int before = _session?.PageCount ?? 0;
            if (!await InsertFileAsync(path, at) || _session is null) return;
            at += _session.PageCount - before;
        }
        ShowPage(first);
    }

    // ───────────────────────── Información ─────────────────────────

    private async Task ShowPageInfoAsync(int page)
    {
        if (_session is not { } session) { SetStatus(T("Abre antes un PDF.")); return; }
        int added = _items.Count(i => i.PageIndex == page);
        var rows = await Task.Run(() => PageRows(session, page, added));
        await ShowRowsAsync(T($"Página {page + 1}"), rows);
    }

    private static List<(string Name, string Value)> PageRows(DocumentSession session, int page, int added)
    {
        PageGeometry geometry = session.Render.GetGeometry(page);
        var (w, h) = geometry.Displayed;
        var rows = new List<(string, string)> { (T("Página"), T($"{page + 1} de {session.PageCount}")), (T("Tamaño"), PageInfo.Size(w, h)) };
        if (geometry.Rotation != 0) rows.Add((T("Girada"), T($"{geometry.Rotation * 90}° a la derecha")));
        PageText text = session.Render.GetText(page);
        string all = text.Letters.Count == 0 ? "" : text.Copy(0, text.Letters.Count - 1);
        int words = all.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var images = session.Render.GetImageSizes(page);
        rows.Add((T("Texto"), words > 0 ? Plural(words, T("palabra"), T("palabras")) : images.Count > 0 ? T("No tiene: es una imagen o un escaneado") : T("No tiene")));
        if (images.Count > 0)
        {
            var dpi = images.Where(i => i.Dpi > 1).Select(i => Math.Round(i.Dpi)).ToList();
            rows.Add((T("Imágenes"), $"{images.Count}" + (dpi.Count == 0 ? "" : dpi.Min() == dpi.Max() ? $" · {dpi[0]:0} ppp" : T($" · de {dpi.Min():0} a {dpi.Max():0} ppp"))));
        }
        if (added > 0) rows.Add((T("Añadidos"), Plural(added, T("objeto o comentario"), T("objetos y comentarios"))));
        if (!session.CanModify) return rows;
        try
        {
            IReadOnlyList<(string Name, bool Embedded)> fonts;
            lock (session.EngineLock) fonts = PageInfo.Fonts(session.Engine, page);
            if (fonts.Count > 0) rows.Add((T("Fuentes"), string.Join("\n", fonts.Select(f => f.Embedded ? f.Name : f.Name + T(" (no va dentro del PDF)")))));
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { }
        return rows;
    }

    // ───────────────────────── Moverse ─────────────────────────

    private readonly TextBox _pageBox = new() { Width = 46, MinHeight = 28, FontSize = 13, Padding = new Thickness(4, 4), TextAlignment = TextAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsEnabled = false };
    private readonly Label _pageCount = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Paleta.TextMuted, FontSize = 13, Margin = new Thickness(4, 0, 2, 0) };

    private Control BuildPageBox()
    {
        _pageBox.GotFocus += (_, _) => Dispatcher.UIThread.Post(_pageBox.SelectAll);
        _pageBox.LostFocus += (_, _) => { UpdatePageLabel(); _pageBox.ClearSelection(); };
        _pageBox.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            if (e.Key == Key.Enter) GoToWritten();
            _scroll.Focus();
            UpdatePageLabel();
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                ToolButton(Icons.Prev, T("Página anterior"), () => GoToPage(CurrentPage() - _pagesPanel.Columns)), _pageBox, _pageCount,
                ToolButton(Icons.Next, T("Página siguiente"), () => GoToPage(CurrentPage() + _pagesPanel.Columns))
            }
        };
    }

    private void FocusPageBox()
    {
        if (_session is null) return;
        if (_tool == Tool.Organize) SetTool(Tool.Select);
        _pageBox.Focus();
    }

    private MenuItem TwoPagesItem()
    {
        var item = new MenuItem { Header = T("_Dos páginas a la vez"), ToggleType = MenuItemToggleType.CheckBox };
        item.Click += (_, _) => ShowColumns(item.IsChecked ? 2 : 1);
        return item;
    }

    private void ShowColumns(int columns)
    {
        int page = CurrentPage();
        _pagesPanel.Columns = columns;
        if (_fitWidth) ApplyZoom(FitZoom(), keepFit: true);
        Dispatcher.UIThread.Post(() => { GoToPage(page); ScheduleVisibleWork(); }, DispatcherPriority.Loaded);
    }

    /// <summary>La parte de la página que se ve en la ventana, en puntos desde su esquina de arriba a la izquierda.</summary>
    private Rect? VisiblePart(PageView? page)
    {
        if (page?.TranslatePoint(default, _scroll) is not { } corner) return null;
        Rect seen = new Rect(_scroll.Viewport).Intersect(new Rect(corner, page.Bounds.Size)).Translate(-(Vector)corner);
        if (seen.Width < 4 || seen.Height < 4) return null;
        if (page.Turn != 0)
        {
            (double w, double h) = page.Geometry.Turned(-page.Turn).Displayed;
            var part = PartOf(page, page.ToUser(seen));
            return new Rect(part.Left * w, part.Top * h, (part.Right - part.Left) * w, (part.Bottom - part.Top) * h);
        }
        return new Rect(seen.X / page.Scale, seen.Y / page.Scale, seen.Width / page.Scale, seen.Height / page.Scale);
    }

    // ───────────────────────── Pantalla completa ─────────────────────────

    private Control[] _chrome = [];
    private (WindowState State, bool Left, Tool Tool, bool Fit, bool FitPage, double Zoom)? _beforeFullScreen;
    private readonly Border _fullScreenHint = new()
    {
        IsVisible = false, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 24),
        Padding = new Thickness(16, 8), CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x20, 0x20, 0x20)),
        Child = new Label { Text = Keyboard.Say(T("Esc o F11 para salir · flechas para pasar de página")), Foreground = Brushes.White, FontSize = 14 }
    };

    private void ToggleFullScreen()
    {
        int page = CurrentPage();
        if (_beforeFullScreen is { } before)
        {
            _beforeFullScreen = null;
            foreach (Control part in _chrome) part.IsVisible = true;
            ShowPanel();
            RefreshTabs();
            _leftPanel.IsVisible = before.Left;
            _fullScreenHint.IsVisible = false;
            WindowState = before.State;
            SetTool(before.Tool);
            _fitPage = before.FitPage;
            ApplyZoom(before.Fit ? FitZoom() : before.Zoom, before.Fit);
        }
        else
        {
            if (_session is null) { SetStatus(T("Abre antes un PDF.")); return; }
            if (_editorBox is not null || _textEditor is not null) { _ = CommitAllAsync(); }
            _beforeFullScreen = (WindowState, _leftPanel.IsVisible, _tool, _fitWidth, _fitPage, _zoom);
            SetTool(Tool.Hand);
            foreach (Control part in _chrome) part.IsVisible = false;
            ShowPanel();
            RefreshTabs();
            _toolsView.IsVisible = false;
            _leftPanel.IsVisible = false;
            HideSearch();
            WindowState = WindowState.FullScreen;
            _fitPage = true;
            ApplyZoom(FitZoom(), keepFit: true);
            _fullScreenHint.IsVisible = true;
            DispatcherTimer.RunOnce(() => _fullScreenHint.IsVisible = false, TimeSpan.FromSeconds(3));
            _scroll.Focus();
        }
        // Dos vueltas: primero se coloca la ventana y después las páginas a su zoom nuevo.
        Dispatcher.UIThread.Post(() => Dispatcher.UIThread.Post(() => { GoToPage(page); ScheduleVisibleWork(); }, DispatcherPriority.Background), DispatcherPriority.Background);
    }

    private bool FullScreenKey(Key key)
    {
        int step = _pagesPanel.Columns;
        int? target = key switch
        {
            Key.Right or Key.Down or Key.PageDown or Key.Space or Key.Enter => CurrentPage() + step,
            Key.Left or Key.Up or Key.PageUp or Key.Back => CurrentPage() - step,
            Key.Home => 0,
            Key.End => _pages.Count - 1,
            _ => null
        };
        if (target is not { } page) return false;
        GoToPage(page);
        return true;
    }
}

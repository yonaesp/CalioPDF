using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>La herramienta «Organizar páginas»: la cuadrícula de miniaturas y sus operaciones. Cada operación es una
/// versión nueva del documento (Deshacer la quita).</summary>
public sealed partial class MainWindow
{
    private IReadOnlyCollection<int>? _selectAfterChange;
    /// <summary>El documento firmado que ya se ha dicho que se quiere cambiar. En otro se vuelve a preguntar.</summary>
    private DocumentSession? _signedAccepted;
    private bool _organizerThumbsRunning;
    private bool _organizerThumbsAgain;

    private void SetupOrganizer()
    {
        _organizer.SelectionChanged += UpdatePanel;
        _organizer.VisibleChanged += () => _ = RenderOrganizerThumbsAsync();
        _organizer.MenuRequested += (at, index) =>
        {
            if (!_organizer.Selected.Contains(index)) _organizer.Select([index]);
            OpenMenu(at, _organizer.Selected.Count > 1 ? SelectedPagesItems() : null, () => index);
        };
        _organizer.MoveRequested += (pages, before) => _ = MovePagesAsync(pages, before);
        _organizer.OpenRequested += index =>
        {
            SetTool(Tool.Select);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => GoToPage(index), Avalonia.Threading.DispatcherPriority.Loaded);
        };
    }

    private bool _leftPanelBeforeOrganizing;

    private void ShowOrganizer()
    {
        // Lo que se está aplicando se cierra solo al acabar.
        if (_editorBox is not null && !_applying) CloseEditor();
        // La cuadrícula ya son las miniaturas: el panel izquierdo sobra mientras se organiza.
        _leftPanelBeforeOrganizing = _leftPanel.IsVisible;
        _leftPanel.IsVisible = false;
        HideSearch();
        ResetOrganizer([CurrentPage()]);
        _scroll.IsVisible = false;
        _organizer.IsVisible = _session is not null;
        _organizer.Focus();
    }

    private void HideOrganizer()
    {
        int target = _organizer.Selected.Count > 0 ? _organizer.Selected.Min() : CurrentPage();
        _organizer.IsVisible = false;
        _scroll.IsVisible = true;
        _leftPanel.IsVisible = _leftPanelBeforeOrganizing || _leftPanel.IsVisible;
        ScheduleThumbs();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { GoToPage(target); ScheduleVisibleWork(); }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void ResetOrganizer(IEnumerable<int> select)
    {
        _organizer.Reset(_session?.PageCount ?? 0, select);
        _organizer.IsVisible = _session is not null && _tool == Tool.Organize;
        _ = RenderOrganizerThumbsAsync();
    }

    /// <summary>Tras una operación: mismas casillas si no cambió el número de páginas, y la selección que dejó.</summary>
    private void RefreshOrganizer()
    {
        IReadOnlyCollection<int> select = _selectAfterChange ?? _organizer.Selected.ToList();
        _selectAfterChange = null;
        if (_organizer.Count != (_session?.PageCount ?? 0)) ResetOrganizer(select);
        else
        {
            _organizer.Select(select);
            _ = RenderOrganizerThumbsAsync();
        }
        UpdatePanel();
    }

    private async Task RenderOrganizerThumbsAsync()
    {
        if (_organizerThumbsRunning) { _organizerThumbsAgain = true; return; }
        _organizerThumbsRunning = true;
        try
        {
            do
            {
                _organizerThumbsAgain = false;
                DocumentSession? session = _session;
                if (session is null || _tool != Tool.Organize) break;
                // Primero las que se ven; después el resto, para que al bajar ya estén.
                var order = _organizer.VisibleIndices().ToList();
                order.AddRange(Enumerable.Range(0, _organizer.Count).Except(order));
                foreach (int i in order)
                {
                    if (session != _session || _organizerThumbsAgain || i >= session.PageCount) break;
                    if (_organizer.ThumbnailVersion(i) == session.Version) continue;
                    int version = session.Version;
                    PageGeometry g = session.Render.GetGeometry(i);
                    (double w, double h) = g.Displayed;
                    double scale = Math.Min(OrganizeView.TileWidth / Math.Max(1, w), OrganizeView.TileWidth * 1.3 / Math.Max(1, h)) * RenderScaling;
                    PageBitmap bitmap;
                    try { bitmap = await Task.Run(() => session.View.Render(i, scale)); }
                    catch (Exception e) when (e is InvalidDataException or ObjectDisposedException) { continue; }
                    if (session == _session && version == session.Version) _organizer.SetThumbnail(i, bitmap, version);
                }
            } while (_organizerThumbsAgain);
        }
        finally { _organizerThumbsRunning = false; }
    }

    private bool OrganizeKey(Key key, bool ctrl)
    {
        if (Keyboard.Deletes(key)) { _ = DeleteSelectedAsync(); return true; }
        if (ctrl && key == Key.A) { _organizer.SelectAll(); return true; }
        if (key == Key.Escape) { if (Selection.Count > 0) _organizer.Select([]); else SetTool(Tool.Select); return true; }
        return false;
    }

    // ───────────────────────── Operaciones ─────────────────────────

    private IReadOnlyList<int> Selection => _organizer.Selected.Order().ToList();

    /// <summary>Hace una operación de páginas sobre el documento actual y la deja como versión nueva.</summary>
    private async Task<bool> RunPageOperationAsync(Func<byte[], byte[]> operation, string done, IReadOnlyCollection<int>? selectAfter = null)
    {
        DocumentSession? session = _session;
        if (session is null) return false;
        if (session.IsSigned && _signedAccepted != session)
        {
            string answer = await Dialogs.AskAsync(this, T("Documento firmado"),
                T("Este PDF lleva firma digital. Si cambias sus páginas, la firma deja de valer. ¿Seguir?"), T("Seguir"), T("Cancelar"));
            if (answer != T("Seguir")) return false;
            _signedAccepted = session;
        }
        if (!session.CanModify) { SetStatus(LockedMessage, Paleta.Bad); return false; }
        SetStatus(T("Trabajando…"));
        // Las páginas elegidas son las que había al pedirlo: con otra orden por delante, los números ya son de otras.
        IReadOnlyList<int> pages = session.PageIds;
        await _editGate.WaitAsync();
        byte[] source = session.Bytes;
        byte[] result;
        try
        {
            if (session != _session) return false;
            if (!ReferenceEquals(pages, session.PageIds) && !pages.SequenceEqual(session.PageIds)) { SetStatus(T("Las páginas han cambiado entretanto: repítelo."), Paleta.Bad); return false; }
            result = await Task.Run(() => operation(source));
            if (_testSlow > 0) await Task.Delay(_testSlow);
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is IOException or UnauthorizedAccessException)
        {
            SetStatus(T($"No se pudo: {Reason.Of(e)}"), Paleta.Bad);
            return false;
        }
        finally { _editGate.Release(); }
        if (session != _session) return false;
        if (ReferenceEquals(result, source)) { SetStatus(T("Sin cambios.")); return true; }
        _selectAfterChange = selectAfter;
        session.Push(result, new OtherChange(operation) { MovesPages = true });
        SetStatus(done, Paleta.Good);
        return true;
    }

    private Task RotateSelectedAsync(bool clockwise)
    {
        var pages = Selection;
        if (pages.Count == 0) { SetStatus(T("Elige antes alguna página.")); return Task.CompletedTask; }
        return RunPageOperationAsync(b => PageOperations.Rotate(b, pages, clockwise),
            T($"{Plural(pages.Count, T("página girada"), T("páginas giradas"))} a la {(clockwise ? T("derecha") : T("izquierda"))}."), pages);
    }

    private Task DeleteSelectedAsync()
    {
        var pages = Selection;
        if (pages.Count == 0) { SetStatus(T("Elige antes alguna página.")); return Task.CompletedTask; }
        int next = Math.Min(pages[0], (_session?.PageCount ?? 1) - pages.Count - 1);
        return RunPageOperationAsync(b => PageOperations.Delete(b, pages), $"{Plural(pages.Count, T("página eliminada"), T("páginas eliminadas"))}.",
            [Math.Max(0, next)]);
    }

    private Task MovePagesAsync(IReadOnlyCollection<int> pages, int before)
    {
        int count = _session?.PageCount ?? 0;
        List<int> order = PageOperations.NewOrder(count, pages, before);
        var moved = pages.Select(p => order.IndexOf(p)).Where(i => i >= 0).ToList();
        return RunPageOperationAsync(b => PageOperations.Move(b, pages, before), $"{Plural(pages.Count, T("página movida"), T("páginas movidas"))}.", moved);
    }

    /// <summary>Dónde se inserta: detrás de la última página elegida, o al final.</summary>
    private int InsertionPoint() => _organizer.Selected.Count > 0 ? _organizer.Selected.Max() + 1 : _session?.PageCount ?? 0;

    private Task InsertBlankAsync()
    {
        int at = InsertionPoint();
        return RunPageOperationAsync(b => PageOperations.InsertBlank(b, at, Math.Max(0, at - 1)), T("Página en blanco insertada."), [at]);
    }

    private async Task InsertFromFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Insertar páginas de otro PDF"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(T("Documentos PDF")) { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] }]
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        await InsertFileAsync(path, InsertionPoint());
    }

    private async Task<bool> InsertFileAsync(string path, int at)
    {
        byte[] other;
        try { other = DocumentSession.Readable(await File.ReadAllBytesAsync(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se pudo leer: {Reason.Of(e)}"), Paleta.Bad); return false; }
        int added;
        try { using var probe = PdfiumDocument.Open(other); added = probe.PageCount; }
        catch (Exception e) when (e is InvalidDataException or UnauthorizedAccessException) { SetStatus(T($"No se puede insertar: {Reason.Of(e)}"), Paleta.Bad); return false; }
        return await RunPageOperationAsync(b => PageOperations.InsertDocument(b, at, other),
            T($"{Plural(added, T("página insertada"), T("páginas insertadas"))} de {Path.GetFileName(path)}."), Enumerable.Range(at, added).ToList());
    }

    private Task ExtractSelectedAsync()
    {
        var pages = Selection;
        if (pages.Count == 0) { SetStatus(T("Elige antes las páginas que quieres extraer.")); return Task.CompletedTask; }
        return ExtractAsync(pages);
    }

    /// <param name="remove">Al terminar se quitan de este documento. Se puede deshacer.</param>
    private async Task ExtractAsync(IReadOnlyList<int> pages, bool remove = false)
    {
        if (_session is null) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!await CommitOutAsync() || _session is null || !await UnprotectedOutAsync(_session, T("lo que se extrae"))) return;
        if (await PickSaveAsync(pages.Count == 1 ? T("Extraer la página a un PDF nuevo") : T("Extraer páginas a un PDF nuevo"),
                $"{Path.GetFileNameWithoutExtension(_session.DisplayName)}_{PageRange(pages)}.pdf", (T("Documento PDF"), "pdf")) is { } path) await ExtractToAsync(pages, path, remove);
    }

    private async Task ExtractEachAsync(IReadOnlyList<int> pages, string? folder = null)
    {
        if (_session is null || !await CommitOutAsync() || _session is not { } session || !await UnprotectedOutAsync(session, T("cada página"))) return;
        if (folder is null)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Carpeta para las páginas") });
            if (folders.Count == 0 || (folder = folders[0].TryGetLocalPath()) is null) return;
        }
        byte[] source = session.BytesToShare();
        string stem = Path.GetFileNameWithoutExtension(session.DisplayName), digits = "D" + $"{session.PageCount}".Length;
        try
        {
            SetStatus(T("Extrayendo…"));
            await Task.Run(() => { foreach (int page in pages) File.WriteAllBytes(Free(Path.Combine(folder, $"{stem}_{(page + 1).ToString(digits)}.pdf")), session.Locked(PageOperations.Extract(source, [page]))); });
            SetStatus(T($"{Plural(pages.Count, T("página extraída"), T("páginas extraídas"))}, cada una en su PDF, en {folder}."), Paleta.Good);
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se pudo extraer: {Reason.Of(e)}"), Paleta.Bad); }
    }

    private async Task<bool> ExtractToAsync(IReadOnlyList<int> pages, string path, bool remove = false)
    {
        if (_session is not { } session) return false;
        byte[] source = session.BytesToShare();
        try
        {
            byte[] extracted = await Task.Run(() => session.Locked(PageOperations.Extract(source, pages)));
            await SafeFile.WriteAsync(path, extracted);
            string said = T($"{Plural(pages.Count, T("página extraída"), T("páginas extraídas"))} a {Path.GetFileName(path)}.");
            if (remove && session == _session && pages.Count < session.PageCount) await RunPageOperationAsync(b => PageOperations.Delete(b, pages), said + T(" Ya no están en este documento."), [Math.Max(0, Math.Min(pages[0], session.PageCount - pages.Count - 1))]);
            else SetStatus(said, Paleta.Good);
            return true;
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is IOException or UnauthorizedAccessException)
        {
            SetStatus(T($"No se pudo extraer: {Reason.Of(e)}"), Paleta.Bad);
            return false;
        }
    }

    private async Task SplitAsync()
    {
        if (_session is null) return;
        int pages = _session.PageCount;
        if (pages < 2) { SetStatus(T("Un PDF de una página no se puede dividir.")); return; }
        int? every = await Dialogs.AskNumberAsync(this, T("Dividir el documento"),
            T($"El documento tiene {pages} páginas. ¿Cuántas páginas quieres en cada parte?"), 1, pages - 1, Math.Max(1, pages / 2));
        if (every is null || _session is null || !await UnprotectedOutAsync(_session, T("cada parte"))) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Carpeta para las partes"), AllowMultiple = false });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } folder) return;
        await SplitToAsync(every.Value, folder);
    }

    private async Task<bool> SplitToAsync(int every, string folder)
    {
        if (_session is not { } session) return false;
        byte[] source = session.BytesToShare();
        string stem = Path.GetFileNameWithoutExtension(session.DisplayName);
        try
        {
            int made = 0;
            // Sin pisar lo que haya: en la carpeta puede haber partes de otra vez, y solo se ha elegido la carpeta.
            await Task.Run(() =>
            {
                foreach (var part in PageOperations.SplitEvery(source, every)) File.WriteAllBytes(Free(Path.Combine(folder, $"{stem}_parte{++made}.pdf")), session.Locked(part.Bytes));
            });
            SetStatus(T($"Dividido en {made} partes de hasta {every} páginas, en {folder}."), Paleta.Good);
            return true;
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is IOException or UnauthorizedAccessException)
        {
            SetStatus(T($"No se pudo dividir: {Reason.Of(e)}"), Paleta.Bad);
            return false;
        }
    }

    private async Task CombineFilesAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Combinar archivos: elige dos o más"),
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType(T("PDF, Word, imágenes…")) { Patterns = ["*.pdf", .. Core.Creation.Importer.Extensions.Select(e => "*" + e)] }, new FilePickerFileType(T("Documentos PDF")) { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] }]
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().OrderBy(p => Path.GetFileName(p), StringComparer.CurrentCultureIgnoreCase).ToList();
        if (paths.Count == 0 || ToolCatalog.Find("combinar") is not { } tool) return;
        if (paths.Select(ToolForm.OddName).FirstOrDefault(o => o is not null) is { } odd) { SetStatus(odd, Paleta.Bad); return; }
        // En el formulario se cambian de orden, se añaden más y se pide el índice o la portada.
        var values = Remembered(tool) is { } last ? new Dictionary<string, string>(last) : tool.Defaults();
        values["ficheros"] = string.Join('\n', paths);
        await OpenToolAsync(tool, values);
    }

    private async Task<bool> CombinePathsAsync(IReadOnlyList<string> paths)
    {
        SetStatus(T($"Combinando {paths.Count} archivos…"));
        try
        {
            byte[] combined = await Task.Run(async () =>
            {
                var data = new List<byte[]>();
                foreach (string p in paths) data.Add(DocumentSession.Readable(await File.ReadAllBytesAsync(p)));
                return PageOperations.Combine(data);
            });
            DocumentSession made = DocumentSession.Unsaved(combined, T("Combinado.pdf"));
            await ShowNewAsync(made);
            SetStatus(T($"Combinados {paths.Count} archivos ({made.PageCount} páginas). Guárdalo con Ctrl+S."), Paleta.Good);
            return true;
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is IOException or UnauthorizedAccessException)
        {
            SetStatus(T($"No se pudo combinar: {Reason.Of(e)}"), Paleta.Bad);
            return false;
        }
    }

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    /// <summary>«págs_3-5» o «pág_2» para el nombre de un fichero.</summary>
    private static string PageRange(IReadOnlyList<int> pages) => pages.Count == 1 ? T($"pág_{pages[0] + 1}")
        : pages[^1] - pages[0] + 1 == pages.Count ? T($"págs_{pages[0] + 1}-{pages[^1] + 1}") : T($"{pages.Count}_págs");

    // ───────────────────────── Panel derecho ─────────────────────────

    private void BuildOrganizePanel(StackPanel panel)
    {
        int count = _session?.PageCount ?? 0, selected = _organizer.Selected.Count;
        panel.Children.Add(Heading(T("Organizar páginas")));
        panel.Children.Add(ActionButton(Icons.Prev, T("Volver al documento"), true, () => SetTool(Tool.Select)));
        panel.Children.Add(Muted(selected == 0
            ? T($"{Plural(count, T("página"), T("páginas"))}. Elige con clic, Ctrl+clic o Mayús+clic; arrastra para cambiarlas de sitio.")
            : T($"{Plural(selected, T("página elegida"), T("páginas elegidas"))} de {count}.")));

        panel.Children.Add(Group(T("Girar"),
            ActionButton(Icons.RotateLeft, T("Izquierda"), selected > 0, () => _ = RotateSelectedAsync(false)),
            ActionButton(Icons.Rotate, T("Derecha"), selected > 0, () => _ = RotateSelectedAsync(true))));
        panel.Children.Add(ActionButton(Icons.Trash, T("Eliminar"), selected > 0 && selected < count, () => _ = DeleteSelectedAsync()));
        panel.Children.Add(new Border { Height = 1, Background = Paleta.Divider, Margin = new Thickness(0, 4) });
        panel.Children.Add(Muted(selected > 0 ? T($"Insertar detrás de la página {_organizer.Selected.Max() + 1}:") : T("Insertar al final:")));
        panel.Children.Add(ActionButton(Icons.Insert, T("Página en blanco"), true, () => _ = InsertBlankAsync()));
        panel.Children.Add(ActionButton(Icons.Open, T("Páginas de otro PDF…"), true, () => _ = InsertFromFileAsync()));
        panel.Children.Add(new Border { Height = 1, Background = Paleta.Divider, Margin = new Thickness(0, 4) });
        panel.Children.Add(ActionButton(Icons.Extract, T("Extraer a un PDF nuevo…"), selected > 0, () => _ = ExtractSelectedAsync()));
        panel.Children.Add(ActionButton(Icons.Split, T("Dividir en partes…"), count > 1, () => _ = SplitAsync()));
        panel.Children.Add(ActionButton(Icons.Combine, T("Combinar archivos…"), true, () => _ = CombineFilesAsync()));
        panel.Children.Add(Muted(T("Supr elimina · Ctrl+A elige todas · doble clic abre la página · Ctrl+Z deshace")));
    }

    private static Control Group(string title, params Control[] buttons)
    {
        var row = new UniformGrid { Columns = buttons.Length };
        foreach (Control b in buttons) { b.Margin = new Thickness(0, 0, 4, 0); row.Children.Add(b); }
        return new StackPanel { Spacing = 4, Children = { new Label { Text = title, FontSize = 11, Foreground = Paleta.TextMuted }, row } };
    }

    private static Button ActionButton(string icon, string text, bool enabled, Action action)
    {
        var button = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { Icons.Make(icon, 16), new Label { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 } }
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = Paleta.ChromeAlt,
            Padding = new Thickness(10, 6),
            IsEnabled = enabled,
            Opacity = enabled ? 1 : 0.45
        };
        button.Click += (_, _) => action();
        return button;
    }
}

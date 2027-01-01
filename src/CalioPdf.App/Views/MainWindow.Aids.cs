using CalioPdf.Core.Documents;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Ayudas para mirar: regla, cuadrícula y lupa. Y buscar en todos los PDF de una carpeta.</summary>
public sealed partial class MainWindow
{
    private MenuItem CheckItem(string text, string gesture, bool on, Action<bool> change)
    {
        var item = new MenuItem { Header = text, ToggleType = MenuItemToggleType.CheckBox, IsChecked = on };
        if (gesture.Length > 0) item.InputGesture = KeyGesture.Parse(gesture);
        item.Click += (_, _) => change(item.IsChecked);
        return item;
    }

    private MenuItem RulersItem() { PageView.Rulers = _prefs.Rulers; return CheckItem(T("Re_glas"), "", _prefs.Rulers, on => SetAids(_prefs.Grid, on)); }
    private MenuItem GridItem() { PageView.Grid = _prefs.Grid; return CheckItem(T("_Cuadrícula"), "", _prefs.Grid, on => SetAids(on, _prefs.Rulers)); }
    private MenuItem LoupeItem() => _loupeItem = CheckItem(T("_Lupa"), "", false, SetLoupe);

    private void SetAids(bool grid, bool rulers)
    {
        PageView.Grid = _prefs.Grid = grid;
        PageView.Rulers = _prefs.Rulers = rulers;
        _prefs.Save();
        foreach (PageView page in _pages) page.Redraw();
    }

    // ───────────────────────── Lupa ─────────────────────────

    private const double LoupeZoom = 3, LoupeWidth = 340, LoupeHeight = 220;
    private MenuItem _loupeItem = null!;
    private readonly Image _loupeImage = new() { Stretch = Stretch.None };
    private Border? _loupe;
    private (PageView Page, int Version, double Scale, Bitmap Bitmap, PixelRect At, PixelSize All)? _loupeSource;
    private bool _loupeBusy;

    private Border BuildLoupe()
    {
        _loupeImage.RenderTransformOrigin = RelativePoint.TopLeft;
        return _loupe = new Border
        {
            IsVisible = false, IsHitTestVisible = false, Width = LoupeWidth, Height = LoupeHeight, ClipToBounds = true, Background = Brushes.White,
            BorderBrush = Paleta.AccentBrush, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, BoxShadow = BoxShadows.Parse("0 3 12 0 #55000000"),
            Child = new Canvas { Children = { _loupeImage } }
        };
    }

    private void SetLoupe(bool on)
    {
        _loupeItem.IsChecked = on;
        if (on) { SetStatus(T("Pasa el ratón por la página para verla ampliada. Esc para quitar la lupa.")); return; }
        _loupe!.IsVisible = false;
        _loupeSource = null;
        _loupeImage.Source = null;
    }

    private async Task MoveLoupeAsync(PageView page, PointerEventArgs e)
    {
        if (!_loupeItem.IsChecked || _loupe is null || _session is not { } session) return;
        Point at = e.GetPosition(page), outside = e.GetPosition(_loupe.Parent as Visual);
        // Si lo que hay pintado llega a todo lo que enseña la lupa en ese punto.
        bool Covers(PixelRect part, PixelSize all)
        {
            double x = at.X / page.Bounds.Width * all.Width, y = at.Y / page.Bounds.Height * all.Height, dx = LoupeWidth * RenderScaling / 2, dy = LoupeHeight * RenderScaling / 2;
            return part.X <= Math.Max(0, x - dx) && part.Y <= Math.Max(0, y - dy) && part.Right >= Math.Min(all.Width, x + dx) && part.Bottom >= Math.Min(all.Height, y + dy);
        }
        double scale = page.Scale * RenderScaling * LoupeZoom;
        if (_loupeSource is not { } source || source.Page != page || source.Version != session.Version || Math.Abs(source.Scale - scale) > 0.001 || !Covers(source.At, source.All))
        {
            if (_loupeBusy) return;
            _loupeBusy = true;
            int version = session.Version;
            try
            {
                // De una página muy grande, solo lo de alrededor del puntero: entera serían cientos de MB.
                (int all, int high) = Core.Rendering.PdfiumDocument.SizeAt(page.Geometry, scale);
                bool whole = (long)all * high <= 16_000_000;
                int wide = whole ? all : Math.Min(all, (int)(LoupeWidth * RenderScaling * 4)), tall = whole ? high : Math.Min(high, (int)(LoupeHeight * RenderScaling * 4));
                int left0 = Math.Clamp((int)(at.X / page.Bounds.Width * all) - wide / 2, 0, all - wide), top0 = Math.Clamp((int)(at.Y / page.Bounds.Height * high) - tall / 2, 0, high - tall);
                PageBitmap drawn = await Task.Run(() => session.View.RenderPart(page.PageIndex, scale, left0, top0, wide, tall, turn: page.Turn));
                _loupeSource = source = (page, version, scale, PageView.ToBitmap(drawn), new PixelRect(left0, top0, wide, tall), new PixelSize(all, high));
            }
            catch (Exception x) when (x is InvalidDataException or ObjectDisposedException) { return; }
            finally { _loupeBusy = false; }
            if (!_loupeItem.IsChecked || session != _session) return;
        }
        _loupeImage.Source = source.Bitmap;
        double k = page.Bounds.Width * LoupeZoom / source.All.Width;
        _loupeImage.Width = source.Bitmap.PixelSize.Width;
        _loupeImage.Height = source.Bitmap.PixelSize.Height;
        _loupeImage.RenderTransform = new ScaleTransform(k, k);
        Canvas.SetLeft(_loupeImage, LoupeWidth / 2 - at.X * LoupeZoom + source.At.X * k);
        Canvas.SetTop(_loupeImage, LoupeHeight / 2 - at.Y * LoupeZoom + source.At.Y * k);
        // Al lado del puntero, sin taparlo ni salirse.
        Size room = (_loupe.Parent as Control)?.Bounds.Size ?? default;
        double left = outside.X + 24 + LoupeWidth > room.Width ? outside.X - 24 - LoupeWidth : outside.X + 24;
        _loupe.Margin = new Thickness(Math.Max(0, left), Math.Clamp(outside.Y - LoupeHeight / 2, 0, Math.Max(0, room.Height - LoupeHeight)), 0, 0);
        _loupe.IsVisible = true;
    }

    // ───────────────────────── Buscar en una carpeta ─────────────────────────

    private sealed record FolderHit(string File, int Page, string Text, int Count);
    /// <summary>Un paso de la búsqueda: algo encontrado, o un fichero acabado (que no se ha podido leer, o que es un escaneo sin texto).</summary>
    private readonly record struct FolderStep(FolderHit? Hit, bool File = false, bool Unread = false, bool Scan = false);

    /// <summary>La lista entera, para Excel: con punto y coma y la marca de UTF-8, el que está en español la abre bien con doble clic.</summary>
    private static byte[] HitList(IEnumerable<FolderHit> hits) => [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(string.Concat(
        hits.Select(h => new[] { Path.GetFileName(h.File), $"{h.Page + 1}", $"{h.Count}", h.Text, h.File }).Prepend([T("Fichero"), T("Página"), T("Veces"), T("Texto"), T("Dónde está")])
            .Select(row => string.Join(';', row.Select(c => Core.Conversion.SheetWriter.Cell(c))) + "\r\n")))];

    private async Task SearchFolderAsync()
    {
        var query = new TextBox { PlaceholderText = T("Texto que buscar. ? vale por una letra, y * por varias"), Text = _searchBox.Text, MinHeight = 30, FontSize = 13 };
        var folder = new Label { Text = _prefs.SearchFolder ?? T("Ninguna carpeta elegida"), TextTrimming = TextTrimming.PathSegmentEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = Paleta.TextMuted };
        var choose = new Button { Content = T("Elegir carpeta…"), FontSize = 13 };
        var inside = new CheckBox { Content = T("También en sus subcarpetas"), IsChecked = true, FontSize = 13 };
        var state = new Label { Foreground = Paleta.TextMuted, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var results = new StackPanel { Spacing = 2 };
        var search = new Button { Content = T("Buscar"), IsDefault = true, Background = Paleta.AccentBrush, Foreground = Brushes.White, Padding = new Thickness(18, 6) };
        var list = new Button { Content = T("Guardar la lista…"), FontSize = 12, Padding = new Thickness(10, 4), IsVisible = false, VerticalAlignment = VerticalAlignment.Top };
        ToolTip.SetTip(list, T("En CSV: se abre con Excel"));
        var all = new List<FolderHit>();
        string? path = _prefs.SearchFolder;
        CancellationTokenSource? running = null;

        DockPanel.SetDock(choose, Dock.Right);
        DockPanel.SetDock(search, Dock.Right);
        DockPanel.SetDock(list, Dock.Right);
        var top = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(16, 16, 16, 8),
            Children = { query, new DockPanel { Children = { choose, folder } }, new DockPanel { Children = { search, inside } }, new DockPanel { Children = { list, state } } }
        };
        DockPanel.SetDock(top, Dock.Top);
        var window = new Window
        {
            Title = T("Buscar en varios PDF"), Width = 620, Height = Dialogs.Room(this, 560, 40), MinWidth = 420, MinHeight = 320, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Background = Paleta.Chrome, Content = new DockPanel { Children = { top, new ScrollViewer { Content = results, Padding = new Thickness(12, 0, 12, 12) } } }
        };
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        choose.Click += async (_, _) =>
        {
            var picked = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Carpeta con los PDF") });
            if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } local) return;
            folder.Text = path = _prefs.SearchFolder = local;
            _prefs.Save();
        };
        search.Click += async (_, _) =>
        {
            if (running is not null) { running.Cancel(); return; }
            string wanted = query.Text?.Trim() ?? "";
            if (wanted.Length == 0 || path is null) { state.Text = path is null ? T("Elige antes una carpeta.") : T("Escribe qué buscar."); return; }
            using var cancel = running = new CancellationTokenSource();
            search.Content = T("Parar");
            results.Children.Clear();
            all.Clear();
            list.IsVisible = false;
            int files = 0, hits = 0, unread = 0, scans = 0;
            var say = new Progress<FolderStep>(p =>
            {
                if (cancel.IsCancellationRequested && p.Hit is null) return;
                if (p.File) files++;
                if (p.Unread) unread++;
                if (p.Scan) scans++;
                if (p.Hit is { } hit) { hits += hit.Count; all.Add(hit); list.IsVisible = true; if (results.Children.Count < 1000) results.Children.Add(HitRow(hit, wanted)); }
                state.Text = T($"{hits} en {files} PDF") + (unread > 0 ? T($" · {unread} no se han podido leer (protegidos o dañados)") : "") + (scans > 0 ? T($" · {scans} sin texto: son escaneos") : "");
            });
            bool deep = inside.IsChecked == true;
            try { await Task.Run(() => SearchFiles(path, deep, wanted, say, cancel.Token)); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { state.Text = T($"No se pudo leer la carpeta: {Reason.Of(x)}"); }
            catch (OperationCanceledException) { }
            running = null;
            search.Content = T("Buscar");
        };
        list.Click += async (_, _) =>
        {
            var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = T("Guardar la lista"), SuggestedFileName = T("Encontrados.csv"), DefaultExtension = "csv", FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }] });
            if (file?.TryGetLocalPath() is not { } to) return;
            try { await File.WriteAllBytesAsync(to, HitList(all)); state.Text = T($"Lista guardada en {Path.GetFileName(to)}."); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { state.Text = T($"No se pudo guardar: {Reason.Of(x)}"); }
        };
        _folderHits = all;
        window.Closed += (_, _) => { running?.Cancel(); Dialogs.Current = null; };
        window.Opened += (_, _) => query.Focus();
        Dialogs.Current = (window, search);
        _folderSearch = window;
        window.Show(this);
        await Task.CompletedTask;
    }

    /// <summary>La búsqueda en una carpeta se queda abierta mientras se trabaja: no es estar ocupado.</summary>
    private Window? _folderSearch;
    private List<FolderHit> _folderHits = [];

    private Button HitRow(FolderHit hit, string wanted)
    {
        var row = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, Padding = new Thickness(8, 6),
            Content = new StackPanel
            {
                Children =
                {
                    new Label { Text = T($"{Path.GetFileName(hit.File)} · pág. {hit.Page + 1}") + (hit.Count > 1 ? T($" · {hit.Count} veces") : ""), FontWeight = FontWeight.SemiBold, FontSize = 13 },
                    new Label { Text = hit.Text, FontSize = 12, Foreground = Paleta.TextMuted, TextTrimming = TextTrimming.CharacterEllipsis }
                }
            }
        };
        ToolTip.SetTip(row, hit.File);
        row.Click += async (_, _) =>
        {
            if (!await OpenFileAsync(hit.File)) return;
            GoToPage(hit.Page);
            ShowSearch();
            _searchBox.Text = wanted;
            await SearchAsync();
        };
        return row;
    }

    private static void SearchFiles(string folder, bool deep, string wanted, IProgress<FolderStep> say, CancellationToken cancel)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = deep, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        foreach (string file in Directory.EnumerateFiles(folder, "*.pdf", options))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (new FileInfo(file).Length > 1_000_000_000) { say.Report(new(null, File: true, Unread: true)); continue; }
                using PdfiumDocument document = PdfiumDocument.Open(File.ReadAllBytes(file));
                int hits = 0;
                bool letters = false;
                for (int page = 0; page < document.PageCount && hits < 200; page++)
                {
                    cancel.ThrowIfCancellationRequested();
                    PageText text = document.GetText(page);
                    document.ForgetText(page); // con cientos de ficheros, guardarlo solo llenaría la memoria
                    letters |= text.Letters.Count > 0;
                    var found = text.FindWild(wanted);
                    if (found.Count == 0) continue;
                    hits++;
                    var (from, to) = found[0];
                    string around = text.Copy(Math.Max(0, from - 40), Math.Min(text.Letters.Count - 1, to + 60));
                    say.Report(new(new FolderHit(file, page, string.Join(' ', around.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), found.Count)));
                }
                say.Report(new(null, File: true, Scan: !letters && document.PageCount > 0));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or OutOfMemoryException or NotSupportedException) { say.Report(new(null, File: true, Unread: true)); }
        }
    }
}

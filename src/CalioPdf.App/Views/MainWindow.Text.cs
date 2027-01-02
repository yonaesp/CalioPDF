using CalioPdf.Core.Documents;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Seleccionar y copiar texto, buscar, y marcar lo seleccionado (resaltar, subrayar, tachar).</summary>
public sealed partial class MainWindow
{
    // ───────────────────────── Selección ─────────────────────────

    private (int Page, int Letter)? _textAnchor, _textFocus;
    private bool HasTextSelection => _textAnchor is not null && _textFocus is not null;

    /// <summary>El texto de una página; vacío si el documento se cierra o cambia mientras se lee.</summary>
    private static async Task<PageText> PageTextAsync(DocumentSession session, int page)
    {
        try { return await Task.Run(() => session.Render.GetText(page)); }
        catch (ObjectDisposedException) { return PageText.Empty; }
    }

    private async void BeginTextSelection(PageView page, Point point, int clicks)
    {
        ClearTextSelection();
        if (_session is not { } session) return;
        var drag = new Drag { Page = page, Mode = DragMode.Text, Start = point };
        _drag = drag;
        PageText text = session.TextIfLoaded(page.PageIndex) ?? await PageTextAsync(session, page.PageIndex);
        if (session != _session) return;
        var (x, y) = page.Geometry.ToUser(point.X, point.Y, page.Scale);
        int hit = text.Hit(x, y, clicks > 1 ? 6 : 40);
        if (hit < 0) return;
        if (clicks == 1) { _pendingAnchor = (page.PageIndex, hit); return; }
        var (from, to) = clicks == 2 ? text.WordAt(hit) : LineAt(text, hit);
        _textAnchor = (page.PageIndex, from);
        _textFocus = (page.PageIndex, to);
        _textAt = (page, point);
        ShowTextSelection();
    }

    private (int Page, int Letter)? _pendingAnchor;

    private static (int, int) LineAt(PageText text, int hit)
    {
        int a = hit, b = hit;
        while (a > 0 && text.Letters[a - 1].Text is not ("\r" or "\n")) a--;
        while (b < text.Letters.Count - 1 && text.Letters[b + 1].Text is not ("\r" or "\n")) b++;
        return (a, b);
    }

    private void ExtendTextSelection(Point inPanel)
    {
        if (_session is not { } session || (_textAnchor ?? _pendingAnchor) is not { } anchor) return;
        PageView? page = _pages.LastOrDefault(p => p.Bounds.Top <= inPanel.Y) ?? _pages.FirstOrDefault();
        if (page is null) return;
        // Con dos páginas a la vez, la de la columna donde está el puntero.
        page = _pages.LastOrDefault(p => Math.Abs(p.Bounds.Top - page.Bounds.Top) < 1 && p.Bounds.Left <= inPanel.X) ?? page;
        Point local = inPanel - page.Bounds.TopLeft;
        PageText text = session.TextIfLoaded(page.PageIndex) ?? session.Render.GetText(page.PageIndex);
        var (x, y) = page.Geometry.ToUser(local.X, local.Y, page.Scale);
        int hit = text.Hit(x, y);
        if (hit < 0) return;
        _textAnchor = anchor;
        _textFocus = (page.PageIndex, hit);
        _textAt = (page, local);
        ShowTextSelection();
    }

    private IEnumerable<(int Page, int From, int To)> SelectedRanges()
    {
        if (_session is not { } session || _textAnchor is not { } a || _textFocus is not { } b) yield break;
        if (a.CompareTo(b) > 0) (a, b) = (b, a);
        for (int p = a.Page; p <= b.Page; p++)
        {
            int count = session.Render.GetText(p).Letters.Count;
            if (count > 0) yield return (p, p == a.Page ? a.Letter : 0, p == b.Page ? b.Letter : count - 1);
        }
    }

    private void ShowTextSelection()
    {
        if (_session is not { } session) return;
        var ranges = SelectedRanges().ToDictionary(r => r.Page);
        foreach (PageView page in _pages)
        {
            IReadOnlyList<PdfContentBounds> boxes = ranges.TryGetValue(page.PageIndex, out var r) ? session.Render.GetText(page.PageIndex).Boxes(r.From, r.To) : [];
            if (boxes.Count == 0 && page.SelectedText.Count == 0) continue;
            page.SelectedText = boxes;
            page.Redraw();
        }
    }

    private void ClearTextSelection()
    {
        HideTextBar();
        _pendingAnchor = null;
        if (!HasTextSelection) return;
        _textAnchor = _textFocus = null;
        foreach (PageView page in _pages.Where(p => p.SelectedText.Count > 0)) { page.SelectedText = []; page.Redraw(); }
        UpdatePanel();
    }

    /// <summary>Dónde está el ratón mientras se selecciona.</summary>
    private (PageView Page, Point At)? _textAt;

    private async Task FinishTextSelectionAsync()
    {
        _pendingAnchor = null;
        if (!HasTextSelection) return;
        if (_placingSpec is { IsMarkup: true } spec) { await MarkSelectionAsync(spec); return; }
        UpdatePanel();
        SetStatus(T($"{SelectedText().Length} caracteres seleccionados · Ctrl+C los copia."));
        if (_textAt is { } at) ShowTextBar(at.Page, at.At);
    }

    private string SelectedText() => _session is not { } session ? "" : string.Join("\n", SelectedRanges().Select(r => session.Render.GetText(r.Page).Copy(r.From, r.To)));

    private Task CopySelectionAsync() => HasTextSelection ? CopyToClipboardAsync(SelectedText()) : Task.CompletedTask;

    private async Task CopyToClipboardAsync(string text, DocumentSession? from = null)
    {
        if (Clipboard is not { } clipboard || text.Length == 0) return;
        if ((from ?? _session) is { CanCopy: false }) { SetStatus(T("El autor de este PDF no permite copiar su texto."), Paleta.Bad); return; }
        await clipboard.SetTextAsync(OperatingSystem.IsWindows() ? text.Replace("\n", "\r\n") : text);
        SetStatus(T("Texto copiado."));
    }

    private async Task SelectPageTextAsync(PageView page)
    {
        if (_session is not { } session) return;
        PageText text = await PageTextAsync(session, page.PageIndex);
        if (text.Letters.Count == 0) { SetStatus(T("Esta página no tiene texto: será una imagen o un escaneado.")); return; }
        Pick(null);
        _textAnchor = (page.PageIndex, 0);
        _textFocus = (page.PageIndex, text.Letters.Count - 1);
        ShowTextSelection();
        UpdatePanel();
    }

    /// <summary>Una marca por página con todas las líneas seleccionadas.</summary>
    private async Task MarkSelectionAsync(OverlaySpec spec)
    {
        if (_session is not { } session) return;
        var ranges = SelectedRanges().ToList();
        ClearTextSelection();
        var marks = ranges.Select(r => (r.Page, Boxes: session.Render.GetText(r.Page).Boxes(r.From, r.To))).Where(m => m.Boxes.Count > 0).ToList();
        if (marks.Count == 0) return;
        var rotations = marks.ToDictionary(m => m.Page, m => _pages[m.Page].Geometry.Rotation);
        string author = AuthorName;
        await RunEditAsync(bytes =>
        {
            foreach (var (page, boxes) in marks)
            {
                OverlaySpec mark = spec with { Text = "", Quads = [.. boxes.Select(b => new[] { b.Left, b.Bottom, b.Right, b.Top })] };
                var area = new PdfContentBounds(boxes.Min(b => b.Left), boxes.Min(b => b.Bottom), boxes.Max(b => b.Right), boxes.Max(b => b.Top));
                // Las cajas de las letras van en el sentido del contenido: el dibujo no se gira.
                bytes = Overlays.Add(bytes, page, 0, area, mark, null, author);
            }
            return bytes;
        }, spec.Kind switch { OverlayKind.Highlight => T("Resaltado."), OverlayKind.Underline or OverlayKind.Squiggly => T("Subrayado."), _ => T("Tachado.") });
        _prefs.Remember(spec);
    }

    // ───────────────────────── Buscar ─────────────────────────

    private readonly TextBox _searchBox = new() { Width = 220, PlaceholderText = T("Buscar en el documento"), FontSize = 13, MinHeight = 30 };
    private readonly Label _searchCount = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Paleta.TextMuted, FontSize = 12, MinWidth = 62 };
    private Border? _searchBar;
    private List<(int Page, IReadOnlyList<PdfContentBounds> Boxes)> _hits = [];
    private int _hit = -1;
    private CancellationTokenSource? _searchCancel;
    private string _searchedFor = "";
    /// <summary>La última búsqueda llegó al final. La que sale sola al escribir corta la que esté en marcha, y sin esto se tomaba por buena, con cero resultados.</summary>
    private bool _searchDone;
    private Task _searching = Task.CompletedTask;
    /// <summary>La búsqueda que sale sola al dejar de escribir.</summary>
    private readonly DispatcherTimer _searchSoon = new() { Interval = TimeSpan.FromMilliseconds(300) };

    private bool SearchedThis => _searchedFor == (_searchBox.Text ?? "") && _searchedVersion == _session?.Version;

    /// <summary>Espera a que esté buscado lo que hay escrito. Si ya se está buscando, no empieza de nuevo.</summary>
    private async Task SearchedAsync()
    {
        // Si salta después, borra lo encontrado y tapa el «1 cambio hecho» con un «no está».
        _searchSoon.Stop();
        for (int i = 0; i < 10 && !(_searchDone && SearchedThis); i++) await (SearchedThis && !_searching.IsCompleted ? _searching : SearchAsync());
    }

    private Task SearchAsync(bool keep = false) => _searching = SearchNowAsync(keep);
    private int _searchedVersion = -1;

    private Border BuildSearchBar()
    {
        MakeSearchToggles();
        // Un mismo texto puede avisar dos veces: lo que ya se ha buscado, o se está buscando, no se repite.
        _searchSoon.Tick += (_, _) => { _searchSoon.Stop(); if (!SearchedThis || !_searchDone && _searching.IsCompleted) _ = SearchAsync(); };
        _searchBox.TextChanged += (_, _) => { _searchSoon.Stop(); _searchSoon.Start(); };
        _searchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Tab && e.Held() == KeyModifiers.None && _replaceRow.IsVisible) { _replaceBox.Focus(); _replaceBox.SelectAll(); e.Handled = true; }
            else if (e.Key is Key.Enter or Key.F3)
            {
                e.Handled = true;
                _searchSoon.Stop();
                if (!(_searchDone && SearchedThis)) await SearchedAsync();
                else StepHit((e.Held() & KeyModifiers.Shift) != 0 ? -1 : 1);
            }
        };
        // La lista, tan ancha como la fila de botones: si no, una línea larga estira la barra entera.
        _searchCount.LayoutUpdated += (_, _) => { if (_searchCount.Parent is Control { Bounds.Width: > 100 } row && Math.Abs(_searchList.Width - row.Bounds.Width) is not < 0.5) _searchList.Width = row.Bounds.Width; };
        _searchBar = new Border
        {
            IsVisible = false, Background = Paleta.Chrome, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 6), Margin = new Thickness(0, 8, 24, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            BoxShadow = BoxShadows.Parse("0 2 8 0 #33000000"),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 4,
                        Children =
                        {
                            _searchBox, _searchCount, _matchCase, _wholeWord, _listToggle,
                            ToolButton(Icons.Replace, T("Reemplazar (Ctrl+H)"), () => ShowReplace(!_replaceRow.IsVisible)),
                            ToolButton(Icons.Close, T("Cerrar (Esc)"), () => HideSearch(keep: true)),
                            ToolButton(Icons.Prev, T("Anterior (Mayús+Intro)"), () => StepHit(-1)),
                            ToolButton(Icons.Next, T("Siguiente (Intro)"), () => StepHit(1))
                        }
                    },
                    BuildReplaceRow(), BuildSearchList()
                }
            }
        };
        // Esc la cierra también desde sus botones.
        _searchBar.KeyDown += (_, e) => { if (e.Key == Key.Escape) { HideSearch(keep: true); e.Handled = true; } };
        return _searchBar;
    }

    private void ShowSearch()
    {
        if (_session is null || _searchBar is null) return;
        if (_tool == Tool.Organize) SetTool(Tool.Select);
        _searchBar.IsVisible = true;
        if (HasTextSelection && SelectedText() is { Length: > 0 and < 80 } text && !text.Contains('\n')) _searchBox.Text = text;
        _searchBox.Focus();
        _searchBox.SelectAll();
    }

    /// <param name="keep">Lo encontrado queda seleccionado, como en un navegador: así se puede copiar o subrayar sin el ratón.</param>
    private void HideSearch(bool keep = false)
    {
        if (_searchBar is null || !_searchBar.IsVisible) return;
        var found = keep && _hit >= 0 && _hit < _hits.Count ? _hits[_hit] : default;
        _searchBar.IsVisible = false;
        _searchCancel?.Cancel();
        _hits = [];
        _hit = -1;
        _searchedFor = "";
        ShowHits();
        FillSearchList([], []);
        _scroll.Focus();
        if (found.Boxes is { Count: > 0 } && _tool is Tool.Select or Tool.Hand && _placing is null && _picked is null) SelectFound(found.Page, found.Boxes);
    }

    private void SelectFound(int index, IReadOnlyList<PdfContentBounds> boxes)
    {
        if (_session?.TextIfLoaded(index) is not { } text) return;
        static (double X, double Y) Middle(PdfContentBounds b, bool start) => (start ? b.Left + 0.5 : b.Right - 0.5, (b.Bottom + b.Top) / 2);
        var (a, b) = (Middle(boxes[0], true), Middle(boxes[^1], false));
        int from = text.Hit(a.X, a.Y, 6), to = text.Hit(b.X, b.Y, 6);
        if (from < 0 || to < from) return;
        (_textAnchor, _textFocus) = ((index, from), (index, to));
        ShowTextSelection();
        UpdatePanel();
    }

    /// <param name="keep">El documento ha cambiado con el buscador abierto: sigue en el mismo resultado, sin mover la vista.</param>
    /// <summary>De las páginas sin una letra, cuántas son una foto o un plano: en una en blanco no hay nada que buscar.</summary>
    private static async Task<int> OnlyPicturesAsync(DocumentSession session, IReadOnlyCollection<int> pages)
    {
        // Con más de 300 basta con saber que las hay.
        try { return await Task.Run(() => pages.Take(300).Count(p => Core.Ocr.OcrService.ImageCover(session.Render, p) > 0.2) is var n && n == 300 ? pages.Count : n); }
        catch (ObjectDisposedException) { return 0; }
    }

    private async Task SearchNowAsync(bool keep)
    {
        int previous = _hit;
        _searchCancel?.Cancel();
        var cancel = _searchCancel = new CancellationTokenSource();
        if (_session is not { } session) return;
        string query = _searchBox.Text ?? "";
        int version = session.Version, first = CurrentPage();
        _searchedFor = query;
        _searchedVersion = version;
        _searchDone = query.Trim().Length == 0;
        _hits = [];
        _hit = -1;
        if (query.Trim().Length == 0) { _searchCount.Text = ""; ShowHits(); FillSearchList([], []); return; }
        var hits = new List<(int, IReadOnlyList<PdfContentBounds>)>();
        var around = new List<Found>();
        bool exact = _matchCase.IsChecked == true, word = _wholeWord.IsChecked == true;
        bool anyText = false;
        var pictured = new SortedSet<int>();
        // Primero, tal cual: un «?» puede ser una interrogación. Si así no está, vale por una letra, y «*» por varias.
        foreach (bool wild in PageText.HasWildcards(query) ? new[] { false, true } : [false])
        {
            if (hits.Count > 0) break;
            around.Clear();
            _wildSearch = wild;
            for (int p = 0; p < session.PageCount; p++)
            {
                int page = p;
                PageText text;
                try { text = await Task.Run(() => session.Render.GetText(page)); }
                catch (ObjectDisposedException) { return; }
                if (cancel.IsCancellationRequested || session != _session || version != session.Version) return;
                anyText |= text.Letters.Count > 0;
                if (text.Letters.Count == 0) pictured.Add(page);
                foreach (var (from, to) in wild ? text.FindWild(query) : text.Find(query, word, exact))
                {
                    var boxes = text.Boxes(from, to);
                    if (boxes.Count == 0) continue;
                    hits.Add((page, boxes));
                    around.Add(new Found(page, Around(text, from - 40, from), Around(text, from, to + 1), Around(text, to + 1, to + 71)));
                }
                if (p % 50 == 49) _searchCount.Text = T($"pág. {p + 1}…");
            }
        }
        _searchDone = true;
        _hits = hits;
        List<Found> aside = FoundAside(session, query, word, exact);
        FillSearchList(around, aside);
        if (hits.Count == 0 && aside.Count > 0)
        {
            _searchCount.Text = "0";
            ShowSearchList(true);
            if (!keep) SetStatus(T($"«{query}» no está en las páginas, pero sí en los comentarios o en los marcadores."));
            ShowHits();
            return;
        }
        if (hits.Count == 0)
        {
            _searchCount.Text = "0";
            int unseen = !keep && anyText ? await OnlyPicturesAsync(session, pictured) : 0;
            // Entretanto se ha podido buscar otra cosa, o pasar a otro documento.
            if (cancel.IsCancellationRequested || session != _session) return;
            if (!keep) SetStatus(unseen > 0 ? T($"«{query}» no aparece en el texto. ") + (unseen == 1 ? T("Hay 1 página que es una imagen, y ahí no se ha podido buscar: pasa antes «Reconocer texto».") : T($"Hay {unseen} páginas que son una imagen, y ahí no se ha podido buscar: pasa antes «Reconocer texto»."))
                : anyText ? T($"«{query}» no aparece en el documento.") : T("Este PDF es un escaneo y no tiene texto que buscar. Pasa antes «Reconocer texto»."));
            ShowHits();
            return;
        }
        // Empieza por la página que se está viendo.
        _hit = keep && previous >= 0 ? Math.Min(previous, hits.Count - 1) : Math.Max(0, hits.FindIndex(h => h.Item1 >= first));
        ShowHits(scroll: !keep);
    }

    /// <summary>Lo encontrado es con comodines: no es un texto que se pueda reemplazar.</summary>
    private bool _wildSearch;

    private void StepHit(int by)
    {
        if (_hits.Count == 0) return;
        _hit = (_hit + by + _hits.Count) % _hits.Count;
        ShowHits(scroll: true);
    }

    private void ShowHits(bool scroll = false)
    {
        if (_second is { } other) other.Query = _searchedFor;
        var byPage = _hits.GroupBy(h => h.Page).ToDictionary(g => g.Key, g => g.SelectMany(h => h.Boxes).ToList());
        PdfContentBounds? current = _hit >= 0 && _hit < _hits.Count ? _hits[_hit].Boxes[0] : null;
        foreach (PageView page in _pages)
        {
            var found = byPage.GetValueOrDefault(page.PageIndex);
            if (found is null && page.Found.Count == 0) continue;
            page.Found = found ?? [];
            page.CurrentFound = _hit >= 0 && _hits[_hit].Page == page.PageIndex ? current : null;
            page.Redraw();
        }
        if (_hits.Count > 0) _searchCount.Text = T($"{_hit + 1} de {_hits.Count}");
        MarkInList();
        if (scroll && current is { } box) ScrollTo(_pages[_hits[_hit].Page], box);
    }

    /// <summary>Lleva a la vista una zona (espacio de usuario PDF), solo si no se ve ya.</summary>
    private void ScrollTo(PageView page, PdfContentBounds box)
    {
        Rect r = page.FromUser(box);
        double top = page.Bounds.Top + _pagesPanel.Margin.Top + r.Top, left = page.Bounds.Left + _pagesPanel.Margin.Left + r.Left;
        double x = _scroll.Offset.X, y = _scroll.Offset.Y;
        if (top < y + 60 || top + r.Height > y + _scroll.Viewport.Height - 40) y = Math.Max(0, top - _scroll.Viewport.Height / 3);
        if (left < x + 20 || left + r.Width > x + _scroll.Viewport.Width - 20) x = Math.Max(0, left - _scroll.Viewport.Width / 3);
        _scroll.Offset = new Vector(x, y);
    }
}

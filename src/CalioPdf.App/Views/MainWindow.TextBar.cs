using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Overlay;

namespace CalioPdf.App.Views;

/// <summary>La barra que sale junto al texto seleccionado, y volver a la vista de antes.</summary>
public partial class MainWindow
{
    private Border? _textBar;
    private (PageView Page, Rect Near)? _textBarAt;

    private Border BuildTextBar()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        void Add(string icon, string tip, Func<Task> run)
        {
            // Sin foco propio: Ctrl+C sigue copiando el texto.
            var b = new Button { Content = Icons.Make(icon, 17), Padding = new Thickness(8, 7), Background = Brushes.Transparent, Focusable = false, Tag = icon == Icons.Copy ? null : "cambia" };
            ToolTip.SetTip(b, tip);
            Avalonia.Automation.AutomationProperties.SetName(b, tip);
            b.Click += (_, _) => { _textBar!.IsVisible = false; _ = run(); };
            row.Children.Add(b);
        }
        Add(Icons.Note, T("Comentar este texto"), CommentSelectionAsync);
        Add(Icons.Strike, T("Tachar", "texto"), () => PlaceAsync(OverlayKind.StrikeOut));
        Add(Icons.Underline, T("Subrayar"), () => PlaceAsync(OverlayKind.Underline));
        Add(Icons.Highlight, T("Resaltar"), () => PlaceAsync(OverlayKind.Highlight));
        Add(Icons.Copy, T("Copiar (Ctrl+C)"), CopySelectionAsync);
        return _textBar = new Border
        {
            IsVisible = false, Child = row, Padding = new Thickness(3), Background = Paleta.Chrome, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, BoxShadow = BoxShadows.Parse("0 3 12 0 #44000000")
        };
    }

    private async Task CommentSelectionAsync()
    {
        int page = SelectedRanges().Select(r => r.Page).DefaultIfEmpty(-1).First();
        if (page < 0 || _session is not { } session) return;
        int before = session.Version;
        await PlaceAsync(OverlayKind.Highlight);
        // Si no se ha podido marcar, el último resaltado de la página es otro: no se escribe en él.
        if (session != _session || session.Version == before) return;
        if (_items.Where(i => i.PageIndex == page).MaxBy(i => i.Index) is not { Spec.Kind: OverlayKind.Highlight } mark) return;
        Pick(_pages[page], mark);
        FocusNote();
    }

    /// <summary>Sale al terminar de seleccionar con el ratón, encima de donde se ha soltado.</summary>
    private void ShowTextBar(PageView? page, Point at)
    {
        if (_textBar is null || page is null || !HasTextSelection || _session is not { } session) return;
        foreach (Control b in ((StackPanel)_textBar.Child!).Children) b.IsVisible = b.Tag is null || session.CanModify;
        Rect line = page.SelectedText.Select(page.FromUser).OrderBy(r => Math.Abs(r.Center.Y - at.Y)).FirstOrDefault(new Rect(at, new Size(1, 1)));
        _textBarAt = (page, new Rect(at.X, line.Y, 1, line.Height));
        _textBar.IsVisible = true;
        Dispatcher.UIThread.Post(PlaceTextBar, DispatcherPriority.Loaded);
        PlaceTextBar();
    }

    private void HideTextBar()
    {
        _textBarAt = null;
        if (_textBar is not null) _textBar.IsVisible = false;
    }

    private void PlaceTextBar()
    {
        if (_textBarAt is not { } at || _textBar is not { IsVisible: true, Parent: Visual parent }) return;
        _textBar.Measure(Size.Infinity);
        // Lo medido trae el margen con el que se colocó la última vez.
        Size own = _textBar.DesiredSize.Deflate(_textBar.Margin), room = parent.Bounds.Size;
        if (at.Page.TranslatePoint(at.Near.TopLeft, parent) is not { } p) { HideTextBar(); return; }
        double zoomed = at.Near.Height, y = p.Y - own.Height - 10;
        // Sin sitio encima, debajo; si el texto se ha ido de la vista, no se ve.
        if (y < 4) y = p.Y + zoomed + 10;
        _textBar.Opacity = y > room.Height - own.Height || p.Y + zoomed < 0 ? 0 : 1;
        _textBar.IsHitTestVisible = _textBar.Opacity > 0;
        _textBar.Margin = new Thickness(Math.Clamp(p.X - own.Width + 24, 4, Math.Max(4, room.Width - own.Width - 4)), Math.Max(0, y), 0, 0);
    }

    // ───────────────────────── Vista anterior ─────────────────────────

    private readonly record struct ViewPlace(int Page, double Down, double Across, double Zoom);

    private DocumentSession? _viewsOf;
    private readonly List<ViewPlace> _viewsBack = [], _viewsNext = [];
    private ViewPlace? _view;
    private bool _viewMoving;
    private DispatcherTimer? _viewTimer;

    private ViewPlace ViewNow()
    {
        int at = CurrentPage();
        PageView page = _pages[at];
        return new(at, (_scroll.Offset.Y - page.Bounds.Top - _pagesPanel.Margin.Top) / Math.Max(1, page.Bounds.Height), _scroll.Offset.X, _zoom);
    }

    /// <summary>Al parar de moverse, si se ha ido lejos o ha cambiado el zoom, la vista de antes se guarda para volver.</summary>
    private void NoteView()
    {
        if (_viewTimer is null)
        {
            _viewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _viewTimer.Tick += (_, _) => { _viewTimer.Stop(); SettleView(); };
        }
        _viewTimer.Stop();
        _viewTimer.Start();
    }

    private void SettleView()
    {
        if (_session is null || _pages.Count == 0) return;
        if (_viewsOf != _session) { (_viewsOf, _view) = (_session, null); _viewsBack.Clear(); _viewsNext.Clear(); }
        ViewPlace now = ViewNow();
        if (_view is { } old && !_viewMoving && (Math.Abs(old.Zoom - now.Zoom) > 0.001 || Math.Abs(old.Page + old.Down - now.Page - now.Down) > 1.2))
        {
            _viewsBack.Add(old);
            if (_viewsBack.Count > 60) _viewsBack.RemoveAt(0);
            _viewsNext.Clear();
        }
        _viewMoving = false;
        _view = now;
    }

    private void StepView(bool back)
    {
        if (_session is null || _pages.Count == 0) return;
        SettleView();
        List<ViewPlace> from = back ? _viewsBack : _viewsNext, to = back ? _viewsNext : _viewsBack;
        if (from.Count == 0) { SetStatus(back ? T("No hay una vista anterior.") : T("No hay una vista siguiente.")); return; }
        ViewPlace next = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(ViewNow());
        _viewMoving = true;
        _view = next;
        if (Math.Abs(next.Zoom - _zoom) > 0.0005) ApplyZoom(next.Zoom);
        // Después de que las páginas tomen su tamaño nuevo.
        Dispatcher.UIThread.Post(() => Dispatcher.UIThread.Post(() =>
        {
            if (next.Page >= _pages.Count) return;
            PageView page = _pages[next.Page];
            _scroll.Offset = new Vector(next.Across, Math.Max(0, page.Bounds.Top + _pagesPanel.Margin.Top + next.Down * page.Bounds.Height));
        }, DispatcherPriority.Background), DispatcherPriority.Loaded);
    }
}

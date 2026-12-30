using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>El otro documento, al lado del que se edita: para leerlo, buscar en él y copiar su texto. No cambia nada del PDF; para eso, un clic lo pasa a ser el que se edita.</summary>
internal sealed class SecondView : DockPanel
{
    private const double PointsToDip = 96.0 / 72.0;
    private readonly PagesPanel _panel = new() { Margin = new Thickness(24, 12, 24, 24), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ScrollViewer _scroll;
    private readonly List<PageView> _pages = [];
    private readonly ToggleButton _link;
    private double _zoom = 1;
    private bool _fit = true, _rendering, _again, _gone;

    public DocumentSession Session { get; }
    /// <summary>Un clic sin arrastrar: se quiere trabajar en este.</summary>
    public event Action? Chosen;
    public event Action? Dismissed;
    public event Action? Scrolled;
    public event Action<string>? Said;
    public bool Linked { get => _link.IsChecked == true; set => _link.IsChecked = value; }
    public event Action? LinkChanged;

    public SecondView(DocumentSession session, double density)
    {
        Session = session;
        _density = density;
        Button Small(Button b, string icon, string tip) { b.Content = Icons.Make(icon, 13); b.Background = Brushes.Transparent; b.Padding = new Thickness(6, 4); ToolTip.SetTip(b, tip); SetDock(b, Dock.Right); return b; }
        var close = Small(new Button(), Icons.Close, T("Dejar de verlo al lado"));
        close.Click += (_, _) => Dismissed?.Invoke();
        _link = (ToggleButton)Small(new ToggleButton { IsChecked = true }, Icons.Link, T("Mover los dos a la vez"));
        _link.IsCheckedChanged += (_, _) => LinkChanged?.Invoke();
        var name = new Label { Text = session.DisplayName, FontSize = 12.5, Foreground = Paleta.TextMuted, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) };
        ToolTip.SetTip(name, T("Un clic en la página, y este pasa a ser el que se edita"));
        var head = new Border { Background = Paleta.ChromeAlt, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(0, 0, 0, 1), Height = 30, Child = new DockPanel { Children = { close, _link, name } } };
        SetDock(head, Dock.Top);
        _scroll = new ScrollViewer { Content = _panel, Background = Paleta.Workspace, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = true };
        Children.Add(head);
        Children.Add(_scroll);
        _ = new WheelPan(_scroll, moving => { foreach (PageView page in _pages) page.Cursor = new Cursor(moving ? StandardCursorType.Hand : StandardCursorType.Ibeam); });
        _scroll.ScrollChanged += (_, _) => { Render(); Scrolled?.Invoke(); };
        _scroll.SizeChanged += (_, _) => { if (_fit) Zoom(null); Render(); };
        _scroll.AddHandler(PointerWheelChangedEvent, (_, e) => { if ((e.Held() & KeyModifiers.Control) == 0) return; e.Handled = true; Zoom(_zoom * (e.Delta.Y > 0 ? 1.15 : 1 / 1.15)); }, RoutingStrategies.Tunnel);
        Build();
        session.Changed += OnChanged;
    }

    /// <summary>Deja de mirar el documento. Se llama antes de cerrarlo.</summary>
    public void Leave() { _gone = true; Session.Changed -= OnChanged; foreach (PageView page in _pages) page.DropBitmap(); }

    // ───────────────────────── Páginas ─────────────────────────

    private double _density;
    public double Density { set { _density = value; foreach (PageView page in _pages) page.SetScale(_zoom * PointsToDip, value); Render(); } }

    private void Build()
    {
        _panel.Children.Clear();
        _pages.Clear();
        _anchor = _focus = null;
        for (int i = 0; i < Session.PageCount; i++)
        {
            var page = new PageView(i, Session.Render.GetGeometry(i), _zoom * PointsToDip, _density) { HorizontalAlignment = HorizontalAlignment.Center, Cursor = new Cursor(StandardCursorType.Ibeam) };
            page.PointerPressed += OnPressed;
            page.PointerMoved += OnMoved;
            page.PointerReleased += OnReleased;
            _pages.Add(page);
            _panel.Children.Add(page);
        }
    }

    private void OnChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(OnChanged); return; }
        if (_gone) return;
        double at = Position;
        if (Session.PageCount != _pages.Count) { Build(); Go(at); }
        else foreach (PageView page in _pages) if (Session.Render.GetGeometry(page.PageIndex) is var now && now != page.Geometry) page.SetGeometry(now);
        Render();
    }

    /// <param name="zoom">Null: lo que quepa a lo ancho.</param>
    public void Zoom(double? zoom)
    {
        if (_pages.Count == 0) return;
        double at = Position;
        _fit = zoom is null;
        double next = Math.Clamp(zoom ?? Math.Max(120, _scroll.Bounds.Width - 48 - 20) / (_pages.Max(p => p.Geometry.Displayed.Width) * PointsToDip), 0.1, 4);
        if (Math.Abs(next - _zoom) < 0.0005) return;
        _zoom = next;
        foreach (PageView page in _pages) page.SetScale(_zoom * PointsToDip, _density);
        Go(at);
    }

    /// <summary>Por dónde se va: la página y qué parte de ella queda por encima. 2,5 es la mitad de la tercera.</summary>
    public double Position { get => PositionOf(_scroll, _panel, _pages); set => MoveTo(_scroll, _panel, _pages, value); }
    public Vector Offset => _scroll.Offset;

    /// <summary>A esa parte, cuando las páginas estén ya en su sitio.</summary>
    public void Go(double position) => Dispatcher.UIThread.Post(() => { if (!_gone) { Position = position; Render(); } }, DispatcherPriority.Loaded);

    internal static double PositionOf(ScrollViewer scroll, PagesPanel panel, IReadOnlyList<PageView> pages)
    {
        double y = scroll.Offset.Y - panel.Margin.Top;
        for (int i = 0; i < pages.Count; i++)
            if (pages[i].Bounds.Bottom > y) return i + Math.Max(-0.5, (y - pages[i].Bounds.Top) / Math.Max(1, pages[i].Bounds.Height));
        return Math.Max(0, pages.Count - 1);
    }

    internal static void MoveTo(ScrollViewer scroll, PagesPanel panel, IReadOnlyList<PageView> pages, double position)
    {
        if (pages.Count == 0) return;
        int page = Math.Clamp((int)Math.Floor(position), 0, pages.Count - 1);
        double y = pages[page].Bounds.Top + (position - page) * pages[page].Bounds.Height + panel.Margin.Top;
        scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(y, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
    }

    /// <summary>Repinta lo que se ve. Con <paramref name="all"/>, también lo que ya estaba pintado (al cambiar al modo noche).</summary>
    public void Render(bool all = false)
    {
        if (all) foreach (PageView page in _pages) page.DropBitmap();
        if (_rendering) { _again = true; return; }
        _rendering = true;
        Dispatcher.UIThread.Post(() => _ = RenderAsync(), DispatcherPriority.Background);
    }

    private IEnumerable<PageView> Near(double margin)
    {
        double top = _scroll.Offset.Y - margin - _panel.Margin.Top, bottom = _scroll.Offset.Y + _scroll.Viewport.Height + margin - _panel.Margin.Top;
        return _pages.Where(p => p.Bounds.Bottom >= top && p.Bounds.Top <= bottom);
    }

    private async Task RenderAsync()
    {
        try
        {
            do
            {
                _again = false;
                foreach (PageView far in _pages.Except(Near(_scroll.Viewport.Height * 3))) if (far.Bitmap is not null) far.DropBitmap();
                foreach (PageView page in Near(_scroll.Viewport.Height * 0.5).ToList())
                {
                    if (_gone) return;
                    double scale = page.Scale * _density, density = _density;
                    int version = Session.Version;
                    try
                    {
                        if (page.BitmapVersion != version || Math.Abs(page.BitmapScale - scale) > 0.001 || page.Bitmap is null)
                        {
                            PageBitmap made = await Task.Run(() => Session.Render.Render(page.PageIndex, scale));
                            if (_gone) return;
                            if (version == Session.Version) page.SetBitmap(made, version, scale, density); else _again = true;
                        }
                        await MarkAsync(page);
                    }
                    catch (Exception e) when (e is InvalidDataException or ObjectDisposedException) { }
                }
            } while (_again && !_gone);
        }
        finally { _rendering = false; }
    }

    // ───────────────────────── Buscar ─────────────────────────

    private string _query = "";
    private readonly Dictionary<PageView, (string Query, int Version)> _marked = [];

    /// <summary>Lo que se busca en el documento de al lado se marca también en este.</summary>
    public string Query { set { if (_query == value) return; _query = value; Render(); } }

    private async Task MarkAsync(PageView page)
    {
        var wanted = (_query, Session.Version);
        if (_marked.GetValueOrDefault(page, ("", -1)) == wanted || _query.Trim().Length == 0 && page.Found.Count == 0) return;
        string query = _query;
        IReadOnlyList<PdfContentBounds> found = query.Trim().Length == 0 ? [] : await Task.Run(() =>
        {
            PageText text = Session.Render.GetText(page.PageIndex);
            var hits = text.Find(query);
            if (hits.Count == 0) hits = text.FindWild(query);
            return (IReadOnlyList<PdfContentBounds>)[.. hits.SelectMany(h => text.Boxes(h.From, h.To))];
        });
        if (_gone || query != _query) { _again = true; return; }
        _marked[page] = wanted;
        page.Found = found;
        page.Redraw();
    }

    // ───────────────────────── Seleccionar y copiar ─────────────────────────

    private (int Page, int Letter)? _anchor, _focus;
    private (PageView Page, Point At)? _pressed;
    private bool _dragged;

    private int LetterAt(PageView page, Point at)
    {
        try
        {
            var (x, y) = page.Geometry.ToUser(at.X, at.Y, page.Scale);
            return Session.Render.GetText(page.PageIndex).Hit(x, y);
        }
        catch (Exception e) when (e is InvalidDataException or ObjectDisposedException) { return -1; }
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not PageView page || !e.GetCurrentPoint(page).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        _scroll.Focus();
        (_pressed, _dragged) = ((page, e.GetPosition(page)), false);
        Unselect();
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } start) return;
        Point here = e.GetPosition(_panel);
        if (!_dragged && Point.Distance(e.GetPosition(start.Page), start.At) < 5) return;
        _dragged = true;
        if ((_pages.LastOrDefault(p => p.Bounds.Top <= here.Y) ?? _pages.FirstOrDefault()) is not { } page) return;
        if (_anchor is null && LetterAt(start.Page, start.At) is >= 0 and var from) _anchor = (start.Page.PageIndex, from);
        if (_anchor is null || LetterAt(page, here - page.Bounds.TopLeft) is not (>= 0 and var to)) return;
        _focus = (page.PageIndex, to);
        ShowSelection();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        bool click = _pressed is not null && !_dragged;
        _pressed = null;
        if (click) Chosen?.Invoke();
        else if (Selected() is { Length: > 0 } text) Said?.Invoke(T($"{text.Length} caracteres seleccionados · Ctrl+C los copia."));
    }

    private IEnumerable<(int Page, int From, int To)> Ranges()
    {
        if (_anchor is not { } a || _focus is not { } b) yield break;
        if (a.CompareTo(b) > 0) (a, b) = (b, a);
        for (int p = a.Page; p <= b.Page && p < _pages.Count; p++)
            if (Session.Render.GetText(p).Letters.Count is > 0 and var count) yield return (p, p == a.Page ? a.Letter : 0, p == b.Page ? Math.Min(b.Letter, count - 1) : count - 1);
    }

    private void ShowSelection()
    {
        var ranges = Ranges().ToDictionary(r => r.Page);
        foreach (PageView page in _pages)
        {
            IReadOnlyList<PdfContentBounds> boxes = ranges.TryGetValue(page.PageIndex, out var r) ? Session.Render.GetText(r.Page).Boxes(r.From, r.To) : [];
            if (boxes.Count == 0 && page.SelectedText.Count == 0) continue;
            page.SelectedText = boxes;
            page.Redraw();
        }
    }

    private void Unselect() { if (_anchor is null) return; _anchor = _focus = null; ShowSelection(); }

    public string Selected() => string.Join("\n", Ranges().Select(r => Session.Render.GetText(r.Page).Copy(r.From, r.To)));

    /// <summary>Las teclas de moverse, cuando el foco está aquí. Las demás son del documento que se edita.</summary>
    public bool Press(Key key, bool ctrl)
    {
        double page = _scroll.Viewport.Height * 0.9;
        double? y = key switch
        {
            Key.PageDown => _scroll.Offset.Y + page, Key.PageUp => _scroll.Offset.Y - page, Key.Down => _scroll.Offset.Y + 60, Key.Up => _scroll.Offset.Y - 60,
            Key.Home => 0, Key.End => _scroll.Extent.Height, _ => null
        };
        if (y is not { } to || ctrl) return false;
        _scroll.Offset = new Vector(_scroll.Offset.X, Math.Clamp(to, 0, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height)));
        return true;
    }

    /// <summary>Para las pruebas con guion.</summary>
    internal PageView PageAt(int index) => _pages[index];
}

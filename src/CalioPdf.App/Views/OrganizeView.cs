using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>La vista de «Organizar páginas»: todas las páginas en miniatura, en cuadrícula. Se eligen con clic, Ctrl+clic
/// y Mayús+clic, y se arrastran para cambiarlas de sitio. Las operaciones las hace la ventana (eventos).</summary>
public sealed class OrganizeView : UserControl
{
    public const double TileWidth = 150;

    private readonly WrapPanel _grid = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(18) };
    private readonly ScrollViewer _scroll;
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private readonly Border _marker = new() { Width = 3, Background = Paleta.AccentBrush, IsVisible = false, CornerRadius = new CornerRadius(1.5) };
    private readonly List<PageTile> _tiles = [];
    private readonly SortedSet<int> _selected = [];
    private int _anchor = -1;

    // Arrastre
    private Point? _pressAt;
    private int _pressTile = -1;
    private bool _dragging;
    private int _dropBefore = -1;

    /// <summary>Se pide mover las páginas elegidas delante de la página dada (o al final si es el número de páginas).</summary>
    public event Action<IReadOnlyCollection<int>, int>? MoveRequested;
    public event Action? SelectionChanged;
    /// <summary>Doble clic en una página: abrirla en la vista normal.</summary>
    public event Action<int>? OpenRequested;
    /// <summary>Botón derecho sobre una página.</summary>
    public event Action<Control, int>? MenuRequested;

    public IReadOnlyCollection<int> Selected => _selected;
    public int Count => _tiles.Count;

    public OrganizeView()
    {
        _scroll = new ScrollViewer { Content = _grid, Background = Paleta.Workspace, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _overlay.Children.Add(_marker);
        Content = new Panel { Children = { _scroll, _overlay } };
        Focusable = true;
        AddHandler(PointerPressedEvent, OnPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _scroll.ScrollChanged += (_, _) => VisibleChanged?.Invoke();
    }

    /// <summary>El área visible cambió: la ventana pinta las miniaturas que faltan.</summary>
    public event Action? VisibleChanged;

    /// <summary>Rehace las casillas para <paramref name="count"/> páginas. Las miniaturas se pintan después.</summary>
    public void Reset(int count, IEnumerable<int>? select = null)
    {
        _grid.Children.Clear();
        _tiles.Clear();
        for (int i = 0; i < count; i++)
        {
            var tile = new PageTile(i);
            _tiles.Add(tile);
            _grid.Children.Add(tile);
        }
        _selected.Clear();
        foreach (int s in select ?? []) if (s >= 0 && s < count) _selected.Add(s);
        _anchor = _selected.Count > 0 ? _selected.Min : -1;
        SetLabels(_labels);
        RefreshSelection();
    }

    private IReadOnlyList<string>? _labels;
    public void SetLabels(IReadOnlyList<string>? labels)
    {
        _labels = labels;
        foreach (PageTile tile in _tiles) tile.SetLabel(labels?.Count == _tiles.Count ? labels[tile.Index] : null);
    }

    public IEnumerable<string> Shown => _tiles.Select(t => t.Shown);

    public void SetThumbnail(int index, PageBitmap bitmap, int version)
    {
        if (index >= 0 && index < _tiles.Count) _tiles[index].SetBitmap(bitmap, version);
    }

    public int ThumbnailVersion(int index) => index >= 0 && index < _tiles.Count ? _tiles[index].Version : -1;

    /// <summary>Las páginas que se ven ahora (y un poco más), para pintar primero esas.</summary>
    public IEnumerable<int> VisibleIndices()
    {
        double top = _scroll.Offset.Y - 200, bottom = _scroll.Offset.Y + _scroll.Viewport.Height + 400;
        for (int i = 0; i < _tiles.Count; i++)
        {
            Rect b = _tiles[i].Bounds;
            double y = b.Y + _grid.Margin.Top;
            if (b.Height == 0 || y + b.Height >= top && y <= bottom) yield return i;
        }
    }

    public void SelectAll()
    {
        _selected.Clear();
        for (int i = 0; i < _tiles.Count; i++) _selected.Add(i);
        RefreshSelection();
    }

    public void Select(IEnumerable<int> pages)
    {
        _selected.Clear();
        foreach (int p in pages) if (p >= 0 && p < _tiles.Count) _selected.Add(p);
        _anchor = _selected.Count > 0 ? _selected.Min : -1;
        RefreshSelection();
        if (_selected.Count > 0) _tiles[_selected.Min].BringIntoView();
    }

    private void RefreshSelection()
    {
        for (int i = 0; i < _tiles.Count; i++) _tiles[i].Selected = _selected.Contains(i);
        SelectionChanged?.Invoke();
    }

    private int TileAt(Point inGrid)
    {
        for (int i = 0; i < _tiles.Count; i++)
            if (_tiles[i].Bounds.Contains(inGrid)) return i;
        return -1;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(_grid);
        if (e.IsSecondary(this) && TileAt(point.Position) is >= 0 and var under) { e.Handled = true; Focus(); MenuRequested?.Invoke(_tiles[under], under); return; }
        if (!point.Properties.IsLeftButtonPressed) return;
        Focus();
        int index = TileAt(point.Position);
        if (index < 0)
        {
            if (e.Held() == KeyModifiers.None) { _selected.Clear(); RefreshSelection(); }
            return;
        }
        if (e.ClickCount == 2) { OpenRequested?.Invoke(index); e.Handled = true; return; }
        bool ctrl = (e.Held() & KeyModifiers.Control) != 0, shift = (e.Held() & KeyModifiers.Shift) != 0;
        if (shift && _anchor >= 0)
        {
            if (!ctrl) _selected.Clear();
            for (int i = Math.Min(_anchor, index); i <= Math.Max(_anchor, index); i++) _selected.Add(i);
        }
        else if (ctrl)
        {
            if (!_selected.Remove(index)) _selected.Add(index);
            _anchor = index;
        }
        else if (!_selected.Contains(index))
        {
            // Pulsar una página no elegida la elige sola; pulsar una ya elegida deja la selección para arrastrarla.
            _selected.Clear();
            _selected.Add(index);
            _anchor = index;
        }
        RefreshSelection();
        _pressAt = point.Position;
        _pressTile = index;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_pressAt is not { } start) return;
        Point now = e.GetPosition(_grid);
        if (!_dragging && Math.Abs(now.X - start.X) + Math.Abs(now.Y - start.Y) < 8) return;
        _dragging = true;
        _dropBefore = DropIndex(now);
        ShowMarker(_dropBefore);
        AutoScroll(e.GetPosition(_scroll));
    }

    internal Control CellAt(int index) => (Control)_grid.Children[index];

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressAt is null) return;
        bool dragged = _dragging;
        int before = _dropBefore;
        e.Pointer.Capture(null);
        _pressAt = null;
        _dragging = false;
        _marker.IsVisible = false;
        if (!dragged)
        {
            // Un clic sin arrastrar sobre una página elegida (sin teclas): queda solo esa.
            if (e.Held() == KeyModifiers.None && _pressTile >= 0 && _selected.Count > 1)
            {
                _selected.Clear();
                _selected.Add(_pressTile);
                _anchor = _pressTile;
                RefreshSelection();
            }
            return;
        }
        if (before >= 0) MoveRequested?.Invoke(_selected.ToList(), before);
    }

    /// <summary>Delante de qué página caería lo arrastrado: la casilla más cercana en la fila del puntero.</summary>
    private int DropIndex(Point p)
    {
        if (_tiles.Count == 0) return 0;
        int best = _tiles.Count;
        double bestDistance = double.MaxValue;
        for (int i = 0; i < _tiles.Count; i++)
        {
            Rect b = _tiles[i].Bounds;
            if (p.Y < b.Top - 10 || p.Y > b.Bottom + 10) continue;
            double left = Math.Abs(p.X - b.Left), right = Math.Abs(p.X - b.Right);
            if (left < bestDistance) { bestDistance = left; best = i; }
            if (right < bestDistance) { bestDistance = right; best = i + 1; }
        }
        if (bestDistance == double.MaxValue)
            best = p.Y < _tiles[0].Bounds.Top ? 0 : _tiles.Count;
        return best;
    }

    private void ShowMarker(int before)
    {
        if (_tiles.Count == 0) return;
        Rect b = before < _tiles.Count ? _tiles[before].Bounds : _tiles[^1].Bounds;
        double x = before < _tiles.Count ? b.Left - 4 : b.Right + 1;
        Point? onOverlay = _grid.TranslatePoint(new Point(x, b.Top), _overlay);
        if (onOverlay is not { } at) return;
        Canvas.SetLeft(_marker, at.X);
        Canvas.SetTop(_marker, at.Y);
        _marker.Height = b.Height;
        _marker.IsVisible = true;
    }

    private void AutoScroll(Point inScroll)
    {
        double edge = 40;
        if (inScroll.Y < edge) _scroll.Offset = new Vector(_scroll.Offset.X, Math.Max(0, _scroll.Offset.Y - 20));
        else if (inScroll.Y > _scroll.Viewport.Height - edge) _scroll.Offset = new Vector(_scroll.Offset.X, _scroll.Offset.Y + 20);
    }
}

/// <summary>Una casilla de la cuadrícula: la miniatura y el número de página.</summary>
internal sealed class PageTile : Border
{
    private static readonly IBrush SelectedBorder = Paleta.AccentBrush;
    private readonly Image _image = new() { Width = OrganizeView.TileWidth, Height = OrganizeView.TileWidth * 1.3, Stretch = Stretch.Uniform };
    private readonly Border _frame;

    public int Index { get; }
    public int Version { get; private set; } = -1;

    public bool Selected
    {
        set
        {
            Background = value ? Paleta.AccentSoft : Brushes.Transparent;
            _frame.BorderBrush = value ? SelectedBorder : Paleta.Divider;
            _frame.BorderThickness = new Thickness(value ? 2 : 1);
        }
    }

    public PageTile(int index)
    {
        Index = index;
        Margin = new Thickness(6);
        Padding = new Thickness(8, 8, 8, 4);
        CornerRadius = new CornerRadius(6);
        _frame = new Border
        {
            Child = _image,
            Background = Brushes.White,
            BorderBrush = Paleta.Divider,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Child = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new Border { Height = OrganizeView.TileWidth * 1.3 + 4, Child = _frame },
                _number
            }
        };
        Selected = false;
    }

    private readonly Label _number = new() { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12, Foreground = Paleta.TextMuted, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = OrganizeView.TileWidth };
    public void SetLabel(string? label)
    {
        _number.Text = label ?? (Index + 1).ToString();
        ToolTip.SetTip(_number, label is null ? null : T($"{label} · página {Index + 1}"));
    }
    public string Shown => _number.Text ?? "";

    public void SetBitmap(PageBitmap page, int version)
    {
        // A 96 ppp, como las páginas.
        var bitmap = new WriteableBitmap(new PixelSize(page.Width, page.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (ILockedFramebuffer buffer = bitmap.Lock())
            for (int y = 0; y < page.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(page.Bgra, y * page.Stride, buffer.Address + y * buffer.RowBytes, page.Stride);
        (_image.Source as IDisposable)?.Dispose();
        _image.Source = bitmap;
        // La imagen ocupa su proporción real dentro de la casilla: apaisadas, más bajas.
        double ratio = (double)page.Height / Math.Max(1, page.Width);
        double max = OrganizeView.TileWidth * 1.3;
        (_image.Width, _image.Height) = ratio * OrganizeView.TileWidth <= max
            ? (OrganizeView.TileWidth, ratio * OrganizeView.TileWidth)
            : (max / ratio, max);
        Version = version;
    }
}

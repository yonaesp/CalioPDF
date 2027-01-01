using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Editing;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Los marcadores del panel: llevarlos a otro sitio con el ratón, su letra y su color, y a dónde van.</summary>
public sealed partial class MainWindow
{
    /// <summary>El que se arrastra, desde dónde, y encima de cuál está.</summary>
    private sealed class MarkDrag
    {
        public int From { get; init; }
        public Point Start { get; init; }
        public bool Moving { get; set; }
        public (int At, BookmarkDrop Drop, bool Open, Border Row)? Over { get; set; }
    }

    private MarkDrag? _markDrag;
    private static readonly Thickness MarkEdge = new(0, 2);

    /// <summary>La línea de un marcador: un clic va a su sitio, y arrastrarla la lleva a otro.</summary>
    private Border MarkRow(TreeView tree, int at, Label text)
    {
        var row = new Border { Child = text, BorderThickness = MarkEdge, BorderBrush = Brushes.Transparent, Background = Brushes.Transparent, Tag = at };
        row.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) _markDrag = new MarkDrag { From = at, Start = e.GetPosition(tree) };
        };
        row.PointerMoved += (_, e) =>
        {
            if (_markDrag is not { } drag || drag.From != at || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            Point now = e.GetPosition(tree);
            if (!drag.Moving)
            {
                if (Point.Distance(now, drag.Start) < 6 || _session is not { CanModify: true }) return;
                drag.Moving = true;
                e.Pointer.Capture(row);
                row.Opacity = 0.5;
                SetStatus(T("Suéltalo encima de otro para meterlo dentro, o entre dos para dejarlo ahí. Esc lo deja como estaba."));
            }
            DragMark(tree, drag, now);
        };
        row.PointerReleased += (_, e) =>
        {
            if (_markDrag is not { } drag || drag.From != at || e.InitialPressMouseButton != MouseButton.Left) return;
            var over = drag.Over;
            bool moved = drag.Moving;
            StopMarkDrag(row);
            e.Pointer.Capture(null);
            if (!moved) GoToBookmark(at);
            else if (over is { } o) _ = MoveBookmarkAsync(at, o.At, o.Drop, o.Open);
            else SetStatus("");
        };
        row.PointerCaptureLost += (_, _) => { if (_markDrag is { Moving: true } drag && drag.From == at) StopMarkDrag(row); };
        return row;
    }

    private void StopMarkDrag(Border? row)
    {
        ShowDrop(null);
        _markDrag = null;
        if (row is not null) row.Opacity = 1;
    }

    /// <summary>Qué hay debajo del puntero, y la raya o el fondo que dice dónde va a caer.</summary>
    private void DragMark(TreeView tree, MarkDrag drag, Point at)
    {
        if (tree.FindDescendantOfType<ScrollViewer>() is { } scroll)
        {
            if (at.Y < 24) scroll.LineUp(); else if (at.Y > tree.Bounds.Height - 24) scroll.LineDown();
        }
        Border? under = null;
        double inside = 0;
        foreach (Border row in tree.GetVisualDescendants().OfType<Border>().Where(b => b.Tag is int && b.IsEffectivelyVisible))
            if (row.TranslatePoint(default, tree) is { } top && at.Y >= top.Y && at.Y < top.Y + row.Bounds.Height) { under = row; inside = (at.Y - top.Y) / row.Bounds.Height; break; }
        if (under?.Tag is not int to || !Bookmarks.CanMove(_nav.Bookmarks, drag.From, to)) { ShowDrop(null); return; }
        BookmarkDrop drop = inside < 0.28 ? BookmarkDrop.Before : inside > 0.72 ? BookmarkDrop.After : BookmarkDrop.Into;
        ShowDrop((to, drop, under.FindAncestorOfType<TreeViewItem>() is { IsExpanded: true }, under));
    }

    private void ShowDrop((int At, BookmarkDrop Drop, bool Open, Border Row)? next)
    {
        if (_markDrag is not { } drag) return;
        if (drag.Over is { } old) (old.Row.BorderBrush, old.Row.Background, old.Row.BorderThickness, old.Row.Padding) = (Brushes.Transparent, Brushes.Transparent, MarkEdge, default);
        drag.Over = next;
        if (next is not { } n) return;
        if (n.Drop == BookmarkDrop.Into) { n.Row.Background = Paleta.Divider; return; }
        // La raya, solo por el lado donde cae; el otro se queda en hueco para que nada se mueva.
        bool above = n.Drop == BookmarkDrop.Before;
        (n.Row.BorderBrush, n.Row.BorderThickness, n.Row.Padding) = (Paleta.AccentBrush, above ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2), above ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0));
    }

    private async Task MoveBookmarkAsync(int from, int to, BookmarkDrop drop, bool open)
    {
        if (_session is not { CanModify: true }) return;
        List<PdfBookmarkOutlineItem> list = [.. _nav.Bookmarks];
        int at = Bookmarks.Move(list, from, to, drop, open);
        if (at < 0) { SetStatus(""); return; }
        if (drop == BookmarkDrop.Into && _nav.Bookmarks[to].SourceObjectNumber is { } id) _openBookmarks.Add(id);
        await ChangeBookmarksAsync(all => { all.Clear(); all.AddRange(list); }, T("Marcador movido."), at);
    }

    /// <summary>Negrita, cursiva y color, los tres que sabe guardar un PDF.</summary>
    private async Task DressBookmarkAsync(int at)
    {
        if (_session is not { CanModify: true } session) return;
        PdfBookmarkOutlineItem mark = _nav.Bookmarks[at];
        int end = SubtreeEnd(at);
        string? color = mark.Color is { } c && (c.Red, c.Green, c.Blue) != (0, 0, 0) ? $"#{Level(c.Red):X2}{Level(c.Green):X2}{Level(c.Blue):X2}" : null;
        var bold = new CheckBox { Content = T("Negrita"), IsChecked = mark.Style.HasFlag(PdfBookmarkStyle.Bold) };
        var italic = new CheckBox { Content = T("Cursiva"), IsChecked = mark.Style.HasFlag(PdfBookmarkStyle.Italic) };
        var all = new CheckBox { Content = T("También los que cuelgan de él"), IsVisible = end > at + 1 };
        var panel = new StackPanel { Spacing = 8, Children = { bold, italic, FormatControls.Row(T("Color"), FormatControls.ColorButton(color, true, T("Color"), hex => color = hex)), all } };
        if (!await Dialogs.FormAsync(this, T("Aspecto del marcador"), 340, panel, T("Cambiar"), () => true) || session != _session) return;
        PdfBookmarkStyle style = (bold.IsChecked == true ? PdfBookmarkStyle.Bold : 0) | (italic.IsChecked == true ? PdfBookmarkStyle.Italic : 0);
        PdfRgbColor? ink = color is null ? null : Color.Parse(color) is var p ? new PdfRgbColor(p.R / 255.0, p.G / 255.0, p.B / 255.0) : null;
        int last = all.IsChecked == true ? end : at + 1;
        await ChangeBookmarksAsync(list => { for (int i = at; i < last; i++) list[i] = list[i] with { Style = style, Color = ink }; }, T("Marcador cambiado."), at);
    }

    private static int Level(double part) => (int)Math.Round(Math.Clamp(part, 0, 1) * 255);

    /// <summary>El color con que se lee en el panel: el suyo, si se distingue del fondo.</summary>
    private static IBrush? MarkInk(PdfRgbColor? color)
    {
        if (color is not { } c || (c.Red, c.Green, c.Blue) == (0, 0, 0)) return null;
        double light = 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
        return light is > 0.85 or < 0.06 ? null : new SolidColorBrush(Color.FromRgb((byte)Level(c.Red), (byte)Level(c.Green), (byte)Level(c.Blue)));
    }

    // ───────────────────────── A dónde van ─────────────────────────

    /// <summary>Lo que se ve ahora: la altura, el lado si la página no cabe entera a lo ancho, y el zoom si se ha elegido uno.</summary>
    private PdfDestination Here()
    {
        PageView page = _pages[CurrentPage()];
        Point corner = page.TranslatePoint(default, _scroll) ?? default;
        double x = Math.Clamp(-corner.X, 0, page.Width), y = Math.Clamp(-corner.Y, 0, page.Height);
        var (left, top) = page.Geometry.ToUser(x, y, page.Scale);
        return PdfDestination.At(x > 4 || page.Geometry.Rotation != 0 ? left : null, top, _fitWidth ? null : Math.Round(_zoom, 3));
    }

    private void GoToDestination(int page, PdfDestination? destination)
    {
        if (_session is not { } session || page < 0 || page >= _pages.Count) return;
        // «Página entera» o «al ancho» no le quitan al que lee el zoom que lleva; un tanto por ciento o una zona, sí.
        if (ZoomFor(_pages[page], destination) is { } zoom && Math.Abs(zoom - _zoom) > 0.005)
        {
            ApplyZoom(zoom);
            Dispatcher.UIThread.Post(() => { if (session == _session && page < _pages.Count) ShowDestination(page, destination); }, DispatcherPriority.Background);
        }
        else ShowDestination(page, destination);
    }

    private double? ZoomFor(PageView page, PdfDestination? destination)
    {
        if (destination is null) return null;
        if (destination.Kind == PdfDestinationKind.Xyz) return destination.Values.ElementAtOrDefault(2) is { } z and > 0.05 ? Math.Min(z, MostZoom) : null;
        if (destination.Kind != PdfDestinationKind.FitR || destination.Values is not [{ } l, { } b, { } r, { } t] || r - l < 1 || t - b < 1) return null;
        bool side = page.Geometry.Rotation % 2 != 0;
        (double w, double h) = side ? (t - b, r - l) : (r - l, t - b);
        return Math.Clamp(Math.Min(_scroll.Viewport.Width / w, _scroll.Viewport.Height / h) / PointsToDip, 0.1, MostZoom);
    }

    private void ShowDestination(int page, PdfDestination? destination)
    {
        GoToPage(page);
        if (destination is null) return;
        var v = destination.Values;
        (double? left, double? top) = destination.Kind switch
        {
            PdfDestinationKind.Xyz => (v.ElementAtOrDefault(0), v.ElementAtOrDefault(1)),
            PdfDestinationKind.FitR => (v.ElementAtOrDefault(0), v.ElementAtOrDefault(3)),
            PdfDestinationKind.FitH or PdfDestinationKind.FitBH => (null, v.ElementAtOrDefault(0)),
            PdfDestinationKind.FitV or PdfDestinationKind.FitBV => (v.ElementAtOrDefault(0), null),
            _ => ((double?)null, (double?)null)
        };
        if (left is null && top is null) return;
        PageView view = _pages[page];
        PageGeometry g = view.Geometry;
        var (x, y) = g.ToDevice(left ?? g.CropLeft, top ?? g.CropTop, view.Scale);
        Vector to = _scroll.Offset;
        if (top is not null || g.Rotation % 2 != 0) { if (y > 0 && y < view.Height) to = to.WithY(to.Y + y); }
        if (left is not null && x > 0 && x < view.Width && view.TranslatePoint(new Point(x, 0), _scroll) is { } seen) to = to.WithX(Math.Max(0, to.X + seen.X));
        _scroll.Offset = to;
    }
}

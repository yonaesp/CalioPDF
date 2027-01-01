using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;

namespace CalioPdf.App.Views;

/// <summary>El imán al medir: el puntero se engancha a los extremos, los cruces y las mitades de las líneas del plano. Con Alt, se suelta.</summary>
public sealed partial class MainWindow
{
    private const double MagnetReach = 11;
    private (DocumentSession Session, int Page, int Version, Task<LineMap?> Lines)? _lines;

    /// <summary>En los guiones, solo si se pide: las medidas de siempre van a un punto exacto.</summary>
    private bool _magnetInTests;
    private bool _magnetOn => _prefs.Magnet && (!_testing || _magnetInTests);

    private Avalonia.Controls.MenuItem MagnetItem() => CheckItem(T("_Imán al medir y dibujar"), "", _prefs.Magnet, on => { _prefs.Magnet = on; _prefs.Save(); DropMagnet(); });

    private LineMap? LinesOf(PageView page)
    {
        if (_session is not { } session) return null;
        if (_lines is not { } known || known.Session != session || known.Page != page.PageIndex || known.Version != session.Version)
        {
            int index = page.PageIndex;
            PageGeometry g = page.Geometry;
            _lines = known = (session, index, session.Version, Task.Run(() =>
            {
                try { return new LineMap(session.View.GetLines(index), g.Width, g.Height, g.CropLeft, g.CropBottom); }
                catch (Exception e) when (e is InvalidDataException or ObjectDisposedException) { return null; }
            }));
        }
        // Mientras se leen, se mide sin imán: no se hace esperar al ratón.
        return known.Lines.IsCompletedSuccessfully ? known.Lines.Result : null;
    }

    /// <summary>El punto que se mide de verdad: el enganchado, o el del puntero si no hay nada cerca. Deja la señal en la página.</summary>
    private Point Magnet(PageView page, Point point, KeyModifiers keys)
    {
        (Point, SnapKind)? caught = null;
        if (_magnetOn && (_placingSpec is { Snaps: true } || _zone?.Click is not null || _drag is { } drag && Reshaping(drag)) && (keys & KeyModifiers.Alt) == 0 && LinesOf(page) is { } lines)
        {
            var (x, y) = page.Geometry.ToUser(point.X, point.Y, page.Scale);
            if (lines.Near(x, y, MagnetReach / page.Scale) is { } near)
            {
                var (dx, dy) = page.Geometry.ToDevice(near.X, near.Y, page.Scale);
                caught = (new Point(dx, dy), near.Kind);
            }
        }
        if (page.Caught != caught) { page.Caught = caught; page.Redraw(); }
        return caught?.Item1 ?? point;
    }

    /// <summary>Se está llevando a otro sitio un punto de una medida.</summary>
    private bool Reshaping(Drag drag) => (drag.Mode == DragMode.Vertex || drag is { Mode: DragMode.Resize, HandleCount: 2 }) && _picked?.Overlay?.Spec is { Snaps: true };

    private void DropMagnet() { foreach (PageView page in _pages) if (page.Caught is not null) { page.Caught = null; page.Redraw(); } }
}

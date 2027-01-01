using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;

namespace CalioPdf.App.Views;

/// <summary>Las guías que se sacan de las reglas, y el imán al mover, estirar o poner algo. Son de la pestaña: en el PDF no queda nada.</summary>
public sealed partial class MainWindow
{
    private const double RulerWidth = 16, SnapReach = 5;

    /// <summary>En el espacio de usuario del PDF: sigue en su sitio al girar la página o cambiar el zoom.</summary>
    private sealed record Guide(bool Vertical, double At);

    /// <summary>La guía elegida, con el número fijo de su página.</summary>
    private (int Page, Guide Line)? _line;

    /// <summary>En los guiones, solo si se pide: lo de siempre va a un punto exacto.</summary>
    private bool _snapInTests;
    private bool _snapOn => _prefs.SnapObjects && (!_testing || _snapInTests);

    private MenuItem SnapItem() => CheckItem(T("I_mán al mover objetos"), "", _prefs.SnapObjects, on => { _prefs.SnapObjects = on; _prefs.Save(); });

    private MenuItem GridStepItem()
    {
        PageView.GridStep = _prefs.GridStep;
        double[] steps = [2.5, 5, 10, 20, 50];
        MenuItem[] items = [.. steps.Select(mm =>
        {
            var item = new MenuItem { Header = $"{mm.ToString("0.#", Culture)} mm", ToggleType = MenuItemToggleType.Radio, GroupName = "cuadrícula", IsChecked = Math.Abs(_prefs.GridStep - mm) < 0.01 };
            item.Click += (_, _) => SetGridStep(mm);
            return item;
        })];
        return MenuGroup(T("_Separación de la cuadrícula"), items);
    }

    private void SetGridStep(double mm)
    {
        PageView.GridStep = _prefs.GridStep = mm;
        _prefs.Save();
        foreach (PageView page in _pages) page.Redraw();
    }

    // ───────────────────────── Guías ─────────────────────────

    private int? PageId(PageView page) => _session is { } s && page.PageIndex < s.PageIds.Count ? s.PageIds[page.PageIndex] : null;

    private List<Guide> GuidesOf(PageView page) => PageView.Rulers && PageId(page) is { } id && _tab?.Guides.GetValueOrDefault(id) is { } all ? all : [];

    /// <summary>Dónde se ve una guía: de arriba abajo o de lado a lado, y a cuánto del borde.</summary>
    private static (bool Vertical, double At) Seen(PageView page, Guide g)
    {
        var (x0, y0) = g.Vertical ? page.Geometry.ToDevice(g.At, 0, page.Scale) : page.Geometry.ToDevice(0, g.At, page.Scale);
        var (x1, _) = g.Vertical ? page.Geometry.ToDevice(g.At, 100, page.Scale) : page.Geometry.ToDevice(100, g.At, page.Scale);
        return Math.Abs(x1 - x0) < 0.01 ? (true, x0) : (false, y0);
    }

    private static Guide MakeGuide(PageView page, bool vertical, double at)
    {
        var (x0, y0) = page.Geometry.ToUser(vertical ? at : 0, vertical ? 0 : at, page.Scale);
        var (x1, _) = page.Geometry.ToUser(vertical ? at : 100, vertical ? 100 : at, page.Scale);
        return Math.Abs(x1 - x0) < 0.01 ? new Guide(true, x0) : new Guide(false, y0);
    }

    private IEnumerable<(bool Vertical, double At, bool Chosen)> SeenGuides(PageView page) =>
        GuidesOf(page).Select(g => { var (v, at) = Seen(page, g); return (v, at, _line is { } c && c.Page == PageId(page) && c.Line == g); });

    private Guide? GuideAt(PageView page, Point point)
    {
        // Sobre la regla se coge por su marca; en la página, solo donde no hay otra cosa debajo.
        Guide? near = GuidesOf(page).Select(g => (Line: g, Seen: Seen(page, g))).Where(g => Math.Abs((g.Seen.Vertical ? point.X : point.Y) - g.Seen.At) <= 3 && !(g.Seen.Vertical ? point.X < RulerWidth : point.Y < RulerWidth))
            .OrderBy(g => Math.Abs((g.Seen.Vertical ? point.X : point.Y) - g.Seen.At)).FirstOrDefault().Line;
        if (near is null || point.X < RulerWidth || point.Y < RulerWidth) return near;
        if (_preparing) return FieldAt(page, point) is null ? near : null;
        if (PieceAt(page, point) is { } piece && piece.Object is not { Kind: PageObjectKind.Path }) return null;
        var (x, y) = page.Geometry.ToUser(point.X, point.Y, page.Scale);
        return _tool == Tool.Select && _session?.TextIfLoaded(page.PageIndex) is { } text && text.Hit(x, y, 1) >= 0 ? null : near;
    }

    /// <summary>La regla que hay en ese punto: la de arriba da guías de lado a lado, y la de la izquierda, de arriba abajo.</summary>
    private static bool? RulerAt(Point point) => !PageView.Rulers || point.X < RulerWidth == point.Y < RulerWidth ? null : point.X < RulerWidth;

    private bool PressGuide(PageView page, Point point)
    {
        if (!PageView.Rulers || PageId(page) is not { } id || _tab is not { } tab) return false;
        Guide? old = GuideAt(page, point);
        if (old is null && RulerAt(point) is null) { DropGuide(); return false; }
        Pick(null);
        ClearTextSelection();
        _line = old is null ? null : (id, old);
        _drag = new Drag { Page = page, Mode = DragMode.Guide, Start = point, Guide = old, GuideDown = old is null ? RulerAt(point)!.Value : Seen(page, old).Vertical };
        page.Redraw();
        return true;
    }

    private void DragGuide(Drag drag, Point point, bool free)
    {
        PageView page = drag.Page;
        if (PageId(page) is not { } id || _tab is not { } tab) return;
        if (!tab.Guides.TryGetValue(id, out List<Guide>? all)) tab.Guides[id] = all = [];
        if (_line is { } now) all.Remove(now.Line);
        double at = drag.GuideDown ? point.X : point.Y, mm = 72 / 25.4 * page.Scale;
        page.Aligned = [];
        if (!free)
        {
            // Al borde de lo que tenga al lado; si no hay nada, a un milímetro justo.
            Stop? stop = Nearest(at, StopsOf(drag).Where(s => s.Vertical == drag.GuideDown && !s.Guide), _ => true);
            double step = mm >= 8 ? 0.5 : 1;
            at = stop is { } s && _snapOn ? s.At : Math.Round(at / mm / step) * step * mm;
        }
        drag.GuideOut = drag.GuideDown ? point.X < RulerWidth || point.X > page.Width : point.Y < RulerWidth || point.Y > page.Height;
        if (drag.GuideOut) { _line = null; SetStatus(drag.Guide is null ? "" : T("Suelta para quitar la guía.")); }
        else
        {
            Guide line = MakeGuide(page, drag.GuideDown, at);
            all.Add(line);
            _line = (id, line);
            string where = (at / mm).ToString("0.#", Culture);
            SetStatus(drag.GuideDown ? T($"Guía a {where} mm del borde izquierdo.") : T($"Guía a {where} mm del borde de arriba."));
        }
        page.Redraw();
    }

    private void DropGuide()
    {
        if (_line is null) return;
        _line = null;
        foreach (PageView page in _pages) page.Redraw();
    }

    /// <summary>Lo que se estaba arrastrando vuelve a donde estaba.</summary>
    private void UndoGuideDrag(Drag drag)
    {
        if (PageId(drag.Page) is not { } id || _tab?.Guides.GetValueOrDefault(id) is not { } all) return;
        if (_line is { } now && drag.Moved) all.Remove(now.Line);
        if (drag.Guide is { } old && !all.Contains(old)) all.Add(old);
        _line = drag.Guide is { } kept ? (id, kept) : null;
    }

    private void RemoveGuide()
    {
        if (_line is not { } gone) return;
        _tab?.Guides.GetValueOrDefault(gone.Page)?.Remove(gone.Line);
        DropGuide();
        SetStatus(T("Guía quitada."));
    }

    private void RemoveGuides()
    {
        _tab?.Guides.Clear();
        _line = null;
        foreach (PageView page in _pages) page.Redraw();
        SetStatus(T("Guías quitadas."));
    }

    // ───────────────────────── Imán ─────────────────────────

    /// <summary>A qué se puede enganchar algo: una línea de arriba abajo o de lado a lado, y el trozo que ocupa quien la pone.</summary>
    private readonly record struct Stop(bool Vertical, double At, double From, double To, bool Middle = false, bool Guide = false, bool Text = false);

    private List<Stop> StopsOf(Drag drag) => drag.Stops ??= StopsOf(drag.Page, drag);

    private List<Stop> StopsOf(PageView page, Drag? drag)
    {
        var stops = new List<Stop>();
        double w = page.Width, h = page.Height;
        void Box(Rect r, bool text = false)
        {
            if (r.Width > w * 0.98 && r.Height > h * 0.98) return;
            stops.Add(new(true, r.Left, r.Top, r.Bottom, Text: text));
            stops.Add(new(true, r.Right, r.Top, r.Bottom, Text: text));
            stops.Add(new(false, r.Top, r.Left, r.Right, Text: text));
            stops.Add(new(false, r.Bottom, r.Left, r.Right, Text: text));
            if (text) return;
            stops.Add(new(true, r.Center.X, r.Top, r.Bottom, Middle: true));
            stops.Add(new(false, r.Center.Y, r.Left, r.Right, Middle: true));
        }
        stops.AddRange([new(true, 0, 0, h), new(true, w, 0, h), new(true, w / 2, 0, h, Middle: true), new(false, 0, 0, w), new(false, h, 0, w), new(false, h / 2, 0, w, Middle: true)]);
        foreach (Guide g in GuidesOf(page)) { var (v, at) = Seen(page, g); stops.Add(new(v, at, 0, v ? h : w, Guide: true)); }
        if (_preparing)
        {
            foreach (FormField f in _fields) if (f.Page == page.PageIndex && !(_picked?.Field is { } own && own.ObjectNumber == f.ObjectNumber)) Box(page.FromUser(f.Bounds));
            return stops;
        }
        List<Piece> moving = drag?.Mode switch { DragMode.Group => _group, DragMode.Block => [new Piece(drag.Block)], DragMode.Move or DragMode.Resize => PiecesOf(page), _ => [] };
        bool crowd = page.Paths.Count > PageView.MostOutlines;
        foreach (Piece p in Framed(page, new Rect(0, 0, w, h), all: true))
            if (!(crowd && p.Object is { Kind: PageObjectKind.Path }) && !moving.Any(m => Same(m, p))) Box(PieceRect(page, p), p.Text is not null);
        return stops;
    }

    private static Stop? Nearest(double at, IEnumerable<Stop> stops, Func<Stop, bool> fits)
    {
        Stop? best = null;
        foreach (Stop s in stops)
            // Las líneas de un texto van muy juntas: si tiraran igual de lejos, no se podría poner nada entre medias.
            if (fits(s) && Math.Abs(s.At - at) <= (s is { Text: true, Vertical: false } ? SnapReach / 2 : SnapReach) && (best is not { } b || Math.Abs(s.At - at) < Math.Abs(b.At - at) - 0.01)) best = s;
        return best;
    }

    /// <summary>La raya de la cuadrícula más cercana, si se ve.</summary>
    private static double? GridNear(PageView page, double at)
    {
        double step = PageView.GridStep * 72 / 25.4 * page.Scale, line = Math.Round(at / step) * step;
        return PageView.Grid && step >= 3 * SnapReach && Math.Abs(line - at) <= SnapReach ? line : null;
    }

    /// <summary>Cuánto hay que correr un recuadro por ese lado para que quede alineado, y con qué.</summary>
    private (double By, Stop? With)? Pull(PageView page, List<Stop> stops, Rect box, bool vertical)
    {
        double near = vertical ? box.Left : box.Top, far = vertical ? box.Right : box.Bottom;
        (double By, Stop? With)? best = null;
        foreach (var (at, middle) in ((double, bool)[])[(near, false), (far, false), ((near + far) / 2, true)])
        {
            if (Nearest(at, stops, s => s.Vertical == vertical && (s.Middle == middle || s.Guide)) is { } s && (best is not { } b || Math.Abs(s.At - at) < Math.Abs(b.By))) best = (s.At - at, s);
            if (best is null && !middle && GridNear(page, at) is { } line) best = (line - at, null);
        }
        return best;
    }

    /// <summary>La raya que enseña con qué ha quedado alineado: de un objeto al otro.</summary>
    private static (Point, Point) Line(Stop s, Rect box) => s.Vertical
        ? (new Point(s.At, Math.Min(s.From, box.Top)), new Point(s.At, Math.Max(s.To, box.Bottom)))
        : (new Point(Math.Min(s.From, box.Left), s.At), new Point(Math.Max(s.To, box.Right), s.At));

    /// <summary>Lo que se mueve, enganchado a lo que tenga cerca.</summary>
    private Vector Settled(Drag drag, Rect box, bool free)
    {
        PageView page = drag.Page;
        page.Aligned = [];
        if (!_snapOn || free) return default;
        List<Stop> stops = StopsOf(drag);
        var x = Pull(page, stops, box, true);
        var y = Pull(page, stops, box, false);
        var by = new Vector(x?.By ?? 0, y?.By ?? 0);
        page.Aligned = [.. new[] { x?.With, y?.With }.OfType<Stop>().Select(s => Line(s, box.Translate(by)))];
        return by;
    }

    /// <summary>Un punto que se pone o se estira: cada coordenada, por su lado.</summary>
    private Point Aligned(PageView page, Drag? drag, Point p, bool free, bool across = true, bool down = true)
    {
        page.Aligned = [];
        if (!_snapOn || free) return p;
        List<Stop> stops = drag is null ? StopsOf(page, null) : StopsOf(drag);
        Stop? x = across ? Nearest(p.X, stops, s => s.Vertical) : null, y = down ? Nearest(p.Y, stops, s => !s.Vertical) : null;
        var to = new Point(x?.At ?? (across ? GridNear(page, p.X) : null) ?? p.X, y?.At ?? (down ? GridNear(page, p.Y) : null) ?? p.Y);
        page.Aligned = [.. new[] { x, y }.OfType<Stop>().Select(s => Line(s, new Rect(to, default(Size))))];
        return to;
    }

    /// <summary>El punto al que se estira. Lo que guarda su forma solo puede obedecer a un lado: manda el que esté más cerca.</summary>
    private Point Stretched(Drag drag, Point p, bool free)
    {
        PageView page = drag.Page;
        bool across = drag.HandleCount == 2 || drag.Handle is not (1 or 5), down = drag.HandleCount != 2 && drag.Handle is not (3 or 7);
        if (!(across && down && KeepsShape(drag))) return Aligned(page, drag, p, free, across, down);
        page.Aligned = [];
        if (!_snapOn || free) return p;
        Rect r = drag.From, box = ResizedBox(drag, p);
        bool west = drag.Handle is 0 or 6, north = drag.Handle is 0 or 2;
        double edgeX = west ? box.Left : box.Right, edgeY = north ? box.Top : box.Bottom;
        List<Stop> stops = StopsOf(drag);
        Stop? x = Nearest(edgeX, stops, s => s.Vertical), y = Nearest(edgeY, stops, s => !s.Vertical);
        if (x is null && y is null) return p;
        bool byX = y is null || x is { } a && Math.Abs(a.At - edgeX) <= Math.Abs(y.Value.At - edgeY);
        // El otro lado se deja en el mínimo: así la medida la pone el que manda.
        Point to = byX ? new Point(x!.Value.At, north ? r.Bottom : r.Top) : new Point(west ? r.Right : r.Left, y!.Value.At);
        page.Aligned = [Line(byX ? x!.Value : y!.Value, ResizedBox(drag, to))];
        return to;
    }
}

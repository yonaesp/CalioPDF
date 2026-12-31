namespace CalioPdf.Core.Overlay;

public enum SnapKind { End, Cross, Middle, Line }

/// <summary>Las líneas de un plano, repartidas en cuadros para encontrar al momento la que queda cerca de un punto. Todo en el espacio de usuario del PDF.</summary>
public sealed class LineMap
{
    private const int Most = 400_000, MostPerCell = 400;
    private readonly (double X0, double Y0, double X1, double Y1)[] _lines;
    private readonly Dictionary<(int, int), List<int>> _cells = [];
    private readonly double _cell;
    public int Count => _lines.Length;

    /// <param name="left">La esquina de abajo a la izquierda de la página; casi siempre, 0 y 0.</param>
    public LineMap(IEnumerable<(double X0, double Y0, double X1, double Y1)> lines, double width, double height, double left = 0, double bottom = 0)
    {
        _lines = [.. lines.Take(Most)];
        _cell = Math.Max(4, Math.Max(width, height) / 250);
        for (int i = 0; i < _lines.Length; i++)
        {
            // Solo lo que cae en la página: fuera no se puede señalar nada, y una línea de kilómetros llenaría la memoria de cuadros.
            if (Inside(_lines[i], left - _cell, bottom - _cell, left + width + _cell, bottom + height + _cell) is not var (x0, y0, x1, y1)) continue;
            // Se recorre la línea a medios cuadros, y se apuntan también los de al lado: así no se escapa ninguna esquina.
            int steps = (int)Math.Clamp(Math.Ceiling(Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)) / _cell * 2), 1, 2000);
            (int, int) last = (int.MinValue, 0);
            for (int s = 0; s <= steps; s++)
            {
                double t = (double)s / steps;
                var at = Cell(x0 + (x1 - x0) * t, y0 + (y1 - y0) * t);
                if (at == last) continue;
                last = at;
                if (!_cells.TryGetValue(at, out List<int>? here)) _cells[at] = here = [];
                if (here.Count < MostPerCell && (here.Count == 0 || here[^1] != i)) here.Add(i);
            }
        }
    }

    /// <summary>El trozo de la línea que queda dentro de esa caja, o nada.</summary>
    private static (double X0, double Y0, double X1, double Y1)? Inside((double X0, double Y0, double X1, double Y1) s, double l, double b, double r, double t)
    {
        double from = 0, to = 1, dx = s.X1 - s.X0, dy = s.Y1 - s.Y0;
        foreach (var (p, q) in new[] { (-dx, s.X0 - l), (dx, r - s.X0), (-dy, s.Y0 - b), (dy, t - s.Y0) })
        {
            if (p == 0) { if (q < 0) return null; continue; }
            if (p < 0) from = Math.Max(from, q / p); else to = Math.Min(to, q / p);
        }
        return from <= to ? (s.X0 + dx * from, s.Y0 + dy * from, s.X0 + dx * to, s.Y0 + dy * to) : null;
    }

    private (int, int) Cell(double x, double y) => ((int)Math.Floor(x / _cell), (int)Math.Floor(y / _cell));

    /// <summary>El punto que interesa cerca de este: antes un extremo o un cruce; si no, la mitad de una línea; si no, la propia línea. Null si no hay nada.</summary>
    public (double X, double Y, SnapKind Kind)? Near(double x, double y, double radius)
    {
        var (cx, cy) = Cell(x, y);
        int reach = Math.Clamp((int)Math.Ceiling(radius / _cell), 1, 6);
        var near = new HashSet<int>();
        for (int i = cx - reach; i <= cx + reach; i++)
            for (int j = cy - reach; j <= cy + reach; j++)
                if (_cells.TryGetValue((i, j), out List<int>? here)) near.UnionWith(here);
        (double X, double Y, SnapKind Kind)? best = null;
        double least = radius * radius;
        void Try(double px, double py, SnapKind kind)
        {
            double d = (px - x) * (px - x) + (py - y) * (py - y);
            if (d >= least) return;
            (least, best) = (d, (px, py, kind));
        }
        List<int> close = [.. near.Where(i => Distance(i, x, y) < radius)];
        foreach (int i in close) { var l = _lines[i]; Try(l.X0, l.Y0, SnapKind.End); Try(l.X1, l.Y1, SnapKind.End); }
        // Con muchas líneas encima, los cruces serían un borrón: no ayudan.
        if (close.Count <= 60)
            for (int a = 0; a < close.Count; a++)
                for (int b = a + 1; b < close.Count; b++)
                    if (Cross(_lines[close[a]], _lines[close[b]]) is { } c) Try(c.X, c.Y, SnapKind.Cross);
        if (best is not null) return best;
        foreach (int i in close) { var l = _lines[i]; Try((l.X0 + l.X1) / 2, (l.Y0 + l.Y1) / 2, SnapKind.Middle); }
        if (best is not null) return best;
        // A la línea hay que acercarse más: si no, no se podría medir al lado de ella.
        least = radius * radius / 4;
        foreach (int i in close) { var (px, py) = Foot(i, x, y); Try(px, py, SnapKind.Line); }
        return best;
    }

    private (double X, double Y) Foot(int i, double x, double y)
    {
        var (x0, y0, x1, y1) = _lines[i];
        double dx = x1 - x0, dy = y1 - y0, length = dx * dx + dy * dy;
        double t = length < 1e-9 ? 0 : Math.Clamp(((x - x0) * dx + (y - y0) * dy) / length, 0, 1);
        return (x0 + dx * t, y0 + dy * t);
    }

    private double Distance(int i, double x, double y) { var (px, py) = Foot(i, x, y); return Math.Sqrt((px - x) * (px - x) + (py - y) * (py - y)); }

    private static (double X, double Y)? Cross((double X0, double Y0, double X1, double Y1) a, (double X0, double Y0, double X1, double Y1) b)
    {
        double ax = a.X1 - a.X0, ay = a.Y1 - a.Y0, bx = b.X1 - b.X0, by = b.Y1 - b.Y0, d = ax * by - ay * bx;
        // Paralelas, o casi: el cruce caería lejos o en cualquier sitio.
        if (Math.Abs(d) < 0.02 * Math.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by))) return null;
        double t = ((b.X0 - a.X0) * by - (b.Y0 - a.Y0) * bx) / d, u = ((b.X0 - a.X0) * ay - (b.Y0 - a.Y0) * ax) / d;
        return t is < 0 or > 1 || u is < 0 or > 1 ? null : (a.X0 + ax * t, a.Y0 + ay * t);
    }
}

using System.Globalization;

namespace CalioPdf.Core.Overlay;

/// <summary>Una cantidad medida: sin redondear, con su unidad y los decimales con los que se enseña.</summary>
public readonly record struct Quantity(double Value, string Unit, int Decimals)
{
    /// <summary>La que se lee. Con ella se hacen el importe y los totales, para que cuadren con una calculadora.</summary>
    public decimal Rounded => Math.Abs(Value) < 1e15 ? decimal.Parse(Value.ToString("F" + Decimals, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) : 0;
    /// <summary>El número solo, como se escribe en el idioma de la app.</summary>
    public string Number => Value.ToString("N" + Decimals, Culture);
    public override string ToString() => Unit == "°" ? Number + Unit : $"{Number} {Unit}";
}

/// <summary>Lo que da una medida: todas sus cantidades y la que se enseña y se cobra. El rótulo, el panel, la lista y el Excel salen de aquí, y así nunca dicen cosas distintas.</summary>
public sealed record Takeoff
{
    /// <summary>Los puntos que pueden sumar un área y sus huecos.</summary>
    public const int MostPoints = 2_000;
    /// <summary>Los cruces entre sus lados. A mano no se llega; un fichero hecho para bloquear el programa, sí.</summary>
    private const int MostCrossings = 4_000;

    /// <summary>Con la pendiente ya contada.</summary>
    public Quantity? Length { get; private init; }
    /// <summary>La longitud en planta: la de la pared, que se levanta en vertical.</summary>
    public Quantity? Plan { get; private init; }
    public Quantity? Gross { get; private init; }
    public Quantity? Holes { get; private init; }
    public Quantity? Net { get; private init; }
    public Quantity? Wall { get; private init; }
    public Quantity? Volume { get; private init; }
    public Quantity? Radius { get; private init; }
    public Quantity? Degrees { get; private init; }
    public Quantity? Count { get; private init; }
    /// <summary>La altura o el espesor.</summary>
    public Quantity? Height { get; private init; }
    public double Slope { get; private init; }
    public Quantity Main { get; private init; }

    public string Label => Main.ToString();

    /// <summary>El importe, sobre la cantidad que se lee. Null si no tiene precio.</summary>
    public static decimal? Amount(Quantity quantity, double? price) => price is { } each && each < 1e12 && Math.Abs(quantity.Value) < 1e12 ? Math.Round(quantity.Rounded * (decimal)each, 2, MidpointRounding.AwayFromZero) : null;

    public static double Factor(double? slope) => slope is > 0 and var p ? Math.Sqrt(1 + p / 100 * (p / 100)) : 1;

    /// <summary>Lo que mide una ficha en una caja de ese ancho y ese alto, en puntos y como se ve en la página. Null si no es una medida, o si no se puede calcular.</summary>
    public static Takeoff? Of(OverlaySpec spec, double width, double height)
    {
        if (!spec.IsMeasure || spec.Strokes is not [{ } first, ..]) return null;
        List<(double X, double Y)> Points(double[] s) => [.. Enumerable.Range(0, s.Length / 2).Select(i => (s[2 * i] * width, s[2 * i + 1] * height))];
        return Of(spec, Points(first), [.. (spec.Holes ?? []).Select(Points)]);
    }

    /// <summary>Lo mismo, con los puntos ya en su sitio (en puntos del PDF: el zoom no cuenta).</summary>
    public static Takeoff? Of(OverlaySpec spec, IReadOnlyList<(double X, double Y)> points, IReadOnlyList<IReadOnlyList<(double X, double Y)>>? holes = null)
    {
        if (!spec.IsMeasure || points.Count == 0) return null;
        if (spec.Kind == OverlayKind.Count) { var count = new Quantity(points.Count, T("ud"), 0); return new Takeoff { Count = count, Main = count }; }
        if (spec.Kind == OverlayKind.Angle) { var degrees = new Quantity(points.Count < 3 ? 0 : Opening(points), "°", 1); return new Takeoff { Degrees = degrees, Main = degrees }; }
        // Traída de otro programa, sin su escala: solo se sabe lo que dice su rótulo.
        if (spec.Scale is null && spec.Text.Length > 0) return null;
        MeasureScale scale = spec.Scale ?? MeasureScale.Paper;
        double per = scale.PerPoint, factor = Factor(spec.Slope), high = spec.Height ?? 0;
        Quantity Line(double v) => new(v, scale.Unit, scale.Decimals);
        Quantity Flat(double v) => new(v, scale.Unit + "²", scale.Decimals);
        Quantity Solid(double v) => new(v, scale.Unit + "³", scale.Decimals);
        // Lo que puede bailar por haber guardado los puntos redondeados: hasta la 1.4.2, con cinco cifras dentro de su caja.
        double side = Math.Max(points.Max(p => p.X) - points.Min(p => p.X), points.Max(p => p.Y) - points.Min(p => p.Y)) * per, loose = side * 1e-5 * Math.Max(1, factor);
        var made = new Takeoff { Slope = spec.Slope ?? 0, Height = high > 0 ? Line(high) with { Decimals = Math.Max(2, scale.Decimals) } : null };
        if (spec.Kind is OverlayKind.Distance or OverlayKind.Perimeter)
        {
            double plan = 0;
            for (int i = 1; i < points.Count; i++) plan += Away(points[i - 1], points[i]) * per;
            made = made with { Plan = Line(plan), Length = Line(plan * factor), Wall = high > 0 ? Flat(plan * high) : null };
            return made with { Main = Seen(made.Wall ?? made.Length!.Value, spec.Text, loose * 2 * points.Count * Math.Max(1, high)) };
        }
        double gross, less = 0, around = 0;
        if (spec.Kind == OverlayKind.Circle)
        {
            if (points.Count < 2) return null;
            double radius = Away(points[0], points[1]) * per;
            (gross, around) = (Math.PI * radius * radius, 2 * Math.PI * radius);
            made = made with { Radius = Line(radius), Length = Line(around) };
        }
        else
        {
            // Un contorno que se cruza (un lazo) se mide por lo que se ve relleno: con la cuenta de siempre, un lado resta del otro y daba 0.
            gross = (points.Count is > 3 and <= 400 && Crosses(points) ? Covered(points, [points]) : null) * per * per ?? Math.Abs(Twice(points)) / 2 * per * per;
            for (int i = 0; i < points.Count; i++) around += Away(points[i], points[(i + 1) % points.Count]) * per;
            if (holes is { Count: > 0 })
            {
                if (Covered(points, holes) is not { } covered) return null;
                less = Math.Min(gross, covered * per * per);
                foreach (var hole in holes) for (int i = 0; i < hole.Count; i++) around += Away(hole[i], hole[(i + 1) % hole.Count]) * per;
            }
        }
        double net = (gross - less) * factor;
        made = made with { Gross = Flat(gross * factor), Holes = less > 0 ? Flat(less * factor) : null, Net = Flat(net), Volume = high > 0 ? Solid(net * high) : null };
        return made with { Main = Seen(made.Volume ?? made.Net!.Value, spec.Text, loose * around * Math.Max(1, high)) };
    }

    /// <summary>Si el rótulo que ya lleva dice lo mismo, salvo por el redondeo de los puntos, manda el rótulo: es lo que se lee en el plano.</summary>
    private static Quantity Seen(Quantity counted, string label, double loose)
    {
        if (label.Length is 0 or > 60 || !label.EndsWith(counted.Unit, StringComparison.Ordinal)) return counted;
        // Solo las cifras: el punto y la coma dependen del idioma con el que se escribió.
        string digits = string.Concat(label[..^counted.Unit.Length].Where(char.IsAsciiDigit));
        if (digits.Length is 0 or > 17) return counted;
        double said = long.Parse(digits, CultureInfo.InvariantCulture) / Math.Pow(10, counted.Decimals);
        return Math.Abs(said - counted.Value) <= loose + 0.51 * Math.Pow(10, -counted.Decimals) ? counted with { Value = said } : counted;
    }

    /// <summary>De dónde sale el número: «24,00 − 3,60 m² de huecos», «12,00 m × 2,50 m de altura». Vacío si no hay nada que contar.</summary>
    public IReadOnlyList<string> Steps()
    {
        var said = new List<string>();
        if (Radius is { } radius)
        {
            Quantity across = radius with { Value = radius.Value * 2 };
            said.Add(T($"Radio {radius} · diámetro {across} · contorno {Length}"));
        }
        if (Holes is { } holes) said.Add(T($"{Gross!.Value.Number} − {holes} de huecos"));
        if (Wall is not null) said.Add(T($"{Plan} × {Height} de altura"));
        if (Volume is not null) said.Add(T($"{Net} × {Height} de espesor"));
        string steep = Slope.ToString("0.##", Culture);
        if (Slope > 0) said.Add(Wall is null ? T($"Con una pendiente del {steep} %") : T($"Con una pendiente del {steep} %, {Length} de largo. La pared se cuenta en planta."));
        return said;
    }

    // ───────────────────────── Geometría ─────────────────────────

    private static double Away((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>Dos lados que no son seguidos se cortan.</summary>
    private static bool Crosses(IReadOnlyList<(double X, double Y)> p)
    {
        static double Side((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        for (int i = 0; i < p.Count; i++)
            for (int j = i + 2; j < p.Count; j++)
            {
                if (i == 0 && j == p.Count - 1) continue;
                var (a, b, c, d) = (p[i], p[i + 1], p[j], p[(j + 1) % p.Count]);
                if (Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0) return true;
            }
        return false;
    }

    /// <summary>El doble del área, con su signo.</summary>
    private static double Twice(IReadOnlyList<(double X, double Y)> p)
    {
        double total = 0;
        for (int i = 0; i < p.Count; i++) { var (a, b) = (p[i], p[(i + 1) % p.Count]); total += a.X * b.Y - b.X * a.Y; }
        return total;
    }

    /// <summary>Un ángulo son tres puntos: un lado, el vértice y el otro lado. En grados, de 0 a 180.</summary>
    private static double Opening(IReadOnlyList<(double X, double Y)> p)
    {
        double ax = p[0].X - p[1].X, ay = p[0].Y - p[1].Y, bx = p[2].X - p[1].X, by = p[2].Y - p[1].Y;
        return Math.Abs(Math.Atan2(ax * by - ay * bx, ax * bx + ay * by)) * 180 / Math.PI;
    }

    private readonly record struct Edge(double X0, double Y0, double X1, double Y1, int Of, int Turn)
    {
        public double At(double y) => X0 + (X1 - X0) * (y - Y0) / (Y1 - Y0);
    }

    /// <summary>Lo que tapan los huecos dentro del contorno, en puntos cuadrados: lo que se sale no cuenta, y lo que pisan dos huecos cuenta una vez.
    /// Se corta en franjas por la altura de cada vértice y de cada cruce: dentro de una franja los lados no se cruzan, y cada trozo es un trapecio. Null si es demasiado.</summary>
    public static double? Covered(IReadOnlyList<(double X, double Y)> outline, IReadOnlyList<IReadOnlyList<(double X, double Y)>> holes)
    {
        if (outline.Count + holes.Sum(h => h.Count) > MostPoints) return null;
        var edges = new List<Edge>();
        var levels = new List<double>();
        void Take(IReadOnlyList<(double X, double Y)> p, int of)
        {
            for (int i = 0; i < p.Count; i++)
            {
                var (a, b) = (p[i], p[(i + 1) % p.Count]);
                levels.Add(a.Y);
                if (a.Y < b.Y) edges.Add(new(a.X, a.Y, b.X, b.Y, of, 1)); else if (a.Y > b.Y) edges.Add(new(b.X, b.Y, a.X, a.Y, of, -1));
            }
        }
        Take(outline, 0);
        for (int h = 0; h < holes.Count; h++) Take(holes[h], h + 1);
        int crossings = 0;
        for (int i = 0; i < edges.Count; i++)
            for (int j = i + 1; j < edges.Count; j++)
            {
                double low = Math.Max(edges[i].Y0, edges[j].Y0), high = Math.Min(edges[i].Y1, edges[j].Y1);
                if (low >= high) continue;
                double from = edges[i].At(low) - edges[j].At(low), to = edges[i].At(high) - edges[j].At(high);
                if (from * to >= 0) continue;
                if (++crossings > MostCrossings) return null;
                levels.Add(low + (high - low) * from / (from - to));
            }
        levels.Sort();
        double total = 0;
        var turns = new int[holes.Count + 1];
        for (int i = 1; i < levels.Count; i++)
        {
            double low = levels[i - 1], high = levels[i], middle = (low + high) / 2;
            if (high - low < 1e-12) continue;
            Array.Clear(turns);
            int open = 0;
            double last = 0;
            foreach (var (x, edge) in edges.Where(e => e.Y0 < middle && e.Y1 > middle).Select(e => (e.At(middle), e)).OrderBy(e => e.Item1))
            {
                if (turns[0] != 0 && open > 0) total += (x - last) * (high - low);
                bool was = turns[edge.Of] != 0;
                turns[edge.Of] += edge.Turn;
                if (edge.Of > 0 && was != (turns[edge.Of] != 0)) open += was ? -1 : 1;
                last = x;
            }
        }
        return total;
    }

    /// <summary>Dónde va el rótulo de un área: en su centro, si cae dentro; si no (una L, un patio en medio), en el sitio con más hueco alrededor.</summary>
    public static (double X, double Y) Middle(IReadOnlyList<(double X, double Y)> outline, IReadOnlyList<IReadOnlyList<(double X, double Y)>>? holes, double need)
    {
        (double X, double Y) centre = (outline.Average(p => p.X), outline.Average(p => p.Y));
        IReadOnlyList<(double X, double Y)>[] rings = [outline, .. holes ?? []];
        if (outline.Count < 3 || rings.Sum(r => r.Count) > MostPoints) return centre;
        double room = Room(centre);
        if (room >= need) return centre;
        double x0 = outline.Min(p => p.X), x1 = outline.Max(p => p.X), y0 = outline.Min(p => p.Y), y1 = outline.Max(p => p.Y);
        var best = (Point: centre, Room: room);
        const int Cells = 24;
        // Una rejilla y, alrededor del mejor sitio, otras dos cada vez más finas.
        for (int pass = 0; pass < 3; pass++)
        {
            double w = (x1 - x0) / Cells, h = (y1 - y0) / Cells;
            for (int i = 0; i < Cells; i++)
                for (int j = 0; j < Cells; j++)
                {
                    (double X, double Y) at = (x0 + (i + 0.5) * w, y0 + (j + 0.5) * h);
                    double here = Room(at);
                    if (here > best.Room * 1.02 + 1e-9 || best.Room < 0 && here > best.Room) best = (at, here);
                }
            (x0, x1, y0, y1) = (best.Point.X - w, best.Point.X + w, best.Point.Y - h, best.Point.Y + h);
        }
        return best.Room > 0 ? best.Point : centre;

        // Lo que hay hasta el lado más cercano; negativo, si cae fuera o en un hueco.
        double Room((double X, double Y) p)
        {
            double near = double.MaxValue;
            bool inside = false;
            for (int r = 0; r < rings.Length; r++)
            {
                bool In = false;
                var ring = rings[r];
                for (int i = 0; i < ring.Count; i++)
                {
                    var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
                    if (a.Y > p.Y != b.Y > p.Y && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) In = !In;
                    double dx = b.X - a.X, dy = b.Y - a.Y, squared = dx * dx + dy * dy, t = squared < 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / squared, 0, 1);
                    near = Math.Min(near, Away(p, (a.X + dx * t, a.Y + dy * t)));
                }
                if (r == 0) inside = In; else if (In) inside = false;
            }
            return inside ? near : -near;
        }
    }
}

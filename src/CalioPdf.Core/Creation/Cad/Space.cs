namespace CalioPdf.Core.Creation.Cad;

internal readonly record struct P3(double X, double Y, double Z = 0)
{
    public static P3 operator +(P3 a, P3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static P3 operator -(P3 a, P3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static P3 operator *(P3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public P3 Unit => Length is var l && l < 1e-12 ? new P3(1, 0) : this * (1 / l);
    public P3 Cross(P3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Dot(P3 b) => X * b.X + Y * b.Y + Z * b.Z;
    public bool Finite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
}

/// <summary>Un cambio de sitio, giro y tamaño: a dónde va cada eje, y el origen. Con doble precisión: las coordenadas de un plano topográfico no caben en menos.</summary>
internal readonly record struct Place(P3 Ax, P3 Ay, P3 Az, P3 O)
{
    public static readonly Place Same = new(new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), new(0, 0, 0));
    public P3 At(P3 p) => Ax * p.X + Ay * p.Y + Az * p.Z + O;
    public P3 Way(P3 p) => Ax * p.X + Ay * p.Y + Az * p.Z;

    /// <summary>Primero <paramref name="inner"/>, y después este.</summary>
    public Place Of(Place inner) => new(Way(inner.Ax), Way(inner.Ay), Way(inner.Az), At(inner.O));

    public static Place Move(P3 by) => Same with { O = by };
    public static Place Turn(double angle) => Same with { Ax = new(Math.Cos(angle), Math.Sin(angle)), Ay = new(-Math.Sin(angle), Math.Cos(angle)) };
    public static Place Size(double x, double y, double z) => new(new(x, 0, 0), new(0, y, 0), new(0, 0, z), new(0, 0, 0));

    /// <summary>Los ejes propios de un objeto dibujado en otro plano (el «algoritmo del eje arbitrario» del formato DXF).</summary>
    public static Place Plane(P3 normal)
    {
        P3 n = normal.Unit;
        if (Math.Abs(n.X) < 1e-9 && Math.Abs(n.Y) < 1e-9 && n.Z > 0) return Same;
        P3 x = (Math.Abs(n.X) < 1.0 / 64 && Math.Abs(n.Y) < 1.0 / 64 ? new P3(0, 1, 0).Cross(n) : new P3(0, 0, 1).Cross(n)).Unit;
        return new Place(x, n.Cross(x).Unit, n, new(0, 0, 0));
    }

    /// <summary>Cuánto agranda, visto desde arriba.</summary>
    public double Scale => Math.Sqrt(Math.Abs(Ax.X * Ay.Y - Ax.Y * Ay.X)) is var s && s > 1e-12 ? s : Math.Max(Math.Sqrt(Ax.X * Ax.X + Ax.Y * Ax.Y), Math.Sqrt(Ay.X * Ay.X + Ay.Y * Ay.Y));
}

/// <summary>Un trazo: puntos unidos por rectas o por curvas de Bézier (de tres en tres), sin colocar todavía.</summary>
internal sealed class Trace
{
    public List<(char Op, P3 A, P3 B, P3 C)> Steps { get; } = [];
    public P3 Last { get; private set; }
    public bool Empty => Steps.Count == 0;
    public Trace Move(P3 p) { Steps.Add(('m', p, default, default)); Last = p; return this; }
    public Trace Line(P3 p) { Steps.Add(('l', p, default, default)); Last = p; return this; }
    public Trace Close() { Steps.Add(('h', default, default, default)); return this; }
    public Trace Poly(IEnumerable<P3> points, bool closed = false)
    {
        bool first = true;
        foreach (P3 p in points) { if (first) Move(p); else Line(p); first = false; }
        if (closed && !first) Close();
        return this;
    }

    /// <summary>Un arco de elipse: centro, los dos semiejes y los ángulos. Con <paramref name="join"/>, sigue desde donde se estaba.</summary>
    public Trace Arc(P3 center, P3 u, P3 v, double from, double to, bool join = false)
    {
        P3 On(double t) => center + u * Math.Cos(t) + v * Math.Sin(t);
        P3 Way(double t) => u * -Math.Sin(t) + v * Math.Cos(t);
        int parts = Math.Clamp((int)Math.Ceiling(Math.Abs(to - from) / (Math.PI / 2) - 1e-9), 1, 64);
        double step = (to - from) / parts, k = 4.0 / 3 * Math.Tan(step / 4);
        if (join) Line(On(from)); else Move(On(from));
        for (int i = 0; i < parts; i++)
        {
            double a = from + step * i, b = a + step;
            Steps.Add(('c', On(a) + Way(a) * k, On(b) - Way(b) * k, On(b)));
        }
        Last = On(to);
        return this;
    }

    /// <summary>De un vértice al siguiente de una polilínea, con su abombamiento.</summary>
    public Trace Bulge(P3 a, P3 b, double bulge)
    {
        if (Math.Abs(bulge) < 1e-9 || (b - a).Length < 1e-12) return Line(b);
        double angle = 4 * Math.Atan(bulge), chord = (b - a).Length, radius = chord / 2 / Math.Sin(angle / 2);
        P3 middle = (a + b) * 0.5, side = new P3(-(b.Y - a.Y), b.X - a.X).Unit;
        P3 center = middle + side * (radius * Math.Cos(angle / 2));
        double start = Math.Atan2(a.Y - center.Y, a.X - center.X), r = Math.Abs(radius);
        return Arc(center, new(r, 0), new(0, r), start, start + angle, true);
    }
}

/// <summary>Una curva libre (NURBS), calculada por el algoritmo de De Boor.</summary>
internal static class Curve
{
    /// <summary>La curva suave que pasa por esos puntos, como la traza AutoCAD: cada tramo dura lo que mide, y una cerrada no hace pico donde empieza.</summary>
    public static List<P3> Through(IReadOnlyList<P3> given, bool closed, P3 start, P3 end)
    {
        List<P3> p = [];
        foreach (P3 g in given) if (g.Finite && (p.Count == 0 || (g - p[^1]).Length > 1e-12)) p.Add(g);
        if (closed && p.Count > 2 && (p[0] - p[^1]).Length > 1e-9) p.Add(p[0]);
        int n = p.Count - 1;
        if (n < 2) return p;
        double[] h = [.. Enumerable.Range(0, n).Select(i => (p[i + 1] - p[i]).Length)];
        P3[] slope = [.. Enumerable.Range(0, n).Select(i => (p[i + 1] - p[i]) * (1 / h[i]))], way = new P3[n + 1];
        for (int i = 0; i <= n; i++) way[i] = slope[Math.Min(i, n - 1)];
        bool first = !closed && start.Length > 1e-9, last = !closed && end.Length > 1e-9;
        if (first) way[0] = start.Unit;
        if (last) way[n] = end.Unit;
        // La matriz tiene la diagonal dominante: en pocas vueltas está resuelta.
        for (int turn = 0; turn < 60; turn++)
        {
            for (int i = 1; i < n; i++) way[i] = ((slope[i - 1] * h[i] + slope[i] * h[i - 1]) * 3 - way[i - 1] * h[i] - way[i + 1] * h[i - 1]) * (0.5 / (h[i - 1] + h[i]));
            if (closed) way[0] = way[n] = ((slope[n - 1] * h[0] + slope[0] * h[n - 1]) * 3 - way[n - 1] * h[0] - way[1] * h[n - 1]) * (0.5 / (h[n - 1] + h[0]));
            else
            {
                if (!first) way[0] = (slope[0] * 3 - way[1]) * 0.5;
                if (!last) way[n] = (slope[n - 1] * 3 - way[n - 1]) * 0.5;
            }
        }
        var points = new List<P3> { p[0] };
        int each = Math.Clamp(3000 / n, 2, 12);
        for (int i = 0; i < n; i++)
            for (int s = 1; s <= each; s++)
            {
                double t = (double)s / each, u = 1 - t;
                points.Add(p[i] * (u * u * (1 + 2 * t)) + way[i] * (h[i] * t * u * u) + p[i + 1] * (t * t * (3 - 2 * t)) - way[i + 1] * (h[i] * t * t * u));
            }
        return points;
    }

    public static List<P3> Points(IReadOnlyList<P3> control, IReadOnlyList<double> weights, IReadOnlyList<double> knots, int degree)
    {
        int n = control.Count;
        // AutoCAD no pasa de grado 11. El trabajo crece con el cubo del grado: quien pone diez mil lo que quiere es que no acabe.
        if (n < 2 || degree is < 1 or > 25 || n <= degree || knots.Count < n + degree + 1) return [];
        double Weight(int i) => i < weights.Count && weights[i] > 0 && double.IsFinite(weights[i]) ? weights[i] : 1;
        double from = knots[degree], to = knots[n];
        if (!(to > from)) return [];
        var points = new List<P3>();
        var d = new (P3 P, double W)[degree + 1];
        int each = Math.Clamp(1500 / Math.Max(1, n - degree), 2, degree == 1 ? 1 : 12);
        for (int k = degree; k < n; k++)
        {
            double a = knots[k], b = knots[k + 1];
            if (!(b > a)) continue;
            for (int s = points.Count == 0 ? 0 : 1; s <= each; s++)
            {
                double t = a + (b - a) * s / each;
                for (int j = 0; j <= degree; j++) { double w = Weight(j + k - degree); d[j] = (control[j + k - degree] * w, w); }
                for (int r = 1; r <= degree; r++)
                    for (int j = degree; j >= r; j--)
                    {
                        double low = knots[j + k - degree], span = knots[j + 1 + k - r] - low, f = span > 0 ? (t - low) / span : 0;
                        d[j] = (d[j - 1].P * (1 - f) + d[j].P * f, d[j - 1].W * (1 - f) + d[j].W * f);
                    }
                P3 p = d[degree].P * (1 / d[degree].W);
                if (p.Finite) points.Add(p);
            }
        }
        return points;
    }
}

using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Fonts;
using KillerPdf.Engine.Objects;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Overlay;

/// <summary>Cómo va el trazo: seguido, a rayas o de eje; en qué acaba una línea, y el rayado de una forma.</summary>
public sealed partial class OverlayService
{
    /// <summary>Lo que ocupa la punta de una línea, desde su extremo.</summary>
    public static double EndSize(double stroke) => Math.Max(6, stroke * 4.5);

    /// <summary>Rayas y huecos, en puntos, a la medida del grosor. Las puntas del trazo son redondas y comen de los huecos.</summary>
    public static double[] DashOf(LineDash? dash, double stroke)
    {
        double s = Math.Max(0.5, stroke);
        return dash switch { LineDash.Dashes => [3 + 3 * s, 2 + 3 * s], LineDash.Dots => [0.01, 1 + 2.2 * s], LineDash.Axis => [6 + 5 * s, 2 + 2.5 * s, 0.01, 2 + 2.5 * s], _ => [] };
    }

    private static void StartDash(PdfContentStreamBuilder c, OverlaySpec spec)
    {
        if (spec is { Dash: { } dash, HasDash: true }) c.SetLineCap(PdfLineCap.Round).SetDashPattern(DashOf(dash, spec.Stroke));
    }

    private static void StopDash(PdfContentStreamBuilder c, OverlaySpec spec)
    {
        if (spec is { Dash: not null, HasDash: true }) c.SetDashPattern([]);
    }

    /// <summary>Lo que se acorta la línea para que no asome por la punta.</summary>
    private static double Short(LineEnd end, double stroke) => end == LineEnd.Arrow ? EndSize(stroke) * 0.8 : 0;

    /// <param name="angle">Hacia dónde mira la punta.</param>
    private static void DrawEnd(PdfContentStreamBuilder c, LineEnd end, double x, double y, double angle, double stroke)
    {
        double size = EndSize(stroke);
        (double X, double Y) Back(double turn, double length) => (x - Math.Cos(angle + turn) * length, y - Math.Sin(angle + turn) * length);
        switch (end)
        {
            case LineEnd.Arrow or LineEnd.Open:
                var (ax, ay) = Back(0.42, size);
                var (bx, by) = Back(-0.42, size);
                if (end == LineEnd.Arrow) c.MoveTo(x, y).LineTo(ax, ay).LineTo(bx, by).ClosePath().Fill();
                else c.MoveTo(ax, ay).LineTo(x, y).LineTo(bx, by).Stroke();
                break;
            case LineEnd.Dot: Oval(c, x, y, size * 0.34, size * 0.34); c.Fill(); break;
            case LineEnd.Bar:
                var (ux, uy) = Back(Math.PI / 2, size * 0.5);
                var (vx, vy) = Back(-Math.PI / 2, size * 0.5);
                c.MoveTo(ux, uy).LineTo(vx, vy).Stroke();
                break;
        }
    }

    /// <summary>Una línea de varios tramos con su trazo y sus dos puntas.</summary>
    private static void DrawLine(PdfContentStreamBuilder c, OverlaySpec spec, List<(double X, double Y)> p)
    {
        var (tail, head) = spec.Ends;
        static double Angle((double X, double Y) from, (double X, double Y) to) => Math.Atan2(to.Y - from.Y, to.X - from.X);
        static (double X, double Y) Pull((double X, double Y) tip, double angle, double by) => (tip.X - Math.Cos(angle) * by, tip.Y - Math.Sin(angle) * by);
        double first = Angle(p[1], p[0]), last = Angle(p[^2], p[^1]);
        var (x0, y0) = Pull(p[0], first, Short(tail, spec.Stroke));
        var (x1, y1) = Pull(p[^1], last, Short(head, spec.Stroke));
        StartDash(c, spec);
        c.MoveTo(x0, y0);
        for (int i = 1; i < p.Count - 1; i++) c.LineTo(p[i].X, p[i].Y);
        c.LineTo(x1, y1).Stroke();
        StopDash(c, spec);
        DrawEnd(c, tail, p[0].X, p[0].Y, first, spec.Stroke);
        DrawEnd(c, head, p[^1].X, p[^1].Y, last, spec.Stroke);
    }

    /// <summary>Pinta una forma: el relleno, el rayado y el contorno.</summary>
    /// <param name="path">Escribe el contorno; se llama una vez por cada cosa que se pinta con él.</param>
    private static void Paint(PdfContentStreamBuilder c, OverlaySpec spec, Action path, double w, double h, bool evenOdd = false)
    {
        bool edge = spec.Stroke >= 0.05 || spec.Kind is not (OverlayKind.Rectangle or OverlayKind.Ellipse);
        if (spec.Hatch is not { } hatch)
        {
            StartDash(c, spec);
            path();
            if (spec.Fill is null) c.Stroke(); else if (!edge) c.Fill(); else if (evenOdd) c.FillAndStrokeEvenOdd(); else c.FillAndStroke();
            StopDash(c, spec);
            return;
        }
        if (spec.Fill is not null) { path(); if (evenOdd) c.FillEvenOdd(); else c.Fill(); }
        c.SaveState();
        path();
        (evenOdd ? c.ClipEvenOdd() : c.Clip()).EndPath();
        // Con una forma enorme no salen más de unos cientos de rayas.
        double step = Math.Max(5 + spec.Stroke, (w + h) / 400);
        c.SetLineWidth(Math.Clamp(spec.Stroke * 0.4, 0.3, 1.5));
        if (hatch is Hatching.Rising or Hatching.Crossed) for (double x = -h; x < w; x += step * 1.414) c.MoveTo(x, 0).LineTo(x + h, h);
        if (hatch is Hatching.Falling or Hatching.Crossed) for (double x = 0; x < w + h; x += step * 1.414) c.MoveTo(x, 0).LineTo(x - h, h);
        if (hatch == Hatching.Level) for (double y = step / 2; y < h; y += step) c.MoveTo(0, y).LineTo(w, y);
        if (hatch == Hatching.Upright) for (double x = step / 2; x < w; x += step) c.MoveTo(x, 0).LineTo(x, h);
        c.Stroke();
        c.RestoreState();
        if (!edge) return;
        StartDash(c, spec);
        path();
        c.Stroke();
        StopDash(c, spec);
    }

    // ───────────────────────── Marca numerada ─────────────────────────

    /// <summary>Lo que pide una marca numerada por su texto, en puntos: redonda y, si el texto no cabe, alargada.</summary>
    public (double Width, double Height) NumberSize(OverlaySpec spec)
    {
        double high = spec.Size * 1.9 + spec.Stroke;
        return (Math.Max(high, Width(FontFor(spec), spec.Text, spec.Size) + spec.Size * 0.9 + spec.Stroke), high);
    }

    private void DrawNumber(PdfContentStreamBuilder c, OverlaySpec spec, double w, double h, PdfRgbColor color)
    {
        double inset = spec.Stroke / 2, wide = Math.Max(0.1, w - spec.Stroke), high = Math.Max(0.1, h - spec.Stroke);
        PdfRgbColor ink = color;
        if (spec.Fill is { } fill)
        {
            PdfRgbColor f = Rgb(fill);
            c.SetFillRgb(f.Red, f.Green, f.Blue);
            static double Light(PdfRgbColor of) => 0.299 * of.Red + 0.587 * of.Green + 0.114 * of.Blue;
            // Sobre un fondo de su mismo color, el número no se vería.
            if (Math.Abs(Light(f) - Light(color)) < 0.25) ink = Light(f) > 0.55 ? new PdfRgbColor(0, 0, 0) : new PdfRgbColor(1, 1, 1);
        }
        void Edge()
        {
            if (spec.Symbol == OverlayKind.Rectangle) c.Rectangle(inset, inset, wide, high);
            else c.RoundedRectangle(inset, inset, wide, high, Math.Min(wide, high) / 2 - 0.001);
        }
        if (spec.Fill is not null) { Edge(); c.Fill(); }
        if (spec.Stroke >= 0.05) { Edge(); c.Stroke(); }
        TrueTypeFont font = FontFor(spec);
        // Si se ha estirado la caja, el número crece con ella.
        double size = Math.Min(h / 1.9, (w - spec.Stroke) / Math.Max(0.01, Width(font, spec.Text, 1) + 0.5)), width = Width(font, spec.Text, size);
        c.SetFillRgb(ink.Red, ink.Green, ink.Blue).BeginText().SetFont(font, size).MoveText((w - width) / 2, h / 2 - size * 0.36).ShowUnicodeText(spec.Text).EndText();
    }

    // ───────────────────────── Sello con datos debajo ─────────────────────────

    /// <summary>Lo que va debajo de un sello, comparado con su primera línea.</summary>
    private const double Below = 0.52;

    /// <summary>Lo que pide un sello por su texto, en puntos.</summary>
    public (double Width, double Height) StampSize(OverlaySpec spec)
    {
        TrueTypeFont font = FontFor(spec);
        string[] lines = spec.Text.Split('\n');
        return (Math.Max(70, lines.Select((l, i) => Width(font, l, i == 0 ? 20 : 20 * Below)).Max() + 24 + 2 * Padding), 27.2 * (1 + Below * (lines.Length - 1)));
    }

    private void DrawStamp(PdfContentStreamBuilder c, OverlaySpec spec, double w, double h)
    {
        TrueTypeFont font = FontFor(spec);
        string[] lines = spec.Text.Split('\n');
        double rows = 1 + Below * (lines.Length - 1), one = h / rows, line = Math.Max(1, one * 0.05), padding = one * 0.14;
        c.SetLineWidth(line).RoundedRectangle(line / 2, line / 2, w - line, h - line, Math.Min(w, one) * 0.16).Stroke();
        double size = Math.Min((w - 2 * padding) / lines.Select((l, i) => Math.Max(0.01, Width(font, l, i == 0 ? 1 : Below))).Max(), (h - 2 * padding) / (rows * LineHeight));
        double y = (h + rows * size * LineHeight) / 2;
        for (int i = 0; i < lines.Length; i++)
        {
            double own = i == 0 ? size : size * Below;
            y -= own * LineHeight;
            if (lines[i].Trim().Length > 0) c.BeginText().SetFont(font, own).MoveText((w - Width(font, lines[i], own)) / 2, y + own * (LineHeight - 0.72) / 2).ShowUnicodeText(lines[i]).EndText();
        }
    }

    // ───────────────────────── Imagen con pie ─────────────────────────

    /// <summary>Cuánto crece una imagen a lo alto por lo escrito debajo: cada línea, un 16 %.</summary>
    public static double CaptionGrowth(string text) => text.Length == 0 ? 1 : 1 + 0.16 * text.Split('\n').Length;

    private void DrawCaptioned(PdfContentStreamBuilder c, OverlaySpec spec, PdfImage image, double w, double h)
    {
        double high = h / CaptionGrowth(spec.Text);
        c.DrawImage(image, 0, h - high, w, high);
        string[] lines = spec.Text.Split('\n');
        TrueTypeFont font = FontFor(spec);
        double step = (h - high) / lines.Length, size = Math.Min(step / 1.25, w / Math.Max(0.01, lines.Max(l => Width(font, l, 1))));
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].Length > 0) c.BeginText().SetFont(font, size).MoveText((w - Width(font, lines[i], size)) / 2, h - high - step * (i + 0.5) - size * 0.36).ShowUnicodeText(lines[i]).EndText();
    }

    /// <summary>El trazo, como lo dice la norma para los demás programas.</summary>
    private static PdfDictionary BorderOf(OverlaySpec spec) => spec is { Dash: { } dash, HasDash: true }
        ? Dict(("W", R(spec.Stroke)), ("S", N("D")), ("D", new PdfArray(DashOf(dash, spec.Stroke).Select(v => (PdfObject)R(Math.Max(0.5, v)))))) : Dict(("W", R(spec.Stroke)), ("S", N("S")));

    private static PdfArray EndsOf(OverlaySpec spec) => new([N(EndName(spec.Ends.Tail)), N(EndName(spec.Ends.Head))]);

    /// <summary>Como se llaman en la norma.</summary>
    internal static string EndName(LineEnd end) => end switch { LineEnd.Arrow => "ClosedArrow", LineEnd.Open => "OpenArrow", LineEnd.Dot => "Circle", LineEnd.Bar => "Butt", _ => "None" };

    /// <summary>Una línea de otro programa con sus puntas. Null si lleva una que aquí no se sabe dibujar: así no cambia de aspecto.</summary>
    internal static OverlaySpec? WithEnds(OverlaySpec spec, string start, string end)
    {
        static LineEnd? Known(string name) => name switch { "" or "None" => LineEnd.None, "ClosedArrow" => LineEnd.Arrow, "OpenArrow" => LineEnd.Open, "Circle" => LineEnd.Dot, "Butt" => LineEnd.Bar, _ => null };
        if (Known(start) is not { } tail || Known(end) is not { } head) return null;
        if (spec.Kind != OverlayKind.PolyLine)
        {
            // La flecha que apunta hacia el principio es la misma dibujada al revés.
            if (tail is LineEnd.Arrow or LineEnd.Open && head == LineEnd.None && spec.Strokes is [{ Length: 4 } l]) (tail, head, spec) = (LineEnd.None, tail, spec with { Strokes = [[l[2], l[3], l[0], l[1]]] });
            spec = spec with { Kind = head is LineEnd.Arrow or LineEnd.Open ? OverlayKind.Arrow : OverlayKind.Line };
        }
        return spec with { Tail = tail == LineEnd.None ? null : tail, Head = head == (spec.Kind == OverlayKind.Arrow ? LineEnd.Arrow : LineEnd.None) ? null : head };
    }

    /// <summary>El trazo de otro programa, el que más se le parezca de los de aquí.</summary>
    internal static LineDash DashLike(double[]? lengths, double stroke) =>
        lengths is { Length: >= 4 } ? LineDash.Axis : lengths is { Length: > 0 } d && d[0] <= Math.Max(0.6, stroke * 0.8) ? LineDash.Dots : LineDash.Dashes;
}

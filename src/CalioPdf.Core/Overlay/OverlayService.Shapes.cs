using System.Globalization;
using System.Text;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Fonts;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Overlay;

/// <summary>Formas de varios puntos, nube, llamada, medidas y fichero adjunto. Y las respuestas a un comentario.</summary>
public sealed partial class OverlayService
{
    // ───────────────────────── Medidas ─────────────────────────

    private static CultureInfo Spanish => Culture;

    /// <summary>El centro del rótulo de una medida, en puntos. Vale con la Y hacia arriba o hacia abajo. <paramref name="width"/> y <paramref name="height"/>, lo que ocupa el rótulo.</summary>
    public static (double X, double Y) LabelSpot(OverlaySpec spec, IReadOnlyList<(double X, double Y)> p, IReadOnlyList<IReadOnlyList<(double X, double Y)>>? holes, double width, double height) => spec.Kind switch
    {
        OverlayKind.Distance when p.Count > 1 => ((p[0].X + p[1].X) / 2, (p[0].Y + p[1].Y) / 2),
        OverlayKind.Area => Takeoff.Middle(p, holes, height * 0.6),
        OverlayKind.Circle => p[0],
        OverlayKind.Angle when p.Count >= 3 && AngleLabel(p, width, height) is var (_, x, y) => (x, y),
        // Al lado del último, para no taparlo.
        OverlayKind.Count => (p[^1].X + spec.Size * 0.6 + width / 2, p[^1].Y),
        _ => p[^1]
    };

    /// <summary>El radio del arco de un ángulo y el centro de su rótulo, que va por dentro, en la mitad. Todo en puntos.</summary>
    public static (double Radius, double X, double Y) AngleLabel(IReadOnlyList<(double X, double Y)> p, double width, double height)
    {
        double ax = p[0].X - p[1].X, ay = p[0].Y - p[1].Y, bx = p[2].X - p[1].X, by = p[2].Y - p[1].Y, a = Math.Max(1e-6, Math.Sqrt(ax * ax + ay * ay)), b = Math.Max(1e-6, Math.Sqrt(bx * bx + by * by));
        double radius = Math.Min(20, Math.Min(a, b) * 0.45), x = ax / a + bx / b, y = ay / a + by / b, length = Math.Sqrt(x * x + y * y);
        // Casi llano: no hay mitad, y se pone a un lado.
        (x, y) = length < 1e-3 ? (-ay / a, ax / a) : (x / length, y / length);
        double away = radius + 3 + Math.Abs(x) * width / 2 + Math.Abs(y) * height / 2;
        return (radius, p[1].X + x * away, p[1].Y + y * away);
    }

    /// <summary>El diccionario con la escala, para que Acrobat siga midiendo igual.</summary>
    internal static PdfDictionary MeasureDictionary(MeasureScale scale)
    {
        PdfDictionary Unit(string name, double factor) => Dict(("Type", N("NumberFormat")), ("U", Text(name)), ("C", new PdfReal(factor)), ("D", new PdfInteger((long)Math.Pow(10, scale.Decimals))));
        double perMm = scale.PerPoint * 72 / 25.4;
        return Dict(("Type", N("Measure")), ("Subtype", N("RL")), ("R", Text(string.Create(Spanish, $"1 mm = {perMm:0.####} {scale.Unit}"))),
            ("X", new PdfArray([Unit(scale.Unit, scale.PerPoint)])), ("D", new PdfArray([Unit(scale.Unit, 1)])), ("A", new PdfArray([Unit(scale.Unit + "²", 1)])));
    }

    // ───────────────────────── Ficha ─────────────────────────

    private static PdfDictionary DescribeShape(PdfDictionary d, OverlaySpec spec, PdfArray color, PdfArray? fill, PdfDictionary border, Func<double, double, (double X, double Y)> at)
    {
        double[] Points(double[] s) => [.. Enumerable.Range(0, s.Length / 2).SelectMany(i => { var (x, y) = at(s[2 * i], s[2 * i + 1]); return new[] { x, y }; })];
        double[] points = Points(spec.Strokes?.FirstOrDefault() ?? []);
        PdfDictionary basic = With(d, ("Name", null), ("C", color), ("BS", border));
        PdfDictionary? measure = spec.HasScale ? MeasureDictionary(spec.Scale ?? MeasureScale.Paper) : null;
        switch (spec.Kind)
        {
            case OverlayKind.Distance:
                return With(basic, ("Subtype", N("Line")), ("L", Numbers(points)), ("LE", new PdfArray([N("Butt"), N("Butt")])), ("IT", N("LineDimension")), ("Measure", measure), ("Cap", new PdfBoolean(true)));
            case OverlayKind.PolyLine or OverlayKind.Perimeter:
                return With(basic, ("Subtype", N("PolyLine")), ("Vertices", Numbers(points)), ("LE", spec.HasEnds ? EndsOf(spec) : null), ("IT", spec.IsMeasure ? N("PolyLineDimension") : null), ("Measure", measure));
            // La norma no tiene ángulos: para otros programas es una línea quebrada, con los grados dibujados y en su texto.
            case OverlayKind.Angle: return With(basic, ("Subtype", N("PolyLine")), ("Vertices", Numbers(points)), ("IT", N("PolyLineAngle")));
            // Tampoco tiene círculos medidos: va como un círculo, con lo que mide dibujado y en su texto.
            case OverlayKind.Circle: return With(basic, ("Subtype", N("Circle")), ("IC", fill));
            case OverlayKind.Callout:
                PdfRgbColor c = Rgb(spec.Color);
                double[] f = spec.Frame ?? [0, 0, 1, 1];
                var (x0, y0) = at(f[0], f[3]);
                var (x1, y1) = at(f[2], f[1]);
                double[] rect = NumbersOf(d, "Rect");
                return With(basic, ("Subtype", N("FreeText")), ("IT", N("FreeTextCallout")), ("CL", Numbers(points)), ("LE", N("OpenArrow")), ("C", fill), ("Q", new PdfInteger((int)spec.Align)),
                    ("RD", rect.Length == 4 ? Numbers(Math.Max(0, x0 - rect[0]), Math.Max(0, y0 - rect[1]), Math.Max(0, rect[2] - x1), Math.Max(0, rect[3] - y1)) : null),
                    ("DA", new PdfString(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{c.Red:0.###} {c.Green:0.###} {c.Blue:0.###} rg /Helv {spec.Size:0.##} Tf")), PdfStringForm.Literal)));
            default:
                return With(basic, ("Subtype", N("Polygon")), ("Vertices", Numbers(points)), ("IC", fill), ("Measure", measure),
                    ("IT", spec.Kind == OverlayKind.Cloud ? N("PolygonCloud") : spec.IsMeasure ? N("PolygonDimension") : null),
                    ("BE", spec.Kind == OverlayKind.Cloud ? Dict(("S", N("C")), ("I", new PdfInteger(1))) : null));
        }
    }

    private static double[] NumbersOf(PdfDictionary d, string key) =>
        d.TryGetValue(N(key), out PdfObject? value) && value is PdfArray array ? [.. array.Select(v => v is PdfInteger i ? i.Value : v is PdfReal r ? r.Value : 0)] : [];

    // ───────────────────────── Dibujo ─────────────────────────

    private void DrawShape(PdfContentStreamBuilder c, OverlaySpec spec, double w, double h)
    {
        if (spec.Strokes is not [{ Length: >= 2 } s, ..]) return;
        List<(double X, double Y)> Points(double[] of) => [.. Enumerable.Range(0, of.Length / 2).Select(i => (of[2 * i] * w, h - of[2 * i + 1] * h))];
        List<(double X, double Y)> p = Points(s);
        List<List<(double X, double Y)>> holes = [.. (spec.Kind == OverlayKind.Area ? spec.Holes ?? [] : []).Select(Points)];
        c.SetLineCap(PdfLineCap.Round).SetLineJoin(PdfLineJoin.Round);
        if (spec.Fill is { } fill) { PdfRgbColor f = Rgb(fill); c.SetFillRgb(f.Red, f.Green, f.Blue); }
        void Outline(List<(double X, double Y)> of, bool close)
        {
            c.MoveTo(of[0].X, of[0].Y);
            foreach (var (x, y) in of.Skip(1)) c.LineTo(x, y);
            if (close) c.ClosePath();
        }
        switch (spec.Kind)
        {
            case OverlayKind.Cloud: if (p.Count > 1) Paint(c, spec, () => Cloud(c, p, spec), w, h); break;
            case OverlayKind.PolyLine when p.Count > 1: DrawLine(c, spec, p); break;
            case OverlayKind.Count:
                double wide = spec.Size;
                foreach (var (x, y) in p) DrawMark(c, spec.Symbol ?? OverlayKind.Dot, x - wide / 2, y - wide / 2, wide, wide, spec.Stroke);
                break;
            case OverlayKind.Circle when p.Count > 1:
                double radius = Math.Sqrt(Math.Pow(p[1].X - p[0].X, 2) + Math.Pow(p[1].Y - p[0].Y, 2));
                Paint(c, spec, () => Oval(c, p[0].X, p[0].Y, radius, radius), w, h);
                break;
            case OverlayKind.Polygon or OverlayKind.Area:
                // Con el relleno par, el hueco se ve hueco.
                Paint(c, spec, () => { Outline(p, true); foreach (var hole in holes) Outline(hole, true); }, w, h, holes.Count > 0);
                break;
            default: StartDash(c, spec); Outline(p, false); c.Stroke(); StopDash(c, spec); break;
        }
        if (spec.Kind == OverlayKind.Distance)
        {
            // Los topes de una cota.
            double angle = Math.Atan2(p[1].Y - p[0].Y, p[1].X - p[0].X) + Math.PI / 2, half = Math.Max(3, spec.Stroke * 2.5);
            foreach (var (x, y) in p.Take(2)) c.MoveTo(x - Math.Cos(angle) * half, y - Math.Sin(angle) * half).LineTo(x + Math.Cos(angle) * half, y + Math.Sin(angle) * half).Stroke();
        }
        if (spec.Kind == OverlayKind.Angle && p.Count >= 3)
        {
            double from = Math.Atan2(p[0].Y - p[1].Y, p[0].X - p[1].X), turn = Math.IEEERemainder(Math.Atan2(p[2].Y - p[1].Y, p[2].X - p[1].X) - from, 2 * Math.PI), radius = AngleLabel(p, 0, 0).Radius;
            const int Steps = 24;
            for (int i = 0; i <= Steps; i++)
            {
                double at0 = from + turn * i / Steps, ax = p[1].X + Math.Cos(at0) * radius, ay = p[1].Y + Math.Sin(at0) * radius;
                if (i == 0) c.MoveTo(ax, ay); else c.LineTo(ax, ay);
            }
            c.Stroke();
        }
        if (!spec.IsMeasure || spec.Text.Length == 0) return;
        TrueTypeFont font = FontFor(spec);
        double size = spec.Size, width = Width(font, spec.Text, size) + 4, height = size * LineHeight;
        var at = spec.LabelAt is [var across, var down] ? (X: across * w, Y: h - down * h) : LabelSpot(spec, p, holes, width, height);
        double left = Math.Clamp(at.X - width / 2, 0, Math.Max(0, w - width)), bottom = Math.Clamp(at.Y - height / 2, 0, Math.Max(0, h - height));
        PdfRgbColor ink = Rgb(spec.Color);
        c.SetFillRgb(1, 1, 1).Rectangle(left, bottom, width, height).Fill().SetFillRgb(ink.Red, ink.Green, ink.Blue)
            .BeginText().SetFont(font, size).MoveText(left + 2, bottom + size * 0.32).ShowUnicodeText(spec.Text).EndText();
    }

    /// <summary>Una marca (visto, aspa, punto, cuadro o aro) en su caja.</summary>
    private static void DrawMark(PdfContentStreamBuilder c, OverlayKind kind, double x, double y, double w, double h, double stroke)
    {
        double line = Math.Min(w, h) * 0.14;
        switch (kind)
        {
            case OverlayKind.Check: c.SetLineWidth(line).SetLineCap(PdfLineCap.Round).SetLineJoin(PdfLineJoin.Round).MoveTo(x + w * 0.14, y + h * 0.48).LineTo(x + w * 0.40, y + h * 0.18).LineTo(x + w * 0.86, y + h * 0.84).Stroke(); break;
            case OverlayKind.Cross: c.SetLineWidth(line).SetLineCap(PdfLineCap.Round).MoveTo(x + w * 0.16, y + h * 0.16).LineTo(x + w * 0.84, y + h * 0.84).MoveTo(x + w * 0.16, y + h * 0.84).LineTo(x + w * 0.84, y + h * 0.16).Stroke(); break;
            case OverlayKind.Rectangle: c.SetLineWidth(Math.Max(0.1, stroke)).Rectangle(x + w * 0.1, y + h * 0.1, w * 0.8, h * 0.8).Stroke(); break;
            case OverlayKind.Ellipse: c.SetLineWidth(Math.Max(0.1, stroke)); Oval(c, x + w / 2, y + h / 2, w * 0.4, h * 0.4); c.Stroke(); break;
            default: Oval(c, x + w / 2, y + h / 2, w * 0.36, h * 0.36); c.Fill(); break;
        }
    }

    /// <summary>Arcos hacia fuera a lo largo del contorno, como la nube de revisión de los planos.</summary>
    private static void Cloud(PdfContentStreamBuilder c, List<(double X, double Y)> p, OverlaySpec spec)
    {
        double twice = 0;
        for (int i = 0; i < p.Count; i++) { var (a, b) = (p[i], p[(i + 1) % p.Count]); twice += a.X * b.Y - b.X * a.Y; }
        if (twice > 0) p = [.. Enumerable.Reverse(p)]; // En el sentido de las agujas del reloj, para que el arco salga hacia fuera.
        bool started = false;
        int left = MostWaves;
        for (int i = 0; i < p.Count; i++)
        {
            var (a, b) = (p[i], p[(i + 1) % p.Count]);
            double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 0.5) continue;
            int bumps = Math.Max(1, (int)Math.Min(Math.Min(3000, left), Math.Round(length / CloudStep(spec))));
            left -= bumps;
            for (int k = 0; k < bumps; k++)
            {
                double sx = a.X + dx * k / bumps, sy = a.Y + dy * k / bumps, ex = a.X + dx * (k + 1) / bumps, ey = a.Y + dy * (k + 1) / bumps;
                double nx = -(ey - sy) * 0.62, ny = (ex - sx) * 0.62;
                if (!started) { c.MoveTo(sx, sy); started = true; }
                c.CurveTo(sx + nx, sy + ny, ex + nx, ey + ny, ex, ey);
            }
        }
        // Con todos los puntos en el mismo sitio no hay contorno, y pintar nada no vale.
        if (!started) c.MoveTo(p[0].X, p[0].Y).LineTo(p[0].X, p[0].Y);
        c.ClosePath();
    }

    /// <summary>Las ondas que puede llevar un objeto entre todos sus lados: con miles de lados larguísimos no cabrían en la memoria.</summary>
    private const int MostWaves = 20_000;

    /// <summary>Lo que mide cada onda de la nube.</summary>
    public static double CloudStep(OverlaySpec spec) => 9 + spec.Stroke * 2;

    private void DrawCallout(PdfContentStreamBuilder c, OverlaySpec spec, double w, double h, PdfRgbColor color)
    {
        double[] f = spec.Frame ?? [0, 0, 1, 1];
        double x0 = f[0] * w, x1 = f[2] * w, y0 = h - f[3] * h, y1 = h - f[1] * h;
        if (spec.Strokes is [{ Length: >= 4 } s, ..])
        {
            double tipX = s[0] * w, tipY = h - s[1] * h, fromX = s[^2] * w, fromY = h - s[^1] * h;
            double angle = Math.Atan2(tipY - fromY, tipX - fromX), head = Math.Max(6, spec.Stroke * 4.5);
            c.SetLineCap(PdfLineCap.Round).SetLineJoin(PdfLineJoin.Round).MoveTo(fromX, fromY).LineTo(tipX - Math.Cos(angle) * head * 0.8, tipY - Math.Sin(angle) * head * 0.8).Stroke()
                .MoveTo(tipX, tipY).LineTo(tipX - Math.Cos(angle + 0.42) * head, tipY - Math.Sin(angle + 0.42) * head)
                .LineTo(tipX - Math.Cos(angle - 0.42) * head, tipY - Math.Sin(angle - 0.42) * head).ClosePath().Fill();
        }
        PdfRgbColor paper = Rgb(spec.Fill ?? "#FFFFFF");
        c.SetFillRgb(paper.Red, paper.Green, paper.Blue).Rectangle(x0, y0, x1 - x0, y1 - y0).FillAndStroke();
        PdfRgbColor text = color;
        c.SaveState().Transform(1, 0, 0, 1, x0, y0).SetFillRgb(text.Red, text.Green, text.Blue).SetStrokeRgb(text.Red, text.Green, text.Blue);
        DrawText(c, spec with { Kind = OverlayKind.Text, Fill = null }, x1 - x0, y1 - y0, text);
        c.RestoreState();
    }

    private static void DrawSquiggle(PdfContentStreamBuilder c, double from, double to, double bottom, double height, int most)
    {
        double wave = Math.Max(Math.Max(1.2, height * 0.1), (to - from) / most), y = bottom + height * 0.08;
        c.SetLineWidth(Math.Max(0.5, height * 0.055)).SetLineJoin(PdfLineJoin.Round).MoveTo(from, y);
        // Se cuentan las ondas: sumando, con una coordenada enorme el punto no avanza y no se acabaría.
        for (int i = 1; i <= most && from + i * wave < to; i++) c.LineTo(from + i * wave, i % 2 == 0 ? y : y + wave);
        c.Stroke();
    }

    /// <summary>Un clip, en una caja de 24 × 24 estirada.</summary>
    private static void DrawClip(PdfContentStreamBuilder c, double w, double h)
    {
        double X(double x) => x / 24 * w;
        double Y(double y) => h - y / 24 * h;
        c.SetLineWidth(Math.Min(w, h) * 0.085).SetLineCap(PdfLineCap.Round).SetLineJoin(PdfLineJoin.Round)
            .MoveTo(X(16.5), Y(7)).LineTo(X(16.5), Y(16.5)).CurveTo(X(16.5), Y(23), X(7), Y(23), X(7), Y(16.5)).LineTo(X(7), Y(6))
            .CurveTo(X(7), Y(1.6), X(13.6), Y(1.6), X(13.6), Y(6)).LineTo(X(13.6), Y(15.5)).CurveTo(X(13.6), Y(18.6), X(10), Y(18.6), X(10), Y(15.5)).LineTo(X(10), Y(8)).Stroke();
    }

    // ───────────────────────── Llamada ─────────────────────────

    /// <summary>La caja de una llamada y su ficha: la punta en <paramref name="tip"/> y el texto en <paramref name="frame"/> (en cualquier unidad, con la Y hacia abajo).</summary>
    public static (double Left, double Top, double Right, double Bottom, OverlaySpec Spec) CalloutBox(OverlaySpec spec, (double X, double Y) tip,
        (double Left, double Top, double Right, double Bottom) frame, double pad)
    {
        double left = Math.Min(tip.X, frame.Left) - pad, top = Math.Min(tip.Y, frame.Top) - pad, right = Math.Max(tip.X, frame.Right) + pad, bottom = Math.Max(tip.Y, frame.Bottom) + pad;
        double w = right - left, h = bottom - top, cx = (frame.Left + frame.Right) / 2, cy = (frame.Top + frame.Bottom) / 2;
        // La línea sale del lado del texto que mira a la punta.
        bool aside = tip.X < frame.Left || tip.X > frame.Right;
        double fromX = aside ? tip.X < frame.Left ? frame.Left : frame.Right : cx, fromY = aside ? cy : tip.Y < frame.Top ? frame.Top : frame.Bottom;
        double[] Unit(double x, double y) => [Math.Round((x - left) / w, 5), Math.Round((y - top) / h, 5)];
        return (left, top, right, bottom, spec with { Strokes = [[.. Unit(tip.X, tip.Y), .. Unit(fromX, fromY)]], Frame = [.. Unit(frame.Left, frame.Top), .. Unit(frame.Right, frame.Bottom)] });
    }

    // ───────────────────────── Fichero adjunto ─────────────────────────

    public static byte[] Attach(byte[] source, int pageIndex, PdfContentBounds box, string name, byte[] content, string mime, string? author)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        var update = new PdfIncrementalUpdateBuilder(document);
        var file = new PdfStream(Dict(("Type", N("EmbeddedFile")), ("Subtype", N(mime)), ("Length", new PdfInteger(content.Length)),
            ("Params", Dict(("Size", new PdfInteger(content.Length)), ("ModDate", Date(DateTimeOffset.Now))))), content);
        PdfIndirectReference data = update.AddObject(file);
        PdfIndirectReference about = update.AddObject(Dict(("Type", N("Filespec")), ("F", Text(name)), ("UF", Text(name)), ("EF", Dict(("F", data), ("UF", data)))));
        var clip = new PdfContentStreamBuilder().SaveState().SetStrokeRgb(0.1, 0.3, 0.6);
        DrawClip(clip, box.Width, box.Height);
        clip.RestoreState();
        PageNode page = Pages(document)[pageIndex];
        PdfDictionary note = Dict(("Type", N("Annot")), ("Subtype", N("FileAttachment")), ("Rect", Numbers(box.Left, box.Bottom, box.Right, box.Top)), ("FS", about), ("Name", N("Paperclip")),
            ("Contents", Text(name)), ("C", Numbers(0.1, 0.3, 0.6)), ("F", new PdfInteger(4)), ("P", page.Reference), ("M", Date(DateTimeOffset.Now)));
        if (author is not null) note = With(note, ("T", Text(author)));
        PdfArray annots = Get(document, page.Dictionary, "Annots") as PdfArray ?? new PdfArray([]);
        update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Annots", new PdfArray(annots.Append(update.AddObject(note))))));
        return update.Build();
    }

    /// <summary>El fichero de una anotación de fichero adjunto.</summary>
    public static (string Name, byte[] Content)? AttachedFile(PdfDocument document, OverlayItem item)
    {
        if (Resolve(document, document.Resolve(item.ObjectNumber)) is not PdfDictionary note || Get(document, note, "FS") is not PdfDictionary about) return null;
        string name = ReadText(Get(document, about, "UF")) ?? ReadText(Get(document, about, "F")) ?? "adjunto";
        if (Get(document, about, "EF") is not PdfDictionary files || (Get(document, files, "UF") ?? Get(document, files, "F")) is not PdfStream stream) return null;
        return (Path.GetFileName(name.Replace('\\', '/')), KillerPdf.Engine.Filters.PdfStreamDecoder.Decode(stream));
    }

    // ───────────────────────── Respuestas ─────────────────────────

    private static ILookup<int, CommentReply> Replies(PdfDocument document, PdfArray annots)
    {
        var found = new List<(int Parent, CommentReply Reply)>();
        var parents = new Dictionary<int, int>();
        foreach (PdfIndirectReference reference in annots.OfType<PdfIndirectReference>())
        {
            if (Resolve(document, reference) is not PdfDictionary a || !a.TryGetValue(N("IRT"), out PdfObject? to) || to is not PdfIndirectReference parent) continue;
            parents[reference.ObjectNumber] = parent.ObjectNumber;
            if ((Get(document, a, "RT") as PdfName)?.ValueAsLatin1() == "Group") continue;
            string? state = ReadText(Get(document, a, "State"));
            ReviewState? review = state is null || ReadText(Get(document, a, "StateModel")) == "Marked" ? null : Enum.TryParse(state, out ReviewState known) ? known : ReviewState.None;
            if (state is not null && review is null) continue;
            found.Add((parent.ObjectNumber, new CommentReply(ReadText(Get(document, a, "T")) ?? "", ReadText(Get(document, a, "Contents")) ?? "", ReadDate(ReadText(Get(document, a, "M"))), review)));
        }
        // Una respuesta a otra respuesta cuelga del mismo comentario.
        int Root(int number) { for (int i = 0; i < 50 && parents.TryGetValue(number, out int up); i++) number = up; return number; }
        return found.ToLookup(f => Root(f.Parent), f => f.Reply);
    }

    /// <summary>Contesta a un comentario o le cambia el estado, como en Acrobat: con otra anotación, oculta, que apunta a la primera.</summary>
    public static byte[] Reply(byte[] source, OverlayItem item, string text, string? author, ReviewState? state = null)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        item = Here(document, item);
        PageNode page = Pages(document)[item.PageIndex];
        PdfContentBounds b = item.Bounds;
        var update = new PdfIncrementalUpdateBuilder(document);
        PdfDictionary reply = Dict(("Type", N("Annot")), ("Subtype", N("Text")), ("Rect", Numbers(b.Left, b.Bottom, b.Right, b.Top)), ("Contents", Text(text)), ("IRT", new PdfIndirectReference(item.ObjectNumber, 0)),
            ("RT", N("R")), ("F", new PdfInteger(2 | 4 | 8 | 16)), ("P", page.Reference), ("M", Date(DateTimeOffset.Now)), ("CreationDate", Date(DateTimeOffset.Now)), ("NM", Text(Guid.NewGuid().ToString())));
        if (author is not null) reply = With(reply, ("T", Text(author)));
        if (state is { } set) reply = With(reply, ("State", Text(set.ToString())), ("StateModel", Text("Review")));
        PdfArray annots = (PdfArray)Get(document, page.Dictionary, "Annots")!;
        update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Annots", new PdfArray(annots.Append(update.AddObject(reply))))));
        return update.Build();
    }

    /// <summary>Al rehacer un comentario (otro color, otro texto) cambia su número: sus respuestas tienen que apuntar al nuevo.</summary>
    private static void PointRepliesTo(PdfDocument document, PdfIncrementalUpdateBuilder update, List<PdfObject> annots, int old, PdfIndirectReference now)
    {
        foreach (PdfIndirectReference r in annots.OfType<PdfIndirectReference>())
            if (Resolve(document, r) is PdfDictionary a && a.TryGetValue(N("IRT"), out PdfObject? to) && to is PdfIndirectReference parent && parent.ObjectNumber == old)
                update.ReplaceObject(r.ObjectNumber, With(a, ("IRT", now)));
    }

    private static PdfString Date(DateTimeOffset when) => new(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
        $"D:{when:yyyyMMddHHmmss}{(when.Offset < TimeSpan.Zero ? '-' : '+')}{Math.Abs(when.Offset.Hours):00}'{Math.Abs(when.Offset.Minutes):00}'")), PdfStringForm.Literal);
}

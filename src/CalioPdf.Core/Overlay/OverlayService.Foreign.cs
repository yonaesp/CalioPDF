using System.Globalization;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Overlay;

/// <summary>Los comentarios hechos con otro programa: se saca su ficha de la propia anotación, y así se editan como los nuestros.</summary>
public sealed partial class OverlayService
{
    /// <summary>Null si no se puede rehacer sin que cambie de aspecto (un sello con dibujo, una marca inclinada, una cota de Acrobat).</summary>
    private static OverlaySpec? Understand(PdfDocument document, PdfDictionary a, string subtype, PdfContentBounds box, string contents)
    {
        if (box.Width < 0.01 || box.Height < 0.01 || a.ContainsKey(N("Measure"))) return null;
        string intent = (Get(document, a, "IT") as PdfName)?.ValueAsLatin1() ?? "";
        PdfDictionary? border = Get(document, a, "BS") as PdfDictionary;
        double stroke = border is not null ? Number(Get(document, border, "W"), 1) : Get(document, a, "Border") is PdfArray { Count: >= 3 } old ? Number(Resolve(document, old[2]), 1) : 1;
        var spec = new OverlaySpec
        {
            // Sus puntos van sobre el papel, sin girar.
            Turn = 0, Text = contents, Color = Hex(document, a, "C") ?? "#000000", Fill = Hex(document, a, "IC"), Stroke = stroke, Opacity = Math.Clamp(Number(Get(document, a, "CA"), 1), 0.05, 1)
        };
        if (border is not null && (Get(document, border, "S") as PdfName)?.ValueAsLatin1() == "D") spec = spec with { Dash = DashLike(NumberArray(document, Get(document, border, "D")), stroke) };
        double[] Unit(double[] p) => [.. Enumerable.Range(0, p.Length / 2).SelectMany(i => new[] { (p[2 * i] - box.Left) / box.Width, (box.Top - p[2 * i + 1]) / box.Height })];
        double[]? Points(string key) => NumberArray(document, Get(document, a, key));
        bool cloudy = Get(document, a, "BE") is PdfDictionary effect && (Get(document, effect, "S") as PdfName)?.ValueAsLatin1() == "C";
        switch (subtype)
        {
            case "Text": return spec with { Kind = OverlayKind.Note, Color = Hex(document, a, "C") ?? "#FFD54A" };
            case "Highlight" or "Underline" or "StrikeOut" or "Squiggly":
                if (Points("QuadPoints") is not { Length: >= 8 } q) return null;
                var quads = new List<double[]>();
                for (int i = 0; i + 7 < q.Length; i += 8)
                {
                    double[] x = [q[i], q[i + 2], q[i + 4], q[i + 6]], y = [q[i + 1], q[i + 3], q[i + 5], q[i + 7]];
                    double left = x.Min(), right = x.Max(), bottom = y.Min(), top = y.Max();
                    // Inclinada: sus esquinas no caen en las de su caja.
                    if (Enumerable.Range(0, 4).Any(k => Math.Min(x[k] - left, right - x[k]) > 1 || Math.Min(y[k] - bottom, top - y[k]) > 1)) return null;
                    quads.Add([left, bottom, right, top]);
                }
                return spec with { Kind = Enum.Parse<OverlayKind>(subtype), Quads = [.. quads] };
            case "Square" or "Circle" when !cloudy: return spec with { Kind = subtype == "Square" ? OverlayKind.Rectangle : OverlayKind.Ellipse };
            case "Line" when Points("L") is { Length: 4 } l:
                string[] ends = Get(document, a, "LE") is PdfArray { Count: 2 } le ? [.. le.Select(e => (Resolve(document, e) as PdfName)?.ValueAsLatin1() ?? "None")] : ["None", "None"];
                return WithEnds(spec with { Kind = OverlayKind.Line, Strokes = [Unit(l)] }, ends[0], ends[1]);
            case "PolyLine" when Points("Vertices") is { Length: >= 4 } p && Get(document, a, "LE") is PdfArray { Count: 2 } tips:
                string Tip(int i) => (Resolve(document, tips[i]) as PdfName)?.ValueAsLatin1() ?? "None";
                return WithEnds(spec with { Kind = OverlayKind.PolyLine, Strokes = [Unit(p)] }, Tip(0), Tip(1));
            case "Polygon" or "PolyLine" when Points("Vertices") is { Length: >= 4 } v:
                return spec with { Kind = subtype == "PolyLine" ? OverlayKind.PolyLine : cloudy ? OverlayKind.Cloud : OverlayKind.Polygon, Strokes = [Unit(v)] };
            case "Ink" when Get(document, a, "InkList") is PdfArray { Count: > 0 } ink:
                return spec with { Kind = OverlayKind.Ink, Strokes = [.. ink.Select(s => Unit(NumberArray(document, Resolve(document, s)) ?? []))] };
            case "FreeText" when intent != "FreeTextCallout" && !a.ContainsKey(N("Rotate")) && ReadText(Get(document, a, "DA")) is { } look:
                string[] t = look.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                double Value(int at) => at >= 0 && at < t.Length && double.TryParse(t[at], NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : 0;
                int tf = Array.LastIndexOf(t, "Tf"), rg = Array.LastIndexOf(t, "rg"), g = Array.LastIndexOf(t, "g");
                double size = Value(tf - 1);
                string font = tf >= 2 ? t[tf - 2] : "";
                return spec with
                {
                    Kind = OverlayKind.Text, Size = size > 0 ? size : 12, Fill = Hex(document, a, "C"), Stroke = 1.5, Align = (TextAlign)Math.Clamp((int)Number(Get(document, a, "Q")), 0, 2),
                    Family = font.Contains("Tim") || font.Contains("Times") ? "Times New Roman" : font.Contains("Cour") ? "Courier New" : "Arial", Bold = font.Contains("Bold"),
                    Color = rg >= 3 ? Hex(Value(rg - 3), Value(rg - 2), Value(rg - 1)) : g >= 1 ? Hex(Value(g - 1), Value(g - 1), Value(g - 1)) : "#000000"
                };
            default: return null;
        }
    }

    private static string Hex(double r, double g, double b)
    {
        static int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return $"#{Byte(r):X2}{Byte(g):X2}{Byte(b):X2}";
    }

    private static string? Hex(PdfDocument document, PdfDictionary a, string key) => NumberArray(document, Get(document, a, key)) switch
    {
        { Length: 1 } g => Hex(g[0], g[0], g[0]),
        { Length: 3 } c => Hex(c[0], c[1], c[2]),
        { Length: 4 } k => Hex((1 - k[0]) * (1 - k[3]), (1 - k[1]) * (1 - k[3]), (1 - k[2]) * (1 - k[3])),
        _ => null
    };
}

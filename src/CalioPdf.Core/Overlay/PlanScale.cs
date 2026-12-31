using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Overlay;

/// <summary>Una escala que trae el documento: la de una zona de la página o, si no es una zona, la de una medida ya hecha en ella.</summary>
public sealed record PlanArea(int Page, PdfContentBounds Box, MeasureScale Scale, bool Zone);

/// <summary>Las escalas que trae el propio plano, cada una con su sitio: una lámina puede llevar la planta a 1:100 y un detalle a 1:20.
/// Las deja el programa de dibujo en la página; si no, se sacan de las medidas ya hechas.</summary>
public sealed class PlanScale
{
    private const int MostPerPage = 500, Most = 20_000;
    private readonly ILookup<int, PlanArea> _pages;

    public static readonly PlanScale Nothing = new([]);

    public IReadOnlyList<PlanArea> Areas { get; }
    /// <summary>Las que hay, sin repetir.</summary>
    public IReadOnlyList<MeasureScale> Different { get; }

    private PlanScale(IReadOnlyList<PlanArea> areas)
    {
        Areas = areas;
        _pages = areas.ToLookup(a => a.Page);
        var different = new List<MeasureScale>();
        foreach (PlanArea area in areas) if (different.Count < 100 && !different.Any(area.Scale.Same)) different.Add(area.Scale);
        Different = different;
    }

    public static PlanScale Read(PdfDocument document)
    {
        var areas = new List<PlanArea>();
        int index = -1;
        foreach (PageNode page in PdfAccess.Pages(document))
        {
            index++;
            if (areas.Count >= Most) break;
            foreach (string where in new[] { "VP", "Annots" })
                if (PdfAccess.Get(document, page.Dictionary, where) is PdfArray several)
                    foreach (PdfObject one in several.Take(MostPerPage))
                        if (PdfAccess.Resolve(document, one) is PdfDictionary d && PdfAccess.Get(document, d, "Measure") is PdfDictionary measure && Of(document, measure) is { } scale
                            && Box(document, d, where == "VP" ? "BBox" : "Rect") is { } box) areas.Add(new PlanArea(index, box, scale, where == "VP"));
        }
        return areas.Count == 0 ? Nothing : new PlanScale(areas);
    }

    /// <summary>La escala de un punto de la página, en el espacio de usuario del PDF; null si el plano no la dice ahí.</summary>
    public MeasureScale? At(int page, double x, double y)
    {
        List<PlanArea> here = [.. _pages[page]];
        // Si dos zonas se pisan manda la última, como dice la norma: el detalle va después de la planta que tiene debajo.
        if (here.LastOrDefault(a => a.Zone && x >= a.Box.Left && x <= a.Box.Right && y >= a.Box.Bottom && y <= a.Box.Top) is { } zone) return zone.Scale;
        if (here.Any(a => a.Zone)) return null;
        // Sin zonas, la de la medida más cercana.
        return here.MinBy(a => Away(a.Box, x, y))?.Scale;
    }

    public bool HasZones(int page) => _pages[page].Any(a => a.Zone);

    private static double Away(PdfContentBounds box, double x, double y)
    {
        double dx = Math.Max(0, Math.Max(box.Left - x, x - box.Right)), dy = Math.Max(0, Math.Max(box.Bottom - y, y - box.Top));
        return dx * dx + dy * dy;
    }

    private static PdfContentBounds? Box(PdfDocument document, PdfDictionary d, string key)
    {
        if (PdfAccess.Get(document, d, key) is not PdfArray { Count: 4 } four) return null;
        double[] n = [.. four.Select(v => PdfAccess.Number(PdfAccess.Resolve(document, v), double.NaN))];
        return n.All(double.IsFinite) ? new PdfContentBounds(Math.Min(n[0], n[2]), Math.Min(n[1], n[3]), Math.Max(n[0], n[2]), Math.Max(n[1], n[3])) : null;
    }

    private static MeasureScale? Of(PdfDocument document, PdfDictionary measure)
    {
        // Las de un mapa (GEO) van con coordenadas de la Tierra: no son una escala.
        if (PdfAccess.Get(document, measure, "Subtype") is PdfName kind && kind.ToString() is { } name && !name.Contains("RL", StringComparison.Ordinal)) return null;
        PdfDictionary? First(string key) => PdfAccess.Get(document, measure, key) is PdfArray { Count: > 0 } list && PdfAccess.Resolve(document, list[0]) is PdfDictionary format ? format : null;
        if (First("X") is not { } x) return null;
        // Por punto, en la unidad de X; las distancias pueden ir en otra, con su propio factor.
        double perPoint = PdfAccess.Number(PdfAccess.Get(document, x, "C"), 1);
        PdfDictionary shown = First("D") is { } d ? d : x;
        if (!ReferenceEquals(shown, x)) perPoint *= PdfAccess.Number(PdfAccess.Get(document, shown, "C"), 1);
        string? unit = PdfAccess.ReadText(PdfAccess.Get(document, shown, "U"))?.Trim().ToLowerInvariant() switch
        {
            "mm" => "mm", "cm" => "cm", "m" or "metros" or "meters" or "metres" => "m", "km" => "km", "in" or "\"" or "inch" or "inches" => "in", "ft" or "'" or "feet" => "ft", _ => null
        };
        if (unit is null || !double.IsFinite(perPoint) || perPoint is <= 1e-9 or > 1e9) return null;
        double parts = PdfAccess.Number(PdfAccess.Get(document, shown, "D"), 100);
        return new MeasureScale(perPoint, unit, Math.Clamp((int)Math.Round(Math.Log10(Math.Max(1, parts))), 0, 4));
    }
}

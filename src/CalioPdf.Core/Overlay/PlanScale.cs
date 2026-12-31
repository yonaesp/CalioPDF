using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Overlay;

/// <summary>La escala que trae el propio plano: la que deja el programa de dibujo en la página, o la de una medida que ya haya hecha con otro editor.</summary>
public static class PlanScale
{
    public static MeasureScale? Read(PdfDocument document)
    {
        foreach (PageNode page in PdfAccess.Pages(document).Take(60))
        {
            foreach (string where in new[] { "VP", "Annots" })
                if (PdfAccess.Get(document, page.Dictionary, where) is PdfArray several)
                    foreach (PdfObject one in several.Take(500))
                        if (PdfAccess.Resolve(document, one) is PdfDictionary d && PdfAccess.Get(document, d, "Measure") is PdfDictionary measure && Of(document, measure) is { } scale) return scale;
        }
        return null;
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

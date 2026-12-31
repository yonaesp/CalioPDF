using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Documents;

/// <summary>Datos de una página para enseñárselos al usuario.</summary>
public static class PageInfo
{
    private static readonly (string Name, double Width, double Height)[] Papers =
    [
        ("A0", 841, 1189), ("A1", 594, 841), ("A2", 420, 594), ("A3", 297, 420), ("A4", 210, 297), ("A5", 148, 210), ("A6", 105, 148),
        (T("Carta"), 215.9, 279.4), (T("Legal"), 215.9, 355.6)
    ];

    /// <summary>«21,0 × 29,7 cm · A4 vertical», a partir del tamaño en puntos tal como se ve.</summary>
    public static string Size(double width, double height)
    {
        double w = width / 72 * 25.4, h = height / 72 * 25.4;
        double small = Math.Min(w, h), large = Math.Max(w, h);
        string text = $"{w / 10:0.0} × {h / 10:0.0} cm";
        string side = Math.Abs(w - h) < 1 ? "" : w > h ? T("horizontal") : T("vertical");
        string? paper = Papers.Where(p => Math.Abs(p.Width - small) < 2.5 && Math.Abs(p.Height - large) < 2.5).Select(p => p.Name).FirstOrDefault();
        return string.Join(" · ", new[] { text, string.Join(" ", new[] { paper, side }.Where(t => !string.IsNullOrEmpty(t))) }.Where(t => t.Length > 0));
    }

    /// <summary>Las fuentes que la página puede usar y si van dentro del PDF.</summary>
    public static IReadOnlyList<(string Name, bool Embedded)> Fonts(PdfDocument document, int pageIndex)
    {
        var found = new SortedDictionary<string, bool>(StringComparer.CurrentCultureIgnoreCase);
        if (Get(document, Pages(document)[pageIndex].Resources, "Font") is not PdfDictionary fonts) return [];
        foreach (var pair in fonts)
        {
            if (Resolve(document, pair.Value) is not PdfDictionary font) continue;
            PdfDictionary described = Get(document, font, "DescendantFonts") is PdfArray { Count: > 0 } many && Resolve(document, many[0]) is PdfDictionary child ? child : font;
            bool drawn = Get(document, font, "Subtype") is PdfName type && type.Equals(N("Type3"));
            string name = drawn ? T("Dibujada en el propio PDF") : Get(document, font, "BaseFont") is PdfName own ? FontNames.Parse(own.ValueAsLatin1()).WithoutSubset : T("Sin nombre");
            bool embedded = drawn || Get(document, described, "FontDescriptor") is PdfDictionary d && new[] { "FontFile", "FontFile2", "FontFile3" }.Any(k => d.ContainsKey(N(k)));
            found[name] = embedded || found.GetValueOrDefault(name);
        }
        return [.. found.Select(f => (f.Key, f.Value))];
    }
}

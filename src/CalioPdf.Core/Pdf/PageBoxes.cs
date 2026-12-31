using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Core.Pdf;

/// <summary>Lo que mide cada página, con las reglas de PDFium: el recorte, sin salirse del papel, y heredado si la página no lo trae.</summary>
public static class PageBoxes
{
    public static IReadOnlyList<PageGeometry?> Read(PdfDocument document) => [.. PdfAccess.Pages(document).Select(p => One(document, p))];

    private static PageGeometry? One(PdfDocument document, PageNode page)
    {
        if (Box("MediaBox") is not { } paper) return null;
        var (l, b, r, t) = paper;
        if (Box("CropBox") is { } cut) (l, b, r, t) = (Math.Max(l, cut.L), Math.Max(b, cut.B), Math.Min(r, cut.R), Math.Min(t, cut.T));
        if (!(r - l is > 0 and < 200_000 && t - b is > 0 and < 200_000 && Math.Abs(l) < 1e7 && Math.Abs(b) < 1e7)) return null;
        int turn = PdfAccess.Inherited(document, page.Dictionary, "Rotate") is { } rotate && PdfAccess.NumberArray(document, new PdfArray([rotate])) is [var angle] ? (int)angle / 90 % 4 : 0;
        return new PageGeometry(l, b, r, t, turn < 0 ? turn + 4 : turn);

        (double L, double B, double R, double T)? Box(string name) => PdfAccess.NumberArray(document, PdfAccess.Inherited(document, page.Dictionary, name)) is { Length: 4 } v
            ? ((float)Math.Min(v[0], v[2]), (float)Math.Min(v[1], v[3]), (float)Math.Max(v[0], v[2]), (float)Math.Max(v[1], v[3])) : null;
    }
}

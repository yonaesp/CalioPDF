using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Overlay;

/// <summary>Girar, voltear y recortar una imagen o una firma añadidas: se cambia cómo se coloca su dibujo, no el dibujo.</summary>
public sealed partial class OverlayService
{
    public static byte[] Turn(byte[] source, OverlayItem item, ImageTurn how, PdfContentBounds page) =>
        Redraw(source, item, (box, matrix, now) => (box, matrix.Then(PageSurgeon.TurnOnly(how)), PageSurgeon.TurnBox(now, how, page).Box));

    public static byte[] Crop(byte[] source, OverlayItem item, PdfContentBounds keep) => Redraw(source, item, (box, matrix, b) =>
    {
        var part = new PdfContentBounds(Math.Max(b.Left, keep.Left), Math.Max(b.Bottom, keep.Bottom), Math.Min(b.Right, keep.Right), Math.Min(b.Top, keep.Top));
        if (part.Width < 3 || part.Height < 3) throw new NotSupportedException(T("la zona marcada no cae sobre la imagen."));
        // De la página al dibujo, para saber qué trozo suyo se queda.
        Affine back = matrix.Then(Affine.Fit(Around(matrix, box), b)).Inverse();
        return (Around(back, part), matrix, part);
    });

    /// <summary>Pone lo elegido por delante, o por detrás, de todo lo demás que se ha añadido a su página; con <paramref name="beside"/>, solo de eso.</summary>
    public static byte[] Reorder(byte[] source, IReadOnlyList<OverlayItem> items, bool front, OverlayItem? beside = null)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        var update = new PdfIncrementalUpdateBuilder(document);
        foreach (var group in items.Select(i => Here(document, i)).GroupBy(i => i.PageIndex))
        {
            PageNode page = Pages(document)[group.Key];
            if (Get(document, page.Dictionary, "Annots") is not PdfArray annots) continue;
            var chosen = group.Select(i => i.ObjectNumber).ToHashSet();
            var moved = annots.Where(a => a is PdfIndirectReference r && chosen.Contains(r.ObjectNumber)).ToList();
            var rest = annots.Except(moved).ToList();
            if (beside is not null)
            {
                int mark = Here(document, beside).ObjectNumber, at = rest.FindIndex(a => a is PdfIndirectReference r && r.ObjectNumber == mark);
                if (at < 0) continue;
                rest.InsertRange(front ? at + 1 : at, moved);
                update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Annots", new PdfArray(rest))));
                continue;
            }
            update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Annots", new PdfArray(front ? [.. rest, .. moved] : [.. moved, .. rest]))));
        }
        return update.Build();
    }

    private static PdfContentBounds Around(Affine m, PdfContentBounds b)
    {
        (double X, double Y)[] c = [m.Map(b.Left, b.Bottom), m.Map(b.Right, b.Bottom), m.Map(b.Left, b.Top), m.Map(b.Right, b.Top)];
        return new(c.Min(p => p.X), c.Min(p => p.Y), c.Max(p => p.X), c.Max(p => p.Y));
    }

    private static byte[] Redraw(byte[] source, OverlayItem item, Func<PdfContentBounds, Affine, PdfContentBounds, (PdfContentBounds Box, Affine Matrix, PdfContentBounds To)> change)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        item = Here(document, item);
        var annotation = (PdfDictionary)Resolve(document, document.Resolve(item.ObjectNumber));
        if (Get(document, annotation, "AP") is not PdfDictionary ap || Get(document, ap, "N") is not PdfStream form)
            throw new NotSupportedException(T("este objeto no trae su dibujo."));
        double[] b = NumberArray(document, Get(document, form.Dictionary, "BBox")) is { Length: 4 } box ? box : [0, 0, item.Bounds.Width, item.Bounds.Height];
        double[] m = NumberArray(document, Get(document, form.Dictionary, "Matrix")) is { Length: 6 } own ? own : [1, 0, 0, 1, 0, 0];
        // Dónde está ahora, y no cuando se eligió: dos giros seguidos se encadenan.
        PdfContentBounds now = NumberArray(document, Get(document, annotation, "Rect")) is { Length: 4 } r ? new(Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Max(r[0], r[2]), Math.Max(r[1], r[3])) : item.Bounds;
        var (part, matrix, to) = change(new(Math.Min(b[0], b[2]), Math.Min(b[1], b[3]), Math.Max(b[0], b[2]), Math.Max(b[1], b[3])), new Affine(m[0], m[1], m[2], m[3], m[4], m[5]), now);
        var update = new PdfIncrementalUpdateBuilder(document);
        // Un dibujo nuevo: el de antes puede ser también el de una copia de este objeto.
        PdfIndirectReference drawn = update.AddObject(new PdfStream(With(form.Dictionary, ("BBox", Numbers(part.Left, part.Bottom, part.Right, part.Top)),
            ("Matrix", Numbers(matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F))), form.EncodedData.Span));
        return update.ReplaceObject(item.ObjectNumber, With(annotation, ("AP", With(ap, ("N", drawn))), ("Rect", Numbers(to.Left, to.Bottom, to.Right, to.Top)))).Build();
    }
}

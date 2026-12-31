using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Pdf;

/// <summary>Cómo se gira o se voltea una imagen, tal como se ve en el PDF sin girar la página.</summary>
public enum ImageTurn { Left, Right, Across, Down }

/// <summary>Girar, voltear y recortar una imagen de la página, sin tocar sus píxeles.</summary>
public static partial class PageSurgeon
{
    /// <summary>El giro alrededor del centro de <paramref name="box"/>, y dónde queda la caja, metida en la página si cabe.</summary>
    public static (Affine Move, PdfContentBounds Box) TurnBox(PdfContentBounds box, ImageTurn how, PdfContentBounds page)
    {
        double cx = (box.Left + box.Right) / 2, cy = (box.Bottom + box.Top) / 2;
        bool quarter = how is ImageTurn.Left or ImageTurn.Right;
        double w = quarter ? box.Height : box.Width, h = quarter ? box.Width : box.Height;
        double left = Math.Max(page.Left, Math.Min(cx - w / 2, page.Right - w)), bottom = Math.Max(page.Bottom, Math.Min(cy - h / 2, page.Top - h));
        return (Affine.Translate(-cx, -cy).Then(TurnOnly(how)).Then(Affine.Translate(left + w / 2, bottom + h / 2)), new(left, bottom, left + w, bottom + h));
    }

    internal static Affine TurnOnly(ImageTurn how) => how switch
    {
        ImageTurn.Left => new(0, 1, -1, 0, 0, 0), ImageTurn.Right => new(0, -1, 1, 0, 0, 0),
        ImageTurn.Across => new(-1, 0, 0, 1, 0, 0), _ => new(1, 0, 0, -1, 0, 0)
    };

    public static byte[] Turn(byte[] source, PageObject image, ImageTurn how, double pageWidth, double pageHeight)
    {
        var (move, box) = TurnBox(image.Bounds, how, new(0, 0, pageWidth, pageHeight));
        return Rewrite(source, image.PageIndex, image.Bounds, box, image, delete: false, turn: move);
    }

    /// <summary>Deja a la vista solo <paramref name="keep"/>. La imagen sigue entera en el fichero, como en cualquier editor: para quitar un
    /// dato está «Tachar datos».</summary>
    public static byte[] Crop(byte[] source, PageObject image, PdfContentBounds keep)
    {
        PdfContentBounds b = image.Bounds;
        var part = new PdfContentBounds(Math.Max(b.Left, keep.Left), Math.Max(b.Bottom, keep.Bottom), Math.Min(b.Right, keep.Right), Math.Min(b.Top, keep.Top));
        if (part.Width < 3 || part.Height < 3) throw new NotSupportedException(T("la zona marcada no cae sobre la imagen."));
        return Rewrite(source, image.PageIndex, b, b, image, delete: false, keep: part);
    }
}

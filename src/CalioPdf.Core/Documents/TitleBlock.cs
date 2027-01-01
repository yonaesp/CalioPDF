using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Documents;

/// <summary>Una zona medida en puntos desde la esquina de abajo a la derecha de la hoja como se ve. En un juego de planos se mezclan tamaños y hojas giradas, y el cajetín va
/// siempre en esa esquina y mide lo mismo.</summary>
public readonly record struct TitleZone(double Right, double Bottom, double Width, double Height)
{
    /// <param name="area">En el espacio de la página, como lo que se marca con el ratón.</param>
    public static TitleZone Of(PageGeometry page, PdfContentBounds area)
    {
        var (x0, y0) = page.ToDevice(area.Left, area.Bottom, 1);
        var (x1, y1) = page.ToDevice(area.Right, area.Top, 1);
        var (w, h) = page.Displayed;
        return new(w - Math.Max(x0, x1), h - Math.Max(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0));
    }

    /// <summary>La misma zona en otra hoja, recortada a lo que cabe: de 0 a 1 desde arriba a la izquierda. Null si cae fuera.</summary>
    public (double Left, double Top, double Right, double Bottom)? Part(PageGeometry page)
    {
        var (w, h) = page.Displayed;
        double left = Math.Max(0, w - Right - Width), top = Math.Max(0, h - Bottom - Height), right = Math.Min(w, w - Right), bottom = Math.Min(h, h - Bottom);
        return w <= 0 || h <= 0 || right - left < 1 || bottom - top < 1 ? null : (left / w, top / h, right / w, bottom / h);
    }

    /// <summary>La misma zona en el espacio de otra hoja. Null si cae fuera.</summary>
    public PdfContentBounds? On(PageGeometry page)
    {
        if (Part(page) is not { } p) return null;
        var (w, h) = page.Displayed;
        var (x0, y0) = page.ToUser(p.Left * w, p.Top * h, 1);
        var (x1, y1) = page.ToUser(p.Right * w, p.Bottom * h, 1);
        return new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
    }

    /// <summary>Lo escrito en esa zona de la hoja, en una línea. En blanco si no hay texto: nunca se inventa.</summary>
    public string Read(PdfiumDocument render, int page) => On(render.GetGeometry(page)) is { } area ? PageLabels.Clean(render.GetText(page).Copy(area)) : "";
}

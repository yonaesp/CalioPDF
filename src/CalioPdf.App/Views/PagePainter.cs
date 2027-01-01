using Avalonia;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Rendering;

namespace CalioPdf.App.Views;

/// <summary>Pinta lo que le falta a una página. Hasta cierto tamaño, entera. Un plano muy ampliado no cabe en la memoria: se pinta entero más pequeño,
/// para que nunca haya un hueco al moverse, y encima, a su medida exacta, el trozo que se está viendo.</summary>
internal static class PagePainter
{
    /// <summary>Hasta aquí, la página se pinta entera: son 48 MB.</summary>
    private const double WholePixels = 12e6;
    /// <summary>Lo más que ocupa el trozo, con lo de alrededor.</summary>
    private const double PartPixels = 18e6;

    /// <param name="seen">Lo que se ve de la página, en sus DIP. Se pregunta en el momento de pintar, porque se puede estar moviendo.</param>
    /// <param name="wanted">Falso, si el documento ya no es ese.</param>
    /// <returns>Falso, si ha cambiado algo mientras se pintaba y hay que repetir.</returns>
    public static async Task<bool> PaintAsync(PageView page, DocumentSession session, double density, Func<Rect> seen, Func<bool> wanted)
    {
        int version = session.Version, look = session.Look, turn = page.Turn;
        bool Same() => version == session.Version && look == session.Look && turn == page.Turn;
        double scale = page.Scale * density; // píxeles por punto: Scale ya son DIP por punto
        (double w, double h) = page.Geometry.Displayed;
        double small = Math.Min(scale, Math.Sqrt(WholePixels / Math.Max(1, w * h)));
        bool parted = small < scale;
        // Con la página ya a la vista, primero el trozo: es lo que se está mirando.
        if (parted && page.Bitmap is not null && !await PartAsync()) return false;
        if (page.BitmapVersion != version || Math.Abs(page.BitmapScale - small) > 0.001)
        {
            PageBitmap whole = await Task.Run(() => session.View.Render(page.PageIndex, small, turn: turn));
            if (!wanted() || !Same()) return !wanted();
            page.SetBitmap(whole, version, small);
        }
        if (!parted) page.DropPart();
        return !parted || await PartAsync();

        async Task<bool> PartAsync()
        {
            Rect view = seen();
            if (view.Width < 1 || view.Height < 1) { page.DropPart(); return true; }
            (int all, int high) = PdfiumDocument.SizeAt(page.Geometry, scale);
            int x0 = Math.Clamp((int)Math.Floor(view.X * density), 0, all), y0 = Math.Clamp((int)Math.Floor(view.Y * density), 0, high);
            int x1 = Math.Clamp((int)Math.Ceiling(view.Right * density), x0, all), y1 = Math.Clamp((int)Math.Ceiling(view.Bottom * density), y0, high);
            if (x1 == x0 || y1 == y0) return true;
            if (page.HasPart(version, scale, new PixelRect(x0, y0, x1 - x0, y1 - y0))) return true;
            // Con algo de más por los lados, moverse un poco no obliga a pintar otra vez.
            double room = Math.Clamp((Math.Sqrt(PartPixels / ((double)(x1 - x0) * (y1 - y0))) - 1) / 2, 0.02, 0.35);
            int dx = (int)((x1 - x0) * room), dy = (int)((y1 - y0) * room);
            (x0, y0, x1, y1) = (Math.Max(0, x0 - dx), Math.Max(0, y0 - dy), Math.Min(all, x1 + dx), Math.Min(high, y1 + dy));
            PageBitmap part = await Task.Run(() => session.View.RenderPart(page.PageIndex, scale, x0, y0, x1 - x0, y1 - y0, turn: turn));
            if (!wanted() || !Same()) return !wanted();
            page.SetPart(part, new PixelRect(x0, y0, part.Width, part.Height), new PixelSize(all, high), version, scale);
            return true;
        }
    }
}

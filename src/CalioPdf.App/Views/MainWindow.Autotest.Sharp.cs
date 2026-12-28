using Avalonia;
using Avalonia.Media.Imaging;
using CalioPdf.Core.Rendering;

namespace CalioPdf.App.Views;

/// <summary>Orden de guion <c>sharp &lt;página&gt; [qué]</c>: la página tiene que verse en la ventana igual que la pinta PDFium, píxel a píxel.</summary>
public sealed partial class MainWindow
{
    private void CheckSharp(string arg, Action<string> log)
    {
        string[] parts = arg.Split(' ', 2);
        PageView page = _pages[int.Parse(parts[0]) - 1];
        double k = RenderScaling;
        // Lo que pinta PDFium a la medida justa que ocupa la página en la pantalla.
        PageBitmap wanted = _session!.Render.Render(page.PageIndex, page.Scale * k);
        using var window = new RenderTargetBitmap(new PixelSize((int)Math.Round(Bounds.Width * k), (int)Math.Round(Bounds.Height * k)), new Vector(96 * k, 96 * k));
        window.Render(this);
        int wide = window.PixelSize.Width, high = window.PixelSize.Height;
        var seen = new byte[wide * high * 4];
        var held = System.Runtime.InteropServices.GCHandle.Alloc(seen, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { window.CopyPixels(new PixelRect(window.PixelSize), held.AddrOfPinnedObject(), seen.Length, wide * 4); }
        finally { held.Free(); }
        Point corner = page.TranslatePoint(default, this)!.Value * k, port = _scroll.TranslatePoint(default, this)!.Value * k;
        int left = (int)Math.Round(corner.X), top = (int)Math.Round(corner.Y);
        // Solo lo que se ve, sin el borde de la página ni las barras de desplazamiento.
        int x0 = Math.Max(left + 3, (int)port.X + 2), x1 = Math.Min(left + wanted.Width - 3, (int)(port.X + (_scroll.Viewport.Width - 20) * k));
        int y0 = Math.Max(top + 3, (int)port.Y + 2), y1 = Math.Min(top + wanted.Height - 3, (int)(port.Y + (_scroll.Viewport.Height - 20) * k));
        long different = 0, edgeSeen = 0, edgeWanted = 0, all = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1 - 1; x++)
            {
                int a = (y * wide + x) * 4, b = (y - top) * wanted.Stride + (x - left) * 4;
                all++;
                // Verde: el mismo sitio en los dos órdenes de color.
                if (Math.Abs(seen[a + 1] - wanted.Bgra[b + 1]) > 6) different++;
                edgeSeen += Math.Abs(seen[a + 1] - seen[a + 5]);
                edgeWanted += Math.Abs(wanted.Bgra[b + 1] - wanted.Bgra[b + 5]);
            }
        double off = all == 0 ? 100 : 100.0 * different / all, edge = edgeWanted == 0 ? 0 : 100.0 * edgeSeen / edgeWanted;
        bool good = all > 10000 && off < 0.01 && Math.Abs(corner.X - left) < 0.01 && Math.Abs(corner.Y - top) < 0.01;
        log($"  {(good ? "bien" : "FALLO")} nitidez a {k:0.##} {(parts.Length > 1 ? parts[1] : "")}: {off:0.00} % de píxeles distintos, bordes al {edge:0} %, esquina ({corner.X:0.00}, {corner.Y:0.00}), " +
            $"mapa {page.Bitmap?.PixelSize.Width}×{page.Bitmap?.PixelSize.Height} para {wanted.Width}×{wanted.Height}");
    }
}

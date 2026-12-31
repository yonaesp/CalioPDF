using System.Runtime.InteropServices;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using SkiaSharp;

namespace CalioPdf.Core.Tools;

/// <summary>Páginas e imágenes como mapas de bits.</summary>
public static class Raster
{
    public static SKBitmap ToBitmap(PageBitmap page)
    {
        var bitmap = new SKBitmap(new SKImageInfo(page.Width, page.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (int y = 0; y < page.Height; y++) Marshal.Copy(page.Bgra, y * page.Stride, bitmap.GetPixels() + y * bitmap.RowBytes, page.Stride);
        return bitmap;
    }

    public static byte[] Encode(SKBitmap bitmap, bool jpeg, int quality)
    {
        if (!jpeg)
        {
            // Medido con planos y con páginas de texto y fotos: entre 3 y 4 veces más rápido que lo de fábrica, y ocupa lo mismo.
            using SKPixmap pixels = bitmap.PeekPixels();
            using SKData? quick = pixels?.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.Up, 3));
            if (quick is not null) return quick.ToArray();
        }
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, quality);
        return data.ToArray();
    }

    /// <summary>El codificador que pide el motor para volver a comprimir las imágenes de un PDF.</summary>
    public static byte[] EncodeJpeg(ReadOnlySpan<byte> samples, int width, int height, int components, int quality)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, components == 1 ? SKColorType.Gray8 : SKColorType.Bgra8888, SKAlphaType.Opaque));
        unsafe
        {
            for (int y = 0; y < height; y++)
            {
                byte* row = (byte*)bitmap.GetPixels() + (long)y * bitmap.RowBytes;
                if (components == 1) { samples.Slice(y * width, width).CopyTo(new Span<byte>(row, width)); continue; }
                ReadOnlySpan<byte> from = samples.Slice(y * width * 3, width * 3);
                for (int x = 0; x < width; x++) { row[4 * x] = from[3 * x + 2]; row[4 * x + 1] = from[3 * x + 1]; row[4 * x + 2] = from[3 * x]; row[4 * x + 3] = 255; }
            }
        }
        return Encode(bitmap, true, quality);
    }

    /// <summary>Un PDF con cada página convertida en una imagen, del mismo tamaño. <paramref name="only"/>, qué páginas; las demás no salen.</summary>
    public static byte[] Pages(PdfiumDocument render, IReadOnlyList<int> only, double dpi, int quality, bool gray, CancellationToken cancel, Action<string>? progress = null)
    {
        var builder = new PdfDocumentBuilder();
        for (int n = 0; n < only.Count; n++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(T($"Página {n + 1} de {only.Count}"));
            var (w, h) = render.GetGeometry(only[n]).Displayed;
            double scale = Math.Min(dpi / 72, 8000 / Math.Max(w, h));
            using SKBitmap page = ToBitmap(render.Render(only[n], scale));
            using SKBitmap shown = gray ? Gray(page) : page.Copy();
            builder.AddPage(w, h, new PdfContentStreamBuilder().DrawImage(PdfImage.FromJpeg(Encode(shown, true, quality)), 0, 0, w, h));
        }
        return builder.Build();
    }

    public static SKBitmap Gray(SKBitmap source)
    {
        var gray = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Gray8, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(gray);
        canvas.DrawBitmap(source, 0, 0);
        return gray;
    }

    /// <summary>La caja de lo pintado, de 0 a 1 con el origen arriba a la izquierda; null si la página está vacía.</summary>
    public static (double Left, double Top, double Right, double Bottom)? Ink(PageBitmap page, int tolerance = 12)
    {
        int left = page.Width, right = -1, top = page.Height, bottom = -1;
        for (int y = 0; y < page.Height; y++)
        for (int x = 0; x < page.Width; x++)
        {
            int i = y * page.Stride + 4 * x;
            if (page.Bgra[i] >= 255 - tolerance && page.Bgra[i + 1] >= 255 - tolerance && page.Bgra[i + 2] >= 255 - tolerance) continue;
            (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
        }
        return right < 0 ? null : ((double)left / page.Width, (double)top / page.Height, (right + 1.0) / page.Width, (bottom + 1.0) / page.Height);
    }
}

using System.Globalization;
using System.Text;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using SkiaSharp;

namespace CalioPdf.App.Views;

/// <summary>Imágenes con SkiaSharp, que ya viene con Avalonia: abrir, quitar el fondo de una firma, y guardar páginas.</summary>
public static class Pictures
{
    /// <summary>Hasta dónde se abre una imagen entera en memoria: 100 millones de píxeles son 400 MB.</summary>
    public const long MaxPixels = 100_000_000;

    /// <summary>Una imagen del portapapeles, si no es más grande de lo que se puede tener en memoria.</summary>
    public static SKBitmap? Decode(byte[] data)
    {
        using SKCodec? codec = SKCodec.Create(new MemoryStream(data));
        return codec is not null && (long)codec.Info.Width * codec.Info.Height <= MaxPixels ? SKBitmap.Decode(codec) : null;
    }

    /// <summary>En pequeño, solo para verla en la ventana. Null si no se puede abrir.</summary>
    public static Avalonia.Media.Imaging.Bitmap? Small(string path)
    {
        try
        {
            using SKBitmap small = Load(path, 600);
            using SKData data = small.Encode(SKEncodedImageFormat.Png, 90);
            return new(new MemoryStream(data.ToArray()));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException) { return null; }
    }

    /// <summary>Abre una imagen ya derecha (los móviles guardan el giro aparte) y sin pasar de <paramref name="maxSide"/> px.</summary>
    public static SKBitmap Load(string path, int maxSide = 4000)
    {
        path = CalioPdf.Core.Creation.PhonePhoto.Readable(path);
        using SKCodec codec = SKCodec.Create(path) ?? throw new InvalidDataException(T("no es una imagen que se pueda abrir."));
        // Un JPG enorme se puede abrir ya reducido, sin tenerlo entero en memoria.
        SKSizeI open = codec.Info.Size;
        if ((long)open.Width * open.Height > MaxPixels) open = codec.GetScaledDimensions(Math.Min(1, 2f * maxSide / Math.Max(open.Width, open.Height)));
        if ((long)open.Width * open.Height > MaxPixels) throw new InvalidDataException(T("la imagen es demasiado grande."));
        var info = new SKImageInfo(open.Width, open.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var raw = new SKBitmap(info);
        if (codec.GetPixels(info, raw.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            raw.Dispose();
            throw new InvalidDataException(T("la imagen está dañada."));
        }
        bool turned = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        double k = Math.Min(1, maxSide / (double)Math.Max(info.Width, info.Height));
        if (codec.EncodedOrigin == SKEncodedOrigin.TopLeft && k == 1) return raw;
        int w = Math.Max(1, (int)Math.Round(info.Width * k)), h = Math.Max(1, (int)Math.Round(info.Height * k));
        var result = new SKBitmap(new SKImageInfo(turned ? h : w, turned ? w : h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.Transparent);
        canvas.Concat(codec.EncodedOrigin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity
        });
        using SKImage image = SKImage.FromBitmap(raw);
        canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        raw.Dispose();
        return result;
    }

    /// <summary>La imagen para el PDF. Un JPG derecho entra tal cual, sin volver a comprimirlo.</summary>
    public static (PdfImage Image, double Aspect) ForPdf(string path)
    {
        path = CalioPdf.Core.Creation.PhonePhoto.Readable(path);
        using (SKCodec? codec = SKCodec.Create(path))
            if (codec is { EncodedFormat: SKEncodedImageFormat.Jpeg, EncodedOrigin: SKEncodedOrigin.TopLeft })
                try { return (PdfImage.FromJpeg(Core.Tools.JpegInfo.WithoutPrivate(File.ReadAllBytes(path))), codec.Info.Width / (double)codec.Info.Height); }
                catch (Exception e) when (e is FormatException or NotSupportedException) { }
        using SKBitmap bitmap = Load(path);
        return (ForPdf(bitmap), bitmap.Width / (double)bitmap.Height);
    }

    public static PdfImage ForPdf(SKBitmap bitmap)
    {
        byte[] pixels = Rgba(bitmap);
        return PdfImage.FromRgba(bitmap.Width, bitmap.Height, pixels);
    }

    /// <summary>Los píxeles RGBA sin premultiplicar, sin relleno entre filas.</summary>
    private static byte[] Rgba(SKBitmap bitmap)
    {
        var info = new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var pixels = new byte[info.BytesSize];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            using SKPixmap source = bitmap.PeekPixels();
            if (!source.ReadPixels(info, handle.AddrOfPinnedObject(), info.RowBytes)) throw new InvalidDataException(T("no se puede leer la imagen."));
        }
        finally { handle.Free(); }
        return pixels;
    }

    /// <summary>De una foto de una firma en papel, solo la tinta: el papel (con sus sombras) pasa a transparente y se recorta.
    /// Null si no se distingue tinta.</summary>
    public static SKBitmap? InkOnly(SKBitmap photo)
    {
        double k = Math.Min(1, 1400.0 / Math.Max(photo.Width, photo.Height));
        int w = Math.Max(1, (int)(photo.Width * k)), h = Math.Max(1, (int)(photo.Height * k));
        using var small = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(small))
        using (SKImage image = SKImage.FromBitmap(photo))
        {
            canvas.Clear(SKColors.White); // un PNG ya transparente se queda igual: lo transparente cuenta como papel
            canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        byte[] p = Rgba(small);
        var light = new int[w * h];
        for (int i = 0; i < light.Length; i++) light[i] = (p[4 * i] * 3 + p[4 * i + 1] * 6 + p[4 * i + 2]) / 10;
        // El papel de cada zona es lo más claro de alrededor: así una sombra no parece tinta.
        const int cell = 24;
        int cw = (w + cell - 1) / cell, ch = (h + cell - 1) / cell;
        var paper = new double[cw * ch];
        for (int cy = 0; cy < ch; cy++)
            for (int cx = 0; cx < cw; cx++)
            {
                var values = new List<int>();
                for (int y = Math.Max(0, (cy - 1) * cell); y < Math.Min(h, (cy + 2) * cell); y += 2)
                    for (int x = Math.Max(0, (cx - 1) * cell); x < Math.Min(w, (cx + 2) * cell); x += 2) values.Add(light[y * w + x]);
                values.Sort();
                paper[cy * cw + cx] = values[(int)(values.Count * 0.85)];
            }
        var ink = new byte[p.Length];
        int left = w, top = h, right = -1, bottom = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double fx = Math.Clamp((x - cell / 2.0) / cell, 0, cw - 1), fy = Math.Clamp((y - cell / 2.0) / cell, 0, ch - 1);
                int x0 = (int)fx, y0 = (int)fy, x1 = Math.Min(cw - 1, x0 + 1), y1 = Math.Min(ch - 1, y0 + 1);
                double white = (paper[y0 * cw + x0] * (1 - fx + x0) + paper[y0 * cw + x1] * (fx - x0)) * (1 - fy + y0)
                    + (paper[y1 * cw + x0] * (1 - fx + x0) + paper[y1 * cw + x1] * (fx - x0)) * (fy - y0);
                int i = y * w + x;
                double alpha = Math.Clamp((white - light[i] - 22) / 60, 0, 1);
                if (alpha <= 0) continue;
                // El color de la tinta, sin el blanco del papel que se mezcla en los bordes.
                for (int c = 0; c < 3; c++) ink[4 * i + c] = (byte)Math.Clamp((p[4 * i + c] - white * (1 - alpha)) / alpha, 0, 255);
                ink[4 * i + 3] = (byte)(alpha * 255);
                if (alpha > 0.4) { left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
            }
        if (right - left < 8 || bottom - top < 4) return null;
        left = Math.Max(0, left - 6); top = Math.Max(0, top - 6); right = Math.Min(w - 1, right + 6); bottom = Math.Min(h - 1, bottom + 6);
        var result = new SKBitmap(new SKImageInfo(right - left + 1, bottom - top + 1, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        for (int y = 0; y < result.Height; y++)
            System.Runtime.InteropServices.Marshal.Copy(ink, ((y + top) * w + left) * 4, result.GetPixels() + y * result.RowBytes, result.Width * 4);
        return result;
    }

    public static void SavePng(SKBitmap bitmap, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    /// <summary>Las fuentes manuscritas que puede haber en Windows, en Office o en las pruebas.</summary>
    public static IReadOnlyList<string> HandwritingFonts(IReadOnlyList<string> installed)
    {
        string[] known = ["Segoe Script", "Ink Free", "Lucida Handwriting", "Brush Script MT", "Freestyle Script", "Edwardian Script ITC", "Bradley Hand ITC",
            "Mistral", "Gabriola", "Segoe Print", "Lucida Calligraphy", "Monotype Corsiva", "Comic Sans MS"];
        var found = known.Where(k => installed.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
        return found.Count > 0 ? found : [installed.FirstOrDefault(f => f.Contains("Serif")) ?? installed.FirstOrDefault() ?? "Arial"];
    }

    /// <summary>Un nombre escrito con una fuente, convertido en contornos de 0 a 1: el PDF no necesita llevar la fuente.</summary>
    public static (string Path, double Aspect)? TextOutline(string text, string family)
    {
        using SKTypeface face = SKTypeface.FromFamilyName(family, SKFontStyle.Italic) ?? SKTypeface.Default;
        using var font = new SKFont(face, 200);
        using SKPath path = font.GetTextPath(text, new SKPoint(0, 0));
        SKRect b = path.TightBounds;
        if (b.Width < 1 || b.Height < 1) return null;
        b.Inflate(4, 4);
        var sb = new StringBuilder();
        void P(char op, params SKPoint[] points)
        {
            sb.Append(op).Append(' ');
            foreach (SKPoint p in points) sb.Append(CultureInfo.InvariantCulture, $"{(p.X - b.Left) / b.Width:0.####} {(p.Y - b.Top) / b.Height:0.####} ");
        }
        using SKPath.Iterator it = path.CreateIterator(false);
        var pts = new SKPoint[4];
        static SKPoint Mix(SKPoint a, SKPoint c, float t) => new(a.X + (c.X - a.X) * t, a.Y + (c.Y - a.Y) * t);
        for (SKPathVerb verb = it.Next(pts); verb != SKPathVerb.Done; verb = it.Next(pts))
            switch (verb)
            {
                case SKPathVerb.Move: P('M', pts[0]); break;
                case SKPathVerb.Line: P('L', pts[1]); break;
                case SKPathVerb.Quad or SKPathVerb.Conic: P('C', Mix(pts[0], pts[1], 2f / 3), Mix(pts[2], pts[1], 2f / 3), pts[2]); break;
                case SKPathVerb.Cubic: P('C', pts[1], pts[2], pts[3]); break;
                case SKPathVerb.Close: sb.Append("Z "); break;
            }
        return (sb.ToString().TrimEnd(), b.Width / (double)b.Height);
    }

    /// <summary>Una página en PNG o JPG con sus puntos por pulgada apuntados, para que al imprimirla salga a su tamaño.</summary>
    public static byte[] Encode(PageBitmap page, bool jpeg, int quality, int dpi, bool gray = false)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(page.Width, page.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        System.Runtime.InteropServices.Marshal.Copy(page.Bgra, 0, bitmap.GetPixels(), page.Bgra.Length);
        SKBitmap source = bitmap;
        if (gray)
        {
            source = new SKBitmap(new SKImageInfo(page.Width, page.Height, SKColorType.Gray8, SKAlphaType.Opaque));
            using var canvas = new SKCanvas(source);
            canvas.DrawBitmap(bitmap, 0, 0);
        }
        using SKData data = source.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, quality);
        if (!ReferenceEquals(source, bitmap)) source.Dispose();
        byte[] bytes = data.ToArray();
        return jpeg ? JpegDpi(bytes, dpi) : PngDpi(bytes, dpi);
    }

    private static byte[] JpegDpi(byte[] jpeg, int dpi)
    {
        if (jpeg.Length > 18 && jpeg[2] == 0xFF && jpeg[3] == 0xE0 && jpeg[6] == 'J' && jpeg[7] == 'F')
        {
            jpeg[13] = 1; // puntos por pulgada
            (jpeg[14], jpeg[15], jpeg[16], jpeg[17]) = ((byte)(dpi >> 8), (byte)dpi, (byte)(dpi >> 8), (byte)dpi);
        }
        return jpeg;
    }

    private static byte[] PngDpi(byte[] png, int dpi)
    {
        int perMeter = (int)Math.Round(dpi / 0.0254);
        var chunk = new byte[21];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(chunk, 9);
        "pHYs"u8.CopyTo(chunk.AsSpan(4));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(8), perMeter);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(12), perMeter);
        chunk[16] = 1;
        uint crc = 0xFFFFFFFF;
        foreach (byte b in chunk.AsSpan(4, 13))
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(17), ~crc);
        const int afterHeader = 33; // firma (8) + IHDR (25)
        return [.. png.AsSpan(0, afterHeader), .. chunk, .. png.AsSpan(afterHeader)];
    }
}

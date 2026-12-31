using System.Buffers.Binary;
using BitMiracle.LibTiff.Classic;
using KillerPdf.Engine.Authoring;
using SkiaSharp;

namespace CalioPdf.Core.Creation;

/// <summary>Una imagen lista para una página. El tamaño, en puntos, según los puntos por pulgada que diga el fichero (0 si no lo dice).</summary>
public sealed record PageImage(PdfImage Image, int Width, int Height, double Dpi);

/// <summary>Lee imágenes: JPG, PNG, WebP, GIF, BMP, ICO, TIFF de varias páginas y, con el lector del sistema, HEIC. Un JPG entra tal cual, sin recomprimir.</summary>
public static class PictureReader
{
    public static readonly string[] Extensions = [".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".webp", ".gif", ".bmp", ".ico", ".tif", ".tiff", ".heic", ".heif"];

    public static List<PageImage> Read(byte[] data)
    {
        if (data.Length > 4 && (data[0] == 'I' && data[1] == 'I' || data[0] == 'M' && data[1] == 'M')) return Tiff(data);
        if (PhonePhoto.Is(data))
        {
            using SKBitmap photo = PhonePhoto.Read(data);
            return [new PageImage(PdfImage.FromJpeg(Jpeg(photo, 93)), photo.Width, photo.Height, 0)];
        }
        using var stream = new SKMemoryStream(data);
        using SKCodec codec = SKCodec.Create(stream) ?? throw new NotSupportedException(T("no es una imagen que se pueda leer."));
        if (codec.EncodedFormat == SKEncodedImageFormat.Jpeg && codec.EncodedOrigin == SKEncodedOrigin.TopLeft)
            try { return [new PageImage(PdfImage.FromJpeg(Tools.JpegInfo.WithoutPrivate(data)), codec.Info.Width, codec.Info.Height, JpegDpi(data))]; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* un JPG raro: se decodifica como los demás */ }
        if ((long)codec.Info.Width * codec.Info.Height > Limits.Pixels * 2) throw new NotSupportedException(T("la imagen es demasiado grande."));
        using var raw = new SKBitmap(new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        if (codec.GetPixels(raw.Info, raw.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) throw new NotSupportedException(T("la imagen está dañada."));
        using SKBitmap right = Upright(raw, codec.EncodedOrigin);
        double dpi = codec.EncodedFormat switch { SKEncodedImageFormat.Png => PngDpi(data), SKEncodedImageFormat.Jpeg => JpegDpi(data), _ => 0 };
        // La foto de un móvil viene tumbada con una nota de giro: se endereza y se vuelve a comprimir con calidad alta.
        PdfImage image = codec.EncodedFormat == SKEncodedImageFormat.Jpeg ? PdfImage.FromJpeg(Jpeg(right, 93)) : Lossless(right.GetPixelSpan(), right.Width, right.Height);
        return [new PageImage(image, right.Width, right.Height, dpi)];
    }

    private static byte[] Jpeg(SKBitmap bitmap, int quality)
    {
        using var opaque = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(opaque)) { canvas.Clear(SKColors.White); canvas.DrawBitmap(bitmap, 0, 0); }
        using SKData encoded = opaque.Encode(SKEncodedImageFormat.Jpeg, quality);
        return encoded.ToArray();
    }

    /// <summary>Sin pérdida y con lo mínimo: un bit si es blanco y negro, un canal si es gris, y transparencia solo si la hay.</summary>
    private static PdfImage Lossless(ReadOnlySpan<byte> rgba, int width, int height)
    {
        bool gray = true, clear = false, two = true;
        int n = width * height;
        for (int i = 0; i < n * 4; i += 4)
        {
            byte r = rgba[i], g = rgba[i + 1], b = rgba[i + 2];
            if (rgba[i + 3] != 255) clear = true;
            if (r != g || g != b) { gray = false; two = false; } else if (r is not (0 or 255)) two = false;
            if (clear && !gray) break;
        }
        if (clear) return PdfImage.FromRgba(width, height, rgba[..(n * 4)].ToArray());
        byte[] samples = new byte[gray ? n : n * 3];
        for (int i = 0, o = 0; i < n * 4; i += 4)
            if (gray) samples[o++] = rgba[i]; else { samples[o++] = rgba[i]; samples[o++] = rgba[i + 1]; samples[o++] = rgba[i + 2]; }
        return two ? PdfImage.FromBitonal(width, height, samples) : gray ? PdfImage.FromGray(width, height, samples) : PdfImage.FromRgb(width, height, samples);
    }

    private static SKBitmap Upright(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default) return source.Copy();
        bool turned = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int w = source.Width, h = source.Height;
        var result = new SKBitmap(new SKImageInfo(turned ? h : w, turned ? w : h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            _ => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
        });
        canvas.DrawBitmap(source, 0, 0);
        return result;
    }

    private static List<PageImage> Tiff(byte[] data)
    {
        BitMiracle.LibTiff.Classic.Tiff.SetErrorHandler(new Quiet());
        using var stream = new MemoryStream(data);
        using BitMiracle.LibTiff.Classic.Tiff tiff = BitMiracle.LibTiff.Classic.Tiff.ClientOpen("imagen", "r", stream, new TiffStream()) ?? throw new NotSupportedException(T("no es un TIFF que se pueda leer."));
        var pages = new List<PageImage>();
        long drawn = 0;
        do
        {
            // Las miniaturas que llevan algunos TIFF no son páginas.
            if (tiff.GetField(TiffTag.SUBFILETYPE) is [var kind, ..] && (kind.ToInt() & 1) != 0) continue;
            int w = tiff.GetField(TiffTag.IMAGEWIDTH)?[0].ToInt() ?? 0, h = tiff.GetField(TiffTag.IMAGELENGTH)?[0].ToInt() ?? 0;
            if (w <= 0 || h <= 0 || (long)w * h > Limits.Pixels * 2 || pages.Count >= 3000) throw new NotSupportedException(T("el TIFF está dañado o es demasiado grande."));
            // Una por una caben, pero miles de páginas enormes que comprimidas no ocupan nada, no.
            if ((drawn += (long)w * h) > 30_000_000_000) throw new NotSupportedException(T("el TIFF está dañado o es demasiado grande."));
            int[] raster = new int[w * h];
            if (!tiff.ReadRGBAImageOriented(w, h, raster, Orientation.TOPLEFT)) throw new NotSupportedException(T("el TIFF usa una compresión que no se sabe leer."));
            byte[] rgba = new byte[w * h * 4];
            for (int i = 0; i < raster.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(rgba.AsSpan(i * 4), raster[i]);
            double dpi = tiff.GetField(TiffTag.XRESOLUTION)?[0].ToDouble() ?? 0;
            if ((tiff.GetField(TiffTag.RESOLUTIONUNIT)?[0].ToInt() ?? 2) == 3) dpi *= 2.54;
            pages.Add(new PageImage(Compact(rgba, w, h), w, h, Sane(dpi)));
        }
        while (tiff.ReadDirectory());
        return pages.Count > 0 ? pages : throw new NotSupportedException(T("el TIFF no tiene ninguna página."));
    }

    // Una foto en TIFF ocuparía decenas de MB sin perder nada: si no es de dos colores, va en JPG de calidad alta.
    private static PdfImage Compact(byte[] rgba, int w, int h)
    {
        for (int i = 0; i < rgba.Length; i += 4)
            if (rgba[i] is not (0 or 255) || rgba[i] != rgba[i + 1] || rgba[i] != rgba[i + 2])
            {
                if (w * (long)h < 500_000) break;
                using var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
                rgba.CopyTo(bitmap.GetPixelSpan());
                return PdfImage.FromJpeg(Jpeg(bitmap, 92));
            }
        return Lossless(rgba, w, h);
    }

    private static double Sane(double dpi) => dpi is >= 40 and <= 4800 ? dpi : 0;

    private static double JpegDpi(byte[] d)
    {
        for (int i = 2; i + 18 < d.Length && d[i] == 0xFF; i += 2 + (d[i + 2] << 8 | d[i + 3]))
        {
            if (d[i + 1] == 0xDA) break;
            if (d[i + 1] != 0xE0 || d[i + 4] != 'J' || d[i + 5] != 'F') continue;
            int x = d[i + 12] << 8 | d[i + 13];
            return d[i + 11] switch { 1 => Sane(x), 2 => Sane(x * 2.54), _ => 0 };
        }
        return 0;
    }

    private static double PngDpi(byte[] d)
    {
        for (int i = 8; i + 21 < d.Length;)
        {
            int size = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(i));
            if (size < 0 || d.AsSpan(i + 4, 4).SequenceEqual("IDAT"u8)) break;
            if (d.AsSpan(i + 4, 4).SequenceEqual("pHYs"u8)) return d[i + 16] == 1 ? Sane(BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(i + 8)) * 0.0254) : 0;
            i += size + 12;
        }
        return 0;
    }

    private sealed class Quiet : TiffErrorHandler
    {
        public override void ErrorHandler(BitMiracle.LibTiff.Classic.Tiff tif, string method, string format, params object[] args) { }
        public override void ErrorHandlerExt(BitMiracle.LibTiff.Classic.Tiff tif, object clientData, string method, string format, params object[] args) { }
        public override void WarningHandler(BitMiracle.LibTiff.Classic.Tiff tif, string method, string format, params object[] args) { }
        public override void WarningHandlerExt(BitMiracle.LibTiff.Classic.Tiff tif, object clientData, string method, string format, params object[] args) { }
    }
}

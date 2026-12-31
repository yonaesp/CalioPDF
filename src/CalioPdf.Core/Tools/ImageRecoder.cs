using System.IO.Compression;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Filters;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using SkiaSharp;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Tools;

/// <summary>Vuelve a escribir las imágenes de un PDF: con menos puntos, con más compresión o en grises. La del motor deja fuera las que
/// llevan transparencia, que son las de casi cualquier captura o logotipo.</summary>
public static class ImageRecoder
{
    public sealed record Options(double TargetDpi, int Quality, bool Gray);

    public static (byte[] Bytes, int Images) Run(byte[] source, Options options, CancellationToken cancel, Action<string>? progress = null)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        Dictionary<(int, int), double> dpi = options.TargetDpi > 0 ? Resolutions(source) : [];
        var update = new PdfIncrementalUpdateBuilder(document);
        int changed = 0, seen = 0;
        foreach ((int number, PdfStream image) in Find(document))
        {
            cancel.ThrowIfCancellationRequested();
            if (++seen % 20 == 0) progress?.Invoke(T($"Imagen {seen}"));
            PdfStream? smaller;
            try { smaller = Recode(document, image, options, dpi); }
            catch (Exception e) when (e is PdfFilterException or FormatException or NotSupportedException or InvalidOperationException or OverflowException or ArgumentException) { continue; }
            if (smaller is null) continue;
            update.ReplaceObject(number, smaller);
            changed++;
        }
        return changed == 0 ? (source, 0) : (update.Build(), changed);
    }

    /// <summary>Los puntos por pulgada a los que sale cada imagen, por su tamaño: si sale varias veces, la más grande.</summary>
    private static Dictionary<(int, int), double> Resolutions(byte[] source)
    {
        var found = new Dictionary<(int, int), double>();
        using PdfiumDocument render = PdfiumDocument.Open(source);
        for (int i = 0; i < render.PageCount; i++)
            foreach (var (w, h, dpi) in render.GetImageSizes(i))
                if (dpi > 0) found[(w, h)] = Math.Min(dpi, found.GetValueOrDefault((w, h), double.MaxValue));
        return found;
    }

    /// <summary>Todas las imágenes a las que se llega desde las páginas y desde los dibujos de las anotaciones.</summary>
    public static IEnumerable<(int Number, PdfStream Image)> Find(PdfDocument document)
    {
        var visited = new HashSet<int>();
        var queue = new Queue<PdfDictionary>();
        foreach (PageNode page in Pages(document))
        {
            queue.Enqueue(page.Resources);
            if (Get(document, page.Dictionary, "Annots") is PdfArray annots)
                foreach (PdfObject a in annots)
                    if (Resolve(document, a) is PdfDictionary annot && Get(document, annot, "AP") is PdfDictionary ap && Get(document, ap, "N") is PdfStream look
                        && Get(document, look.Dictionary, "Resources") is PdfDictionary own) queue.Enqueue(own);
        }
        while (queue.TryDequeue(out PdfDictionary? resources))
        {
            foreach (string kind in new[] { "XObject", "Pattern" })
            {
                if (Get(document, resources, kind) is not PdfDictionary entries) continue;
                foreach (var entry in entries)
                {
                    if (entry.Value is not PdfIndirectReference reference || !visited.Add(reference.ObjectNumber) || Resolve(document, reference) is not PdfStream stream) continue;
                    if (Get(document, stream.Dictionary, "Subtype") is PdfName type && type.ValueAsLatin1() == "Image") yield return (reference.ObjectNumber, stream);
                    else if (Get(document, stream.Dictionary, "Resources") is PdfDictionary inner) queue.Enqueue(inner);
                }
            }
        }
    }

    private static PdfStream? Recode(PdfDocument document, PdfStream image, Options options, Dictionary<(int, int), double> dpi)
    {
        PdfDictionary d = image.Dictionary;
        // Máscaras, colores clave y escalas raras: se dejan como están.
        if (d.ContainsKey(N("ImageMask")) || d.ContainsKey(N("Decode")) || Get(document, d, "Mask") is PdfArray) return null;
        using SKBitmap? pixels = Pixels(document, image);
        if (pixels is null) return null;
        double scale = 1;
        if (options.TargetDpi > 0 && dpi.TryGetValue((pixels.Width, pixels.Height), out double now) && now > options.TargetDpi * 1.3) scale = options.TargetDpi / now;
        int w = Math.Max(1, (int)Math.Round(pixels.Width * scale)), h = Math.Max(1, (int)Math.Round(pixels.Height * scale));
        bool gray = options.Gray || pixels.ColorType == SKColorType.Gray8;
        using SKBitmap result = new(new SKImageInfo(w, h, gray ? SKColorType.Gray8 : SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(result))
        using (SKImage from = SKImage.FromBitmap(pixels))
            canvas.DrawImage(from, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, scale < 1 ? SKMipmapMode.Linear : SKMipmapMode.None));
        bool wasJpeg = Get(document, d, "Filter") is PdfName f && f.ValueAsLatin1() == "DCTDecode"
            || Get(document, d, "Filter") is PdfArray { Count: 1 } list && Resolve(document, list[0]) is PdfName only && only.ValueAsLatin1() == "DCTDecode";
        byte[] jpeg = Raster.Encode(result, true, options.Quality);
        byte[] data = jpeg;
        string filter = "DCTDecode";
        // Un dibujo o una captura de pocos colores ocupa menos sin pérdida, y además se ve mejor.
        if (!wasJpeg && Flat(result) is { } raw && raw.Length < jpeg.Length) { data = raw; filter = "FlateDecode"; }
        bool recolored = options.Gray && !(Get(document, d, "ColorSpace") is PdfName space && space.ValueAsLatin1() == "DeviceGray");
        if (!recolored && data.Length >= image.EncodedData.Length * 0.95) return null;
        var changed = With(d, ("Width", new PdfInteger(w)), ("Height", new PdfInteger(h)), ("BitsPerComponent", new PdfInteger(8)),
            ("ColorSpace", N(gray ? "DeviceGray" : "DeviceRGB")), ("Filter", N(filter)), ("DecodeParms", null), ("DL", null), ("Length", null));
        return new PdfStream(changed, data);
    }

    private static byte[]? Flat(SKBitmap bitmap)
    {
        int channels = bitmap.ColorType == SKColorType.Gray8 ? 1 : 3;
        byte[] raw = new byte[bitmap.Width * bitmap.Height * channels];
        ReadOnlySpan<byte> from = bitmap.GetPixelSpan();
        for (int y = 0, o = 0; y < bitmap.Height; y++)
        {
            ReadOnlySpan<byte> row = from[(y * bitmap.RowBytes)..];
            if (channels == 1) { row[..bitmap.Width].CopyTo(raw.AsSpan(o)); o += bitmap.Width; }
            else for (int x = 0; x < bitmap.Width; x++) { raw[o++] = row[4 * x + 2]; raw[o++] = row[4 * x + 1]; raw[o++] = row[4 * x]; }
        }
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, true)) zlib.Write(raw);
        return output.ToArray();
    }

    /// <summary>Los puntos de una imagen, sin su transparencia; null si no se saben leer (CMYK, JPEG 2000…).</summary>
    public static SKBitmap? Pixels(PdfDocument document, PdfStream image)
    {
        PdfDictionary d = image.Dictionary;
        int w = (int)Number(Get(document, d, "Width")), h = (int)Number(Get(document, d, "Height"));
        if (w < 1 || h < 1 || (long)w * h > 200_000_000) return null;
        string[] filters = Get(document, d, "Filter") switch
        {
            PdfName one => [one.ValueAsLatin1()],
            PdfArray many => [.. many.Select(f => (Resolve(document, f) as PdfName)?.ValueAsLatin1() ?? "?")],
            _ => []
        };
        int components = Components(document, Get(document, d, "ColorSpace"));
        if (filters is ["DCTDecode"])
        {
            // Los JPEG en CMYK van con los colores al revés según el programa: no se tocan.
            if (components is not (1 or 3)) return null;
            // Lo que mide lo dice también el propio JPEG, y es lo que ocupará en memoria: se mira antes de abrirlo.
            using SKData data = SKData.CreateCopy(image.EncodedData.Span);
            using (SKCodec? codec = SKCodec.Create(data)) if (codec is null || codec.Info.Width != w || codec.Info.Height != h) return null;
            return SKBitmap.Decode(data);
        }
        if (components is not (1 or 3) || (int)Number(Get(document, d, "BitsPerComponent")) != 8 || filters.Any(f => f is not ("FlateDecode" or "LZWDecode" or "ASCII85Decode" or "ASCIIHexDecode" or "RunLengthDecode"))) return null;
        byte[] raw = PdfStreamDecoder.Decode(new PdfStream(With(d, ("DecodeParms", Inline(document, Get(document, d, "DecodeParms")))), image.EncodedData.Span), 800_000_000);
        if (raw.Length < (long)w * h * components) return null;
        var bitmap = new SKBitmap(new SKImageInfo(w, h, components == 1 ? SKColorType.Gray8 : SKColorType.Bgra8888, SKAlphaType.Opaque));
        unsafe
        {
            byte* to = (byte*)bitmap.GetPixels();
            for (int y = 0; y < h; y++)
            {
                byte* row = to + (long)y * bitmap.RowBytes;
                ReadOnlySpan<byte> from = raw.AsSpan(y * w * components, w * components);
                if (components == 1) from.CopyTo(new Span<byte>(row, w));
                else for (int x = 0; x < w; x++) { row[4 * x] = from[3 * x + 2]; row[4 * x + 1] = from[3 * x + 1]; row[4 * x + 2] = from[3 * x]; row[4 * x + 3] = 255; }
            }
        }
        return bitmap;
    }

    private static PdfObject? Inline(PdfDocument document, PdfObject? value, int depth = 0) => depth > 2 ? throw new FormatException(T("La forma de guardar la imagen está mal escrita.")) : value switch
    {
        PdfDictionary dictionary => new PdfDictionary(dictionary.Select(p => new KeyValuePair<PdfName, PdfObject>(p.Key, Resolve(document, p.Value)))),
        PdfArray { Count: > 64 } => throw new FormatException(T("La forma de guardar la imagen está mal escrita.")),
        PdfArray array => new PdfArray(array.Select(v => Inline(document, Resolve(document, v), depth + 1) ?? PdfNull.Instance)),
        _ => value
    };

    internal static int Components(PdfDocument document, PdfObject? space) => space switch
    {
        PdfName name => name.ValueAsLatin1() switch { "DeviceGray" or "CalGray" => 1, "DeviceRGB" or "CalRGB" => 3, "DeviceCMYK" => 4, _ => 0 },
        PdfArray { Count: >= 2 } array when Resolve(document, array[0]) is PdfName kind => kind.ValueAsLatin1() switch
        {
            "ICCBased" when Resolve(document, array[1]) is PdfStream profile => (int)Number(Get(document, profile.Dictionary, "N")),
            "CalGray" => 1, "CalRGB" => 3, _ => 0
        },
        _ => 0
    };
}

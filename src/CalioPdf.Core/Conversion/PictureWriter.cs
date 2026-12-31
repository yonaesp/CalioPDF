using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using SkiaSharp;
using static CalioPdf.Core.Conversion.Package;

namespace CalioPdf.Core.Conversion;

public enum TiffColor { Color, Gray, BlackWhite }

/// <summary>TIFF de varias páginas y SVG.</summary>
public static class PictureWriter
{
    /// <summary>Un TIFF con todas las páginas, comprimido sin pérdida (ZIP), que abren Windows y los programas de fax y archivo.</summary>
    public static byte[] Tiff(IEnumerable<SKBitmap> pages, double dpi, TiffColor color)
    {
        using var file = new MemoryStream();
        file.Write([(byte)'I', (byte)'I', 42, 0, 0, 0, 0, 0]);
        long link = 4;
        foreach (SKBitmap page in pages)
        {
            int w = page.Width, h = page.Height, samples = color == TiffColor.Color ? 3 : 1, bits = color == TiffColor.BlackWhite ? 1 : 8, stride = color == TiffColor.BlackWhite ? (w + 7) / 8 : w * samples;
            byte[] data = new byte[(long)stride * h];
            ReadOnlySpan<byte> pixels = page.GetPixelSpan();
            for (int y = 0; y < h; y++)
            {
                ReadOnlySpan<byte> row = pixels.Slice(y * page.RowBytes, w * 4);
                Span<byte> into = data.AsSpan(y * stride, stride);
                for (int x = 0; x < w; x++)
                {
                    byte b = row[4 * x], g = row[4 * x + 1], r = row[4 * x + 2];
                    if (samples == 3) { into[3 * x] = r; into[3 * x + 1] = g; into[3 * x + 2] = b; continue; }
                    int light = (r * 299 + g * 587 + b * 114) / 1000;
                    if (bits == 8) into[x] = (byte)light;
                    else if (light < 160) into[x >> 3] |= (byte)(0x80 >> (x & 7));
                }
            }
            using var packed = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true)) z.Write(data);
            page.Dispose();
            if (file.Position % 2 == 1) file.WriteByte(0);
            uint strip = (uint)file.Position;
            packed.WriteTo(file);
            if (file.Position % 2 == 1) file.WriteByte(0);
            uint depth = (uint)file.Position;
            for (int i = 0; i < 3; i++) U16((ushort)bits);
            uint resolution = (uint)file.Position;
            U32((uint)Math.Round(dpi * 100)); U32(100);
            uint directory = (uint)file.Position;
            (ushort Tag, ushort Type, uint Count, uint Value)[] tags =
            [
                (254, 4, 1, 2), (256, 4, 1, (uint)w), (257, 4, 1, (uint)h), (258, 3, (uint)samples, samples == 3 ? depth : (uint)bits), (259, 3, 1, 8), (262, 3, 1, samples == 3 ? 2u : bits == 1 ? 0u : 1u),
                (273, 4, 1, strip), (277, 3, 1, (uint)samples), (278, 4, 1, (uint)h), (279, 4, 1, (uint)packed.Length), (282, 5, 1, resolution), (283, 5, 1, resolution), (284, 3, 1, 1), (296, 3, 1, 2)
            ];
            U16((ushort)tags.Length);
            foreach (var t in tags) { U16(t.Tag); U16(t.Type); U32(t.Count); U32(t.Value); }
            long next = file.Position;
            U32(0);
            long end = file.Position;
            file.Position = link; U32(directory); file.Position = end;
            link = next;
        }
        return file.ToArray();
        void U16(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); file.Write(b); }
        void U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); file.Write(b); }
    }

    /// <summary>La página en SVG: los trazos y las imágenes, tal cual; el texto, como texto, palabra a palabra y con su ancho.</summary>
    public static byte[] Svg(PdfDocument document, PdfiumDocument render, int page)
    {
        PageGeometry g = render.GetGeometry(page);
        var (w, h) = g.Displayed;
        var s = new StringBuilder($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"{N(w)}pt\" height=\"{N(h)}pt\" viewBox=\"0 0 {N(w)} {N(h)}\">\n<rect width=\"100%\" height=\"100%\" fill=\"#fff\"/>\n");
        // De las coordenadas del PDF (hacia arriba) a las del SVG (hacia abajo), con el giro de la página.
        string turn = g.Rotation switch
        {
            1 => $"matrix(0 1 1 0 {N(-g.CropBottom)} {N(-g.CropLeft)})",
            2 => $"matrix(-1 0 0 1 {N(g.CropLeft + g.Width)} {N(-g.CropBottom)})",
            3 => $"matrix(0 -1 -1 0 {N(g.CropBottom + g.Height)} {N(g.CropLeft + g.Width)})",
            _ => $"matrix(1 0 0 -1 {N(-g.CropLeft)} {N(g.CropBottom + g.Height)})"
        };
        s.Append($"<g transform=\"{turn}\">\n");
        var clips = new Dictionary<string, int>();
        long room = 300_000_000;
        foreach (VectorShape shape in render.GetShapes(page))
        {
            foreach (string c in shape.Clips)
            {
                if (!clips.TryGetValue(c, out int id)) { clips[c] = id = clips.Count + 1; s.Append($"<clipPath id=\"c{id}\"><path d=\"{c}\"/></clipPath>"); }
                s.Append($"<g clip-path=\"url(#c{id})\">");
            }
            if (shape.Image is { } image)
            {
                (byte[] bytes, bool jpeg) = Light(image);
                if ((room -= bytes.Length) < 0) throw new NotSupportedException(T("las imágenes de la página no caben en un SVG."));
                string data = $"data:image/{(jpeg ? "jpeg" : "png")};base64,{System.Convert.ToBase64String(bytes)}";
                // Una imagen de PDF ocupa el cuadrado de 1 por 1, con la primera fila arriba.
                s.Append($"<image transform=\"matrix({shape.Matrix}) matrix(1 0 0 -1 0 1)\" width=\"1\" height=\"1\" preserveAspectRatio=\"none\" xlink:href=\"{data}\"/>");
            }
            else s.Append($"<path transform=\"matrix({shape.Matrix})\" d=\"{shape.Path}\" fill=\"{shape.Fill ?? "none"}\"{(shape.FillOpacity < 0.999 ? $" fill-opacity=\"{N(shape.FillOpacity)}\"" : "")}{(shape.EvenOdd ? " fill-rule=\"evenodd\"" : "")}"
                + (shape.Stroke is { } line ? $" stroke=\"{line}\" stroke-width=\"{N(Math.Max(0.1, shape.Width), 3)}\"{(shape.StrokeOpacity < 0.999 ? $" stroke-opacity=\"{N(shape.StrokeOpacity)}\"" : "")}{(shape.Dashes.Any(d => d > 0) ? $" stroke-dasharray=\"{string.Join(' ', shape.Dashes.Select(d => N(d)))}\"" : "")}" : "") + "/>");
            s.Append(string.Concat(Enumerable.Repeat("</g>", shape.Clips.Count))).Append('\n');
        }
        s.Append("</g>\n");
        // El texto se escribe en la página sin girar, y se gira con ella.
        s.Append(g.Rotation switch
        {
            1 => $"<g transform=\"matrix(0 1 -1 0 {N(g.Height)} 0)\">\n",
            2 => $"<g transform=\"matrix(-1 0 0 -1 {N(g.Width)} {N(g.Height)})\">\n",
            3 => $"<g transform=\"matrix(0 -1 1 0 0 {N(g.Width)})\">\n",
            _ => "<g>\n"
        });
        {
            var colors = render.GetTextColors(page);
            foreach (EditableBlock block in PageLayout.Blocks(document, render, page))
                foreach (TextRow row in block.Rows)
                    foreach (WordBox word in row.Words)
                    {
                        ParsedFontName f = FontNames.Parse(word.Font.Length > 0 ? word.Font : row.FontName);
                        double x = word.Start > 0 ? word.Start : word.Bounds.Left, size = word.Size > 0 ? word.Size : row.FontSize, width = Math.Max(0.1, (word.End > x ? word.End : word.Bounds.Right) - x);
                        double cx = (word.Bounds.Left + word.Bounds.Right) / 2 + g.CropLeft, cy = (row.Bounds.Top + row.Bounds.Bottom) / 2 + g.CropBottom;
                        var near = colors.Count == 0 ? (cx, cy, "000000", word.Bounds.Bottom + g.CropBottom) : colors.MinBy(c => Math.Abs(c.X - cx) + 3 * Math.Abs(c.Y - cy));
                        string color = near.Item3;
                        string kind = FontNames.LooksMono(f.FamilyKey) ? "monospace" : FontNames.LooksSerif(f.FamilyKey) ? "serif" : "sans-serif";
                        s.Append($"<text x=\"{N(x)}\" y=\"{N(g.Height - (near.Item4 - g.CropBottom))}\" font-family=\"{Esc(FlowStyles.FontName(f.Family))}, {kind}\" font-size=\"{N(size)}\"{(f.Bold ? " font-weight=\"bold\"" : "")}{(f.Italic ? " font-style=\"italic\"" : "")}{(color == "000000" ? "" : $" fill=\"#{color}\"")} textLength=\"{N(width)}\" lengthAdjust=\"spacingAndGlyphs\">{Esc(word.Text)}</text>\n");
                    }
        }
        return Encoding.UTF8.GetBytes(s.Append("</g>\n</svg>\n").ToString());
    }

    /// <summary>La imagen tal cual, salvo que sea enorme (la foto aérea de un plano): muchos programas no abren un SVG con un dato de más de 10 MB.</summary>
    private static (byte[] Data, bool Jpeg) Light(PdfiumImage image)
    {
        byte[] data = image.Jpeg ?? PageLayout.Png(image.Pixels!);
        if (data.Length < 3_000_000) return (data, image.Jpeg is not null);
        using (var peek = SKCodec.Create(new SKMemoryStream(data))) if (peek is null || (long)peek.Info.Width * peek.Info.Height > 60_000_000) return (data, image.Jpeg is not null);
        using SKBitmap? big = SKBitmap.Decode(data);
        if (big is null) return (data, image.Jpeg is not null);
        bool clear = false;
        if (image.Jpeg is null) for (int y = 0; y < big.Height && !clear; y += 7) for (int x = 0; x < big.Width; x += 7) if (big.GetPixel(x, y).Alpha < 250) { clear = true; break; }
        for (int side = 3000; ; side = side * 2 / 3)
        {
            double k = Math.Min(1, side / (double)Math.Max(big.Width, big.Height));
            using SKBitmap small = big.Resize(new SKImageInfo(Math.Max(1, (int)(big.Width * k)), Math.Max(1, (int)(big.Height * k))), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            using SKData made = small.Encode(clear ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 85);
            if (made.Size < 3_000_000 || side < 400) return (made.ToArray(), !clear);
        }
    }
}

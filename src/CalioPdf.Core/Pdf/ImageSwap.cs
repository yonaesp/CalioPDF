using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Parsing;
using KillerPdf.Engine.Writing;
using SkiaSharp;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Pdf;

/// <summary>Cambia una imagen de la página por otra, en su mismo hueco y sin deformarla.</summary>
public static class ImageSwap
{
    /// <summary><paramref name="jpeg"/>: el fichero original si ya es un JPG derecho; entra sin volver a comprimirlo.</summary>
    public static byte[] Replace(byte[] source, PageObject target, SKBitmap picture, byte[]? jpeg = null)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        using PdfiumDocument before = PdfiumDocument.Open(source);
        PageNode page = Pages(document)[target.PageIndex];
        PdfContentInstruction[] content = [.. new PdfPageContentReader(document).ReadInstructions(target.PageIndex)];
        List<(int Index, int Type)> draws = PageSurgeon.Draws(document, target.PageIndex, content);
        var objects = before.GetObjects(target.PageIndex).Where(o => o.Type is 3 or 5).ToList();
        if (draws.Count != objects.Count || draws.Where((d, i) => d.Type != objects[i].Type).Any() || target.Order >= draws.Count || draws[target.Order].Type != 3)
            throw new NotSupportedException(T("no se puede saber qué orden dibuja esta imagen."));
        int at = draws[target.Order].Index;

        Affine ctm = Affine.Identity;
        var open = new Stack<Affine>();
        foreach (PdfContentInstruction ins in content.Take(at))
        {
            if (ins.Operator == "q") open.Push(ctm);
            else if (ins.Operator == "Q" && open.Count > 0) ctm = open.Pop();
            else if (ins.Operator == "cm" && ins.Operands.Count == 6)
                ctm = new Affine(Number(ins.Operands[0]), Number(ins.Operands[1]), Number(ins.Operands[2]), Number(ins.Operands[3]), Number(ins.Operands[4]), Number(ins.Operands[5])).Then(ctm);
        }
        // El hueco mide lo que miden los lados de la imagen vieja, aunque esté girada.
        double w = Math.Sqrt(ctm.A * ctm.A + ctm.B * ctm.B), h = Math.Sqrt(ctm.C * ctm.C + ctm.D * ctm.D);
        if (w < 0.01 || h < 0.01) throw new NotSupportedException(T("la imagen no tiene tamaño en la página."));
        double hole = w / h, own = picture.Width / (double)picture.Height;
        double sx = own < hole ? own / hole : 1, sy = own < hole ? 1 : hole / own;
        // Una matriz del revés quiere decir que la imagen vieja estaba guardada boca abajo: la nueva no lo está.
        bool flipped = ctm.A * ctm.D - ctm.B * ctm.C < 0;
        Affine fit = new(sx, 0, 0, flipped ? -sy : sy, (1 - sx) / 2, flipped ? (1 + sy) / 2 : (1 - sy) / 2);

        var update = new PdfIncrementalUpdateBuilder(document);
        var named = Get(document, page.Resources, "XObject") as PdfDictionary;
        int number = 1;
        while (named is not null && Get(document, named, $"EPimagen{number}") is not null) number++;
        string name = $"EPimagen{number}";
        PdfContentInstruction Op(string op, params PdfObject[] operands) => new(op, 0, operands);
        PdfContentInstruction[] changed = [.. content.Take(at), Op("q"), Op("cm", R(fit.A), R(fit.B), R(fit.C), R(fit.D), R(fit.E), R(fit.F)), Op("Do", N(name)), Op("Q"), .. content.Skip(at + 1)];
        update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Contents", update.AddObject(Deflate(PdfContentStreamWriter.Write(changed)))),
            // La vieja se va también de los recursos: si no, seguiría entera dentro del fichero.
            ("Resources", With(page.Resources, ("XObject", With((Without(document, page.Resources, NoLongerDrawn(content, changed)) is { } fewer ? Get(document, fewer, "XObject") as PdfDictionary : named) ?? Dict(),
                (name, Add(update, picture, jpeg))))))));
        HandDown(document, update, page);
        byte[] result = update.Build();

        using PdfiumDocument after = PdfiumDocument.Open(result);
        PdfContentBounds b = target.Bounds;
        if (PageCheck.Compare(before, after, target.PageIndex, [new(b.Left - 2, b.Bottom - 2, b.Right + 2, b.Top + 2)]).OutsideRatio > 0.0004)
            throw new NotSupportedException(T("cambiaría otra parte de la página, así que se deja como estaba."));
        return result;
    }

    private static PdfObject Add(PdfIncrementalUpdateBuilder update, SKBitmap picture, byte[]? jpeg)
    {
        PdfStream Stream(byte[] data, string filter, string space, int width, int height, PdfObject? mask) => new(Dict([("Type", N("XObject")), ("Subtype", N("Image")), ("Width", new PdfInteger(width)), ("Height", new PdfInteger(height)),
            ("BitsPerComponent", new PdfInteger(8)), ("ColorSpace", N(space)), ("Filter", N(filter)), .. mask is null ? Array.Empty<(string, PdfObject)>() : [("SMask", mask)]]), data);
        if (jpeg is not null && Frame(jpeg) is (var jw, var jh, 1 or 3) and var frame) return update.AddObject(Stream(jpeg, "DCTDecode", frame.Item3 == 1 ? "DeviceGray" : "DeviceRGB", jw, jh, null));
        int w = picture.Width, h = picture.Height;
        var rgb = new byte[w * h * 3];
        var alpha = new byte[w * h];
        bool clear = false;
        using (var plain = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul)))
        {
            using (SKPixmap from = picture.PeekPixels()) if (!from.ReadPixels(plain.Info, plain.GetPixels(), plain.RowBytes)) throw new InvalidDataException(T("no se puede leer la imagen."));
            ReadOnlySpan<byte> px = plain.GetPixelSpan();
            for (int i = 0; i < w * h; i++)
            {
                (rgb[3 * i], rgb[3 * i + 1], rgb[3 * i + 2], alpha[i]) = (px[4 * i], px[4 * i + 1], px[4 * i + 2], px[4 * i + 3]);
                clear |= alpha[i] < 255;
            }
        }
        byte[] exact = Zip(rgb);
        PdfObject? mask = clear ? update.AddObject(Stream(Zip(alpha), "FlateDecode", "DeviceGray", w, h, null)) : null;
        // Una foto que no viene en JPG ocupa muchísimo sin pérdida.
        byte[] small = exact.Length > 400_000 ? Raster.EncodeJpeg(rgb, w, h, 3, 92) : exact;
        return update.AddObject(small.Length * 4 < exact.Length ? Stream(small, "DCTDecode", "DeviceRGB", w, h, mask) : Stream(exact, "FlateDecode", "DeviceRGB", w, h, mask));
    }

    private static byte[] Zip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(output, System.IO.Compression.CompressionLevel.Optimal, true)) zlib.Write(data);
        return output.ToArray();
    }

    /// <summary>Ancho, alto y canales de un JPG, leídos de su cabecera.</summary>
    private static (int Width, int Height, int Channels)? Frame(byte[] jpeg)
    {
        for (int i = 2; i + 9 < jpeg.Length && jpeg[i] == 0xFF;)
        {
            int marker = jpeg[i + 1];
            if (marker == 0xFF) { i++; continue; }
            if (marker is >= 0xC0 and <= 0xC2) return (jpeg[i + 7] << 8 | jpeg[i + 8], jpeg[i + 5] << 8 | jpeg[i + 6], jpeg[i + 9]);
            i += 2 + (jpeg[i + 2] << 8 | jpeg[i + 3]);
        }
        return null;
    }
}

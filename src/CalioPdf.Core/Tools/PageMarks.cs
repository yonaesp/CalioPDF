using System.Globalization;
using System.Text;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Parsing;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Tools;

/// <summary>Lo que se pone en muchas páginas y no es del texto: marca de agua, fondo, encabezado, numeración. Va entre
/// <c>/Artifact … BDC</c> y <c>EMC</c> con nuestra señal, para poder cambiarlo o quitarlo aunque después se edite el texto y todo el
/// contenido quede en un solo trozo.</summary>
public static class PageMarks
{
    private const string Key = "EditorPDF";

    /// <summary>Un dibujo para una página: <paramref name="Width"/>×<paramref name="Height"/> es la página tal como se ve, ya girada.</summary>
    public sealed record Drawing(int PageIndex, double Width, double Height, PdfContentStreamBuilder Content);

    /// <summary>El tamaño de cada página tal como se ve.</summary>
    public static IReadOnlyList<(double Width, double Height)> Sizes(PdfDocument document) =>
        [.. PdfPageInformation.Read(document).Select(p => p.Rotation % 180 == 0 ? (p.Width, p.Height) : (p.Height, p.Width))];

    public static byte[] Apply(byte[] source, string kind, IReadOnlyList<Drawing> drawings, bool behind, bool replace = true)
    {
        if (replace) source = Remove(source, kind).Bytes;
        if (drawings.Count == 0) return source;
        PdfDocument document = TextEditService.OpenDocument(source);
        // Los dibujos se hacen en un PDF aparte y se traen como un grupo de dibujo (Form XObject) cada uno.
        var donor = new PdfDocumentBuilder();
        foreach (Drawing d in drawings) donor.AddPage(d.Width, d.Height, d.Content);
        return Place(document, PdfDocument.Open(donor.Build()), [.. drawings.Select((d, i) => (d.PageIndex, i))], kind, behind, _ => Affine.Identity);
    }

    /// <summary>Pone páginas de otro PDF encima o debajo de las de este. <paramref name="fit"/> recibe el índice en <paramref name="pages"/> y dice cómo
    /// se coloca la página de origen (en puntos, tal como se ve) sobre la de destino.</summary>
    public static byte[] Place(PdfDocument document, PdfDocument donor, IReadOnlyList<(int Page, int Source)> pages, string kind, bool behind, Func<int, Affine> fit)
    {
        IReadOnlyList<PageNode> own = Pages(document), theirs = Pages(donor);
        IReadOnlyList<PdfPageInformation> info = PdfPageInformation.Read(document), sourceInfo = PdfPageInformation.Read(donor);
        var update = new PdfIncrementalUpdateBuilder(document);
        var copied = new Dictionary<int, PdfIndirectReference>();
        var forms = new Dictionary<int, PdfIndirectReference>();
        var reader = new PdfPageContentReader(donor);
        foreach (var group in pages.Select((p, i) => (p.Page, p.Source, Index: i)).GroupBy(p => p.Page))
        {
            PageNode page = own[group.Key];
            var (x, y, w, h, rotation) = Box(document, page, info[group.Key]);
            var xobjects = (Get(document, page.Resources, "XObject") as PdfDictionary ?? new PdfDictionary([])).ToDictionary(p => p.Key, p => p.Value);
            var draw = new StringBuilder();
            int number = 1;
            foreach (var item in group)
            {
                if (!forms.TryGetValue(item.Source, out PdfIndirectReference? form))
                {
                    PageNode from = theirs[item.Source];
                    var b = Box(donor, from, sourceInfo[item.Source]);
                    // El grupo mide lo que se ve de la página, con el origen en su esquina y ya derecha.
                    Affine upright = Affine.Translate(-b.X, -b.Y).Then(Upright(b.W, b.H, b.Rotation));
                    byte[] content = PdfContentStreamWriter.Write([.. reader.ReadInstructions(item.Source)]);
                    forms[item.Source] = form = update.AddObject(Deflate(content, ("Type", N("XObject")), ("Subtype", N("Form")),
                        ("BBox", Numbers(b.X, b.Y, b.X + b.W, b.Y + b.H)), ("Matrix", Numbers(upright.A, upright.B, upright.C, upright.D, upright.E, upright.F)),
                        ("Resources", Copy(donor, from.Resources, update, copied))));
                }
                while (xobjects.ContainsKey(N($"EPmarca{number}"))) number++;
                xobjects[N($"EPmarca{number}")] = form;
                // De «como se ve» a las coordenadas de la página.
                Affine m = fit(item.Index).Then(Upright(w, h, rotation).Inverse()).Then(Affine.Translate(x, y));
                draw.Append(CultureInfo.InvariantCulture, $"/Artifact <</Type/Pagination/{Key} ({kind})>> BDC\nq {m.A:0.######} {m.B:0.######} {m.C:0.######} {m.D:0.######} {m.E:0.####} {m.F:0.####} cm /EPmarca{number} Do Q\nEMC\n");
            }
            PdfObject[] old = page.Dictionary.TryGetValue(N("Contents"), out PdfObject? contents)
                ? Resolve(document, contents) is PdfArray many ? [.. many] : [contents] : [];
            PdfObject Part(string text) => update.AddObject(Deflate(Encoding.Latin1.GetBytes(text)));
            PdfObject[] parts = behind ? [Part(draw.ToString()), .. old] : [Part("q\n"), .. old, Part("\nQ\n" + draw)];
            update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Contents", new PdfArray(parts)),
                ("Resources", With(page.Resources, ("XObject", new PdfDictionary(xobjects))))));
        }
        return update.Build();
    }

    private static (double X, double Y, double W, double H, int Rotation) Box(PdfDocument document, PageNode page, PdfPageInformation info)
    {
        double[]? box = Inherited("CropBox") ?? Inherited("MediaBox");
        double[]? media = Inherited("MediaBox");
        if (box is not { Length: 4 }) return (0, 0, info.Width, info.Height, info.Rotation);
        (double l, double b, double r, double t) = (Math.Min(box[0], box[2]), Math.Min(box[1], box[3]), Math.Max(box[0], box[2]), Math.Max(box[1], box[3]));
        if (media is { Length: 4 })
            (l, b, r, t) = (Math.Max(l, Math.Min(media[0], media[2])), Math.Max(b, Math.Min(media[1], media[3])), Math.Min(r, Math.Max(media[0], media[2])), Math.Min(t, Math.Max(media[1], media[3])));
        return (l, b, r - l, t - b, info.Rotation);

        double[]? Inherited(string key)
        {
            PdfDictionary? node = page.Dictionary;
            for (int depth = 0; node is not null && depth < 64; depth++)
            {
                if (NumberArray(document, Get(document, node, key)) is { Length: 4 } found) return found;
                node = Get(document, node, "Parent") as PdfDictionary;
            }
            return null;
        }
    }

    /// <summary>Lleva una página de w×h sin girar a como se ve, con el origen abajo a la izquierda.</summary>
    internal static Affine Upright(double w, double h, int rotation) => ((rotation % 360 + 360) % 360) switch
    {
        90 => new(0, -1, 1, 0, 0, w),
        180 => new(-1, 0, 0, -1, w, h),
        270 => new(0, 1, -1, 0, h, 0),
        _ => Affine.Identity
    };

    /// <summary>Copia un objeto de otro documento con todo aquello a lo que apunta. No sigue hacia arriba (<c>Parent</c>).</summary>
    internal static PdfObject Copy(PdfDocument from, PdfObject value, PdfIncrementalUpdateBuilder update, Dictionary<int, PdfIndirectReference> copied)
    {
        Limits.Deep();
        switch (value)
        {
            case PdfIndirectReference reference:
                if (copied.TryGetValue(reference.ObjectNumber, out PdfIndirectReference? known)) return known;
                PdfObject target = Resolve(from, reference);
                if (target is PdfDictionary page && Get(from, page, "Type") is PdfName type && type.ValueAsLatin1() is ("Page" or "Pages")) return PdfNull.Instance;
                PdfIndirectReference slot = copied[reference.ObjectNumber] = update.ReserveObject();
                update.SetObject(slot, Copy(from, target, update, copied));
                return slot;
            case PdfDictionary dictionary:
                return new PdfDictionary(dictionary.Where(p => p.Key.ValueAsLatin1() is not "Parent").Select(p => new KeyValuePair<PdfName, PdfObject>(p.Key, Copy(from, p.Value, update, copied))));
            case PdfArray array: return new PdfArray(array.Select(v => Copy(from, v, update, copied)));
            case PdfStream stream: return new PdfStream((PdfDictionary)Copy(from, stream.Dictionary, update, copied), stream.EncodedData.Span);
            default: return value;
        }
    }

    /// <summary>Qué clases de marcas nuestras lleva el documento.</summary>
    public static IReadOnlyList<string> Kinds(byte[] source)
    {
        if (source.AsSpan().IndexOf("EPmarca"u8) < 0 && source.AsSpan().IndexOf("ObjStm"u8) < 0) return [];
        PdfDocument document = TextEditService.OpenDocument(source);
        var reader = new PdfPageContentReader(document);
        var found = new HashSet<string>();
        for (int i = 0; i < Pages(document).Count; i++)
            foreach (PdfContentInstruction ins in reader.ReadInstructions(i))
                if (KindOf(ins) is { } kind) found.Add(kind);
        return [.. found];
    }

    private static string? KindOf(PdfContentInstruction ins) => ins.Operator == "BDC" && ins.Operands.Count == 2 && ins.Operands[1] is PdfDictionary d
        && d.TryGetValue(N(Key), out PdfObject? value) ? ReadText(value) : null;

    /// <summary>Quita nuestras marcas de una clase, o todas.</summary>
    public static (byte[] Bytes, int Pages) Remove(byte[] source, string? kind = null)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        var reader = new PdfPageContentReader(document);
        IReadOnlyList<PageNode> pages = Pages(document);
        PdfIncrementalUpdateBuilder? update = null;
        int changed = 0;
        for (int i = 0; i < pages.Count; i++)
        {
            if (Get(document, pages[i].Resources, "XObject") is not PdfDictionary x || !x.Any(p => p.Key.ValueAsLatin1().StartsWith("EPmarca", StringComparison.Ordinal))) continue;
            var kept = new List<PdfContentInstruction>();
            int skip = 0;
            bool removed = false;
            foreach (PdfContentInstruction ins in reader.ReadInstructions(i))
            {
                if (skip > 0)
                {
                    if (ins.Operator is "BDC" or "BMC") skip++;
                    else if (ins.Operator == "EMC") skip--;
                    continue;
                }
                if (KindOf(ins) is { } own && (kind is null || own == kind)) { skip = 1; removed = true; continue; }
                kept.Add(ins);
            }
            if (!removed) continue;
            changed++;
            update ??= new PdfIncrementalUpdateBuilder(document);
            var used = kept.Where(k => k.Operator == "Do" && k.Operands.Count == 1).Select(k => ((PdfName)k.Operands[0]).ValueAsLatin1()).ToHashSet();
            var left = new PdfDictionary(x.Where(p => !p.Key.ValueAsLatin1().StartsWith("EPmarca", StringComparison.Ordinal) || used.Contains(p.Key.ValueAsLatin1())));
            update.ReplaceObject(pages[i].Reference.ObjectNumber, With(pages[i].Dictionary, ("Contents", update.AddObject(Deflate(PdfContentStreamWriter.Write(kept)))),
                ("Resources", With(pages[i].Resources, ("XObject", left)))));
        }
        return (update?.Build() ?? source, changed);
    }
}

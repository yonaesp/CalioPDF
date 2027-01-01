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

/// <summary>Dónde se ve una marca.</summary>
public enum MarkSeen { Always, Screen, Print }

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

    public static byte[] Apply(byte[] source, string kind, IReadOnlyList<Drawing> drawings, bool behind, bool replace = true, MarkSeen seen = MarkSeen.Always)
    {
        if (replace) source = Remove(source, kind).Bytes;
        if (drawings.Count == 0) return source;
        PdfDocument document = TextEditService.OpenDocument(source);
        // Los dibujos se hacen en un PDF aparte y se traen como un grupo de dibujo (Form XObject) cada uno.
        var donor = new PdfDocumentBuilder();
        foreach (Drawing d in drawings) donor.AddPage(d.Width, d.Height, d.Content);
        return Place(document, PdfDocument.Open(donor.Build()), [.. drawings.Select((d, i) => (d.PageIndex, i))], kind, behind, _ => Affine.Identity, seen: seen);
    }

    /// <summary>Pone páginas de otro PDF encima o debajo de las de este. <paramref name="fit"/> recibe el índice en <paramref name="pages"/> y dice cómo
    /// se coloca la página de origen (en puntos, tal como se ve) sobre la de destino.</summary>
    /// <param name="opacity">De 0 a 1, para la página traída como un todo.</param>
    /// <param name="seen">Solo en la pantalla o solo en el papel: va en una capa que lo dice.</param>
    public static byte[] Place(PdfDocument document, PdfDocument donor, IReadOnlyList<(int Page, int Source)> pages, string kind, bool behind, Func<int, Affine> fit, double opacity = 1, MarkSeen seen = MarkSeen.Always)
    {
        IReadOnlyList<PageNode> own = Pages(document), theirs = Pages(donor);
        IReadOnlyList<PdfPageInformation> info = PdfPageInformation.Read(document), sourceInfo = PdfPageInformation.Read(donor);
        var update = new PdfIncrementalUpdateBuilder(document);
        var copied = new Dictionary<int, PdfIndirectReference>();
        var forms = new Dictionary<int, PdfIndirectReference>();
        var reader = new PdfPageContentReader(donor);
        PdfIndirectReference? layer = seen == MarkSeen.Always ? null : AddLayer(document, update, kind, seen);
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
                    form = Form(donor, reader, theirs[item.Source], sourceInfo[item.Source], item.Source, update, copied, whole: opacity < 1);
                    if (opacity < 1 || layer is not null) form = Wrapped(update, form, Sizes(sourceInfo[item.Source]), opacity, layer);
                    forms[item.Source] = form;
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

    /// <summary>Una página de otro PDF como grupo de dibujo: mide lo que se ve de ella, con el origen en su esquina de abajo a la izquierda y ya derecha.</summary>
    /// <param name="whole">Para hacerla transparente como un todo: si no, donde se pisan dos cosas se vería la de debajo.</param>
    internal static PdfIndirectReference Form(PdfDocument donor, PdfPageContentReader reader, PageNode from, PdfPageInformation info, int index, PdfIncrementalUpdateBuilder update, Dictionary<int, PdfIndirectReference> copied, bool whole = false)
    {
        var b = Box(donor, from, info);
        Affine upright = Affine.Translate(-b.X, -b.Y).Then(Upright(b.W, b.H, b.Rotation));
        byte[] content = PdfContentStreamWriter.Write([.. reader.ReadInstructions(index)]);
        (string, PdfObject)[] group = whole ? [("Group", Dict(("S", N("Transparency")), ("I", new PdfBoolean(true))))] : [];
        return update.AddObject(Deflate(content, [("Type", N("XObject")), ("Subtype", N("Form")),
            ("BBox", Numbers(b.X, b.Y, b.X + b.W, b.Y + b.H)), ("Matrix", Numbers(upright.A, upright.B, upright.C, upright.D, upright.E, upright.F)),
            ("Resources", Copy(donor, from.Resources, update, copied)), .. group]));
    }

    private static (double Width, double Height) Sizes(PdfPageInformation p) => p.Rotation % 180 == 0 ? (p.Width, p.Height) : (p.Height, p.Width);

    /// <summary>El mismo dibujo dentro de otro que le pone la transparencia y la capa: así no hay que tocar nada más de la página.</summary>
    private static PdfIndirectReference Wrapped(PdfIncrementalUpdateBuilder update, PdfIndirectReference form, (double Width, double Height) size, double opacity, PdfIndirectReference? layer)
    {
        (string, PdfObject)[] when = layer is null ? [] : [("OC", layer)];
        return update.AddObject(Deflate("/G gs /F Do"u8, [("Type", N("XObject")), ("Subtype", N("Form")), ("BBox", Numbers(0, 0, size.Width, size.Height)), .. when,
            ("Resources", Dict(("XObject", Dict(("F", form))), ("ExtGState", Dict(("G", Dict(("ca", new PdfReal(opacity)), ("CA", new PdfReal(opacity))))))))]));
    }

    /// <summary>Una capa que se ve solo en la pantalla o solo en el papel. Lo dice ella misma (<c>Usage</c>) y también la lista del documento, que es lo que mira Acrobat.</summary>
    private static PdfIndirectReference AddLayer(PdfDocument document, PdfIncrementalUpdateBuilder update, string kind, MarkSeen seen)
    {
        PdfName On(bool on) => N(on ? "ON" : "OFF");
        PdfIndirectReference layer = update.AddObject(Dict(("Type", N("OCG")), ("Name", Text(seen == MarkSeen.Print ? T("Solo al imprimir") : T("Solo en la pantalla"))), (Key, Text(kind)),
            ("Usage", Dict(("View", Dict(("ViewState", On(seen == MarkSeen.Screen)))), ("Print", Dict(("PrintState", On(seen == MarkSeen.Print))))))));
        var rootAt = (PdfIndirectReference)document.Trailer[N("Root")];
        var root = (PdfDictionary)Resolve(document, rootAt);
        PdfDictionary all = Get(document, root, "OCProperties") as PdfDictionary ?? Dict(), view = Get(document, all, "D") as PdfDictionary ?? Dict();
        PdfArray Plus(PdfDictionary of, string key, params PdfObject[] more) => new([.. Get(document, of, key) as PdfArray ?? new PdfArray([]), .. more]);
        PdfDictionary When(string name) => Dict(("Event", N(name)), ("Category", new PdfArray([N(name)])), ("OCGs", new PdfArray([layer])));
        view = With(view, ("Order", Plus(view, "Order", layer)), ("AS", Plus(view, "AS", When("View"), When("Print"))), (seen == MarkSeen.Print ? "OFF" : "ON", Plus(view, seen == MarkSeen.Print ? "OFF" : "ON", layer)));
        SetLayers(update, rootAt, root, With(all, ("OCGs", Plus(all, "OCGs", layer)), ("D", view)));
        return layer;
    }

    private static void SetLayers(PdfIncrementalUpdateBuilder update, PdfIndirectReference rootAt, PdfDictionary root, PdfDictionary? all)
    {
        if (all is not null && root.TryGetValue(N("OCProperties"), out PdfObject? at) && at is PdfIndirectReference own) update.ReplaceObject(own.ObjectNumber, all);
        else update.ReplaceObject(rootAt.ObjectNumber, With(root, ("OCProperties", all)));
    }

    /// <summary>Al quitar la marca se quita también su capa de la lista: si no, quedaría una que no enseña nada.</summary>
    private static void RemoveLayers(PdfDocument document, PdfIncrementalUpdateBuilder update, string? kind)
    {
        var rootAt = (PdfIndirectReference)document.Trailer[N("Root")];
        var root = (PdfDictionary)Resolve(document, rootAt);
        if (Get(document, root, "OCProperties") is not PdfDictionary all || Get(document, all, "OCGs") is not PdfArray layers) return;
        HashSet<int> gone = [.. layers.OfType<PdfIndirectReference>().Where(r => Resolve(document, r) is PdfDictionary layer && ReadText(Get(document, layer, Key)) is { } own && (kind is null || own == kind)).Select(r => r.ObjectNumber)];
        if (gone.Count == 0) return;
        PdfArray? Left(PdfDictionary of, string key) => Get(document, of, key) is PdfArray list ? new PdfArray(list.Where(o => o is not PdfIndirectReference r || !gone.Contains(r.ObjectNumber))) : null;
        PdfArray left = Left(all, "OCGs")!;
        if (left.Count == 0) { SetLayers(update, rootAt, root, null); return; }
        PdfDictionary view = Get(document, all, "D") as PdfDictionary ?? Dict();
        PdfObject[] uses = [.. (Get(document, view, "AS") as PdfArray ?? new PdfArray([])).Select(u => Resolve(document, u) is PdfDictionary use && Left(use, "OCGs") is { } kept ? (kept.Count > 0 ? With(use, ("OCGs", kept)) : null) : u).OfType<PdfObject>()];
        view = With(view, ("Order", Left(view, "Order")), ("ON", Left(view, "ON")), ("OFF", Left(view, "OFF")), ("AS", uses.Length > 0 ? new PdfArray(uses) : null));
        SetLayers(update, rootAt, root, With(all, ("OCGs", left), ("D", view)));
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
        if (update is not null) RemoveLayers(document, update, kind);
        return (update?.Build() ?? source, changed);
    }
}

using System.Globalization;
using System.Text;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Filters;
using KillerPdf.Engine.Fonts;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Overlay;

/// <summary>Añade, cambia, mueve, borra y fija objetos. Cada uno es una anotación estándar con su dibujo dentro, así que se
/// ve igual en cualquier visor y Acrobat también lo puede mover.</summary>
public sealed partial class OverlayService(FontResolver fonts)
{
    private const string SpecKey = "EditorPDF";
    private const int MostItems = 100_000;
    private static readonly HashSet<string> Editable = ["Text", "FreeText", "Highlight", "Underline", "StrikeOut", "Squiggly", "Stamp", "Ink", "Square", "Circle", "Line", "Polygon", "PolyLine", "Caret", "FileAttachment"];

    public static IReadOnlyList<OverlayItem> Read(PdfDocument document)
    {
        var items = new List<OverlayItem>();
        IReadOnlyList<PageNode> pages = Pages(document);
        // La misma anotación puede estar nombrada miles de veces: se lee la primera. Y entre todas, con un tope: un fichero de unos KB llenaba la memoria al abrirlo.
        var seen = new HashSet<(int Page, int Number)>();
        long room = 200_000_000;
        var turns = new int?[pages.Count];
        for (int p = 0; p < pages.Count && items.Count < MostItems && room > 0; p++)
        {
            if (Get(document, pages[p].Dictionary, "Annots") is not PdfArray annots) continue;
            ILookup<int, CommentReply> replies = Replies(document, annots);
            for (int i = 0; i < annots.Count && items.Count < MostItems && room > 0; i++)
            {
                if (annots[i] is not PdfIndirectReference reference || !seen.Add((p, reference.ObjectNumber)) || Known(document, reference) is not { } a) continue;
                string subtype = (Get(document, a, "Subtype") as PdfName)?.ValueAsLatin1() ?? "";
                if (!Editable.Contains(subtype) || a.ContainsKey(N("IRT"))) continue;
                if (((int)Number(Get(document, a, "F")) & 2) != 0) continue; // oculta
                if (NumberArray(document, Get(document, a, "Rect")) is not { Length: 4 } r) continue;
                var item = new OverlayItem(p, i, reference.ObjectNumber, subtype,
                    new(Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Max(r[0], r[2]), Math.Max(r[1], r[3])),
                    OverlaySpec.FromJson(ReadText(Get(document, a, SpecKey))), Cut(ReadText(Get(document, a, "Contents")), 100_000),
                    Cut(ReadText(Get(document, a, "T")), 200), ReadDate(ReadText(Get(document, a, "M")))) { Replies = [.. replies[reference.ObjectNumber]] };
                room -= 200 + item.Contents.Length + item.Replies.Sum(r => 100L + r.Text.Length);
                // Un texto que no cabe entero no se ofrece para cambiarlo: al guardarlo se perdería lo que falta.
                if (item.Contents.Length == 100_000) item = item with { Spec = null, Foreign = true };
                else if (item.Spec is null) item = item with { Spec = Understand(document, a, subtype, item.Bounds, item.Contents), Foreign = true };
                if (item is { Foreign: false, Spec: { Turn: null } old } && (old.Strokes ?? old.Holes) is not null) item = item with { Spec = old with { Turn = DrawnTurn(document, a) } };
                if (item.Spec is { Turn: not null } made) item = item with { Spec = made.Framed(turns[p] ??= TurnOf(document, pages[p])) };
                // La descripción que se le puso por ser un PDF etiquetado no es un comentario.
                items.Add(item.Spec is { Text: "" } && item.Contents == item.Label ? item with { Contents = "" } : item);
            }
        }
        return items;
    }

    /// <summary>Una anotación, o null si no se puede leer: una mal escrita (la de una firma dañada, por ejemplo) no puede dejar sin las demás.</summary>
    private static PdfDictionary? Known(PdfDocument document, PdfIndirectReference reference)
    {
        try { return Resolve(document, reference) as PdfDictionary; }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return null; }
    }

    /// <summary>Los cuartos de vuelta con que se ve una página.</summary>
    internal static int TurnOf(PdfDocument document, PageNode page) =>
        Inherited(document, page.Dictionary, "Rotate") is { } rotate && NumberArray(document, new PdfArray([rotate])) is [var angle] && Math.Abs(angle) < 1e6 ? (((int)Math.Round(angle / 90)) % 4 + 4) % 4 : 0;

    /// <summary>El giro de la página al hacer una marca de antes de la 1.5.0, que no lo apuntaba: su dibujo empieza girándose.</summary>
    internal static int? DrawnTurn(PdfDocument document, PdfDictionary annotation)
    {
        if (Get(document, annotation, "AP") is not PdfDictionary looks || Get(document, looks, "N") is not PdfStream { EncodedData.Length: < 4000 } look) return null;
        string start;
        try { byte[] all = PdfStreamDecoder.Decode(look); start = Encoding.Latin1.GetString(all, 0, Math.Min(200, all.Length)); }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or FormatException) { return null; }
        string[] words = start.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words is ["q", var a, var b, var c, _, _, _, "cm", ..] ? (a, b, c) switch { ("0", "1", "-1") => 1, ("-1", "0", "0") => 2, ("0", "-1", "1") => 3, _ => 0 } : 0;
    }

    private static string Cut(string? text, int most) => text is null ? "" : text.Length <= most ? text : text[..most];

    /// <summary>Añade un objeto. <paramref name="box"/> va en el espacio de usuario PDF; <paramref name="image"/>, solo para
    /// imágenes. <paramref name="replaces"/> es el objeto que sustituye, y conserva su puesto.</summary>
    public byte[] Add(byte[] source, int pageIndex, int rotation, PdfContentBounds box, OverlaySpec spec, PdfImage? image = null,
        string? author = null, OverlayItem? replaces = null)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        if (replaces is not null) replaces = Here(document, replaces);
        spec = spec with { Turn = rotation & 3 };
        bool side = rotation % 2 != 0;
        double w = Math.Max(1, side ? box.Height : box.Width), h = Math.Max(1, side ? box.Width : box.Height);
        PdfContentStreamBuilder inner = Draw(spec, w, h, box, image);
        var content = new PdfContentStreamBuilder().SaveState();
        // La página girada se ve derecha, pero su contenido va tumbado: el dibujo se gira al revés.
        if (rotation == 1) content.Transform(0, 1, -1, 0, h, 0);
        else if (rotation == 2) content.Transform(-1, 0, 0, -1, w, h);
        else if (rotation == 3) content.Transform(0, -1, 1, 0, 0, w);
        content.DrawForm(new PdfFormXObject(w, h, inner), 0, 0).RestoreState();
        double bw = Math.Max(1, box.Width), bh = Math.Max(1, box.Height);
        // Un PDF etiquetado (los de Word lo son) exige que todo objeto diga qué es, para los lectores de pantalla.
        bool tagged = Get(document, document.Trailer, "Root") is PdfDictionary root && Get(document, root, "StructTreeRoot") is not null;
        string contents = tagged && string.IsNullOrWhiteSpace(spec.Text) ? new OverlayItem(0, 0, 0, "", box, spec, "", "", null).Label : spec.Text;
        document = PdfDocument.Open(AnnotationAdder.Add(document, [pageIndex], d =>
        {
            var editor = new PdfIncrementalAnnotationEditor(d);
            editor.AddStamp(pageIndex, box.Left, box.Bottom, bw, bh, new PdfFormXObject(bw, bh, content), contents,
                new PdfAnnotationMetadata { Author = author, ModificationDate = DateTimeOffset.Now, CreationDate = DateTimeOffset.Now });
            return editor.Build();
        }));

        // El motor la añade como sello al final: aquí se le pone su tipo de verdad, su ficha y su puesto.
        PageNode page = Pages(document)[pageIndex];
        var annots = ((PdfArray)Get(document, page.Dictionary, "Annots")!).ToList();
        var added = (PdfIndirectReference)annots[^1];
        var update = new PdfIncrementalUpdateBuilder(document);
        update.ReplaceObject(added.ObjectNumber, Describe((PdfDictionary)Resolve(document, added), spec, box));
        if (replaces is not null)
        {
            annots.RemoveAt(annots.Count - 1);
            PointRepliesTo(document, update, annots, replaces.ObjectNumber, added);
            int at = annots.FindIndex(a => a is PdfIndirectReference r && r.ObjectNumber == replaces.ObjectNumber);
            if (at >= 0) annots[at] = added; else annots.Add(added);
            update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Annots", new PdfArray(annots))));
            Forget(document, update, [replaces.ObjectNumber]);
        }
        return update.Build();
    }

    /// <summary>Lo lleva a otra caja: si solo se mueve, o si se estira (imagen, firma), no se vuelve a dibujar.</summary>
    public byte[] Move(byte[] source, OverlayItem item, int rotation, PdfContentBounds to)
    {
        bool resized = Math.Abs(to.Width - item.Bounds.Width) > 0.01 || Math.Abs(to.Height - item.Bounds.Height) > 0.01;
        if (resized && item.Spec is { Stretches: false } spec) return Add(source, item.PageIndex, rotation, to, spec, null, item.Author, item);
        PdfDocument document = TextEditService.OpenDocument(source);
        item = Here(document, item);
        var annotation = (PdfDictionary)Resolve(document, document.Resolve(item.ObjectNumber));
        return new PdfIncrementalUpdateBuilder(document).ReplaceObject(item.ObjectNumber, Relocate(document, annotation, item, to)).Build();
    }

    private static PdfDictionary Relocate(PdfDocument document, PdfDictionary annotation, OverlayItem item, PdfContentBounds to)
    {
        Affine move = Affine.Fit(item.Bounds, to);
        PdfDictionary moved = With(annotation, ("Rect", Numbers(to.Left, to.Bottom, to.Right, to.Top)));
        foreach (string key in new[] { "QuadPoints", "L", "Vertices", "CL" })
            if (NumberArray(document, Get(document, annotation, key)) is { } points) moved = With(moved, (key, Numbers(MapPoints(points, move))));
        if (Get(document, annotation, "InkList") is PdfArray ink)
            moved = With(moved, ("InkList", new PdfArray(ink.Select(s => (PdfObject)Numbers(MapPoints(NumberArray(document, Resolve(document, s)) ?? [], move))))));
        if (item.Spec is { Quads: { } quads } marked)
            moved = With(moved, (SpecKey, PdfAccess.Text((marked with { Quads = [.. quads.Select(q => MapPoints(q, move))] }).ToJson())));
        return moved;
    }

    /// <summary>Cambia solo la ficha (la partida, el precio) de varios objetos: su dibujo es el mismo y no se rehace.</summary>
    public static byte[] SetSpecs(byte[] source, IReadOnlyList<(OverlayItem Item, OverlaySpec Spec)> changes)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        var update = new PdfIncrementalUpdateBuilder(document);
        foreach (var (item, spec) in changes)
        {
            int number = Here(document, item).ObjectNumber;
            update.ReplaceObject(number, With((PdfDictionary)Resolve(document, document.Resolve(number)), (SpecKey, PdfAccess.Text(spec.ToJson()))));
        }
        return update.Build();
    }

    private static double[] MapPoints(double[] points, Affine move)
    {
        var result = new double[points.Length];
        for (int i = 0; i + 1 < points.Length; i += 2) (result[i], result[i + 1]) = move.Map(points[i], points[i + 1]);
        return result;
    }

    /// <summary>Otra copia del objeto, desplazada, en la misma página o en otra.</summary>
    /// <param name="seed">Un texto distinto en cada uso: lo que iba agrupado forma otro grupo.</param>
    public static byte[] Duplicate(byte[] source, OverlayItem item, int toPage, double dx, double dy, string? seed = null)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        item = Here(document, item);
        var annotation = (PdfDictionary)Resolve(document, document.Resolve(item.ObjectNumber));
        PdfContentBounds b = item.Bounds;
        PageNode page = Pages(document)[toPage];
        PdfDictionary copy = Relocate(document, With(annotation, ("NM", null), ("Popup", null), ("StructParent", null), ("P", page.Reference)), item,
            new PdfContentBounds(b.Left + dx, b.Bottom + dy, b.Right + dx, b.Top + dy));
        copy = Regrouped(copy, item, seed);
        var update = new PdfIncrementalUpdateBuilder(document);
        PdfIndirectReference added = update.AddObject(copy);
        PdfArray annots = Get(document, page.Dictionary, "Annots") as PdfArray ?? new PdfArray([]);
        update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Annots", new PdfArray(annots.Append(added)))));
        return update.Build();
    }

    /// <summary>Trae objetos de otro documento, o de una versión anterior de este, con sus fuentes e imágenes. Los enlaces a una página de allí no se traen.</summary>
    public static byte[] Bring(byte[] target, byte[] source, IReadOnlyList<OverlayItem> items, int toPage, double dx, double dy, string? seed = null)
    {
        PdfDocument from = TextEditService.OpenDocument(source), document = TextEditService.OpenDocument(target);
        PageNode page = Pages(document)[toPage];
        var update = new PdfIncrementalUpdateBuilder(document);
        var copied = new Dictionary<int, PdfIndirectReference>();
        PdfObject[] added = [.. items.Select(asked =>
        {
            OverlayItem item = Here(from, asked);
            var annotation = (PdfDictionary)Resolve(from, from.Resolve(item.ObjectNumber));
            PdfContentBounds b = item.Bounds;
            PdfDictionary moved = Relocate(from, With(annotation, ("NM", null), ("Popup", null), ("IRT", null), ("StructParent", null), ("P", null), ("OC", null), ("Dest", null)), item, new PdfContentBounds(b.Left + dx, b.Bottom + dy, b.Right + dx, b.Top + dy));
            return update.AddObject(With((PdfDictionary)CalioPdf.Core.Tools.PageMarks.Copy(from, Regrouped(moved, item, seed), update, copied), ("P", page.Reference)));
        })];
        PdfArray annots = Get(document, page.Dictionary, "Annots") as PdfArray ?? new PdfArray([]);
        update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Annots", new PdfArray(annots.Concat(added)))));
        return update.Build();
    }

    /// <summary>El mismo objeto en este documento. Al repetir un cambio sobre otra versión (<c>TextHistory</c>), el objeto puede tener
    /// otro número: se reconoce por su tipo y su sitio.</summary>
    private static OverlayItem Here(PdfDocument document, OverlayItem item)
    {
        PageNode page = Pages(document)[item.PageIndex];
        var annots = (Get(document, page.Dictionary, "Annots") as PdfArray ?? new PdfArray([])).OfType<PdfIndirectReference>().ToList();
        bool Is(PdfIndirectReference r) => Resolve(document, r) is PdfDictionary a && (Get(document, a, "Subtype") as PdfName)?.ValueAsLatin1() == item.Subtype
            && NumberArray(document, Get(document, a, "Rect")) is { Length: 4 } box
            && Math.Abs(Math.Min(box[0], box[2]) - item.Bounds.Left) < 0.1 && Math.Abs(Math.Min(box[1], box[3]) - item.Bounds.Bottom) < 0.1
            && Math.Abs(Math.Max(box[0], box[2]) - item.Bounds.Right) < 0.1 && Math.Abs(Math.Max(box[1], box[3]) - item.Bounds.Top) < 0.1;
        if (annots.Any(r => r.ObjectNumber == item.ObjectNumber && Is(r))) return item;
        return annots.LastOrDefault(Is) is { } moved ? item with { ObjectNumber = moved.ObjectNumber } : item;
    }

    public static byte[] Delete(byte[] source, IReadOnlyCollection<OverlayItem> items)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        items = [.. items.Select(i => Here(document, i))];
        var update = new PdfIncrementalUpdateBuilder(document);
        RemoveFromPages(document, update, items, page => page.Dictionary);
        return update.Build();
    }

    /// <summary>Quita anotaciones por su puesto en la lista de su página, sin mirar las demás. La que también esté en otra página se queda allí.</summary>
    internal static byte[] RemoveAt(PdfDocument document, IReadOnlyCollection<(int Page, int Index)> places)
    {
        IReadOnlyList<PageNode> pages = Pages(document);
        var gone = places.ToHashSet();
        List<List<PdfObject>> all = [.. pages.Select(p => (Get(document, p.Dictionary, "Annots") as PdfArray)?.ToList() ?? [])];
        List<List<PdfObject>> left = [.. all.Select((list, p) => list.Where((_, i) => !gone.Contains((p, i))).ToList())];
        var kept = left.SelectMany(l => l).OfType<PdfIndirectReference>().Select(r => r.ObjectNumber).ToHashSet();
        var update = new PdfIncrementalUpdateBuilder(document);
        foreach (int p in places.Select(l => l.Page).Distinct())
            update.ReplaceObject(pages[p].Reference.ObjectNumber, With(pages[p].Dictionary, ("Annots", left[p].Count == 0 ? null : new PdfArray(left[p]))));
        Forget(document, update, [.. gone.Select(l => all[l.Page][l.Index]).OfType<PdfIndirectReference>().Select(r => r.ObjectNumber).Where(n => !kept.Contains(n)).Distinct()]);
        return update.Build();
    }

    private static void RemoveFromPages(PdfDocument document, PdfIncrementalUpdateBuilder update, IReadOnlyCollection<OverlayItem> items,
        Func<PageNode, PdfDictionary> dictionary)
    {
        IReadOnlyList<PageNode> pages = Pages(document);
        foreach (var group in items.GroupBy(i => i.PageIndex))
        {
            PageNode page = pages[group.Key];
            var gone = group.Select(i => i.ObjectNumber).ToHashSet();
            // Se van también sus ventanas emergentes y sus respuestas.
            var annots = ((PdfArray)Get(document, page.Dictionary, "Annots")!).ToList();
            bool Linked(PdfObject a, string key) => Resolve(document, a) is PdfDictionary d && d.TryGetValue(N(key), out PdfObject? v)
                && v is PdfIndirectReference r && gone.Contains(r.ObjectNumber);
            foreach (PdfIndirectReference r in annots.OfType<PdfIndirectReference>().ToList())
                if (Linked(r, "Parent") || Linked(r, "IRT")) gone.Add(r.ObjectNumber);
            annots.RemoveAll(a => a is PdfIndirectReference r && gone.Contains(r.ObjectNumber));
            update.ReplaceObject(page.Reference.ObjectNumber, With(dictionary(page), ("Annots", annots.Count == 0 ? null : new PdfArray(annots))));
            Forget(document, update, gone);
        }
    }

    /// <summary>Libera las anotaciones y las quita también del árbol de etiquetas. Si quedara ahí la referencia a un objeto que ya
    /// no existe, el PDF no se podría reescribir limpio al guardar.</summary>
    private static void Forget(PdfDocument document, PdfIncrementalUpdateBuilder update, IReadOnlyCollection<int> numbers)
    {
        PdfObject? parents = Get(document, document.Trailer, "Root") is PdfDictionary root && Get(document, root, "StructTreeRoot") is PdfDictionary tree
            ? Get(document, tree, "ParentTree") : null;
        foreach (int number in numbers)
        {
            if (parents is PdfDictionary numberTree && Resolve(document, document.Resolve(number)) is PdfDictionary annotation
                && Get(document, annotation, "StructParent") is PdfInteger key
                && InNumberTree(document, numberTree, key.Value) is PdfIndirectReference element && Resolve(document, element) is PdfDictionary tag)
            {
                bool Points(PdfObject k) => Resolve(document, k) is PdfDictionary d && d.TryGetValue(N("Obj"), out PdfObject? o)
                    && o is PdfIndirectReference r && r.ObjectNumber == number;
                PdfObject? kids = Get(document, tag, "K");
                PdfObject[] left = kids is PdfArray many ? [.. many.Where(k => !Points(k))] : kids is null || Points(kids) ? [] : [kids];
                update.ReplaceObject(element.ObjectNumber, left.Length > 0 ? With(tag, ("K", new PdfArray(left)))
                    : With(tag, ("K", null), ("Alt", null), ("S", N("NonStruct"))));
            }
            update.FreeObject(number);
        }
    }

    private static PdfObject? InNumberTree(PdfDocument document, PdfDictionary node, long key, HashSet<PdfDictionary>? seen = null)
    {
        // Un árbol que se repite a sí mismo no acabaría nunca, y uno de miles de niveles agotaría la pila.
        Limits.Deep();
        if (!(seen ??= []).Add(node) || seen.Count > 100_000) return null;
        if (Get(document, node, "Nums") is PdfArray pairs)
            for (int i = 0; i + 1 < pairs.Count; i += 2)
                if (Resolve(document, pairs[i]) is PdfInteger k && k.Value == key) return pairs[i + 1];
        if (Get(document, node, "Kids") is PdfArray kids)
            foreach (PdfObject kid in kids)
                if (Resolve(document, kid) is PdfDictionary child && InNumberTree(document, child, key, seen) is { } found) return found;
        return null;
    }

    /// <summary>Las que traen su dibujo, que son las que se pueden fijar a la página.</summary>
    public static IReadOnlyList<OverlayItem> WithDrawing(byte[] source, IReadOnlyList<OverlayItem> items)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        var good = new List<OverlayItem>();
        foreach (OverlayItem item in items)
            try
            {
                if (Resolve(document, document.Resolve(Here(document, item).ObjectNumber)) is PdfDictionary annotation && Get(document, annotation, "AP") is PdfDictionary ap
                    && ap.TryGetValue(N("N"), out PdfObject? normal) && normal is PdfIndirectReference reference && Resolve(document, reference) is PdfStream) good.Add(item);
            }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { }
        return good;
    }

    /// <summary>Pasa el dibujo de los objetos a la propia página y quita las anotaciones: ya no se pueden mover.</summary>
    public static byte[] Flatten(byte[] source, IReadOnlyCollection<OverlayItem> items)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        items = [.. items.Select(i => Here(document, i))];
        var update = new PdfIncrementalUpdateBuilder(document);
        RemoveFromPages(document, update, items, page =>
        {
            int pageIndex = items.First(i => Pages(document)[i.PageIndex].Reference.ObjectNumber == page.Reference.ObjectNumber).PageIndex;
            var xobjects = (Get(document, page.Resources, "XObject") as PdfDictionary ?? new PdfDictionary([])).ToDictionary(p => p.Key, p => p.Value);
            var draw = new StringBuilder("Q\n");
            int number = 1;
            foreach (OverlayItem item in items.Where(i => i.PageIndex == pageIndex).OrderBy(i => i.Index))
            {
                var annotation = (PdfDictionary)Resolve(document, document.Resolve(item.ObjectNumber));
                if (Get(document, annotation, "AP") is not PdfDictionary ap || !ap.TryGetValue(N("N"), out PdfObject? normal)
                    || normal is not PdfIndirectReference reference || Resolve(document, reference) is not PdfStream form)
                    throw new NotSupportedException(T("este objeto no trae su dibujo y no se puede fijar."));
                double[] b = NumberArray(document, Get(document, form.Dictionary, "BBox")) is { Length: 4 } drawn ? drawn : [0, 0, item.Bounds.Width, item.Bounds.Height];
                double[] m = NumberArray(document, Get(document, form.Dictionary, "Matrix")) is { Length: 6 } own ? own : [1, 0, 0, 1, 0, 0];
                var matrix = new Affine(m[0], m[1], m[2], m[3], m[4], m[5]);
                var corners = new[] { matrix.Map(b[0], b[1]), matrix.Map(b[2], b[1]), matrix.Map(b[0], b[3]), matrix.Map(b[2], b[3]) };
                Affine fit = Affine.Fit(new(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y)), item.Bounds);
                while (xobjects.ContainsKey(N($"EPfijo{number}"))) number++;
                xobjects[N($"EPfijo{number}")] = reference;
                draw.Append(CultureInfo.InvariantCulture, $"q {fit.A:0.#####} 0 0 {fit.D:0.#####} {fit.E:0.###} {fit.F:0.###} cm /EPfijo{number} Do Q\n");
            }
            PdfObject[] old = page.Dictionary.TryGetValue(N("Contents"), out PdfObject? contents)
                ? Resolve(document, contents) is PdfArray many ? [.. many] : [contents] : [];
            PdfIndirectReference open = update.AddObject(Deflate("q\n"u8)), close = update.AddObject(Deflate(Encoding.ASCII.GetBytes(draw.ToString())));
            return With(page.Dictionary, ("Contents", new PdfArray([open, .. old, close])),
                ("Resources", With(page.Resources, ("XObject", new PdfDictionary(xobjects)))));
        });
        return update.Build();
    }

    // ───────────────────────── Dibujo ─────────────────────────

    private static PdfDictionary Describe(PdfDictionary stamp, OverlaySpec spec, PdfContentBounds box)
    {
        PdfRgbColor c = Rgb(spec.Color);
        PdfArray color = Numbers(c.Red, c.Green, c.Blue);
        PdfDictionary d = With(stamp, (SpecKey, PdfAccess.Text(spec.ToJson())), ("CA", R(spec.Opacity)));
        // La ficha va como se ve la página; lo que leen los demás programas, sobre el papel.
        spec = spec.Framed(0);
        PdfDictionary border = BorderOf(spec);
        PdfArray? fill = spec.Fill is { } f ? Numbers(Rgb(f).Red, Rgb(f).Green, Rgb(f).Blue) : null;
        (double X, double Y) At(double x, double y) => (box.Left + x * box.Width, box.Top - y * box.Height);
        switch (spec.Kind)
        {
            case OverlayKind.Text:
                string rgb = string.Create(CultureInfo.InvariantCulture, $"{c.Red:0.###} {c.Green:0.###} {c.Blue:0.###}");
                return With(d, ("Subtype", N("FreeText")), ("Name", null), ("C", fill), ("Q", new PdfInteger((int)spec.Align)),
                    ("DA", new PdfString(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{rgb} rg /Helv {spec.Size:0.##} Tf")), PdfStringForm.Literal)),
                    ("BS", Dict(("W", new PdfInteger(0)))));
            case OverlayKind.Rectangle or OverlayKind.Ellipse:
                return With(d, ("Subtype", N(spec.Kind == OverlayKind.Rectangle ? "Square" : "Circle")), ("Name", null), ("C", color), ("IC", fill), ("BS", border));
            case OverlayKind.Line or OverlayKind.Arrow when spec.Strokes is [{ Length: >= 4 } s, ..]:
                var (x0, y0) = At(s[0], s[1]);
                var (x1, y1) = At(s[2], s[3]);
                return With(d, ("Subtype", N("Line")), ("Name", null), ("C", color), ("BS", border), ("L", Numbers(x0, y0, x1, y1)),
                    ("LE", EndsOf(spec)));
            case OverlayKind.Ink when spec.Strokes is { } strokes:
                return With(d, ("Subtype", N("Ink")), ("Name", null), ("C", color), ("BS", border), ("InkList", new PdfArray(strokes.Select(stroke =>
                    (PdfObject)Numbers([.. Enumerable.Range(0, stroke.Length / 2).SelectMany(i => { var (x, y) = At(stroke[2 * i], stroke[2 * i + 1]); return new[] { x, y }; })])))));
            case OverlayKind.Highlight or OverlayKind.Underline or OverlayKind.StrikeOut or OverlayKind.Squiggly when spec.Quads is { } quads:
                return With(d, ("Subtype", N(spec.Kind.ToString())), ("Name", null), ("C", color),
                    ("QuadPoints", Numbers([.. quads.SelectMany(q => new[] { q[0], q[3], q[2], q[3], q[0], q[1], q[2], q[1] })])));
            case OverlayKind.Note:
                // Que no se gire ni crezca con el zoom, como las notas de Acrobat.
                return With(d, ("Subtype", N("Text")), ("Name", N("Comment")), ("C", color), ("F", new PdfInteger(4 | 8 | 16)));
            case OverlayKind.Polygon or OverlayKind.PolyLine or OverlayKind.Cloud or OverlayKind.Callout or OverlayKind.Distance or OverlayKind.Perimeter or OverlayKind.Area or OverlayKind.Angle or OverlayKind.Circle:
                return DescribeShape(d, spec, color, fill, border, At);
            default:
                return With(d, ("Name", N(spec.Kind == OverlayKind.Signature ? "Firma" : "Image")));
        }
    }

    public static PdfRgbColor Rgb(string hex)
    {
        int v = hex.Length == 7 && int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
        return new PdfRgbColor((v >> 16 & 255) / 255.0, (v >> 8 & 255) / 255.0, (v & 255) / 255.0);
    }

    private PdfContentStreamBuilder Draw(OverlaySpec spec, double w, double h, PdfContentBounds box, PdfImage? image)
    {
        var c = new PdfContentStreamBuilder().SaveState();
        PdfRgbColor color = Rgb(spec.Color);
        c.SetStrokeRgb(color.Red, color.Green, color.Blue).SetFillRgb(color.Red, color.Green, color.Blue).SetLineWidth(Math.Max(0.1, spec.Stroke));
        if (spec.Kind == OverlayKind.Highlight) c.SetGraphicsState(new PdfGraphicsState(spec.Opacity, spec.Opacity, PdfBlendMode.Multiply));
        else if (spec.Opacity < 1) c.SetOpacity(spec.Opacity);
        double inset = spec.Stroke / 2;
        switch (spec.Kind)
        {
            case OverlayKind.Text or OverlayKind.Stamp: DrawText(c, spec, w, h, color); break;
            case OverlayKind.Seal: DrawSeal(c, spec, w, h, image); break;
            case OverlayKind.Image when image is not null && spec.Text.Length > 0: DrawCaptioned(c, spec, image, w, h); break;
            case OverlayKind.Number: DrawNumber(c, spec, w, h, color); break;
            case OverlayKind.Image: c.DrawImage(image ?? throw new ArgumentNullException(nameof(image)), 0, 0, w, h); break;
            case OverlayKind.Signature when image is not null: c.DrawImage(image, 0, 0, w, h); break;
            case OverlayKind.Rectangle or OverlayKind.Ellipse:
                if (spec.Fill is { } fill) { PdfRgbColor f = Rgb(fill); c.SetFillRgb(f.Red, f.Green, f.Blue); }
                Paint(c, spec, () =>
                {
                    if (spec.Kind == OverlayKind.Rectangle) c.Rectangle(inset, inset, Math.Max(0.1, w - spec.Stroke), Math.Max(0.1, h - spec.Stroke));
                    else Oval(c, w / 2, h / 2, Math.Max(0.1, w / 2 - inset), Math.Max(0.1, h / 2 - inset));
                }, w, h);
                break;
            case OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Ink or OverlayKind.Signature:
                if (spec.Path is { } path) DrawPath(c, path, w, h);
                foreach (double[] s in spec.Strokes ?? []) DrawStroke(c, spec, s, w, h);
                break;
            case OverlayKind.Check or OverlayKind.Cross or OverlayKind.Dot: DrawMark(c, spec.Kind, 0, 0, w, h, spec.Stroke); break;
            case OverlayKind.Highlight:
                foreach (double[] q in spec.Quads ?? []) c.Rectangle(q[0] - box.Left, q[1] - box.Bottom, q[2] - q[0], q[3] - q[1]).Fill();
                break;
            case OverlayKind.Underline or OverlayKind.StrikeOut:
                foreach (double[] q in spec.Quads ?? [])
                {
                    double height = q[3] - q[1], y = q[1] - box.Bottom + height * (spec.Kind == OverlayKind.Underline ? 0.1 : 0.42);
                    c.SetLineWidth(Math.Max(0.5, height * 0.07)).MoveTo(q[0] - box.Left, y).LineTo(q[2] - box.Left, y).Stroke();
                }
                break;
            case OverlayKind.Squiggly:
                foreach (double[] q in spec.Quads ?? []) DrawSquiggle(c, q[0] - box.Left, q[2] - box.Left, q[1] - box.Bottom, q[3] - q[1], Math.Clamp(MostWaves / spec.Quads!.Length, 1, 3000));
                break;
            case OverlayKind.Polygon or OverlayKind.PolyLine or OverlayKind.Cloud or OverlayKind.Distance or OverlayKind.Perimeter or OverlayKind.Area or OverlayKind.Angle or OverlayKind.Count or OverlayKind.Circle:
                DrawShape(c, spec, w, h);
                break;
            case OverlayKind.Callout: DrawCallout(c, spec, w, h, color); break;
            case OverlayKind.Attachment: DrawClip(c, w, h); break;
            case OverlayKind.Note:
                c.SetLineWidth(w * 0.05).SetStrokeRgb(0.35, 0.28, 0).SetLineJoin(PdfLineJoin.Round)
                    .MoveTo(w * 0.08, h * 0.92).LineTo(w * 0.92, h * 0.92).LineTo(w * 0.92, h * 0.3).LineTo(w * 0.5, h * 0.3)
                    .LineTo(w * 0.28, h * 0.08).LineTo(w * 0.28, h * 0.3).LineTo(w * 0.08, h * 0.3).CloseFillAndStroke();
                foreach (double y in new[] { 0.74, 0.6, 0.46 }) c.MoveTo(w * 0.24, h * y).LineTo(w * 0.76, h * y).Stroke();
                break;
        }
        return c.RestoreState();
    }

    private static void Oval(PdfContentStreamBuilder c, double cx, double cy, double rx, double ry)
    {
        const double k = 0.5522847498;
        c.MoveTo(cx + rx, cy).CurveTo(cx + rx, cy + ry * k, cx + rx * k, cy + ry, cx, cy + ry)
            .CurveTo(cx - rx * k, cy + ry, cx - rx, cy + ry * k, cx - rx, cy)
            .CurveTo(cx - rx, cy - ry * k, cx - rx * k, cy - ry, cx, cy - ry)
            .CurveTo(cx + rx * k, cy - ry, cx + rx, cy - ry * k, cx + rx, cy).ClosePath();
    }

    private static void DrawStroke(PdfContentStreamBuilder c, OverlaySpec spec, double[] s, double w, double h)
    {
        int n = s.Length / 2;
        if (n == 0) return;
        double X(int i) => s[2 * i] * w;
        double Y(int i) => h - s[2 * i + 1] * h;
        c.SetLineWidth(Math.Max(0.1, spec.Stroke)).SetLineCap(PdfLineCap.Round).SetLineJoin(PdfLineJoin.Round);
        if (n == 1) { Oval(c, X(0), Y(0), spec.Stroke / 2, spec.Stroke / 2); c.Fill(); return; }
        if (spec.Kind is OverlayKind.Line or OverlayKind.Arrow) { DrawLine(c, spec, [(X(0), Y(0)), (X(1), Y(1))]); return; }
        StartDash(c, spec);
        c.MoveTo(X(0), Y(0));
        if (n == 2 || spec.IsLine) c.LineTo(X(1), Y(1));
        else
        {
            // Curva suave por los puntos medios: el trazo del ratón no sale a picos.
            for (int i = 1; i < n - 1; i++)
            {
                double mx = (X(i) + X(i + 1)) / 2, my = (Y(i) + Y(i + 1)) / 2;
                double px = i == 1 ? X(0) : (X(i - 1) + X(i)) / 2, py = i == 1 ? Y(0) : (Y(i - 1) + Y(i)) / 2;
                c.CurveTo(px + 2.0 / 3 * (X(i) - px), py + 2.0 / 3 * (Y(i) - py), mx + 2.0 / 3 * (X(i) - mx), my + 2.0 / 3 * (Y(i) - my), mx, my);
            }
            c.LineTo(X(n - 1), Y(n - 1));
        }
        c.Stroke();
        StopDash(c, spec);
    }

    private static void DrawPath(PdfContentStreamBuilder c, string path, double w, double h)
    {
        string[] t = path.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int i = 0;
        double X() => double.Parse(t[i++], CultureInfo.InvariantCulture) * w;
        double Y() => h - double.Parse(t[i++], CultureInfo.InvariantCulture) * h;
        while (i < t.Length)
            switch (t[i++])
            {
                case "M": c.MoveTo(X(), Y()); break;
                case "L": c.LineTo(X(), Y()); break;
                case "C": c.CurveTo(X(), Y(), X(), Y(), X(), Y()); break;
                case "Z": c.ClosePath(); break;
            }
        c.Fill();
    }

    // ───────────────────────── Texto ─────────────────────────

    public const double LineHeight = 1.2, Padding = 2;

    internal TrueTypeFont FontFor(OverlaySpec spec)
    {
        string text = spec.Text.Replace("\n", " ") + " ", flat = TextMarks.Flattened(text);
        return (fonts.Find(spec.Family, spec.Bold, spec.Italic, text)
            ?? (flat != text ? fonts.Find(spec.Family, spec.Bold, spec.Italic, flat) : null)
            ?? fonts.Resolve(new FontRequest(spec.Family, spec.Bold, spec.Italic, flat), null)
            ?? throw new NotSupportedException(T("no hay ninguna fuente que pueda escribir este texto."))).Font;
    }

    /// <summary>Lo que ocupa un texto: el alto para un ancho dado o, sin ancho, el justo para no partir líneas.</summary>
    public (double Width, double Height) Measure(OverlaySpec spec, double? width = null)
    {
        TrueTypeFont font = FontFor(spec);
        var lines = Wrap(font, spec, width is { } w ? w - 2 * Padding : double.MaxValue);
        bool drawn = TextMarks.Drawn(font, spec.Text);
        return (width ?? lines.Max(l => l.Indent + Width(font, l.Text, spec.Size, drawn)) + 2 * Padding + 0.5, lines.Count * LineOf(spec) + 2 * Padding);
    }

    /// <summary>De una línea a la siguiente, en puntos.</summary>
    public static double LineOf(OverlaySpec spec) => spec.Size * LineHeight * (spec.Kind == OverlayKind.Text ? spec.Leading ?? 1 : 1);

    internal static double Width(TrueTypeFont font, string text, double size, bool drawn = false) =>
        text.EnumerateRunes().Sum(r => TextMarks.Units(font, r, drawn)) * size / font.UnitsPerEm;

    /// <summary>Las líneas que salen, y lo que se mete cada una: lo que sigue a una viñeta cae debajo de su texto, no de la viñeta.</summary>
    private static List<(string Text, double Indent)> Wrap(TrueTypeFont font, OverlaySpec spec, double width)
    {
        var lines = new List<(string Text, double Indent)>();
        bool drawn = TextMarks.Drawn(font, spec.Text);
        long hang = 0, left = 0;
        long Units(string s) => s.EnumerateRunes().Sum(r => TextMarks.Units(font, r, drawn));
        bool Over(long u) => (u + left) * spec.Size / font.UnitsPerEm > width;
        void Put(string line) { lines.Add((line, left * spec.Size / font.UnitsPerEm)); left = hang; }
        long space = Units(" ");
        foreach (string paragraph in spec.Text.Replace("\r\n", "\n").Split('\n'))
        {
            // El ancho se lleva sumado, en unidades de la fuente: volver a medir la línea a cada paso, con un texto largo, no acaba.
            var line = new StringBuilder();
            long units = 0;
            (hang, left) = (0, 0);
            if (spec is { Kind: OverlayKind.Text, Align: TextAlign.Left } && TextMarks.Prefix(paragraph) is > 0 and int prefix && Units(paragraph[..prefix]) is var bullet && bullet * spec.Size / font.UnitsPerEm < width / 2) hang = bullet;
            foreach (string word in paragraph.Split(' '))
            {
                long own = Units(word);
                if (line.Length > 0 && Over(units + space + own)) { Put(line.ToString()); line.Clear().Append(word); units = own; }
                else
                {
                    if (line.Length > 0) { line.Append(' '); units += space; }
                    line.Append(word);
                    units += own;
                }
                if (line.Length < 2 || !Over(units)) continue;
                // Una palabra que no cabe ni sola: se parte por donde quepa, sin separar las dos mitades de un emoji.
                string all = line.ToString();
                int start = 0;
                while (all.Length - start > 1 && Over(units))
                {
                    int end = start;
                    long part = 0;
                    while (end < all.Length)
                    {
                        Rune.DecodeFromUtf16(all.AsSpan(end), out Rune rune, out int used);
                        long one = TextMarks.Units(font, rune, drawn);
                        if (end > start && Over(part + one)) break;
                        part += one;
                        end += used;
                    }
                    if (end >= all.Length) break;
                    Put(all[start..end]);
                    units -= part;
                    start = end;
                }
                line.Clear().Append(all, start, all.Length - start);
            }
            Put(line.ToString());
        }
        return lines;
    }

    private void DrawText(PdfContentStreamBuilder c, OverlaySpec spec, double w, double h, PdfRgbColor color)
    {
        if (spec.Kind == OverlayKind.Stamp && spec.Text.Contains('\n')) { DrawStamp(c, spec, w, h); return; }
        TrueTypeFont font = FontFor(spec);
        double size = spec.Size, padding = Padding;
        bool drawn = TextMarks.Drawn(font, spec.Text);
        List<(string Text, double Indent)> lines;
        if (spec.Kind == OverlayKind.Stamp)
        {
            // El sello llena su caja: marco redondeado y el texto, tan grande como quepa.
            double line = Math.Max(1, h * 0.05);
            c.SetLineWidth(line).RoundedRectangle(line / 2, line / 2, w - line, h - line, Math.Min(w, h) * 0.16).Stroke();
            lines = [.. spec.Text.Split('\n').Select(l => (l, 0.0))];
            padding = h * 0.14;
            size = Math.Min((w - 2 * padding) / lines.Max(l => Math.Max(0.01, Width(font, l.Text, 1, drawn))), (h - 2 * padding) / (lines.Count * LineHeight));
        }
        else
        {
            if (spec.Fill is { } fill)
            {
                PdfRgbColor f = Rgb(fill);
                c.SetFillRgb(f.Red, f.Green, f.Blue).Rectangle(0, 0, w, h).Fill().SetFillRgb(color.Red, color.Green, color.Blue);
            }
            lines = Wrap(font, spec, w - 2 * padding + 0.6);
        }
        double top = spec.Kind == OverlayKind.Stamp ? (h + lines.Count * size * LineHeight) / 2 : h - padding;
        double ascent = font.Ascender / (double)font.UnitsPerEm, descent = -font.Descender / (double)font.UnitsPerEm;
        double lead = (LineHeight - (ascent + descent)) / 2, step = spec.Kind == OverlayKind.Stamp ? size * LineHeight : LineOf(spec);
        // El aire que da o quita el interlineado se reparte arriba y abajo de cada línea, como al escribirlo.
        double extra = (step - size * LineHeight) / 2;
        TextAlign align = spec.Kind == OverlayKind.Stamp ? TextAlign.Center : spec.Align;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Text.Trim().Length == 0) continue;
            double width = Width(font, lines[i].Text, size, drawn);
            double x = align == TextAlign.Center ? (w - width) / 2 : align == TextAlign.Right ? w - padding - width : padding + lines[i].Indent;
            double y = top - i * step - extra - (lead + ascent) * size, at = x;
            foreach (var (piece, part, rise) in TextMarks.Pieces(lines[i].Text, drawn))
            {
                c.BeginText().SetFont(font, size * part).MoveText(at, y + rise * size).ShowUnicodeText(piece).EndText();
                at += Width(font, piece, size * part);
            }
            if (spec.Underlined) c.SetLineWidth(size * 0.06).MoveTo(x, y - size * 0.12).LineTo(x + width, y - size * 0.12).Stroke();
        }
    }

    /// <summary>El sello de la firma con certificado: a la izquierda, la firma manuscrita si la hay; a la derecha, los datos.</summary>
    private void DrawSeal(PdfContentStreamBuilder c, OverlaySpec spec, double w, double h, PdfImage? image)
    {
        c.SetFillRgb(1, 1, 1).SetStrokeRgb(0.55, 0.6, 0.68).SetLineWidth(0.7).Rectangle(0.35, 0.35, w - 0.7, h - 0.7).FillAndStroke();
        double left = 0;
        if (image is not null || spec.Path is not null || spec.Strokes is not null)
        {
            left = w * 0.42;
            double pad = h * 0.08, aw = left - 2 * pad, ah = h - 2 * pad;
            c.SaveState().Transform(1, 0, 0, 1, pad, pad);
            PdfRgbColor ink = Rgb(spec.Color);
            c.SetStrokeRgb(ink.Red, ink.Green, ink.Blue).SetFillRgb(ink.Red, ink.Green, ink.Blue);
            if (image is not null)
            {
                double fit = Math.Min(aw / image.Width, ah / image.Height);
                c.DrawImage(image, (aw - image.Width * fit) / 2, (ah - image.Height * fit) / 2, image.Width * fit, image.Height * fit);
            }
            if (spec.Path is { } path) DrawPath(c, path, aw, ah);
            foreach (double[] s in spec.Strokes ?? []) DrawStroke(c, spec with { Kind = OverlayKind.Ink }, s, aw, ah);
            c.RestoreState();
        }
        OverlaySpec label = spec with { Family = "Arial", Bold = false, Italic = false };
        TrueTypeFont font = FontFor(label);
        const double pad2 = 5;
        double room = w - left - 2 * pad2, size = 11;
        List<(string Text, double Indent)> lines;
        // La letra más grande con la que caben todas las líneas.
        do { size -= 0.25; lines = Wrap(font, label with { Size = size }, room); }
        while (size > 3 && lines.Count * size * LineHeight > h - 2 * pad2);
        double top = (h + lines.Count * size * LineHeight) / 2;
        c.SetFillRgb(0.1, 0.1, 0.12);
        for (int i = 0; i < lines.Count; i++)
            if (lines[i].Text.Trim().Length > 0)
                c.BeginText().SetFont(font, size).MoveText(left + pad2 + lines[i].Indent, top - i * size * LineHeight - size * 0.95).ShowUnicodeText(lines[i].Text).EndText();
    }

    public static DateTimeOffset? ReadDate(string? value)
    {
        if (value is null) return null;
        string digits = new([.. value.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit)]);
        return DateTime.TryParseExact(digits.PadRight(14, '0')[..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTime d) ? d : null;
    }
}

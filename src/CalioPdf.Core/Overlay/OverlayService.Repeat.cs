using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Overlay;

/// <summary>La misma marca en otro sitio, en otras páginas o en otro documento. No se vuelve a dibujar: se copia lo que ya hay, con su imagen y su letra.</summary>
public sealed partial class OverlayService
{
    /// <summary>De la página de donde sale a donde va: cada punto, en el espacio de usuario de una y de la otra.</summary>
    /// <param name="Quarters">Lo que hay que girar el dibujo, en cuartos de vuelta a la izquierda, para que se vea igual en una página con otro giro.</param>
    private readonly record struct Carry(Affine Move, int Quarters);

    /// <summary>Lo que se ve desde la esquina de arriba a la izquierda de una página, llevado <paramref name="dx"/>, <paramref name="dy"/> puntos más allá en la otra.</summary>
    private static Carry CarryTo(PageGeometry from, PageGeometry to, double dx, double dy)
    {
        (double X, double Y) Map(double x, double y)
        {
            var (sx, sy) = from.ToDevice(x, y, 1);
            return to.ToUser(sx + dx, sy + dy, 1);
        }
        var o = Map(0, 0);
        var x1 = Map(1, 0);
        var y1 = Map(0, 1);
        return new(new Affine(x1.X - o.X, x1.Y - o.Y, y1.X - o.X, y1.Y - o.Y, o.X, o.Y), (to.Rotation - from.Rotation) & 3);
    }

    private static PdfContentBounds Moved(PdfContentBounds b, Affine move)
    {
        var (x0, y0) = move.Map(b.Left, b.Bottom);
        var (x1, y1) = move.Map(b.Right, b.Top);
        return new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
    }

    /// <summary>La caja de varios objetos tal como se ve, en puntos desde la esquina de arriba a la izquierda de la página.</summary>
    public static (double Left, double Top, double Right, double Bottom) SeenBox(IReadOnlyList<OverlayItem> items, PageGeometry page)
    {
        var corners = items.SelectMany(i => new[] { page.ToDevice(i.Bounds.Left, i.Bounds.Bottom, 1), page.ToDevice(i.Bounds.Right, i.Bounds.Top, 1) }).ToList();
        return (corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y));
    }

    /// <summary>Cuánto hay que correrlo para que quede en el mismo sitio de una página de otra medida: se cuenta desde el borde que tiene más cerca, y lo que está en medio sigue en medio.</summary>
    public static (double X, double Y) SamePlace((double Left, double Top, double Right, double Bottom) box, PageGeometry from, PageGeometry to)
    {
        static double Along(double start, double end, double before, double after)
        {
            double middle = (start + end) / 2;
            return Math.Abs(middle - before / 2) < before / 10 ? (after - before) / 2 : middle < before / 2 ? 0 : after - before;
        }
        return (Along(box.Left, box.Right, from.Displayed.Width, to.Displayed.Width), Along(box.Top, box.Bottom, from.Displayed.Height, to.Displayed.Height));
    }

    /// <summary>El grupo de una copia. Distinto del original y de las demás copias, y el mismo si el cambio se repite.</summary>
    private static string? NewGroup(string? group, string seed) => group is null ? null : (seed + "-" + group) is { Length: > 64 } far ? far[..64] : seed + "-" + group;

    private static PdfDictionary Regrouped(PdfDictionary annotation, OverlayItem item, string? seed) =>
        seed is not null && item is { Foreign: false, Spec: { Group: not null } spec } ? With(annotation, (SpecKey, PdfAccess.Text((spec with { Group = NewGroup(spec.Group, seed) }).ToJson()))) : annotation;

    /// <summary>La anotación, copiada a otro sitio: su caja, sus puntos, su ficha y, si la página está en otra postura, su dibujo girado.</summary>
    private static PdfDictionary Carried(PdfDocument document, PdfIncrementalUpdateBuilder update, OverlayItem item, Carry carry, string seed, Dictionary<(int Item, int Quarters), PdfObject> drawn)
    {
        var annotation = (PdfDictionary)Resolve(document, document.Resolve(item.ObjectNumber));
        PdfContentBounds to = Moved(item.Bounds, carry.Move);
        PdfDictionary made = With(annotation, ("NM", null), ("Popup", null), ("IRT", null), ("StructParent", null), ("Rect", Numbers(to.Left, to.Bottom, to.Right, to.Top)));
        foreach (string key in new[] { "QuadPoints", "L", "Vertices", "CL" })
            if (NumberArray(document, Get(document, annotation, key)) is { } points) made = With(made, (key, Numbers(MapPoints(points, carry.Move))));
        if (Get(document, annotation, "InkList") is PdfArray ink)
            made = With(made, ("InkList", new PdfArray(ink.Select(s => (PdfObject)Numbers(MapPoints(NumberArray(document, Resolve(document, s)) ?? [], carry.Move))))));
        // La ficha de otro programa se deduce al leerla: no se le pone una nuestra.
        if (item is { Spec: { } spec, Foreign: false })
            made = With(made, (SpecKey, PdfAccess.Text((spec with
            {
                Group = NewGroup(spec.Group, seed), Turn = spec.Turn is { } turn ? (turn + carry.Quarters) & 3 : null,
                Quads = spec.Quads is null ? null : [.. spec.Quads.Select(q => Moved(new(q[0], q[1], q[2], q[3]), carry.Move) is var b ? new[] { b.Left, b.Bottom, b.Right, b.Top } : q)]
            }).ToJson())));
        if (carry.Quarters == 0 || Get(document, annotation, "AP") is not PdfDictionary looks || Get(document, looks, "N") is not PdfStream look) return made;
        if (!drawn.TryGetValue((item.ObjectNumber, carry.Quarters), out PdfObject? turned))
        {
            double[] m = NumberArray(document, Get(document, look.Dictionary, "Matrix")) is { Length: 6 } own ? own : [1, 0, 0, 1, 0, 0];
            Affine turn = carry.Quarters switch { 1 => new(0, 1, -1, 0, 0, 0), 2 => new(-1, 0, 0, -1, 0, 0), _ => new(0, -1, 1, 0, 0, 0) };
            Affine all = new Affine(m[0], m[1], m[2], m[3], m[4], m[5]).Then(turn);
            drawn[(item.ObjectNumber, carry.Quarters)] = turned = update.AddObject(new PdfStream(With(look.Dictionary, ("Matrix", Numbers(all.A, all.B, all.C, all.D, all.E, all.F))), look.EncodedData.Span));
        }
        return With(made, ("AP", Dict(("N", turned))));
    }

    /// <summary>Las mismas marcas en otras páginas, en el mismo sitio de cada una.</summary>
    /// <param name="geometry">Cómo es cada página.</param>
    /// <param name="seed">Un texto distinto en cada uso, decidido antes: las copias de un grupo forman el suyo.</param>
    public static byte[] Repeat(byte[] source, IReadOnlyList<OverlayItem> items, IReadOnlyList<int> pages, Func<int, PageGeometry> geometry, string seed)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        IReadOnlyList<PageNode> nodes = Pages(document);
        pages = [.. pages.Distinct().Where(p => items.Count > 0 && p != items[0].PageIndex && p >= 0 && p < nodes.Count)];
        if (pages.Count == 0) return source;
        items = [.. items.Select(i => Here(document, i))];
        PageGeometry from = geometry(items[0].PageIndex);
        var box = SeenBox(items, from);
        var update = new PdfIncrementalUpdateBuilder(document);
        var drawn = new Dictionary<(int, int), PdfObject>();
        foreach (int p in pages)
        {
            PageGeometry to = geometry(p);
            var (dx, dy) = SamePlace(box, from, to);
            Carry carry = CarryTo(from, to, dx, dy);
            PdfObject[] added = [.. items.Select(i => (PdfObject)update.AddObject(With(Carried(document, update, i, carry, $"{seed}-{p + 1}", drawn), ("P", nodes[p].Reference))))];
            PdfArray annots = Get(document, nodes[p].Dictionary, "Annots") as PdfArray ?? new PdfArray([]);
            update.ReplaceObject(nodes[p].Reference.ObjectNumber, With(nodes[p].Dictionary, ("Annots", new PdfArray(annots.Concat(added)))));
        }
        return update.Build();
    }

    /// <summary>Las deja, en su propio documento, como tienen que quedar en la página de otro. Después las trae <see cref="Bring"/>.</summary>
    /// <param name="dx">Cuánto se corren, en puntos de lo que se ve.</param>
    internal static (byte[] Bytes, IReadOnlyList<OverlayItem> Items) Prepared(byte[] source, IReadOnlyList<OverlayItem> items, PageGeometry from, PageGeometry to, double dx, double dy, string seed)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        items = [.. items.Select(i => Here(document, i))];
        var update = new PdfIncrementalUpdateBuilder(document);
        var drawn = new Dictionary<(int, int), PdfObject>();
        Carry carry = CarryTo(from, to, dx, dy);
        foreach (OverlayItem item in items) update.ReplaceObject(item.ObjectNumber, Carried(document, update, item, carry, seed, drawn));
        return (update.Build(), [.. items.Select(i => i with { Bounds = Moved(i.Bounds, carry.Move) })]);
    }

    /// <summary>Cuánto se corre en el espacio de usuario lo que en la pantalla se corre <paramref name="dx"/>, <paramref name="dy"/>. Nada, si las páginas no tienen el mismo giro: entonces no basta con correrlo.</summary>
    public static (double X, double Y)? Shift(PageGeometry from, PageGeometry to, double dx, double dy) => CarryTo(from, to, dx, dy) is { Quarters: 0, Move: var move } ? (move.E, move.F) : null;

    /// <summary>Las trae de otro documento, o de una versión anterior de este, a una página que puede tener otro giro.</summary>
    public static byte[] Bring(byte[] target, byte[] source, IReadOnlyList<OverlayItem> items, int toPage, PageGeometry from, PageGeometry to, double dx, double dy, string seed)
    {
        if (Shift(from, to, dx, dy) is var (x, y)) return Bring(target, source, items, toPage, x, y, seed);
        var (ready, moved) = Prepared(source, items, from, to, dx, dy, seed);
        return Bring(target, ready, moved, toPage, 0, 0);
    }

    /// <summary>Pone el autor y la fecha a las últimas <paramref name="count"/> marcas de una página.</summary>
    internal static byte[] Sign(byte[] source, int page, int count, string author)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        if (Get(document, Pages(document)[page].Dictionary, "Annots") is not PdfArray annots) return source;
        var update = new PdfIncrementalUpdateBuilder(document);
        string now = DateTimeOffset.UtcNow.ToString("'D:'yyyyMMddHHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        foreach (PdfIndirectReference added in annots.TakeLast(count).OfType<PdfIndirectReference>())
            update.ReplaceObject(added.ObjectNumber, With((PdfDictionary)Resolve(document, added), ("T", author.Length > 0 ? PdfAccess.Text(author) : null), ("M", PdfAccess.Text(now)), ("CreationDate", PdfAccess.Text(now))));
        return update.Build();
    }

    /// <summary>Les pone el mismo grupo, o se lo quita. Solo a las nuestras: las de otro programa no tienen dónde apuntarlo.</summary>
    public static byte[] Group(byte[] source, IReadOnlyList<OverlayItem> items, string? name) =>
        SetSpecs(source, [.. items.Where(i => i is { Spec: not null, Foreign: false }).Select(i => (i, i.Spec! with { Group = name }))]);
}

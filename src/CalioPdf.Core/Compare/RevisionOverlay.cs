using System.Globalization;
using System.Text;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Compare;

/// <summary>Una hoja de la superposición: la antigua, la nueva, o las dos con cómo se encaja la primera sobre la segunda.</summary>
public sealed record OverlaySheet(int? Old, int? New, Affine Fit);

/// <summary>Dos revisiones de un plano, una encima de otra y cada una de un color. Va en vectores: un A0 no pierde las rayas finas. Cada hoja va en su grupo de transparencia, sobre blanco;
/// «Saturation» con un gris le quita el color y «Screen» cambia lo negro por el suyo, y los dos grupos se juntan en «Multiply». Así lo común sale casi negro.</summary>
public static class RevisionOverlay
{
    public static readonly (double R, double G, double B) Before = (0.90, 0.10, 0.10), After = (0, 0.62, 0.68);

    private const string OldName = "EPantes", NewName = "EPahora", Key = "EditorPDF";

    public static byte[] Build(byte[] old, byte[] now, IReadOnlyList<OverlaySheet> sheets)
    {
        PdfDocument before = TextEditService.OpenDocument(old), after = TextEditService.OpenDocument(now);
        IReadOnlyList<(double Width, double Height)> oldSizes = PageMarks.Sizes(before), newSizes = PageMarks.Sizes(after);
        var paper = new PdfDocumentBuilder();
        foreach (OverlaySheet s in sheets)
        {
            var (w, h) = s.New is { } n ? newSizes[n] : oldSizes[s.Old!.Value];
            paper.AddPage(w, h, new PdfContentStreamBuilder().SetFillGray(1).Rectangle(0, 0, w, h).Fill());
        }
        PdfDocument made = PdfDocument.Open(paper.Build());
        IReadOnlyList<PageNode> pages = Pages(made);
        var update = new PdfIncrementalUpdateBuilder(made);
        var was = new Donor(before, update);
        var it = new Donor(after, update);
        PdfIndirectReference Layer(string name) => update.AddObject(Dict(("Type", N("OCG")), ("Name", Text(name))));
        PdfIndirectReference oldLayer = Layer(T("Antes")), newLayer = Layer(T("Ahora"));
        for (int i = 0; i < sheets.Count; i++)
        {
            OverlaySheet s = sheets[i];
            var (w, h) = s.New is { } n ? newSizes[n] : oldSizes[s.Old!.Value];
            var objects = new List<(string, PdfObject)>();
            var draw = new StringBuilder();
            if (s.Old is { } o) { objects.Add((OldName, Group(update, was.Form(o), w, h, s.New is null ? Affine.Identity : s.Fit, Before))); draw.Append($"/OC /EPcapaA BDC\n/{OldName} Do\nEMC\n"); }
            if (s.New is { } m) { objects.Add((NewName, Group(update, it.Form(m), w, h, Affine.Identity, After))); draw.Append($"/OC /EPcapaB BDC\nq /EPpor gs /{NewName} Do Q\nEMC\n"); }
            var resources = Dict(("XObject", Dict([.. objects])), ("ExtGState", Dict(("EPpor", Dict(("BM", N("Multiply")))))), ("Properties", Dict(("EPcapaA", oldLayer), ("EPcapaB", newLayer))));
            update.ReplaceObject(pages[i].Reference.ObjectNumber, With(pages[i].Dictionary, ("Contents", update.AddObject(Deflate(Encoding.Latin1.GetBytes(draw.ToString())))), ("Resources", resources),
                ("Group", Dict(("S", N("Transparency")), ("CS", N("DeviceRGB")), ("I", new PdfBoolean(true))))));
        }
        // Las capas que traen los planos: sin apuntarlas, las que allí están apagadas saldrían a la vista.
        PdfIndirectReference[] brought = [.. was.Layers().Concat(it.Layers()).Select(l => l.Layer)], off = [.. was.Layers().Concat(it.Layers()).Where(l => l.Off).Select(l => l.Layer)];
        var root = (PdfIndirectReference)made.Trailer[N("Root")];
        update.ReplaceObject(root.ObjectNumber, With((PdfDictionary)Resolve(made, root), ("OCProperties", Dict(("OCGs", new PdfArray([oldLayer, newLayer, .. brought])),
            ("D", Dict(("Order", new PdfArray([oldLayer, newLayer])), ("OFF", new PdfArray(off))))))));
        return update.Build();
    }

    /// <summary>La hoja antigua tal cual, pero ya colocada y con el tamaño de la nueva: para compararlas punto a punto.</summary>
    public static byte[] Placed(byte[] old, int page, Affine fit, (double Width, double Height) size)
    {
        var paper = new PdfDocumentBuilder();
        paper.AddPage(size.Width, size.Height, new PdfContentStreamBuilder().SetFillGray(1).Rectangle(0, 0, size.Width, size.Height).Fill());
        return PageMarks.Place(PdfDocument.Open(paper.Build()), TextEditService.OpenDocument(old), [(0, page)], "revisión", false, _ => fit);
    }

    private sealed class Donor(PdfDocument document, PdfIncrementalUpdateBuilder update)
    {
        private readonly Dictionary<int, PdfIndirectReference> _copied = [];
        private readonly IReadOnlyList<PageNode> _pages = Pages(document);
        private readonly IReadOnlyList<PdfPageInformation> _info = PdfPageInformation.Read(document);
        private readonly PdfPageContentReader _reader = new(document);

        public PdfIndirectReference Form(int page) => PageMarks.Form(document, _reader, _pages[page], _info[page], page, update, _copied);

        public IEnumerable<(PdfIndirectReference Layer, bool Off)> Layers()
        {
            IReadOnlyList<LayerInfo> layers;
            try { layers = LayerView.Read(document); }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return []; }
            return [.. layers.Where(l => _copied.ContainsKey(l.Number)).Select(l => (_copied[l.Number], !l.Visible))];
        }
    }

    private static PdfIndirectReference Group(PdfIncrementalUpdateBuilder update, PdfObject form, double w, double h, Affine fit, (double R, double G, double B) color) => update.AddObject(Deflate(Drawing(w, h, fit, color),
        ("Type", N("XObject")), ("Subtype", N("Form")), ("BBox", Numbers(0, 0, w, h)), (Key, Exact(fit.A, fit.B, fit.C, fit.D, fit.E, fit.F, color.R, color.G, color.B)),
        ("Group", Dict(("S", N("Transparency")), ("CS", N("DeviceRGB")), ("I", new PdfBoolean(true)))),
        ("Resources", Dict(("XObject", Dict(("EPhoja", form))), ("ExtGState", Dict(("EPgris", Dict(("BM", N("Saturation")))), ("EPtinta", Dict(("BM", N("Screen"))))))))));

    // Con más cifras que lo normal: en un A0, un giro redondeado a la quinta se come una décima de punto en la otra punta.
    private static PdfArray Exact(params double[] values) => new(values.Select(v => (PdfObject)new PdfReal(Math.Round(v, 9))));

    // Cada cosa, entre q y Q: una hoja hereda el color que haya puesto, y lo que dibuja sin decir cuál saldría en blanco, como el papel.
    private static byte[] Drawing(double w, double h, Affine m, (double R, double G, double B) c) => Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture,
        $"q 1 1 1 rg 0 0 {w:0.###} {h:0.###} re f Q\nq {m.A:0.#########} {m.B:0.#########} {m.C:0.#########} {m.D:0.#########} {m.E:0.####} {m.F:0.####} cm /EPhoja Do Q\nq /EPgris gs 0.5 0.5 0.5 rg 0 0 {w:0.###} {h:0.###} re f Q\nq /EPtinta gs {c.R:0.###} {c.G:0.###} {c.B:0.###} rg 0 0 {w:0.###} {h:0.###} re f Q\n"));

    /// <summary>Las páginas que son una superposición con las dos hojas: en esas se puede ajustar la antigua.</summary>
    public static IReadOnlySet<int> Find(PdfDocument document) =>
        Pages(document).Select((p, i) => (Page: i, Is: Get(document, p.Resources, "XObject") is PdfDictionary x && x.ContainsKey(N(OldName)) && x.ContainsKey(N(NewName)))).Where(p => p.Is).Select(p => p.Page).ToHashSet();

    /// <summary>Vuelve a colocar la hoja antigua: <paramref name="more"/> se suma a como estaba puesta.</summary>
    public static byte[] Adjust(byte[] source, int page, Affine more)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        IReadOnlyList<PageNode> pages = Pages(document);
        if (page < 0 || page >= pages.Count || Get(document, pages[page].Resources, "XObject") is not PdfDictionary objects || !objects.TryGetValue(N(OldName), out PdfObject? at) || at is not PdfIndirectReference reference
            || Resolve(document, at) is not PdfStream group || NumberArray(document, Get(document, group.Dictionary, Key)) is not { Length: 9 } v || NumberArray(document, Get(document, group.Dictionary, "BBox")) is not { Length: 4 } box)
            throw new NotSupportedException(T("esta página no es una superposición de dos planos."));
        Affine fit = new Affine(v[0], v[1], v[2], v[3], v[4], v[5]).Then(more);
        PdfStream fresh = Deflate(Drawing(box[2], box[3], fit, (v[6], v[7], v[8])));
        var facts = With(group.Dictionary, (Key, Exact(fit.A, fit.B, fit.C, fit.D, fit.E, fit.F, v[6], v[7], v[8])), ("DecodeParms", null), ("Filter", Get(document, fresh.Dictionary, "Filter")), ("Length", new PdfInteger(fresh.EncodedData.Length)));
        var update = new PdfIncrementalUpdateBuilder(document);
        update.ReplaceObject(reference.ObjectNumber, new PdfStream(facts, fresh.EncodedData.Span));
        return update.Build();
    }
}

/// <summary>Qué hoja de un juego es cada una del otro.</summary>
public static class SheetPairs
{
    /// <summary>Por su etiqueta («E-03» con «E-03») si los dos juegos las llevan y alguna coincide; si no, por lo que se parecen. Primero las del nuevo, en su orden, y al final las que ya no están.</summary>
    public static (IReadOnlyList<PagePair> Pairs, bool ByLabel) Match(PdfiumDocument old, IReadOnlyList<string>? oldLabels, PdfiumDocument now, IReadOnlyList<string>? newLabels, CancellationToken cancel)
    {
        if (oldLabels is not null && newLabels is not null)
        {
            var free = Enumerable.Range(0, oldLabels.Count).ToList();
            var pairs = new List<PagePair>();
            for (int q = 0; q < newLabels.Count; q++)
            {
                int at = free.FindIndex(p => PageLabels.Alike(oldLabels[p], newLabels[q]));
                pairs.Add(new PagePair(at < 0 ? null : free[at], q));
                if (at >= 0) free.RemoveAt(at);
            }
            if (pairs.Any(p => p.Old is not null)) return ([.. pairs, .. free.Select(p => new PagePair(p, null))], true);
        }
        // Una hoja contra otra: se han elegido a propósito.
        if (old.PageCount == 1 && now.PageCount == 1) return ([new PagePair(0, 0)], false);
        IReadOnlyList<PagePair> seen = DocumentComparer.Pairs(old, now, cancel);
        return ([.. seen.Where(p => p.New is not null), .. seen.Where(p => p.New is null)], false);
    }

    /// <summary>A qué página del juego sustituye cada hoja revisada, y por qué se sabe. Primero por su etiqueta; si no la lleva, por el número del juego que tiene escrito (el más grande, que es el del
    /// cajetín); y si no, por lo que se parecen.</summary>
    public static IReadOnlyList<(int? Old, PairedBy By)> Targets(PdfiumDocument old, IReadOnlyList<string>? oldLabels, PdfiumDocument now, IReadOnlyList<string>? newLabels, CancellationToken cancel)
    {
        var found = new (int? Old, PairedBy By)[now.PageCount];
        var free = Enumerable.Range(0, old.PageCount).ToList();
        void Take(int q, int p, PairedBy by) { found[q] = (p, by); free.Remove(p); }
        if (oldLabels is not null && newLabels is not null)
            for (int q = 0; q < found.Length; q++)
                if (free.FindIndex(p => PageLabels.Alike(oldLabels[p], newLabels[q])) is >= 0 and var at) Take(q, free[at], PairedBy.Label);
        if (oldLabels is not null && found.Any(f => f.Old is null))
            foreach (var page in DocumentComparer.Words(now, cancel).Where(w => found[w.Page].Old is null).GroupBy(w => w.Page).ToList())
            {
                // Un número suelto puede ser una cota: solo valen los que llevan letra y cifra.
                var here = page.Select(w => (Word: w, Old: w.Text.Any(char.IsDigit) && w.Text.Any(char.IsLetter) ? free.FindIndex(p => PageLabels.Alike(oldLabels[p], w.Text)) : -1)).Where(w => w.Old >= 0).ToList();
                if (here.Count == 0) continue;
                double tallest = here.Max(w => w.Word.Seen.Height);
                Take(page.Key, free[here.Where(w => w.Word.Seen.Height > tallest * 0.9).MaxBy(w => w.Word.Seen.Right - w.Word.Seen.Top).Old], PairedBy.Written);
            }
        // En cuanto el juego va por números, la que lleva otro es nueva, aunque se parezca mucho a una: dos plantas de un edificio son casi iguales.
        if (found.Any(f => f.Old is not null)) return found;
        if (old.PageCount == 1 && now.PageCount == 1) { Take(0, 0, PairedBy.Look); return found; }
        foreach (PagePair pair in DocumentComparer.Pairs(old, now, cancel, together: false))
            if (pair is { Old: { } p, New: { } q } && found[q].Old is null && free.Contains(p)) Take(q, p, PairedBy.Look);
        return found;
    }
}

public enum PairedBy { Nothing, Label, Written, Look }

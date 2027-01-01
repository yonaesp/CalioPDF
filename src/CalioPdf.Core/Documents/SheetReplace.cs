using CalioPdf.Core.Compare;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Fonts;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Documents;

/// <summary>Una hoja revisada y la página a la que sustituye; null, es nueva y va al final.</summary>
public sealed record SheetSwap(int New, int? Old);

/// <param name="Marks">Las marcas que han pasado a la hoja nueva.</param>
/// <param name="Shifted">Las páginas en que se han corrido con el plano.</param>
/// <param name="Unsure">Las que llevan marcas y no se ha podido ver cómo encajan: las marcas se quedan donde estaban.</param>
/// <param name="Outside">Las marcas que caen fuera de la hoja nueva.</param>
/// <param name="Boxes">Lo escrito en las casillas de las hojas sustituidas; null si no había formulario.</param>
public sealed record SheetReplacement(byte[] Bytes, int Replaced, int Added, int Marks, IReadOnlyList<int> Shifted, IReadOnlyList<int> Unsure, int Outside, PassedValues? Boxes = null);

/// <summary>Sustituye hojas de un juego por sus revisiones. La página sigue siendo el mismo objeto del PDF y lo que cambia es su contenido: así las marcas, las respuestas, los marcadores y los enlaces que
/// llegan a ella siguen valiendo. Lo antiguo se queda en la página que trajo la hoja nueva, que luego se quita o se guarda anulada.</summary>
public static class SheetReplace
{
    // Lo que es de la página y no de su contenido.
    private static readonly string[] Stays = ["Type", "Parent", "Annots"];
    private static readonly string[] Inheritable = ["MediaBox", "CropBox", "Rotate"];
    private static readonly HashSet<string> Marks = ["Text", "FreeText", "Highlight", "Underline", "StrikeOut", "Squiggly", "Stamp", "Ink", "Square", "Circle", "Line", "Polygon", "PolyLine", "Caret", "FileAttachment", "Popup", "Redact", "Sound"];

    /// <param name="keepOld">Las antiguas se quedan al final, con el sello «ANULADO».</param>
    public static SheetReplacement Apply(byte[] current, byte[] revised, IReadOnlyList<SheetSwap> swaps, bool carryMarks, bool keepOld, FontResolver fonts, CancellationToken cancel, Action<string>? progress = null)
    {
        int count, fresh;
        var fits = new Dictionary<int, Affine>();
        List<int> shifted = [], unsure = [];
        PdfDocument before = TextEditService.OpenDocument(current);
        IReadOnlyList<string>? labels = PageLabels.Read(before, Pages(before).Count), newLabels;
        using (PdfiumDocument old = PdfiumDocument.Open(current), now = PdfiumDocument.Open(revised))
        {
            (count, fresh) = (old.PageCount, now.PageCount);
            if (swaps.Any(s => s.New < 0 || s.New >= fresh || s.Old is < 0 || s.Old >= count) || swaps.Select(s => s.New).Distinct().Count() < swaps.Count || swaps.Where(s => s.Old is not null).GroupBy(s => s.Old).Any(g => g.Count() > 1))
                throw new ToolError(T("dos hojas no pueden sustituir a la misma página."));
            newLabels = Labels(revised, fresh);
            IReadOnlyList<PageNode> pages = Pages(before);
            foreach (SheetSwap s in swaps)
            {
                if (s.Old is not { } p) continue;
                PageGeometry g = old.GetGeometry(p), h = now.GetGeometry(s.New);
                Affine fit = Affine.Identity;
                if (carryMarks && Annots(before, pages[p]).Any(a => IsMark(before, a)))
                {
                    progress?.Invoke(T($"Encajando las marcas: página {p + 1}"));
                    (fit, AlignResult how) = Alignment.Find(old, p, now, s.New, cancel);
                    if (how == AlignResult.Moved) shifted.Add(p);
                    if (how == AlignResult.Unsure) unsure.Add(p);
                }
                fits[p] = Upright(g).Then(fit).Then(Upright(h).Inverse());
            }
        }
        progress?.Invoke(T("Cambiando las hojas"));
        HashSet<int> gone = [.. swaps.Where(s => s.Old is not null).Select(s => s.Old!.Value)];
        FormField[] filled = FormService.HasForm(before) ? [.. FormService.Read(before, hidden: true).Where(f => gone.Contains(f.Page))] : [];
        if (filled.Length > 0) current = FormService.Retire(current, gone, keepOld);
        // El otro entra entero: el motor junta bien las fuentes, las capas y los formularios, y lo que sobre se quita al final.
        PdfDocument all = TextEditService.OpenDocument(PageOperations.InsertDocument(current, count, revised));
        IReadOnlyList<PageNode> sheets = Pages(all);
        var update = new PdfIncrementalUpdateBuilder(all);
        int carried = 0, outside = 0;
        foreach (SheetSwap s in swaps)
        {
            if (s.Old is not { } p) continue;
            PageNode mine = sheets[p], theirs = sheets[count + s.New];
            List<PdfObject> own = Annots(all, mine), brought = Annots(all, theirs);
            bool links = !brought.Any(a => Kind(all, a) == "Link");
            bool Goes(PdfObject a) => carryMarks && (IsMark(all, a) || links && Kind(all, a) == "Link");
            double[] paper = NumberArray(all, Inherited(all, theirs.Dictionary, "CropBox")) is { Length: 4 } crop ? crop : NumberArray(all, Inherited(all, theirs.Dictionary, "MediaBox")) is { Length: 4 } media ? media : [0, 0, 1e9, 1e9];
            var moved = new List<PdfObject>();
            foreach (PdfObject a in own.Where(Goes))
            {
                PdfDictionary carriedOver = Carry(all, (PdfDictionary)Resolve(all, a), fits[p], update);
                if (Kind(all, a) is not ("Popup" or "Link") && !((PdfDictionary)Resolve(all, a)).ContainsKey(N("IRT")))
                {
                    carried++;
                    double[] r = NumberArray(all, Get(all, carriedOver, "Rect")) ?? [];
                    if (r.Length == 4 && ((r[0] + r[2]) / 2 is var x && (r[1] + r[3]) / 2 is var y) && (x < Math.Min(paper[0], paper[2]) || x > Math.Max(paper[0], paper[2]) || y < Math.Min(paper[1], paper[3]) || y > Math.Max(paper[1], paper[3]))) outside++;
                }
                moved.Add(Put(a, carriedOver));
            }
            // Lo que trae la hoja nueva cambia de página, y lo que se queda en la antigua, también.
            PdfArray onTop = new([.. brought.Select(a => Belongs(a, mine)), .. moved]), behind = new(own.Where(a => !Goes(a)).Select(a => Belongs(a, theirs)));
            update.ReplaceObject(mine.Reference.ObjectNumber, Content(theirs, mine, onTop));
            update.ReplaceObject(theirs.Reference.ObjectNumber, Content(mine, theirs, behind));
        }
        byte[] made = update.Build();
        // Primero las de siempre, en su sitio; después las nuevas y, si se guardan, las anuladas.
        SheetSwap[] added = [.. swaps.Where(s => s.Old is null)], replaced = [.. swaps.Where(s => s.Old is not null)];
        List<int> order = [.. Enumerable.Range(0, count), .. added.Select(s => count + s.New)];
        int voided = order.Count;
        if (keepOld) order.AddRange(replaced.Select(s => count + s.New));
        made = PageOperations.Arrange(made, order);
        if (labels is not null || keepOld && replaced.Length > 0)
        {
            var names = new Dictionary<int, string>();
            if (labels is not null) for (int i = 0; i < count; i++) names[i] = labels[i];
            // En blanco, su número: sin decirlo se queda con el que tenía en su fichero.
            for (int i = 0; i < added.Length; i++) names[count + i] = newLabels?[added[i].New] ?? "";
            if (keepOld) for (int i = 0; i < replaced.Length; i++) names[voided + i] = T($"{(labels is null ? $"{replaced[i].Old + 1}" : labels[replaced[i].Old!.Value])} (anulada)");
            made = PageLabels.Set(made, names);
        }
        if (keepOld && replaced.Length > 0) made = Void(made, Enumerable.Range(voided, replaced.Length), fonts);
        PassedValues? boxes = null;
        if (filled.Length > 0)
        {
            boxes = FormService.Pass(made, filled, [.. FormService.Read(revised, hidden: true).Where(f => swaps.Any(s => s.New == f.Page && s.Old is not null)).Select(f => f with { Page = swaps.First(s => s.New == f.Page).Old!.Value })]);
            made = boxes.Bytes;
        }
        return new SheetReplacement(made, replaced.Length, added.Length, carried, shifted, unsure, outside, boxes);

        PdfObject Put(PdfObject a, PdfDictionary value)
        {
            if (a is not PdfIndirectReference r) return value;
            update.ReplaceObject(r.ObjectNumber, value);
            return r;
        }
        PdfObject Belongs(PdfObject a, PageNode page) => Resolve(all, a) is PdfDictionary d && d.ContainsKey(N("P")) ? Put(a, With(d, ("P", page.Reference))) : a;
        // La página «to» con el contenido de «from». Lo que una hoja hereda de su árbol se escribe en ella.
        PdfDictionary Content(PageNode from, PageNode to, PdfArray annots)
        {
            var made = from.Dictionary.Where(e => !Stays.Contains(e.Key.ValueAsLatin1())).ToDictionary(e => e.Key, e => e.Value);
            foreach (string key in Inheritable) if (Inherited(all, from.Dictionary, key) is { } value) made[N(key)] = value;
            if (!made.ContainsKey(N("Rotate"))) made[N("Rotate")] = new PdfInteger(0);
            made[N("Type")] = N("Page");
            made[N("Resources")] = from.Resources;
            made[N("Parent")] = to.Dictionary[N("Parent")];
            if (annots.Count > 0) made[N("Annots")] = annots;
            return new PdfDictionary(made);
        }
    }

    private static IReadOnlyList<string>? Labels(byte[] bytes, int count)
    {
        try { return PageLabels.Read(TextEditService.OpenDocument(bytes), count); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return null; }
    }

    private static Affine Upright(PageGeometry g) => Affine.Translate(-g.CropLeft, -g.CropBottom).Then(PageMarks.Upright(g.Width, g.Height, g.Rotation * 90));

    private static List<PdfObject> Annots(PdfDocument document, PageNode page) => Get(document, page.Dictionary, "Annots") is PdfArray list ? [.. list.Where(a => Resolve(document, a) is PdfDictionary)] : [];

    private static string Kind(PdfDocument document, PdfObject annotation) => Resolve(document, annotation) is PdfDictionary a && Get(document, a, "Subtype") is PdfName kind ? kind.ValueAsLatin1() : "";

    /// <summary>Una marca de quien revisa. Los textos que AutoCAD pone como comentarios son del plano antiguo, y se van con él.</summary>
    private static bool IsMark(PdfDocument document, PdfObject annotation) => Marks.Contains(Kind(document, annotation))
        && !(ReadText(Get(document, (PdfDictionary)Resolve(document, annotation), "T")) ?? "").StartsWith("AutoCAD SHX", StringComparison.OrdinalIgnoreCase);

    /// <summary>La marca, llevada a su sitio en la hoja nueva. Si el papel va girado de otra manera, su dibujo gira con él; si la hoja es de otro tamaño, la escala de una medida cambia y su número, no.</summary>
    internal static PdfDictionary Carry(PdfDocument document, PdfDictionary a, Affine move, PdfIncrementalUpdateBuilder update)
    {
        double size = Math.Sqrt(move.A * move.A + move.B * move.B);
        bool turned = Math.Abs(move.B) > 1e-6 || move.A < 0, resized = Math.Abs(size - 1) > 1e-4;
        PdfDictionary made = a;
        double[] Points(double[] p) { var to = new double[p.Length]; for (int i = 0; i + 1 < p.Length; i += 2) (to[i], to[i + 1]) = move.Map(p[i], p[i + 1]); return to; }
        if (NumberArray(document, Get(document, a, "Rect")) is { Length: 4 } r)
        {
            double[] to = Points(r);
            made = With(made, ("Rect", Numbers(Math.Min(to[0], to[2]), Math.Min(to[1], to[3]), Math.Max(to[0], to[2]), Math.Max(to[1], to[3]))));
        }
        foreach (string key in new[] { "QuadPoints", "L", "Vertices", "CL" })
            if (NumberArray(document, Get(document, a, key)) is { Length: > 1 } points) made = With(made, (key, Numbers(Points(points))));
        if (Get(document, a, "InkList") is PdfArray ink) made = With(made, ("InkList", new PdfArray(ink.Select(s => (PdfObject)Numbers(Points(NumberArray(document, Resolve(document, s)) ?? []))))));
        if (turned && Get(document, a, "AP") is PdfDictionary looks)
        {
            var spin = new Affine(move.A / size, move.B / size, move.C / size, move.D / size, 0, 0);
            PdfObject Turn(PdfObject look)
            {
                if (Resolve(document, look) is PdfDictionary states) return new PdfDictionary(states.Select(s => new KeyValuePair<PdfName, PdfObject>(s.Key, Turn(s.Value))));
                if (Resolve(document, look) is not PdfStream drawing) return look;
                double[] m = NumberArray(document, Get(document, drawing.Dictionary, "Matrix")) is { Length: 6 } own ? own : [1, 0, 0, 1, 0, 0];
                Affine t = new Affine(m[0], m[1], m[2], m[3], m[4], m[5]).Then(spin);
                return update.AddObject(new PdfStream(With(drawing.Dictionary, ("Matrix", Numbers(t.A, t.B, t.C, t.D, t.E, t.F))), drawing.EncodedData.Span));
            }
            made = With(made, ("AP", new PdfDictionary(looks.Select(l => new KeyValuePair<PdfName, PdfObject>(l.Key, Turn(l.Value))))));
        }
        if (resized)
        {
            // La letra de una casilla o de un texto, el grosor del trazo y el hueco del marco van con el tamaño: si no, al cambiarlo después saldría con los de antes.
            if (ReadText(Get(document, a, "DA") ?? (Kind(document, a) == "Widget" ? Inherited(document, a, "DA") : null)) is { Length: < 1000 } look) made = With(made, ("DA", new PdfString(System.Text.Encoding.Latin1.GetBytes(PageFit.Lettered(look, size)), PdfStringForm.Literal)));
            if (Get(document, a, "BS") is PdfDictionary line && Get(document, line, "W") is { } width) made = With(made, ("BS", With(line, ("W", R(Number(width, 1) * size)))));
            if (NumberArray(document, Get(document, a, "RD")) is { Length: 4 } inner) made = With(made, ("RD", Numbers([.. inner.Select(v => v * size)])));
        }
        if (OverlaySpec.FromJson(ReadText(Get(document, a, "EditorPDF"))) is { } spec)
        {
            // Sus puntos son de como se veía la página al dibujarla: si el papel gira, aquella postura gira con él.
            int quarters = ((int)Math.Round(Math.Atan2(move.B, move.A) / (Math.PI / 2)) + 4) % 4;
            OverlaySpec next = (spec.Turn ?? ((spec.Strokes ?? spec.Holes) is null ? null : OverlayService.DrawnTurn(document, a))) is { } turn && quarters != 0 ? spec with { Turn = (turn + quarters) & 3 } : spec;
            if (spec.Quads is { } quads)
                next = next with { Quads = [.. quads.Select(q => Points(q) is var t ? new[] { Math.Min(t[0], t[2]), Math.Min(t[1], t[3]), Math.Max(t[0], t[2]), Math.Max(t[1], t[3]) } : q)] };
            if (resized) next = next with { Size = Math.Clamp(spec.Size * size, 0.1, 5000), Stroke = spec.Stroke * size, Scale = spec.Scale is { } scale ? scale with { PerPoint = scale.PerPoint / size } : null };
            if (!ReferenceEquals(next, spec)) made = With(made, ("EditorPDF", PdfAccess.Text(next.ToJson())));
        }
        // La escala que leen otros programas: cada punto vale ahora otra cosa.
        if (resized && PageFit.Measured(document, a, size) is { } measure) made = With(made, ("Measure", measure));
        return made;
    }

    /// <summary>«ANULADO» en rojo, de esquina a esquina, en las hojas que se guardan.</summary>
    private static byte[] Void(byte[] source, IEnumerable<int> pages, FontResolver fonts)
    {
        string word = T("ANULADO");
        TrueTypeFont letter = (fonts.Resolve(new FontRequest("Arial", true, false, word), null) ?? throw new ToolError(T("no hay ninguna fuente instalada."))).Font;
        double wide = word.EnumerateRunes().Sum(r => letter.GetAdvanceWidth(letter.GetGlyphId(r.Value))) / (double)letter.UnitsPerEm;
        IReadOnlyList<(double Width, double Height)> sizes = PageMarks.Sizes(TextEditService.OpenDocument(source));
        return PageMarks.Apply(source, "anulada", [.. pages.Select(page =>
        {
            var (w, h) = sizes[page];
            double across = Math.Sqrt(w * w + h * h), size = across * 0.6 / wide, cos = w / across, sin = h / across, half = wide * size / 2, low = size * 0.35;
            return new PageMarks.Drawing(page, w, h, new PdfContentStreamBuilder().SetStrokeRgb(0.78, 0.16, 0.16).SetLineWidth(Math.Max(1, size / 40)).BeginText().SetFont(letter, size).SetTextRenderingMode(PdfTextRenderingMode.Stroke)
                .SetTextMatrix(cos, sin, -sin, cos, w / 2 - half * cos + low * sin, h / 2 - half * sin - low * cos).ShowUnicodeText(word).EndText());
        })], behind: false);
    }
}

using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Parsing;

namespace CalioPdf.Core.Pdf;

/// <summary>Un texto, una imagen o un trazo de la página y el sitio al que va.</summary>
public sealed record Moved(EditableBlock? Text, PageObject? Object, PdfContentBounds To)
{
    public PdfContentBounds From => Text?.Bounds ?? Object!.Bounds;
}

/// <summary>Los trazos de la página (recuadros de fondo, líneas) y los cambios de varias cosas a la vez.</summary>
public static partial class PageSurgeon
{
    /// <summary>Los trazos que se ven, con sus colores. <see cref="PageObject.Order"/> es su puesto entre todos los trazos.</summary>
    public static IReadOnlyList<PageObject> FindPaths(PdfiumDocument render, int pageIndex)
    {
        PageGeometry g = render.GetGeometry(pageIndex);
        var found = new List<PageObject>();
        int order = -1;
        var unseen = new PdfiumDocument.Unseen();
        var paths = render.GetPaths(pageIndex, unseen);
        if (unseen.Paths.Count > 0) KeepPlain(render, pageIndex, paths, unseen);
        foreach (var (o, fill, stroke, width) in paths)
        {
            order++;
            // Word pone detrás de cada párrafo un rectángulo blanco sobre el papel blanco: no se ve, así que no se enseña.
            if (fill is null && stroke is null || unseen.Paths.Contains(order)) continue;
            if (o.Shown(g) is not { } b || Math.Max(b.Width, b.Height) < 3) continue;
            found.Add(new PageObject(pageIndex, PageObjectKind.Path, b, order) { Look = new PathLook(fill, stroke, width) });
        }
        return found;
    }

    /// <summary>De los trazos que parecen no verse, quita los que sí: PDFium da por blanco un degradado. Se mira en la página pintada: dentro solo puede haber
    /// otro color donde hay otra cosa.</summary>
    private static void KeepPlain(PdfiumDocument render, int pageIndex, IReadOnlyList<(PdfiumObject Object, string? Fill, string? Stroke, double Width)> paths, PdfiumDocument.Unseen unseen)
    {
        PageGeometry g = render.GetGeometry(pageIndex);
        // Un plano con decenas de miles de trazos tarda en pintarse, y sus blancos no estorban.
        if (paths.Count > 20_000) { unseen.Paths.Clear(); return; }
        double scale = Math.Min(1.5, Math.Sqrt(3e6 / Math.Max(1, g.Width * g.Height)));
        PageBitmap page = render.Render(pageIndex, scale, annotations: false);
        (int X0, int Y0, int X1, int Y1) Pixels(double left, double bottom, double right, double top, int grow)
        {
            var (ax, ay) = g.ToDevice(left, top, scale);
            var (bx, by) = g.ToDevice(right, bottom, scale);
            return ((int)Math.Clamp(Math.Min(ax, bx) - grow, 0, page.Width), (int)Math.Clamp(Math.Min(ay, by) - grow, 0, page.Height),
                (int)Math.Clamp(Math.Ceiling(Math.Max(ax, bx)) + grow, 0, page.Width), (int)Math.Clamp(Math.Ceiling(Math.Max(ay, by)) + grow, 0, page.Height));
        }
        var other = new bool[page.Width * page.Height];
        foreach (var (l, b, r, t) in unseen.Others)
        {
            var (x0, y0, x1, y1) = Pixels(l, b, r, t, 2);
            for (int y = y0; y < y1 && x1 > x0; y++) Array.Fill(other, true, y * page.Width + x0, x1 - x0);
        }
        unseen.Paths.RemoveWhere(n =>
        {
            if (paths[n].Object.Shown(g) is not { } b) return false;
            var (x0, y0, x1, y1) = Pixels(b.Left + g.CropLeft, b.Bottom + g.CropBottom, b.Right + g.CropLeft, b.Top + g.CropBottom, 0);
            uint want = Convert.ToUInt32(paths[n].Fill![1..], 16);
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int at = y * page.Stride + x * 4;
                    if (!other[y * page.Width + x] && (uint)(page.Bgra[at + 2] << 16 | page.Bgra[at + 1] << 8 | page.Bgra[at]) != want) return true;
                }
            return false;
        });
    }

    /// <summary>Mueve varias cosas de una página, cada una a su sitio, en una sola pasada: así lo que ya se ha movido no se confunde con lo
    /// que había debajo.</summary>
    public static byte[] MoveAll(byte[] source, int pageIndex, IReadOnlyList<Moved> what) => RewriteMany(source, pageIndex, what, delete: false);

    public static byte[] DeleteAll(byte[] source, int pageIndex, IReadOnlyList<Moved> what) => RewriteMany(source, pageIndex, what, delete: true);

    /// <summary>Cambia el relleno, el borde o el grosor de un trazo.</summary>
    public static byte[] PaintPath(byte[] source, PageObject path, PathLook look) =>
        RewriteMany(source, path.PageIndex, [new Moved(null, path, path.Bounds)], delete: false, look);

    private static byte[] RewriteMany(byte[] source, int pageIndex, IReadOnlyList<Moved> what, bool delete, PathLook? look = null)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        using PdfiumDocument before = PdfiumDocument.Open(source);
        PageGeometry g = before.GetGeometry(pageIndex);
        PdfContentBounds Absolute(PdfContentBounds b) => new(b.Left + g.CropLeft, b.Bottom + g.CropBottom, b.Right + g.CropLeft, b.Top + g.CropBottom);
        // Mover sin cambiar de tamaño es una traslación exacta: con decimales sueltos, dos cosas movidas a la vez parecerían ir a sitios distintos.
        Affine MoveOf(Moved m) => Math.Abs(m.To.Width - m.From.Width) < 1e-4 && Math.Abs(m.To.Height - m.From.Height) < 1e-4
            ? Affine.Translate(Math.Round(m.To.Left - m.From.Left, 4), Math.Round(m.To.Bottom - m.From.Bottom, 4)) : Affine.Fit(Absolute(m.From), Absolute(m.To));

        List<PdfContentInstruction> content = Normalize(new PdfPageContentReader(document).ReadInstructions(pageIndex), 1000);
        PdfContentInstruction[] original = [.. content];
        IReadOnlyList<PdfiumObject> objects;
        using (PdfiumDocument normalized = PdfiumDocument.Open(PdfAccess.SetPageContent(document, pageIndex, PdfContentStreamWriter.Write(content))))
            objects = normalized.GetObjects(pageIndex);

        // Qué órdenes son de cada texto se mira antes de mover nada.
        var texts = objects.Where(o => o.Type == 1).ToList();
        var moves = new Dictionary<int, Affine>();
        foreach (Moved m in what)
        {
            if (m.Text is not { } block) continue;
            List<int> own = block.Over.Count == 0 ? [.. Within(texts, Absolute(block.Bounds))] : [.. Owned(texts, block, true, g)];
            if (own.Count == 0) throw new NotSupportedException(T("uno de los textos está dentro de un grupo de dibujo."));
            foreach (int i in own) moves[i] = MoveOf(m);
        }
        if (moves.Count > 0) content = RewriteText(content, texts, [], Affine.Identity, delete, null, null, [.. moves.Keys], moves);

        var chosen = new List<Chosen>();
        if (what.Any(m => m.Object is { Kind: not PageObjectKind.Path }))
        {
            List<(int Index, int Type)> draws = Draws(document, pageIndex, content);
            var pictures = objects.Where(o => o.Type is 3 or 5).ToList();
            if (draws.Count != pictures.Count || draws.Where((d, i) => d.Type != pictures[i].Type).Any()) throw new NotSupportedException(T("no se puede saber qué orden dibuja esta imagen."));
            chosen.AddRange(what.Where(m => m.Object is { Kind: not PageObjectKind.Path }).Select(m => new Chosen(draws[m.Object!.Order].Index, draws[m.Object.Order].Index, false, MoveOf(m))));
        }
        if (what.Any(m => m.Object is { Kind: PageObjectKind.Path }))
        {
            List<DrawnPath> paths = DrawnPaths(content);
            if (paths.Count != objects.Count(o => o.Type == 2)) throw new NotSupportedException(T("no se puede saber qué orden dibuja este recuadro."));
            foreach (Moved m in what.Where(m => m.Object is { Kind: PageObjectKind.Path }))
            {
                DrawnPath p = paths[m.Object!.Order];
                if (p.Mixed) throw new NotSupportedException(T("este recuadro está escrito de una forma que no se puede cambiar."));
                chosen.Add(new Chosen(p.Start, p.End, p.Clips, MoveOf(m)));
            }
        }
        if (chosen.Count > 0) content = RewriteShapes(content, chosen, delete, look);
        byte[] result = PdfAccess.SetPageContent(document, pageIndex, PdfContentStreamWriter.Write(content), delete ? PdfAccess.NoLongerDrawn(original, content) : null);

        using PdfiumDocument changed = PdfiumDocument.Open(result);
        // El borde nuevo sobresale la mitad de su grosor.
        double grow = 3 + (look is null ? 0 : look.Width / 2);
        PageCheck check = PageCheck.Compare(before, changed, pageIndex, [.. what.SelectMany(m => new[] { Grow(m.From, grow), Grow(m.To, grow) })]);
        if (check.OutsideRatio > 0.0004) throw new NotSupportedException(T("cambiaría otra parte de la página, así que se deja como estaba."));
        if (check.InsidePixels == 0 && !delete && look is null && what.Any(m => m.From != m.To))
            throw new NotSupportedException(T("está recortado o tapado por el diseño de la página y no se vería en el sitio nuevo."));
        if (!delete && look is null) StillShown(before, changed, pageIndex, what);
        return result;
    }

    /// <summary>Lo dibujado dentro de un recorte que no se mueve con él puede salir cortado, o desaparecer: entonces no se hace.</summary>
    private static void StillShown(PdfiumDocument before, PdfiumDocument changed, int pageIndex, IReadOnlyList<Moved> what)
    {
        PageGeometry g = changed.GetGeometry(pageIndex);
        foreach (bool path in new[] { true, false })
        {
            List<Moved> mine = [.. what.Where(m => m.Object is { } o && o.Kind == PageObjectKind.Path == path && m.From != m.To)];
            if (mine.Count == 0) continue;
            List<PdfiumObject> Drawn(PdfiumDocument d) => path ? [.. d.GetPaths(pageIndex).Select(p => p.Object)] : [.. d.GetObjects(pageIndex).Where(o => o.Type is 3 or 5)];
            List<PdfiumObject> then = Drawn(before), now = Drawn(changed);
            if (then.Count != now.Count) throw new NotSupportedException(T("no se puede comprobar cómo queda en el sitio nuevo."));
            foreach (Moved m in mine)
            {
                double w = Math.Min(m.To.Right, g.Width) - Math.Max(m.To.Left, 0), h = Math.Min(m.To.Top, g.Height) - Math.Max(m.To.Bottom, 0);
                if (w <= 1 && h <= 1) continue;
                PdfContentBounds? seen = now[m.Object!.Order].Shown(g);
                if (seen is not { } s || s.Width < w - Math.Max(2, w * 0.03) || s.Height < h - Math.Max(2, h * 0.03))
                    throw new NotSupportedException(T("comparte un recorte con otras cosas de la página, y en el sitio nuevo saldría cortado."));
            }
        }
    }

    // ───────────────────────── Trazos ─────────────────────────

    /// <summary>De la primera orden que lo traza a la que lo pinta. <paramref name="Clips"/>: además recorta lo que viene detrás.
    /// <paramref name="Mixed"/>: lleva en medio órdenes que no son suyas.</summary>
    private readonly record struct DrawnPath(int Start, int End, bool Clips, bool Mixed);

    private readonly record struct Chosen(int Start, int End, bool Clips, Affine Move);

    /// <summary>Los trazos que PDFium convierte en objetos, con sus mismas reglas: hacen falta dos puntos, o uno cerrado con la punta redonda.</summary>
    private static List<DrawnPath> DrawnPaths(IReadOnlyList<PdfContentInstruction> content)
    {
        var found = new List<DrawnPath>();
        var caps = new Stack<double>();
        double cap = 0;
        int start = -1, points = 0;
        bool loose = false, dot = false, clips = false, mixed = false;
        for (int i = 0; i < content.Count; i++)
        {
            string op = content[i].Operator;
            switch (op)
            {
                case "m" or "l" or "c" or "v" or "y" or "re" or "h" or "W" or "W*":
                    if (start < 0) start = i;
                    if (op == "m") { if (points == 0 || !loose) points++; loose = true; dot = false; }
                    else if (op == "re") { points += loose ? 4 : 5; loose = false; }
                    else if (op == "h") { dot = points == 1; loose = false; }
                    else if (op is "W" or "W*") clips = true;
                    else if (points > 0) { points += op == "l" ? 1 : 3; loose = false; }
                    break;
                case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" or "n":
                    if (op is "s" or "b" or "b*") dot = points == 1;
                    if (op != "n" && start >= 0 && (points >= 2 || points == 1 && dot && cap == 1)) found.Add(new DrawnPath(start, i, clips, mixed));
                    (start, points, loose, dot, clips, mixed) = (-1, 0, false, false, false, false);
                    break;
                default:
                    if (op == "q") caps.Push(cap);
                    else if (op == "Q" && caps.Count > 0) cap = caps.Pop();
                    else if (op == "J" && content[i].Operands.Count > 0) cap = PdfAccess.Number(content[i].Operands[0]);
                    if (start >= 0) mixed = true;
                    break;
            }
        }
        return found;
    }

    private static PdfContentInstruction Op(string name, params double[] values) => new(name, 0, [.. values.Select(v => (PdfObject)new PdfReal(Math.Round(v, 7)))]);

    private static List<PdfContentInstruction> RewriteShapes(List<PdfContentInstruction> content, List<Chosen> chosen, bool delete, PathLook? look)
    {
        var drop = new HashSet<int>();
        var before = new Dictionary<int, List<PdfContentInstruction>>();
        var after = new Dictionary<int, List<PdfContentInstruction>>();
        var swap = new Dictionary<int, PdfContentInstruction>();
        void Put(Dictionary<int, List<PdfContentInstruction>> where, int at, params PdfContentInstruction[] what)
        {
            if (!where.TryGetValue(at, out var list)) where[at] = list = [];
            list.AddRange(what);
        }

        if (delete)
            foreach (Chosen c in chosen)
            {
                // Si también recorta lo de detrás, se deja de pintar pero sigue recortando.
                if (c.Clips) swap[c.End] = Op("n");
                else for (int i = c.Start; i <= c.End; i++) drop.Add(i);
            }
        else
        {
            // Parejas q…Q, con la matriz al entrar, y la matriz que hay en cada cosa elegida.
            var byStart = chosen.ToDictionary(c => c.Start);
            var ctmAt = new Dictionary<int, Affine>();
            var pairs = new List<(int Start, int End, Affine Ctm)>();
            var open = new Stack<(int Start, Affine Ctm)>();
            Affine ctm = Affine.Identity;
            for (int i = 0; i < content.Count; i++)
            {
                PdfContentInstruction ins = content[i];
                if (ins.Operator == "q") open.Push((i, ctm));
                else if (ins.Operator == "Q" && open.Count > 0) { var (start, saved) = open.Pop(); ctm = saved; pairs.Add((start, i, saved)); }
                else if (ins.Operator == "cm" && ins.Operands.Count == 6)
                {
                    double[] v = [.. ins.Operands.Select(o => PdfAccess.Number(o))];
                    ctm = new Affine(v[0], v[1], v[2], v[3], v[4], v[5]).Then(ctm);
                }
                if (byStart.ContainsKey(i)) ctmAt[i] = ctm;
            }
            static PdfContentInstruction Shift(Affine basis, Affine move)
            {
                Affine local = basis.Then(move).Then(basis.Inverse());
                return Op("cm", local.A, local.B, local.C, local.D, local.E, local.F);
            }
            var left = chosen.OrderBy(c => c.Start).ToList();
            if (look is null)
            {
                // Un grupo que solo pinta cosas elegidas se mueve entero, con su recorte. Los de fuera, primero.
                var ends = chosen.Select(c => c.End).ToHashSet();
                var others = new int[content.Count + 1];
                for (int i = 0; i < content.Count; i++) others[i + 1] = others[i] + (Paints(content[i].Operator) && !ends.Contains(i) ? 1 : 0);
                int covered = -1, next = 0;
                var rest = new List<Chosen>();
                foreach (var pair in pairs.OrderBy(p => p.Start))
                {
                    if (pair.Start < covered || others[pair.End + 1] != others[pair.Start]) continue;
                    // Van en orden, así que lo de dentro es un tramo seguido.
                    while (next < left.Count && left[next].Start <= pair.Start) rest.Add(left[next++]);
                    int end = next;
                    while (end < left.Count && left[end].End < pair.End && left[end].Move == left[next].Move) end++;
                    if (end == next || end < left.Count && left[end].Start < pair.End) continue;
                    Put(after, pair.Start, Shift(pair.Ctm, left[next].Move));
                    next = end;
                    covered = pair.End;
                }
                rest.AddRange(left.Skip(next));
                left = rest;
            }
            foreach (Chosen c in left)
            {
                Affine at = ctmAt[c.Start];
                Put(before, c.Start, Op("q"));
                if (look is null) Put(before, c.Start, Shift(at, c.Move));
                else
                {
                    if (look.Fill is { } fill) Put(before, c.Start, Op("rg", Rgb(fill)));
                    if (look.Stroke is { } stroke) Put(before, c.Start, Op("RG", Rgb(stroke)), Op("w", look.Width / Math.Max(1e-6, Math.Sqrt(Math.Abs(at.A * at.D - at.B * at.C)))));
                    swap[c.End] = Op(PaintOperator(content[c.End].Operator, look));
                }
                Put(after, c.End, Op("Q"));
                // El recorte se queda donde estaba.
                if (c.Clips) Put(after, c.End, [.. content.GetRange(c.Start, c.End - c.Start), Op("n")]);
            }
        }

        var output = new List<PdfContentInstruction>(content.Count + chosen.Count * 4);
        for (int i = 0; i < content.Count; i++)
        {
            if (before.TryGetValue(i, out var first)) output.AddRange(first);
            if (!drop.Contains(i)) output.Add(swap.TryGetValue(i, out PdfContentInstruction? other) ? other : content[i]);
            if (after.TryGetValue(i, out var last)) output.AddRange(last);
        }
        return output;
    }

    private static double[] Rgb(string hex) => [.. Enumerable.Range(0, 3).Select(i => Convert.ToInt32(hex.Substring(1 + i * 2, 2), 16) / 255.0)];

    /// <summary>La orden que pinta con ese relleno y ese borde. Rellenar cierra la figura; si pasa a tener solo borde, se cierra a propósito.</summary>
    private static string PaintOperator(string old, PathLook look)
    {
        bool odd = old is "f*" or "B*" or "b*", closed = old is "f" or "F" or "f*" or "s" or "b" or "b*";
        return (look.Fill, look.Stroke) switch
        {
            (null, null) => "n",
            (null, _) => closed ? "s" : "S",
            (_, null) => odd ? "f*" : "f",
            _ => (closed ? "b" : "B") + (odd ? "*" : "")
        };
    }
}

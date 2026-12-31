using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Parsing;

namespace CalioPdf.Core.Pdf;

public enum PageObjectKind { Text = 1, Path = 2, Image = 3, Form = 5 }

/// <summary>Una imagen o un dibujo agrupado que ya trae la página. <see cref="Bounds"/>, en puntos relativos a la esquina de la
/// caja visible, como los bloques de texto; <see cref="Order"/> es su puesto entre las imágenes y grupos del contenido.</summary>
public sealed record PageObject(int PageIndex, PageObjectKind Kind, PdfContentBounds Bounds, int Order)
{
    /// <summary>Los colores de un trazo; en una imagen, nada.</summary>
    public PathLook? Look { get; init; }
}

/// <summary>Cómo se pinta un trazo: relleno y borde (#RRGGBB, o nada) y el grosor del borde en puntos.</summary>
public sealed record PathLook(string? Fill, string? Stroke, double Width);

/// <summary>Mueve, cambia de tamaño o borra lo que ya está dibujado en la página, reescribiendo solo las órdenes de ese
/// objeto y dejando las demás como estaban. PDFium dice dónde cae cada objeto; el contenido lo reescribe este código, porque
/// <c>FPDFPage_GenerateContent</c> estropea 1 de cada 5 páginas. Aun así, cada cambio se comprueba pintando.</summary>
public static partial class PageSurgeon
{
    /// <summary>Las imágenes y grupos de la página que se pueden elegir (los que no la ocupan casi entera).</summary>
    public static IReadOnlyList<PageObject> FindImages(PdfiumDocument render, int pageIndex)
    {
        PageGeometry g = render.GetGeometry(pageIndex);
        double pageArea = g.Width * g.Height;
        var found = new List<PageObject>();
        int order = -1;
        foreach (PdfiumObject o in render.GetObjects(pageIndex))
        {
            if (o.Type is not (3 or 5)) continue;
            order++;
            if (o.Shown(g) is not { } b) continue;
            if (b.Width < 3 || b.Height < 3 || b.Width * b.Height > 0.85 * pageArea) continue;
            found.Add(new PageObject(pageIndex, (PageObjectKind)o.Type, b, order));
        }
        return found;
    }

    public static byte[] Transform(byte[] source, PageObject target, PdfContentBounds to) => target.Kind == PageObjectKind.Path
        ? RewriteMany(source, target.PageIndex, [new Moved(null, target, to)], delete: false)
        : Rewrite(source, target.PageIndex, target.Bounds, to, target, delete: false);

    public static byte[] Delete(byte[] source, PageObject target) => target.Kind == PageObjectKind.Path
        ? RewriteMany(source, target.PageIndex, [new Moved(null, target, target.Bounds)], delete: true)
        : Rewrite(source, target.PageIndex, target.Bounds, target.Bounds, target, delete: true);

    /// <summary>Mueve el texto que cae dentro de <paramref name="region"/> (el recuadro de un bloque).</summary>
    public static byte[] MoveText(byte[] source, int pageIndex, PdfContentBounds region, double dx, double dy) =>
        Rewrite(source, pageIndex, region, new PdfContentBounds(region.Left + dx, region.Bottom + dy, region.Right + dx, region.Top + dy),
            null, delete: false);

    /// <summary>Corre <paramref name="dx"/> lo que va detrás de una palabra (<paramref name="rest"/>) y lo dibuja después de ella. El motor
    /// escribe la palabra nueva tras la orden entera, y si lo de detrás se queda delante, la línea se lee «García López Ana»: se copia
    /// mal y al volver a pulsarla salen dos recuadros.</summary>
    public static byte[] MoveTail(byte[] source, int pageIndex, PdfContentBounds word, PdfContentBounds rest, double dx, double fontSize) =>
        Rewrite(source, pageIndex, rest, new PdfContentBounds(rest.Left + dx, rest.Bottom, rest.Right + dx, rest.Top), null, delete: false,
            after: word, split: Math.Clamp((word.Right - word.Left) / Math.Max(1, fontSize) * 700, 100, 1000));

    /// <summary>Mueve un recuadro. Si tiene otro texto impreso encima, solo se lleva sus órdenes.</summary>
    public static byte[] MoveText(byte[] source, EditableBlock block, double dx, double dy)
    {
        if (block.Over.Count == 0) return MoveText(source, block.PageIndex, block.Bounds, dx, dy);
        PdfContentBounds b = block.Bounds;
        return Rewrite(source, block.PageIndex, b, new PdfContentBounds(b.Left + dx, b.Bottom + dy, b.Right + dx, b.Top + dy), null, delete: false, among: (block, true));
    }

    public static byte[] DeleteText(byte[] source, EditableBlock block) => block.Over.Count == 0 ? DeleteText(source, block.PageIndex, block.Bounds)
        : Rewrite(source, block.PageIndex, block.Bounds, block.Bounds, null, delete: true, among: (block, true));

    /// <summary>Aparta <paramref name="away"/> puntos hacia arriba, fuera de la página, lo que hay impreso encima de un recuadro.</summary>
    internal static byte[] MoveOver(byte[] source, EditableBlock block, double away)
    {
        PdfContentBounds b = new(block.Over.Min(r => r.Bounds.Left), block.Over.Min(r => r.Bounds.Bottom), block.Over.Max(r => r.Bounds.Right), block.Over.Max(r => r.Bounds.Top));
        return Rewrite(source, block.PageIndex, b, new PdfContentBounds(b.Left, b.Bottom + away, b.Right, b.Top + away), null, delete: false, among: (block, false));
    }

    /// <summary>Devuelve a su sitio lo que apartó <see cref="MoveOver"/>: es lo único que hay a esa altura.</summary>
    internal static byte[] MoveBack(byte[] source, int pageIndex, PdfContentBounds zone, double away)
    {
        var from = new PdfContentBounds(zone.Left - 1000, zone.Bottom + away - 500, zone.Right + 1000, zone.Top + away + 500);
        return Rewrite(source, pageIndex, from, new PdfContentBounds(from.Left, from.Bottom - away, from.Right, from.Top - away), null, delete: false, seen: zone);
    }

    public static byte[] DeleteText(byte[] source, int pageIndex, PdfContentBounds region) =>
        Rewrite(source, pageIndex, region, region, null, delete: true);

    /// <summary>Cambia solo el color de unas líneas. No se vuelve a escribir el texto: cada letra se queda en su sitio exacto, también en
    /// un párrafo justificado.</summary>
    public static byte[] PaintText(byte[] source, int pageIndex, IReadOnlyList<PdfContentBounds> rows, PdfRgbColor color) =>
        Rewrite(source, pageIndex, rows[0], rows[0], null, delete: false, rows, color);

    private static byte[] Rewrite(byte[] source, int pageIndex, PdfContentBounds from, PdfContentBounds to, PageObject? target, bool delete,
        IReadOnlyList<PdfContentBounds>? rows = null, PdfRgbColor? paint = null, PdfContentBounds? after = null, double split = 1000,
        (EditableBlock Block, bool Own)? among = null, PdfContentBounds? seen = null,
        Affine? turn = null, PdfContentBounds? keep = null)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        using PdfiumDocument before = PdfiumDocument.Open(source);
        PageGeometry g = before.GetGeometry(pageIndex);
        PdfContentBounds Absolute(PdfContentBounds b) => new(b.Left + g.CropLeft, b.Bottom + g.CropBottom, b.Right + g.CropLeft, b.Top + g.CropBottom);
        Affine move = turn is { } exact ? Affine.Translate(-g.CropLeft, -g.CropBottom).Then(exact).Then(Affine.Translate(g.CropLeft, g.CropBottom)) : Affine.Fit(Absolute(from), Absolute(to));

        List<PdfContentInstruction> content = Normalize(new PdfPageContentReader(document).ReadInstructions(pageIndex), split);
        // PDFium lee el contenido ya normalizado (cada columna, en su propia orden), así que los puestos coinciden.
        IReadOnlyList<PdfiumObject> objects;
        using (PdfiumDocument normalized = PdfiumDocument.Open(PdfAccess.SetPageContent(document, pageIndex, PdfContentStreamWriter.Write(content))))
            objects = normalized.GetObjects(pageIndex);

        var texts = objects.Where(o => o.Type == 1).ToList();
        List<PdfContentInstruction> rewritten = target is null
            ? RewriteText(content, texts, [.. (rows ?? [from]).Select(Absolute)], move, delete, paint, after is { } a ? Absolute(a) : null,
                among is { } one ? Owned(texts, one.Block, one.Own, g) : null)
            : RewriteImage(document, pageIndex, content, objects.Where(o => o.Type is 3 or 5).ToList(), target.Order, move, delete, keep is { } part ? Absolute(part) : null);
        byte[] result = PdfAccess.SetPageContent(document, pageIndex, PdfContentStreamWriter.Write(rewritten), delete ? PdfAccess.NoLongerDrawn(content, rewritten) : null);

        using PdfiumDocument changed = PdfiumDocument.Open(result);
        double grow = target is null ? 3 : 2;
        PageCheck check = PageCheck.Compare(before, changed, pageIndex, [.. (seen is { } only ? [only] : rows ?? [from, to]).Select(b => Grow(b, grow))]);
        if (check.OutsideRatio > 0.0004) throw new NotSupportedException(T("al moverlo cambiaría otra parte de la página, así que se deja como estaba."));
        if (check.InsidePixels == 0 && paint is not null) throw new NotSupportedException(T("este texto no toma el color de la página."));
        if (check.InsidePixels == 0 && move != Affine.Identity) throw new NotSupportedException(T("está recortado por el diseño de la página y no se vería en el sitio nuevo."));
        return result;
    }

    private static PdfContentBounds Grow(PdfContentBounds b, double by) => new(b.Left - by, b.Bottom - by, b.Right + by, b.Top + by);

    /// <summary>Separa en órdenes distintas los trozos de un mismo TJ con un salto de más de 1 em entre ellos (columnas). Se
    /// dibuja exactamente igual.</summary>
    internal static List<PdfContentInstruction> Normalize(IReadOnlyList<PdfContentInstruction> content, double split)
    {
        var result = new List<PdfContentInstruction>(content.Count);
        foreach (PdfContentInstruction ins in content)
        {
            if (ins.Operator != "TJ" || ins.Operands.Count != 1 || ins.Operands[0] is not PdfArray parts) { result.Add(ins); continue; }
            var current = new List<PdfObject>();
            bool hasText = false;
            foreach (PdfObject part in parts)
            {
                if (hasText && part is not PdfString && PdfAccess.Number(part) < -split)
                {
                    result.Add(new PdfContentInstruction("TJ", 0, [new PdfArray(current)]));
                    current = [];
                    hasText = false;
                }
                current.Add(part);
                hasText |= part is PdfString { Bytes.Length: > 0 };
            }
            result.Add(new PdfContentInstruction("TJ", 0, [new PdfArray(current)]));
        }
        return result;
    }

    // ───────────────────────── Texto ─────────────────────────

    private sealed record TextState(Affine Ctm, double Size, double Scale, double Rise, double Leading, IReadOnlyList<PdfContentInstruction> Fill);

    private static List<PdfContentInstruction> RewriteText(List<PdfContentInstruction> content, List<PdfiumObject> texts,
        IReadOnlyList<PdfContentBounds> regions, Affine move, bool delete, PdfRgbColor? paint, PdfContentBounds? after, HashSet<int>? owned = null,
        IReadOnlyDictionary<int, Affine>? moves = null)
    {
        Affine MoveOf(int i) => moves is not null && moves.TryGetValue(i, out Affine own) ? own : move;
        int shows = content.Sum(i => i.Operator is "Tj" or "'" or "\"" or "TJ" && ShowsText(i) ? 1 : 0);
        if (shows != texts.Count) throw new NotSupportedException(T("no se puede saber qué órdenes dibujan este texto."));
        HashSet<int> selected = owned ?? [];
        if (owned is null) foreach (PdfContentBounds region in regions) selected.UnionWith(Within(texts, region));
        // La orden que tiene que ir delante de las elegidas (MoveTail), y las que se guardan hasta pasarla.
        int pivot = after is not { } word ? -1 : Enumerable.Range(0, texts.Count).LastOrDefault(i => !selected.Contains(i)
            && Math.Min(texts[i].Right, word.Right) - Math.Max(texts[i].Left, word.Left) > 0.8 * (texts[i].Right - texts[i].Left)
            && (texts[i].Bottom + texts[i].Top) / 2 > word.Bottom - 1 && (texts[i].Bottom + texts[i].Top) / 2 < word.Top + 1, -1);
        if (after is not null && pivot < 0) throw new NotSupportedException(T("no se encuentra la palabra que se ha escrito."));
        var held = new List<PdfContentInstruction>();
        string heldLook = "";
        var look = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var looks = new Stack<SortedDictionary<string, string>>();
        string Look(TextState s) => string.Join(" ", look.Select(l => l.Value)) + s.Ctm + s.Rise + Describe(s.Fill);
        static string Describe(IEnumerable<PdfContentInstruction> list) => System.Text.Encoding.Latin1.GetString(PdfContentStreamWriter.Write([.. list]));
        if (selected.Count == 0) throw new NotSupportedException(T("este texto está dentro de un grupo de dibujo."));

        var output = new List<PdfContentInstruction>(content.Count + selected.Count * 3);
        var stack = new Stack<TextState>();
        // Un PDF empieza pintando en negro.
        var state = new TextState(Affine.Identity, 0, 1, 0, 0, [new PdfContentInstruction("g", 0, [new PdfInteger(0)])]);
        Affine line = Affine.Identity;   // matriz de la línea en el PDF original
        bool dirty = false;              // la matriz del contenido nuevo ya no es la del original
        bool fresh = true;               // desde la última orden de posición no se ha escrito nada
        int order = -1;
        void SetTm(Affine m) => output.Add(new PdfContentInstruction("Tm", 0, [PdfAccess.R(m.A), PdfAccess.R(m.B), PdfAccess.R(m.C), PdfAccess.R(m.D), PdfAccess.R(m.E), PdfAccess.R(m.F)]));
        void Position(Affine next, PdfContentInstruction ins)
        {
            if (dirty) { SetTm(line); dirty = false; }
            line = next;
            fresh = true;
            output.Add(ins);
        }
        foreach (PdfContentInstruction raw in content)
        {
            PdfContentInstruction ins = raw;
            double V(int i) => i < ins.Operands.Count ? PdfAccess.Number(ins.Operands[i]) : 0;
            if (held.Count > 0 && order >= pivot && ins.Operator is "Tm" or "Td" or "TD" or "T*" or "'" or "\"" or "Tj" or "TJ" or "ET")
            {
                if (Look(state) != heldLook) throw new NotSupportedException(T("lo que va detrás lleva otro formato y no se puede reordenar."));
                output.AddRange(held);
                held.Clear();
                dirty = true;
            }
            if (ins.Operator is "Tf" or "gs") look[ins.Operator] = Describe([ins]);
            else if (ins.Operator is "Tc" or "Tw" or "Tz" or "Tr")
            {
                // Decir «0 Tc» es lo mismo que no decir nada.
                if (V(0) == (ins.Operator == "Tz" ? 100 : 0)) look.Remove(ins.Operator);
                else look[ins.Operator] = $"{V(0):0.####} {ins.Operator}";
            }
            switch (ins.Operator)
            {
                case "q": stack.Push(state); looks.Push(new(look, StringComparer.Ordinal)); break;
                case "Q": if (stack.Count > 0) { state = stack.Pop(); look = looks.Pop(); } break;
                case "cm": state = state with { Ctm = new Affine(V(0), V(1), V(2), V(3), V(4), V(5)).Then(state.Ctm) }; break;
                case "g" or "rg" or "k" or "cs": state = state with { Fill = [ins] }; break;
                case "sc" or "scn": state = state with { Fill = state.Fill[0].Operator == "cs" ? [state.Fill[0], ins] : [ins] }; break;
                case "BT": line = Affine.Identity; dirty = false; fresh = true; break;
                case "Tf": state = state with { Size = V(1) }; break;
                case "Tz": state = state with { Scale = V(0) / 100 }; break;
                case "Ts": state = state with { Rise = V(0) }; break;
                case "TL": state = state with { Leading = V(0) }; break;
                case "Tm": dirty = false; Position(new Affine(V(0), V(1), V(2), V(3), V(4), V(5)), ins); continue;
                case "Td": Position(Affine.Translate(V(0), V(1)).Then(line), ins); continue;
                case "TD": state = state with { Leading = -V(1) }; Position(Affine.Translate(V(0), V(1)).Then(line), ins); continue;
                case "T*": Position(Affine.Translate(0, -state.Leading).Then(line), ins); continue;
                case "'" or "\"":
                    if (ins.Operator == "\"")
                    {
                        output.Add(new PdfContentInstruction("Tw", 0, [ins.Operands[0]]));
                        output.Add(new PdfContentInstruction("Tc", 0, [ins.Operands[1]]));
                    }
                    Position(Affine.Translate(0, -state.Leading).Then(line), new PdfContentInstruction("T*", 0, []));
                    ins = new PdfContentInstruction("Tj", 0, [ins.Operands[ins.Operands.Count - 1]]);
                    goto case "Tj";
                case "Tj":
                case "TJ":
                {
                    if (!ShowsText(ins)) { if (!dirty) output.Add(ins); fresh = false; continue; }
                    order++;
                    bool chosen = selected.Contains(order);
                    if (chosen && delete) { dirty = true; fresh = false; continue; }
                    if (chosen && order < pivot)
                    {
                        Affine at = (fresh && !dirty ? line : StartOf(texts[order], ins, state, line)).Then(state.Ctm).Then(MoveOf(order)).Then(state.Ctm.Inverse());
                        if (held.Count > 0 && Look(state) != heldLook) throw new NotSupportedException(T("lo que va detrás lleva varios formatos y no se puede reordenar."));
                        heldLook = Look(state);
                        held.Add(new PdfContentInstruction("Tm", 0, [PdfAccess.R(at.A), PdfAccess.R(at.B), PdfAccess.R(at.C), PdfAccess.R(at.D), PdfAccess.R(at.E), PdfAccess.R(at.F)]));
                        held.Add(ins);
                        dirty = true;
                        fresh = false;
                        continue;
                    }
                    if (chosen && paint is { } color)
                    {
                        if (dirty) { SetTm(StartOf(texts[order], ins, state, line)); }
                        output.Add(new PdfContentInstruction("rg", 0, [PdfAccess.R(color.Red), PdfAccess.R(color.Green), PdfAccess.R(color.Blue)]));
                        output.Add(ins);
                        output.AddRange(state.Fill);
                        fresh = false;
                        continue;
                    }
                    if (chosen || dirty)
                    {
                        Affine start = fresh && !dirty ? line : StartOf(texts[order], ins, state, line);
                        if (chosen) start = start.Then(state.Ctm).Then(MoveOf(order)).Then(state.Ctm.Inverse());
                        SetTm(start);
                        dirty = true;
                    }
                    fresh = false;
                    output.Add(ins);
                    continue;
                }
            }
            output.Add(ins);
        }
        if (held.Count > 0) throw new NotSupportedException(T("no se puede reordenar lo que va detrás."));
        return output;
    }

    /// <summary>Las órdenes de texto que caen dentro de una zona.</summary>
    private static IEnumerable<int> Within(List<PdfiumObject> texts, PdfContentBounds region)
    {
        for (int i = 0; i < texts.Count; i++)
        {
            PdfiumObject o = texts[i];
            double cy = (o.Bottom + o.Top) / 2;
            if (cy < region.Bottom - 1 || cy > region.Top + 1 || o.Right < region.Left || o.Left > region.Right) continue;
            double covered = Math.Min(o.Right, region.Right + 2) - Math.Max(o.Left, region.Left - 2), width = Math.Max(0.01, o.Right - o.Left);
            if (covered / width > 0.9) yield return i;
            else if (covered / width > 0.25 && covered > 2) throw new NotSupportedException(T("este texto va unido a otro en una sola orden del PDF."));
        }
    }

    /// <summary>Las órdenes que dibujan un recuadro (<paramref name="own"/>) o lo que tiene impreso encima. Cada orden es del texto que tiene una
    /// palabra que empieza donde ella; si va letra a letra, del mismo que la anterior.</summary>
    private static HashSet<int> Owned(List<PdfiumObject> texts, EditableBlock block, bool own, PageGeometry g)
    {
        var mine = block.Rows.SelectMany(r => r.Words).ToList();
        var others = block.Over.SelectMany(r => r.Words).ToList();
        var chosen = new HashSet<int>();
        bool? last = null;
        for (int i = 0; i < texts.Count; i++)
        {
            PdfiumObject o = texts[i];
            double left = o.Left - g.CropLeft, right = o.Right - g.CropLeft, middle = (o.Bottom + o.Top) / 2 - g.CropBottom;
            bool Touches(WordBox w) => middle > w.Bounds.Bottom - 1 && middle < w.Bounds.Top + 1 && Math.Min(right, w.Bounds.Right) - Math.Max(left, w.Bounds.Left) > 0.3;
            double Miss(List<WordBox> words) => words.Where(Touches).Select(w => Math.Min(Math.Abs(w.Bounds.Left - left), Math.Abs(w.Start - (o.OriginX - g.CropLeft)))).DefaultIfEmpty(1e6).Min();
            double a = Miss(mine), b = Miss(others);
            if (a > 1e5 && b > 1e5) { last = null; continue; }
            bool isMine;
            if (a > 1e5 || b > 1e5) isMine = b > 1e5;
            else if (Math.Min(a, b) < 0.6 && Math.Abs(a - b) > 0.6) isMine = a < b;
            else if (last is { } same) isMine = same;
            else throw new NotSupportedException(T("hay dos textos impresos en el mismo sitio y no se pueden separar."));
            last = isMine;
            if (isMine == own) chosen.Add(i);
        }
        return chosen;
    }

    internal static bool ShowsText(PdfContentInstruction ins) => ins.Operands.Count > 0 && ins.Operands[^1] switch
    {
        PdfString s => s.Bytes.Length > 0,
        PdfArray a => a.Any(p => p is PdfString { Bytes.Length: > 0 }),
        _ => false
    };

    /// <summary>La matriz de texto con la que empieza una orden, deducida de dónde la dibuja PDFium.</summary>
    private static Affine StartOf(PdfiumObject o, PdfContentInstruction ins, TextState state, Affine line)
    {
        (double x, double y) = state.Ctm.Inverse().Map(o.OriginX, o.OriginY);
        double lead = 0;
        if (ins.Operands[0] is PdfArray parts)
            foreach (PdfObject part in parts)
            {
                if (part is PdfString) break;
                lead -= PdfAccess.Number(part) / 1000 * state.Size * state.Scale;
            }
        return line with
        {
            E = x - state.Rise * line.C - lead * line.A,
            F = y - state.Rise * line.D - lead * line.B
        };
    }

    // ───────────────────────── Imágenes ─────────────────────────

    private static bool Paints(string op) => op is "Do" or "BI" or "sh" or "Tj" or "TJ" or "'" or "\""
        or "f" or "F" or "f*" or "S" or "s" or "B" or "B*" or "b" or "b*";

    /// <summary>Las órdenes que dibujan una imagen (3) o un grupo (5), en su orden.</summary>
    internal static List<(int Index, int Type)> Draws(PdfDocument document, int pageIndex, IReadOnlyList<PdfContentInstruction> content)
    {
        PdfDictionary? xobjects = PdfAccess.Get(document, PdfAccess.Pages(document)[pageIndex].Resources, "XObject") as PdfDictionary;
        var draws = new List<(int Index, int Type)>();
        for (int i = 0; i < content.Count; i++)
        {
            if (content[i].Operator == "BI") draws.Add((i, 3));
            else if (content[i].Operator == "Do" && content[i].Operands.Count == 1 && content[i].Operands[0] is PdfName name && xobjects is not null
                && PdfAccess.Get(document, xobjects, name.ValueAsLatin1()) is PdfStream x
                && PdfAccess.Get(document, x.Dictionary, "Subtype") is PdfName subtype)
                draws.Add((i, subtype.ValueAsLatin1() == "Form" ? 5 : 3));
        }
        return draws;
    }

    private static List<PdfContentInstruction> RewriteImage(PdfDocument document, int pageIndex, List<PdfContentInstruction> content,
        List<PdfiumObject> objects, int target, Affine move, bool delete, PdfContentBounds? keep = null)
    {
        List<(int Index, int Type)> draws = Draws(document, pageIndex, content);
        if (draws.Count != objects.Count || draws.Where((d, i) => d.Type != objects[i].Type).Any() || target >= draws.Count)
            throw new NotSupportedException(T("no se puede saber qué orden dibuja esta imagen."));
        int at = draws[target].Index;
        if (delete) return [.. content.Where((_, i) => i != at)];

        // Parejas q…Q, con la matriz al entrar y cuántas cosas pinta cada una.
        var open = new Stack<(int Start, Affine Ctm)>();
        Affine ctm = Affine.Identity, atCtm = Affine.Identity;
        var enclosing = new List<(int Start, int End, Affine Ctm)>();
        for (int i = 0; i < content.Count; i++)
        {
            PdfContentInstruction ins = content[i];
            if (ins.Operator == "q") open.Push((i, ctm));
            else if (ins.Operator == "Q" && open.Count > 0)
            {
                var (start, saved) = open.Pop();
                ctm = saved;
                if (start < at && at < i) enclosing.Add((start, i, saved));
            }
            else if (ins.Operator == "cm" && ins.Operands.Count == 6)
                ctm = new Affine(PdfAccess.Number(ins.Operands[0]), PdfAccess.Number(ins.Operands[1]), PdfAccess.Number(ins.Operands[2]),
                    PdfAccess.Number(ins.Operands[3]), PdfAccess.Number(ins.Operands[4]), PdfAccess.Number(ins.Operands[5])).Then(ctm);
            if (i == at) atCtm = ctm;
        }
        // El grupo más grande que solo pinta esta imagen: así su recorte se mueve con ella.
        (int Start, int End, Affine Ctm)? group = null;
        var painted = new int[content.Count + 1];
        for (int i = 0; i < content.Count; i++) painted[i + 1] = painted[i] + (Paints(content[i].Operator) ? 1 : 0);
        foreach (var pair in enclosing)
        {
            if (painted[pair.End + 1] - painted[pair.Start] != 1) break;
            group = pair;
        }
        Affine basis = group?.Ctm ?? atCtm;
        Affine local = basis.Then(move).Then(basis.Inverse());
        var cm = new PdfContentInstruction("cm", 0, new[] { local.A, local.B, local.C, local.D, local.E, local.F }.Select(v => (PdfObject)new PdfReal(Math.Round(v, 7))));
        var output = new List<PdfContentInstruction>(content.Count + 3);
        for (int i = 0; i < content.Count; i++)
        {
            if (keep is { } part && i == at)
            {
                // El recorte, en las medidas de quien dibuja la imagen: puede estar girada.
                Affine back = atCtm.Inverse();
                PdfContentInstruction Corner(string op, double x, double y) => back.Map(x, y) is var p
                    ? new(op, 0, [new PdfReal(Math.Round(p.X, 7)), new PdfReal(Math.Round(p.Y, 7))]) : null!;
                output.AddRange([new("q", 0, []), Corner("m", part.Left, part.Bottom), Corner("l", part.Right, part.Bottom), Corner("l", part.Right, part.Top), Corner("l", part.Left, part.Top),
                    new("h", 0, []), new("W", 0, []), new("n", 0, []), content[i], new("Q", 0, [])]);
                continue;
            }
            if (group is null && i == at)
            {
                output.Add(new PdfContentInstruction("q", 0, []));
                output.Add(cm);
                output.Add(content[i]);
                output.Add(new PdfContentInstruction("Q", 0, []));
                continue;
            }
            output.Add(content[i]);
            if (group is { } g && i == g.Start) output.Add(cm);
        }
        return output;
    }
}

/// <summary>Compara cómo se pinta una página antes y después de un cambio.</summary>
public readonly record struct PageCheck(double OutsideRatio, int InsidePixels)
{
    /// <param name="zones">Donde sí puede cambiar, en puntos relativos a la caja visible.</param>
    public static PageCheck Compare(PdfiumDocument before, PdfiumDocument after, int pageIndex, IReadOnlyList<PdfContentBounds> zones)
    {
        PageGeometry g = before.GetGeometry(pageIndex);
        if (after.GetGeometry(pageIndex) != g) return new(1, 0);
        double scale = Math.Min(1.5, 1400 / Math.Max(1, Math.Max(g.Width, g.Height)));
        PageBitmap a = before.Render(pageIndex, scale), b = after.Render(pageIndex, scale);
        if (a.Width != b.Width || a.Height != b.Height) return new(1, 0);
        var rects = zones.Select(z =>
        {
            var (x0, y0) = g.ToDevice(z.Left + g.CropLeft, z.Top + g.CropBottom, scale);
            var (x1, y1) = g.ToDevice(z.Right + g.CropLeft, z.Bottom + g.CropBottom, scale);
            return (L: Math.Min(x0, x1) - 2, T: Math.Min(y0, y1) - 2, R: Math.Max(x0, x1) + 2, B: Math.Max(y0, y1) + 2);
        }).ToList();
        // Cuántas zonas tapan cada punto, con sumas acumuladas: preguntarlo zona por zona, con miles de trazos, no acaba.
        int wide = a.Width + 1;
        var cover = new int[wide * (a.Height + 1)];
        foreach (var r in rects)
        {
            int l = (int)Math.Clamp(Math.Ceiling(r.L), 0, a.Width), t = (int)Math.Clamp(Math.Ceiling(r.T), 0, a.Height);
            int e = (int)Math.Clamp(Math.Floor(r.R) + 1, 0, a.Width), f = (int)Math.Clamp(Math.Floor(r.B) + 1, 0, a.Height);
            if (e <= l || f <= t) continue;
            cover[t * wide + l]++; cover[t * wide + e]--; cover[f * wide + l]--; cover[f * wide + e]++;
        }
        for (int y = 0; y <= a.Height; y++)
            for (int x = 1; x < wide; x++) cover[y * wide + x] += cover[y * wide + x - 1];
        for (int y = 1; y <= a.Height; y++)
            for (int x = 0; x < wide; x++) cover[y * wide + x] += cover[(y - 1) * wide + x];
        int outside = 0, inside = 0;
        for (int y = 0; y < a.Height; y++)
        {
            int row = y * a.Stride;
            if (a.Bgra.AsSpan(row, a.Stride).SequenceEqual(b.Bgra.AsSpan(row, a.Stride))) continue;
            for (int x = 0; x < a.Width; x++)
            {
                int i = row + x * 4;
                if (Math.Abs(a.Bgra[i] - b.Bgra[i]) <= 24 && Math.Abs(a.Bgra[i + 1] - b.Bgra[i + 1]) <= 24 && Math.Abs(a.Bgra[i + 2] - b.Bgra[i + 2]) <= 24) continue;
                if (cover[y * wide + x] > 0) inside++;
                else outside++;
            }
        }
        return new((double)outside / (a.Width * a.Height), inside);
    }
}

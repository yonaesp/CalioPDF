using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Parsing;

namespace CalioPdf.Core.Pdf;

/// <summary>Deja libre un texto para que pueda crecer, sin que se note nada: le quita el recorte que lo encierra o lo saca de debajo de lo que se dibuja después. Muchos programas
/// recortan cada línea a su medida justa, y el motor se niega a escribir una letra más. Si la página no se ve exactamente igual, no vale.</summary>
public static partial class PageSurgeon
{
    /// <summary>Las formas de dejarlo libre, de la que menos toca a la que más. Cada una ya comprobada.</summary>
    /// <param name="need">El sitio que va a ocupar, en puntos relativos a la caja visible.</param>
    internal static IEnumerable<byte[]> Free(byte[] source, EditableBlock block, PdfContentBounds need)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        using PdfiumDocument before = PdfiumDocument.Open(source);
        PageGeometry g = before.GetGeometry(block.PageIndex);
        PdfContentBounds Absolute(PdfContentBounds b) => new(b.Left + g.CropLeft, b.Bottom + g.CropBottom, b.Right + g.CropLeft, b.Top + g.CropBottom);
        List<PdfContentInstruction> content = Normalize(new PdfPageContentReader(document).ReadInstructions(block.PageIndex), 1000);
        List<PdfiumObject> texts;
        using (PdfiumDocument normalized = PdfiumDocument.Open(PdfAccess.SetPageContent(document, block.PageIndex, PdfContentStreamWriter.Write(content))))
            texts = [.. normalized.GetObjects(block.PageIndex).Where(o => o.Type == 1)];
        if (content.Sum(i => i.Operator is "Tj" or "'" or "\"" or "TJ" && ShowsText(i) ? 1 : 0) != texts.Count) yield break;
        PdfContentBounds[] rows = [.. block.Rows.Select(r => Absolute(r.Bounds))];
        HashSet<int> chosen = [.. rows.SelectMany(r => Within(texts, r))];
        if (chosen.Count == 0 || Trace(content, texts, chosen, Absolute(need)) is not { } traced) yield break;

        if (traced.Clips.Count > 0)
        {
            // El recorte deja de recortar y la orden que lo cerraba, que no pinta, se queda.
            var open = content.Where((_, i) => !traced.Clips.Contains(i)).ToList();
            if (Same(open) is { } freed) yield return freed;
        }
        if (traced.Tail is { } tail)
        {
            // Lo etiquetado se va entero con su etiqueta: la de antes se queda vacía y sin número, que no puede haber dos iguales.
            var emptied = content.Select((c, i) => traced.Emptied.Contains(i) ? new PdfContentInstruction("BMC", 0, [new PdfName("Artifact"u8)]) : c).ToList();
            List<PdfContentInstruction> rest = RewriteText(emptied, texts, [], Affine.Identity, delete: true, null, null, traced.Chosen);
            if (Same([new("q", 0, []), .. rest, .. Enumerable.Repeat(new PdfContentInstruction("Q", 0, []), traced.Depth + 1), .. tail]) is { } raised) yield return raised;
        }

        byte[]? Same(List<PdfContentInstruction> made)
        {
            byte[] result = PdfAccess.SetPageContent(document, block.PageIndex, PdfContentStreamWriter.Write(made));
            using PdfiumDocument changed = PdfiumDocument.Open(result);
            return PageCheck.Compare(before, changed, block.PageIndex, []).OutsideRatio <= 0.00001 ? result : null;
        }
    }

    /// <summary>Qué recortes estorban a esas órdenes de texto y cómo se escribirían sueltas, al final. Null si la página no se entiende.</summary>
    private static (HashSet<int> Clips, List<PdfContentInstruction>? Tail, int Depth, HashSet<int> Chosen, HashSet<int> Emptied)? Trace(List<PdfContentInstruction> content, List<PdfiumObject> texts, HashSet<int> chosen, PdfContentBounds need)
    {
        var clips = new HashSet<int>();
        var tail = new List<PdfContentInstruction>();
        if (WithTheirTags(content, chosen) is not { } whole) return null;
        HashSet<int> moved = whole.Chosen ?? [];
        bool fixedPlace = whole.Chosen is null;
        IReadOnlyList<int> written = [];
        var state = new TextState(Affine.Identity, 0, 1, 0, 0, [new PdfContentInstruction("g", 0, [new PdfInteger(0)])]);
        var look = new SortedDictionary<string, PdfContentInstruction>(StringComparer.Ordinal);
        IReadOnlyList<(int At, PdfContentBounds Box)> active = [];
        var stack = new Stack<(TextState State, SortedDictionary<string, PdfContentInstruction> Look, IReadOnlyList<(int, PdfContentBounds)> Active)>();
        var marks = new List<int>();
        double left = double.MaxValue, bottom = double.MaxValue, right = double.MinValue, top = double.MinValue;
        int cut = -1, order = -1;
        Affine line = Affine.Identity;
        for (int i = 0; i < content.Count; i++)
        {
            PdfContentInstruction ins = content[i];
            double V(int k) => k < ins.Operands.Count ? PdfAccess.Number(ins.Operands[k]) : 0;
            void Point(double x, double y)
            {
                (x, y) = state.Ctm.Map(x, y);
                (left, bottom, right, top) = (Math.Min(left, x), Math.Min(bottom, y), Math.Max(right, x), Math.Max(top, y));
            }
            switch (ins.Operator)
            {
                case "q": stack.Push((state, new(look, StringComparer.Ordinal), active)); break;
                case "Q":
                    if (stack.Count == 0) return null;
                    (state, look, active) = stack.Pop();
                    break;
                case "cm": state = state with { Ctm = new Affine(V(0), V(1), V(2), V(3), V(4), V(5)).Then(state.Ctm) }; break;
                case "g" or "rg" or "k" or "cs": state = state with { Fill = [ins] }; break;
                case "sc" or "scn": state = state with { Fill = state.Fill[0].Operator == "cs" ? [state.Fill[0], ins] : [ins] }; break;
                case "BT": line = Affine.Identity; break;
                case "TL": state = state with { Leading = V(0) }; break;
                case "Tm": line = new Affine(V(0), V(1), V(2), V(3), V(4), V(5)); break;
                case "Td": line = Affine.Translate(V(0), V(1)).Then(line); break;
                case "TD": state = state with { Leading = -V(1) }; line = Affine.Translate(V(0), V(1)).Then(line); break;
                case "T*": line = Affine.Translate(0, -state.Leading).Then(line); break;
                case "Tf": state = state with { Size = V(1) }; look["Tf"] = ins; break;
                case "Tz": state = state with { Scale = V(0) / 100 }; look["Tz"] = ins; break;
                case "Ts": state = state with { Rise = V(0) }; look["Ts"] = ins; break;
                case "Tc" or "Tw" or "Tr" or "gs": look[ins.Operator] = ins; break;
                case "BMC" or "BDC": marks.Add(i); break;
                case "EMC": if (marks.Count > 0) marks.RemoveAt(marks.Count - 1); break;
                case "m" or "l": Point(V(0), V(1)); break;
                case "c": Point(V(0), V(1)); Point(V(2), V(3)); Point(V(4), V(5)); break;
                case "v" or "y": Point(V(0), V(1)); Point(V(2), V(3)); break;
                case "re": Point(V(0), V(1)); Point(V(0) + V(2), V(1)); Point(V(0), V(1) + V(3)); Point(V(0) + V(2), V(1) + V(3)); break;
                case "W" or "W*": cut = i; break;
                case "n" or "f" or "F" or "f*" or "S" or "s" or "B" or "B*" or "b" or "b*":
                    if (cut >= 0 && right >= left) active = [.. active, (cut, new PdfContentBounds(left, bottom, right, top))];
                    (left, bottom, right, top, cut) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, -1);
                    break;
                case "Tj" or "TJ" or "'" or "\"":
                    if (ins.Operator is "'" or "\"") line = Affine.Translate(0, -state.Leading).Then(line);
                    if (!ShowsText(ins)) break;
                    order++;
                    if (chosen.Contains(order)) clips.UnionWith(active.Where(a => a.Box.Left > need.Left || a.Box.Right < need.Right || a.Box.Bottom > need.Bottom || a.Box.Top < need.Top).Select(a => a.At));
                    if (!moved.Contains(order)) break;
                    // «'» y «"» traen además su salto de línea y su separación: no se sacan.
                    if (ins.Operator is "'" or "\"") { fixedPlace = true; break; }
                    Affine m = state.Ctm;
                    if (!written.SequenceEqual(marks))
                    {
                        tail.AddRange(written.Select(_ => new PdfContentInstruction("EMC", 0, [])));
                        written = [.. marks];
                        tail.AddRange(written.Select(k => content[k]));
                    }
                    tail.Add(new("q", 0, []));
                    tail.Add(new("cm", 0, [PdfAccess.R(m.A), PdfAccess.R(m.B), PdfAccess.R(m.C), PdfAccess.R(m.D), PdfAccess.R(m.E), PdfAccess.R(m.F)]));
                    tail.AddRange(state.Fill);
                    tail.AddRange(look.Values);
                    tail.Add(new("BT", 0, []));
                    Affine at = StartOf(texts[order], ins, state, line);
                    tail.Add(new("Tm", 0, [PdfAccess.R(at.A), PdfAccess.R(at.B), PdfAccess.R(at.C), PdfAccess.R(at.D), PdfAccess.R(at.E), PdfAccess.R(at.F)]));
                    tail.Add(ins);
                    tail.Add(new("ET", 0, []));
                    tail.Add(new("Q", 0, []));
                    break;
            }
        }
        tail.AddRange(written.Select(_ => new PdfContentInstruction("EMC", 0, [])));
        return (clips, fixedPlace || tail.Count == 0 ? null : tail, stack.Count, moved, whole.Emptied);
    }

    /// <summary>Las órdenes elegidas y las que comparten etiqueta con ellas (un párrafo entero, si está etiquetado), y las etiquetas que se quedarían vacías.
    /// Sin órdenes, si esa etiqueta lleva además un dibujo: no se puede sacar. Null si las etiquetas no cuadran.</summary>
    private static (HashSet<int>? Chosen, HashSet<int> Emptied)? WithTheirTags(List<PdfContentInstruction> content, HashSet<int> chosen)
    {
        var tags = new Dictionary<int, (List<int> Shows, List<int> Inner, bool Drawn)>();
        var open = new List<(int At, bool Numbered)>();
        int order = -1;
        for (int i = 0; i < content.Count; i++)
        {
            PdfContentInstruction ins = content[i];
            int outer = open.FindIndex(m => m.Numbered);
            switch (ins.Operator)
            {
                case "BMC" or "BDC":
                    // Las capas (OC) y los adornos (Artifact) se pueden repetir; lo demás lleva un número que es solo suyo.
                    string name = ins.Operands.Count > 0 && ins.Operands[0] is PdfName n ? n.ValueAsLatin1() : "";
                    open.Add((i, ins.Operator == "BDC" && name is not ("OC" or "Artifact")));
                    if (outer >= 0) tags[open[outer].At].Inner.Add(i);
                    else if (open[^1].Numbered) tags[i] = ([], [i], false);
                    break;
                case "EMC":
                    if (open.Count == 0) return null;
                    open.RemoveAt(open.Count - 1);
                    break;
                case "Tj" or "TJ" or "'" or "\"":
                    if (!ShowsText(ins)) break;
                    order++;
                    if (outer >= 0) tags[open[outer].At].Shows.Add(order);
                    break;
                default:
                    if (outer >= 0 && Paints(ins.Operator)) tags[open[outer].At] = tags[open[outer].At] with { Drawn = true };
                    break;
            }
        }
        var mine = tags.Values.Where(t => t.Shows.Any(chosen.Contains)).ToList();
        if (mine.Any(t => t.Drawn)) return (null, []);
        return ([.. chosen, .. mine.SelectMany(t => t.Shows)], [.. mine.SelectMany(t => t.Inner)]);
    }
}

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Parsing;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Tools;

/// <summary>Cambia a grises los colores del texto y de los dibujos. El conversor del motor no admite los PDF etiquetados, que son todos
/// los de Word, ni las imágenes dentro del contenido.</summary>
public static partial class GrayConverter
{
    public static byte[] Run(byte[] source)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        var update = new PdfIncrementalUpdateBuilder(document);
        var reader = new PdfPageContentReader(document);
        IReadOnlyList<PageNode> pages = Pages(document);
        var forms = new HashSet<int>();
        var notes = new HashSet<int>();
        bool any = false;
        for (int i = 0; i < pages.Count; i++)
        {
            PdfDictionary page = pages[i].Dictionary;
            List<PdfContentInstruction> old = [.. reader.ReadInstructions(i)];
            if (Convert(document, pages[i].Resources, old) is { } gray)
                page = With(page, ("Contents", update.AddObject(Deflate(PdfContentStreamWriter.Write(gray)))));
            Forms(pages[i].Resources, pages[i].Resources);
            if (Get(document, page, "Annots") is PdfArray annots)
            {
                bool inside = false;
                List<PdfObject> list = [.. annots];
                for (int a = 0; a < list.Count; a++)
                {
                    if (Resolve(document, list[a]) is not PdfDictionary annot) continue;
                    if (Get(document, annot, "AP") is PdfDictionary ap && ap.TryGetValue(N("N"), out PdfObject? look)) Appearance(look, 0);
                    if (Note(document, annot) is not { } plain) continue;
                    if (list[a] is not PdfIndirectReference reference) { list[a] = plain; inside = true; }
                    else if (notes.Add(reference.ObjectNumber)) { update.ReplaceObject(reference.ObjectNumber, plain); any = true; }
                }
                if (inside) page = With(page, ("Annots", new PdfArray(list)));
            }
            if (ReferenceEquals(page, pages[i].Dictionary)) continue;
            update.ReplaceObject(pages[i].Reference.ObjectNumber, page);
            any = true;
        }
        return any ? update.Build() : source;

        void Appearance(PdfObject look, int depth)
        {
            if (Resolve(document, look) is PdfDictionary states && depth == 0) { foreach (var state in states) Appearance(state.Value, 1); return; }
            if (look is PdfIndirectReference reference) Form(reference, new PdfDictionary([]));
        }

        void Forms(PdfDictionary resources, PdfDictionary inherited)
        {
            if (Get(document, resources, "XObject") is not PdfDictionary entries) return;
            foreach (var entry in entries) if (entry.Value is PdfIndirectReference reference) Form(reference, inherited);
        }

        void Form(PdfIndirectReference reference, PdfDictionary inherited)
        {
            Limits.Deep();
            if (!forms.Add(reference.ObjectNumber) || Resolve(document, reference) is not PdfStream stream
                || Get(document, stream.Dictionary, "Subtype") is not PdfName type || type.ValueAsLatin1() != "Form") return;
            PdfDictionary own = Get(document, stream.Dictionary, "Resources") as PdfDictionary ?? inherited;
            try
            {
                List<PdfContentInstruction> old = [.. PdfContentStreamReader.Read(KillerPdf.Engine.Filters.PdfStreamDecoder.Decode(stream))];
                if (Convert(document, own, old) is { } gray)
                {
                    PdfStream packed = Deflate(PdfContentStreamWriter.Write(gray));
                    update.ReplaceObject(reference.ObjectNumber, new PdfStream(With(stream.Dictionary, ("Filter", N("FlateDecode")), ("DecodeParms", null), ("DL", null), ("Length", null)), packed.EncodedData.Span));
                    any = true;
                }
            }
            catch (Exception e) when (e is FormatException or NotSupportedException or InvalidOperationException) { }
            Forms(own, own);
        }
    }

    /// <summary>La anotación con sus propios colores en gris, o null si no tenía. Con ellos la pinta cada visor cuando no trae dibujo (el marco de un enlace, el de una casilla).</summary>
    private static PdfDictionary? Note(PdfDocument document, PdfDictionary annotation)
    {
        PdfDictionary made = annotation;
        foreach (string key in new[] { "C", "IC" }) if (Plain(document, annotation, key) is { } gray) made = With(made, (key, gray));
        if (Get(document, annotation, "MK") is PdfDictionary look)
        {
            PdfDictionary marks = look;
            foreach (string key in new[] { "BC", "BG" }) if (Plain(document, look, key) is { } gray) marks = With(marks, (key, gray));
            if (!ReferenceEquals(marks, look)) made = With(made, ("MK", marks));
        }
        if (Get(document, annotation, "DA") is PdfString letters)
        {
            string text = Encoding.Latin1.GetString(letters.Bytes.Span);
            string plain = TextColor().Replace(text, m => Gray([.. m.Groups[1].Captures.Select(c => double.Parse(c.Value, CultureInfo.InvariantCulture))]).ToString("0.####", CultureInfo.InvariantCulture) + " g");
            if (plain != text) made = With(made, ("DA", new PdfString(Encoding.Latin1.GetBytes(plain), PdfStringForm.Literal)));
        }
        return ReferenceEquals(made, annotation) ? null : made;
    }

    private static PdfArray? Plain(PdfDocument document, PdfDictionary dictionary, string key) =>
        NumberArray(document, Get(document, dictionary, key)) is { Length: 3 or 4 } color ? Numbers(Gray(color)) : null;

    private static double Gray(double[] color)
    {
        double[] v = [.. color.Select(c => Math.Clamp(c, 0, 1))];
        return Math.Round(v.Length switch
        {
            1 => v[0], 3 => 0.299 * v[0] + 0.587 * v[1] + 0.114 * v[2],
            4 => 1 - Math.Min(1, 0.299 * v[0] + 0.587 * v[1] + 0.114 * v[2] + v[3]), _ => 0
        }, 4);
    }

    [GeneratedRegex(@"(?:(?<![\w.+-])([-+]?(?>\d+(?:\.\d*)?|\.\d+))(?>\s+)){3,4}(?:rg|k)(?!\w)")] private static partial Regex TextColor();

    private static List<PdfContentInstruction>? Convert(PdfDocument document, PdfDictionary resources, List<PdfContentInstruction> source)
    {
        PdfDictionary? spaces = Get(document, resources, "ColorSpace") as PdfDictionary;
        var result = new List<PdfContentInstruction>(source.Count);
        var stack = new Stack<(int, int)>();
        // Cuántos números lleva el color de relleno y de trazo; 0, si no es un espacio que se sepa pasar a grises.
        int fill = 1, stroke = 1;
        bool changed = false;
        foreach (PdfContentInstruction ins in source)
        {
            switch (ins.Operator)
            {
                case "q": stack.Push((fill, stroke)); break;
                case "Q": if (stack.TryPop(out var before)) (fill, stroke) = before; break;
                case "g": fill = 1; break;
                case "G": stroke = 1; break;
                case "rg" or "k": Set(false, ins); fill = 1; continue;
                case "RG" or "K": Set(true, ins); stroke = 1; continue;
                case "cs" or "CS" when ins.Operands is [PdfName name]:
                    int n = Components(name);
                    if (ins.Operator == "cs") fill = n; else stroke = n;
                    if (n == 0) break;
                    changed = true;
                    result.Add(new(ins.Operator == "cs" ? "g" : "G", ins.Offset, [new PdfInteger(0)]));
                    continue;
                case "sc" or "scn" when fill > 0 && ins.Operands.Count == fill: Set(false, ins); continue;
                case "SC" or "SCN" when stroke > 0 && ins.Operands.Count == stroke: Set(true, ins); continue;
            }
            result.Add(ins);
        }
        return changed ? result : null;

        void Set(bool line, PdfContentInstruction ins)
        {
            result.Add(new(line ? "G" : "g", ins.Offset, [new PdfReal(Gray([.. ins.Operands.Select(o => Number(o))]))]));
            changed = true;
        }

        int Components(PdfName name)
        {
            PdfObject? space = name.ValueAsLatin1().StartsWith("Device", StringComparison.Ordinal) ? name : spaces is null ? null : Get(document, spaces, name.ValueAsLatin1());
            return ImageRecoder.Components(document, space);
        }
    }
}

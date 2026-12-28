using CalioPdf.Core.Editing;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Filters;
using KillerPdf.Engine.Fonts;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Parsing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Archive;

/// <summary>Qué letras se escriben con cada fuente y en qué páginas: hace falta para incrustar solo esas.</summary>
internal sealed class FontUsage(PdfDocument document, CancellationToken cancel = default)
{
    public sealed class Entry(PdfDictionary font)
    {
        public PdfDictionary Font { get; } = font;
        public Dictionary<uint, string> Codes { get; } = [];
        public HashSet<int> Pages { get; } = [];
        public PdfExtractionFont? Reader { get; set; }
    }

    /// <summary>Por número de objeto. Las que van escritas dentro del propio diccionario de recursos llevan un número negativo.</summary>
    public Dictionary<int, Entry> Fonts { get; } = [];
    /// <summary>Páginas con algo que no se puede archivar tal cual.</summary>
    public HashSet<int> Hard { get; } = [];

    private readonly Dictionary<PdfDictionary, int> _loose = new(ReferenceEqualityComparer.Instance);

    private readonly HashSet<(PdfStream Form, PdfDictionary Inherited, int Page, Entry? Font, int Mode)> _read = [];

    public void ReadPage(int page, PdfDictionary dictionary, PdfDictionary resources)
    {
        Read(new PdfPageContentReader(document).ReadInstructions(page), resources, page, 0, null, 0);
        if (Get(document, dictionary, "Annots") is not PdfArray annots) return;
        foreach (PdfObject a in annots)
            if (Resolve(document, a) is PdfDictionary annot && Get(document, annot, "AP") is PdfDictionary ap && Get(document, ap, "N") is { } look)
            {
                if (look is PdfStream one) Form(one, Dict(), page, 0, null, 0);
                else if (look is PdfDictionary states) foreach (var state in states) if (Resolve(document, state.Value) is PdfStream s) Form(s, Dict(), page, 0, null, 0);
            }
    }

    private void Form(PdfStream form, PdfDictionary inherited, int page, int depth, Entry? font, int mode)
    {
        // El mismo dibujo con la misma letra da lo mismo: leerlo otra vez, dentro de otros, puede no acabar.
        if (depth > 12 || !_read.Add((form, inherited, page, font, mode))) return;
        PdfContentInstruction[] content;
        try { content = [.. PdfContentStreamReader.Read(PdfStreamDecoder.Decode(form))]; }
        catch (Exception e) when (e is FormatException or NotSupportedException or InvalidOperationException) { Hard.Add(page); return; }
        Read(content, Get(document, form.Dictionary, "Resources") as PdfDictionary ?? inherited, page, depth + 1, font, mode);
    }

    private void Read(IEnumerable<PdfContentInstruction> content, PdfDictionary resources, int page, int depth, Entry? font, int mode)
    {
        var fonts = Get(document, resources, "Font") as PdfDictionary;
        var objects = Get(document, resources, "XObject") as PdfDictionary;
        var states = Get(document, resources, "ExtGState") as PdfDictionary;
        if (Get(document, resources, "Pattern") is PdfDictionary patterns)
            foreach (var pattern in patterns) if (Resolve(document, pattern.Value) is PdfStream tile) Form(tile, resources, page, depth, null, 0);
        foreach (string kind in new[] { "ColorSpace", "Shading", "Pattern", "XObject" })
            if (Get(document, resources, kind) is PdfDictionary entries) foreach (var entry in entries) if (Inks(entry.Value, 0)) Hard.Add(page);
        var saved = new Stack<(Entry?, int)>();
        cancel.ThrowIfCancellationRequested();
        foreach (PdfContentInstruction ins in content)
            switch (ins.Operator)
            {
                case "q": saved.Push((font, mode)); break;
                case "Q": if (saved.TryPop(out var before)) (font, mode) = before; break;
                case "Tr": mode = (int)Number(ins.Operands.FirstOrDefault()); break;
                case "Tf" when ins.Operands is [PdfName name, ..]: font = Entry_(fonts, name); break;
                case "gs" when ins.Operands is [PdfName state] && states is not null && Get(document, states, state.ValueAsLatin1()) is PdfDictionary facts && Get(document, facts, "Font") is PdfArray { Count: 2 } set:
                    font = Entry_(set[0]); break;
                case "Tj" or "'" or "\"" when mode != 3 && ins.Operands.LastOrDefault() is PdfString text: Show(font, text, page); break;
                case "TJ" when mode != 3 && ins.Operands is [PdfArray list]: foreach (PdfObject part in list) if (part is PdfString text) Show(font, text, page); break;
                case "Do" when ins.Operands is [PdfName drawn] && objects is not null && Get(document, objects, drawn.ValueAsLatin1()) is PdfStream form
                    && Get(document, form.Dictionary, "Subtype") is PdfName type && type.ValueAsLatin1() == "Form": Form(form, resources, page, depth, font, mode); break;
            }
    }

    /// <summary>Si ese color, degradado o imagen usa una mezcla de tintas sin explicar.</summary>
    private bool Inks(PdfObject value, int depth)
    {
        if (depth > 4) return false;
        switch (Resolve(document, value))
        {
            case PdfArray { Count: >= 2 } parts: return parts.Count >= 4 && Resolve(document, parts[0]) is PdfName kind && kind.ValueAsLatin1() == "DeviceN" ? Unnamed(parts) : parts.Count < 6 && parts.Any(p => p is not PdfInteger and not PdfReal && Inks(p, depth + 1));
            case PdfStream stream: return new[] { "ColorSpace", "Shading" }.Any(k => stream.Dictionary.TryGetValue(N(k), out PdfObject? inner) && Inks(inner, depth + 1));
            case PdfDictionary facts: return new[] { "ColorSpace", "Shading" }.Any(k => facts.TryGetValue(N(k), out PdfObject? inner) && Inks(inner, depth + 1));
            default: return false;
        }
    }

    /// <summary>Una mezcla de tintas de las que no se dice cómo es cada una.</summary>
    private bool Unnamed(PdfArray space)
    {
        if (Resolve(document, space[1]) is not PdfArray inks) return false;
        var known = space.Count > 4 && Resolve(document, space[4]) is PdfDictionary facts ? Get(document, facts, "Colorants") as PdfDictionary : null;
        return inks.Select(i => Resolve(document, i)).OfType<PdfName>().Any(i => i.ValueAsLatin1() is not ("Cyan" or "Magenta" or "Yellow" or "Black" or "None") && known?.ContainsKey(i) != true);
    }

    private Entry? Entry_(PdfDictionary? fonts, PdfName name) => fonts is not null && fonts.TryGetValue(name, out PdfObject? value) ? Entry_(value) : null;

    private Entry? Entry_(PdfObject value)
    {
        if (Resolve(document, value) is not PdfDictionary font) return null;
        int key;
        if (value is PdfIndirectReference reference) key = reference.ObjectNumber;
        else if (!_loose.TryGetValue(font, out key)) _loose[font] = key = -1 - _loose.Count;
        if (Fonts.TryGetValue(key, out Entry? known)) return known;
        var entry = new Entry(font);
        try { entry.Reader = PdfFontResourceReader.Read(document, font); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { }
        return Fonts[key] = entry;
    }

    private void Show(Entry? font, PdfString text, int page)
    {
        if (font is null) return;
        font.Pages.Add(page);
        if (font.Reader is not { } reader) return;
        foreach (PdfDecodedCharacter c in reader.Decode(text.Bytes)) font.Codes.TryAdd(c.Code, c.Text);
    }
}

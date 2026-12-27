using CalioPdf.Core.Editing;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Parsing;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Ocr;

/// <summary>El texto invisible de una página: la capa que deja un reconocimiento de texto.</summary>
public static class HiddenText
{
    /// <summary>Lo quita del contenido de esas páginas. Lo que se ve no cambia.</summary>
    public static (byte[] Bytes, int Pages) Remove(byte[] source, IEnumerable<int> pages)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        var reader = new PdfPageContentReader(document);
        var nodes = Pages(document);
        PdfIncrementalUpdateBuilder? update = null;
        // El OCR suele dejar su texto en un grupo aparte, no en la propia página.
        var forms = new Dictionary<int, bool>();
        int changed = 0;
        foreach (int page in pages)
        {
            IReadOnlyList<PdfContentInstruction> all;
            try { all = [.. reader.ReadInstructions(page)]; }
            catch (Exception ex) when (TextEditService.IsEngineRefusal(ex)) { continue; }
            (List<PdfContentInstruction> kept, bool own, bool inside) = Filter(all, nodes[page].Resources, 0, 0);
            if (own)
            {
                update ??= new PdfIncrementalUpdateBuilder(document);
                update.ReplaceObject(nodes[page].Reference.ObjectNumber, With(nodes[page].Dictionary, ("Contents", update.AddObject(Deflate(PdfContentStreamWriter.Write(kept))))));
            }
            if (own || inside) changed++;
        }
        return (update?.Build() ?? source, changed);

        (List<PdfContentInstruction> Kept, bool Own, bool Inside) Filter(IReadOnlyList<PdfContentInstruction> content, PdfDictionary resources, int mode, int depth)
        {
            var kept = new List<PdfContentInstruction>(content.Count);
            var saved = new Stack<int>();
            bool own = false, inside = false;
            var objects = Get(document, resources, "XObject") as PdfDictionary;
            foreach (PdfContentInstruction ins in content)
            {
                switch (ins.Operator)
                {
                    case "q": saved.Push(mode); break;
                    case "Q": if (saved.Count > 0) mode = saved.Pop(); break;
                    case "Tr": if (ins.Operands.Count == 1) mode = (int)Number(ins.Operands[0]); break;
                    case "Tj" or "TJ" or "'" or "\"" when mode == 3: own = true; continue;
                    case "Do" when ins.Operands is [PdfName name] && objects is not null && objects.TryGetValue(name, out PdfObject? value) && value is PdfIndirectReference reference: inside |= Form(reference, resources, mode, depth); break;
                }
                kept.Add(ins);
            }
            return (kept, own, inside);
        }

        bool Form(PdfIndirectReference reference, PdfDictionary around, int mode, int depth)
        {
            if (forms.TryGetValue(reference.ObjectNumber, out bool known)) return known;
            forms[reference.ObjectNumber] = false;
            if (depth > 8 || Resolve(document, reference) is not PdfStream form || Get(document, form.Dictionary, "Subtype") is not PdfName type || type.ValueAsLatin1() != "Form") return false;
            IReadOnlyList<PdfContentInstruction> all;
            try { all = [.. PdfContentStreamReader.Read(KillerPdf.Engine.Filters.PdfStreamDecoder.Decode(form))]; }
            catch (Exception e) when (e is FormatException or NotSupportedException or InvalidOperationException) { return false; }
            (List<PdfContentInstruction> kept, bool own, bool inside) = Filter(all, Get(document, form.Dictionary, "Resources") as PdfDictionary ?? around, mode, depth + 1);
            if (own)
            {
                update ??= new PdfIncrementalUpdateBuilder(document);
                update.ReplaceObject(reference.ObjectNumber, new PdfStream(With(form.Dictionary, ("Filter", N("FlateDecode")), ("DecodeParms", null), ("DL", null), ("Length", null)), Deflate(PdfContentStreamWriter.Write(kept)).EncodedData.Span));
            }
            return forms[reference.ObjectNumber] = own || inside;
        }
    }
}

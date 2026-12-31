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
    /// <returns>El documento, en cuántas páginas había, y las páginas que no se han podido mirar enteras: ahí puede quedar.</returns>
    public static (byte[] Bytes, int Pages, IReadOnlyList<int> Unread) Remove(byte[] source, IEnumerable<int> pages, CancellationToken cancel = default)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        var reader = new PdfPageContentReader(document);
        var nodes = Pages(document);
        PdfIncrementalUpdateBuilder? update = null;
        // El OCR suele dejar su texto en un grupo aparte, no en la propia página.
        // El mismo grupo se puede dibujar unas veces a la vista y otras no: se mira con cada modo, y al final se deja la versión que conserva lo que se ve.
        var versions = new Dictionary<int, List<(int Kept, PdfStream? Made, int Page)>>();
        var forms = new Dictionary<(int Number, int Mode), bool>();
        int changed = 0, now = 0;
        var unread = new SortedSet<int>();
        foreach (int page in pages)
        {
            cancel.ThrowIfCancellationRequested();
            now = page;
            IReadOnlyList<PdfContentInstruction> all;
            try { all = [.. reader.ReadInstructions(page)]; }
            catch (Exception ex) when (TextEditService.IsEngineRefusal(ex)) { unread.Add(page); continue; }
            (List<PdfContentInstruction> kept, bool own, bool inside) = Filter(all, nodes[page].Resources, 0, 0);
            if (own)
            {
                update ??= new PdfIncrementalUpdateBuilder(document);
                update.ReplaceObject(nodes[page].Reference.ObjectNumber, With(nodes[page].Dictionary, ("Contents", update.AddObject(Deflate(PdfContentStreamWriter.Write(kept))))));
            }
            if (own || inside) changed++;
        }
        foreach (var (number, all) in versions)
        {
            (int most, PdfStream? made, _) = all.MaxBy(v => v.Kept);
            foreach (int page in all.Where(v => v.Kept < most).Select(v => v.Page)) unread.Add(page);
            if (made is not null) (update ??= new PdfIncrementalUpdateBuilder(document)).ReplaceObject(number, made);
        }
        return (update?.Build() ?? source, changed, [.. unread]);

        (List<PdfContentInstruction> Kept, bool Own, bool Inside) Filter(IReadOnlyList<PdfContentInstruction> content, PdfDictionary resources, int mode, int depth)
        {
            var kept = new List<PdfContentInstruction>(content.Count);
            var saved = new Stack<int>();
            var marks = new Stack<int>();
            bool own = false, inside = false;
            var objects = Get(document, resources, "XObject") as PdfDictionary;
            var properties = Get(document, resources, "Properties") as PdfDictionary;
            foreach (PdfContentInstruction ins in content)
            {
                switch (ins.Operator)
                {
                    case "q": saved.Push(mode); break;
                    case "Q": if (saved.Count > 0) mode = saved.Pop(); break;
                    case "Tr": if (ins.Operands.Count == 1) mode = (int)Number(ins.Operands[0]); break;
                    case "Tj" or "TJ" or "'" or "\"" when mode == 3:
                        own = true;
                        // Lo que dice el texto puede estar escrito también en la marca que lo rodea.
                        foreach (int at in marks.Where(m => m >= 0))
                            if (kept[at].Operands is [PdfName, PdfName named] && properties is not null && properties.TryGetValue(named, out PdfObject? listed) && Resolve(document, listed) is PdfDictionary said && said.ContainsKey(N("ActualText")))
                            {
                                // También puede estar aparte, y la marca solo lo nombra.
                                if (listed is PdfIndirectReference place) (update ??= new PdfIncrementalUpdateBuilder(document)).ReplaceObject(place.ObjectNumber, With(said, ("ActualText", null)));
                                else unread.Add(now);
                            }
                            else if (kept[at].Operands is [PdfName tag, PdfDictionary facts] && facts.ContainsKey(N("ActualText"))) kept[at] = new PdfContentInstruction("BDC", 0, [tag, With(facts, ("ActualText", null))]);
                        continue;
                    // Este modo recorta lo de detrás con la forma de las letras: quitarlo cambiaría lo que se ve, así que se avisa.
                    case "Tj" or "TJ" or "'" or "\"" when mode == 7: unread.Add(now); break;
                    case "BMC": marks.Push(-1); break;
                    case "BDC": marks.Push(kept.Count); break;
                    case "EMC": marks.TryPop(out _); break;
                    case "Do" when ins.Operands is [PdfName name] && objects is not null && objects.TryGetValue(name, out PdfObject? value) && value is PdfIndirectReference reference: inside |= Form(reference, resources, mode, depth); break;
                }
                kept.Add(ins);
            }
            return (kept, own, inside);
        }

        bool Form(PdfIndirectReference reference, PdfDictionary around, int mode, int depth)
        {
            var key = (reference.ObjectNumber, mode);
            if (forms.TryGetValue(key, out bool known)) return known;
            forms[key] = false;
            if (depth > 8) { unread.Add(now); return false; }
            if (Resolve(document, reference) is not PdfStream form || Get(document, form.Dictionary, "Subtype") is not PdfName type || type.ValueAsLatin1() != "Form") return false;
            IReadOnlyList<PdfContentInstruction> all;
            try { all = [.. PdfContentStreamReader.Read(KillerPdf.Engine.Filters.PdfStreamDecoder.Decode(form))]; }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { unread.Add(now); return false; }
            (List<PdfContentInstruction> kept, bool own, bool inside) = Filter(all, Get(document, form.Dictionary, "Resources") as PdfDictionary ?? around, mode, depth + 1);
            if (!versions.TryGetValue(reference.ObjectNumber, out var said)) versions[reference.ObjectNumber] = said = [];
            said.Add((kept.Count, !own ? null : new PdfStream(With(form.Dictionary, ("Filter", N("FlateDecode")), ("DecodeParms", null), ("DL", null), ("Length", null)), Deflate(PdfContentStreamWriter.Write(kept)).EncodedData.Span), now));
            return forms[key] = own || inside;
        }
    }
}

using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Parsing;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Access;

/// <summary>La descripción de una imagen (texto alternativo), en su etiqueta.</summary>
public static class ImageDescription
{
    public static string? Read(byte[] source, PageObject image)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        return Element(document, image) is { } reference && Resolve(document, reference) is PdfDictionary element ? ReadText(Get(document, element, "Alt")) : null;
    }

    public static byte[] Write(byte[] source, PageObject image, string text, string? language = null)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        // Sin etiquetas no hay dónde apuntarla.
        if (!Tagger.IsTagged(document)) document = TextEditService.OpenDocument(source = Tagger.Tag(source, language ?? Texts.DocumentLanguage).Document);
        if (Element(document, image) is not { } reference || Resolve(document, reference) is not PdfDictionary element) throw new NotSupportedException(T("esta imagen está marcada como adorno, o forma parte de un dibujo mayor, y no se le puede poner descripción."));
        return new PdfIncrementalUpdateBuilder(document).ReplaceObject(reference.ObjectNumber, With(element, ("Alt", text.Trim().Length == 0 ? null : Text(text.Trim())))).Build();
    }

    /// <summary>La etiqueta de una imagen: la marca (MCID) que la rodea en la página, buscada en el índice de etiquetas.</summary>
    private static PdfIndirectReference? Element(PdfDocument document, PageObject image)
    {
        PageNode page = Pages(document)[image.PageIndex];
        if (Get(document, page.Dictionary, "StructParents") is not PdfInteger key || Get(document, document.Trailer, "Root") is not PdfDictionary root
            || Get(document, root, "StructTreeRoot") is not PdfDictionary tree || Get(document, tree, "ParentTree") is not PdfDictionary numbers) return null;
        var named = Get(document, page.Resources, "XObject") as PdfDictionary;
        var properties = Get(document, page.Resources, "Properties") as PdfDictionary;
        var open = new Stack<int>();
        int order = -1;
        foreach (PdfContentInstruction ins in new PdfPageContentReader(document).ReadInstructions(image.PageIndex))
        {
            if (ins.Operator == "BMC") open.Push(-1);
            else if (ins.Operator == "BDC")
            {
                PdfDictionary? facts = ins.Operands.Count < 2 ? null : ins.Operands[1] is PdfName name ? properties is null ? null : Get(document, properties, name.ValueAsLatin1()) as PdfDictionary : ins.Operands[1] as PdfDictionary;
                open.Push(facts is not null && Get(document, facts, "MCID") is PdfInteger id ? (int)id.Value : -1);
            }
            else if (ins.Operator == "EMC" && open.Count > 0) open.Pop();
            else if (ins.Operator == "BI" || ins.Operator == "Do" && ins.Operands is [PdfName drawn] && named is not null && Get(document, named, drawn.ValueAsLatin1()) is PdfStream)
            {
                if (++order != image.Order) continue;
                int mark = open.FirstOrDefault(m => m >= 0, -1);
                return mark >= 0 && Find(document, numbers, key.Value, []) is PdfArray marks && mark < marks.Count ? marks[mark] as PdfIndirectReference : null;
            }
        }
        return null;
    }

    private static PdfObject? Find(PdfDocument document, PdfDictionary node, long key, HashSet<PdfDictionary> seen)
    {
        // Un árbol que se repite a sí mismo no acabaría nunca, y uno de miles de niveles agotaría la pila.
        Limits.Deep();
        if (seen.Count > 100_000 || !seen.Add(node)) return null;
        if (Get(document, node, "Nums") is PdfArray pairs)
            for (int i = 0; i + 1 < pairs.Count; i += 2) if (Resolve(document, pairs[i]) is PdfInteger number && number.Value == key) return Resolve(document, pairs[i + 1]);
        if (Get(document, node, "Kids") is PdfArray kids)
            foreach (PdfObject kid in kids) if (Resolve(document, kid) is PdfDictionary child && seen.Count < 100_000 && Find(document, child, key, seen) is { } found) return found;
        return null;
    }
}

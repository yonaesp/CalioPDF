using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Tools;

/// <summary>Repetir páginas y preparar las de otro PDF para traerlas.</summary>
public static class PageCopies
{
    /// <summary>Pone <paramref name="copies"/> copias de cada página justo detrás de ella. La copia usa el mismo contenido, así que casi no ocupa; los
    /// campos de formulario se quedan solo en la primera, porque dos con el mismo nombre serían el mismo.</summary>
    public static byte[] Duplicate(byte[] source, IReadOnlyCollection<int> pages, int copies = 1)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        IReadOnlyList<PageNode> nodes = Pages(document);
        var update = new PdfIncrementalUpdateBuilder(document);
        var kids = new Dictionary<int, List<PdfObject>>();
        var parents = new Dictionary<int, PdfDictionary>();
        var added = new Dictionary<int, int>();
        foreach (int index in pages.Distinct())
        {
            PageNode page = nodes[index];
            if (!page.Dictionary.TryGetValue(N("Parent"), out PdfObject? up) || up is not PdfIndirectReference parent) throw new NotSupportedException(T("El índice de páginas de este PDF está mal hecho."));
            List<PdfObject> list = Kids(parent.ObjectNumber);
            int at = list.FindIndex(k => k is PdfIndirectReference r && r.ObjectNumber == page.Reference.ObjectNumber);
            for (int n = 0; n < copies; n++)
            {
                var annots = new List<PdfObject>();
                if (Get(document, page.Dictionary, "Annots") is PdfArray old)
                    foreach (PdfObject a in old)
                        if (Resolve(document, a) is PdfDictionary annot && Get(document, annot, "Subtype") is PdfName kind && kind.ValueAsLatin1() is not ("Widget" or "Popup"))
                            annots.Add(update.AddObject(With(annot, ("P", null), ("Popup", null), ("Parent", null), ("StructParent", null), ("IRT", null), ("NM", null))));
                list.Insert(at + 1, update.AddObject(With(page.Dictionary, ("Annots", annots.Count > 0 ? new PdfArray(annots) : null), ("StructParents", null), ("B", null))));
            }
            for (int number = parent.ObjectNumber, depth = 0; number > 0 && depth < 64; depth++)
            {
                Kids(number);
                added[number] = added.GetValueOrDefault(number) + copies;
                number = parents[number].TryGetValue(N("Parent"), out PdfObject? next) && next is PdfIndirectReference r ? r.ObjectNumber : 0;
            }
        }
        foreach (var (number, list) in kids)
            update.ReplaceObject(number, With(parents[number], ("Kids", new PdfArray(list)), ("Count", new PdfInteger((long)Number(Get(document, parents[number], "Count")) + added.GetValueOrDefault(number)))));
        return update.Build();

        List<PdfObject> Kids(int number)
        {
            if (kids.TryGetValue(number, out List<PdfObject>? known)) return known;
            var node = (PdfDictionary)document.Resolve(number);
            parents[number] = node;
            return kids[number] = [.. (PdfArray)Get(document, node, "Kids")!];
        }
    }

    /// <summary>Otro PDF, listo para traer sus páginas. Si viene mal hecho, antes lo rehace PDFium.</summary>
    public static PdfDocument Importable(byte[] donor, PdfDocument target)
    {
        try { return Importable(TextEditService.OpenDocument(donor), target); }
        catch (Exception e) when (e is not ToolError)
        {
            using PdfiumDocument render = PdfiumDocument.Open(donor);
            return Importable(TextEditService.OpenDocument(render.SaveCopy(removeSecurity: true)), target);
        }
    }

    /// <summary>Lo deja listo para traer sus páginas a <paramref name="target"/>: el motor rechaza los /ProcSet incompletos (hace años que no sirven para nada) y
    /// los campos de formulario que se llamen igual en los dos.</summary>
    public static PdfDocument Importable(PdfDocument donor, PdfDocument target)
    {
        var update = new PdfIncrementalUpdateBuilder(donor);
        bool any = false;
        var done = new HashSet<int>();
        foreach (PageNode page in Pages(donor))
        {
            if (!page.Resources.ContainsKey(N("ProcSet")) || !done.Add(page.Reference.ObjectNumber)) continue;
            update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Resources", With(page.Resources, ("ProcSet", null)))));
            any = true;
        }
        HashSet<string> taken = [.. Fields(target).Select(f => f.Name)];
        var next = new Dictionary<string, int>();
        var renamed = new HashSet<int>();
        if (taken.Count > 0)
            foreach (var (number, field, name) in Fields(donor))
            {
                if (!taken.Contains(name) || !renamed.Add(number)) continue;
                int n = next.GetValueOrDefault(name, 2);
                while (!taken.Add($"{name} {n}")) n++;
                next[name] = n + 1;
                update.ReplaceObject(number, With(field, ("T", Text($"{name} {n}"))));
                any = true;
            }
        return any ? PdfDocument.Open(update.Build()) : donor;
    }

    private static IEnumerable<(int Number, PdfDictionary Field, string Name)> Fields(PdfDocument document)
    {
        if (Get(document, document.Trailer, "Root") is not PdfDictionary root || Get(document, root, "AcroForm") is not PdfDictionary form || Get(document, form, "Fields") is not PdfArray fields) yield break;
        foreach (PdfObject f in fields)
            if (f is PdfIndirectReference reference && Resolve(document, f) is PdfDictionary field && ReadText(Get(document, field, "T")) is { } name) yield return (reference.ObjectNumber, field, name);
    }
}

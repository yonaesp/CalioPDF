using System.Runtime.ExceptionServices;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Overlay;

/// <summary>Añade anotaciones con el motor. Antes de añadir una, el motor repasa las que ya hay en la página, y si alguna está mal escrita (sin sitio, con la fecha
/// mal, apuntando a otra página, sin su ventana emergente…) se niega. Entonces se añade como si la página no tuviera ninguna, y después vuelven las de antes tal cual.</summary>
public static class AnnotationAdder
{
    /// <summary>El motor se queja de una anotación que ya estaba en la página («Page 3 /Annots contains…»), y no de una firma, un permiso o lo que se añade.</summary>
    public static bool IsAboutNotes(Exception e) => TextEditService.IsEngineRefusal(e)
        && (e.Message.StartsWith("Page ", StringComparison.Ordinal) && e.Message.Contains("nnot", StringComparison.Ordinal) || e.Message.StartsWith("Annotation '", StringComparison.Ordinal));

    /// <summary><paramref name="pages"/> son las páginas donde <paramref name="add"/> añade algo. Lo añadido queda siempre al final de la lista de su página.</summary>
    public static byte[] Add(PdfDocument document, IEnumerable<int> pages, Func<PdfDocument, byte[]> add)
    {
        try { return add(document); }
        catch (Exception refusal) when (TextEditService.IsEngineRefusal(refusal))
        {
            IReadOnlyList<PageNode> before = Pages(document);
            List<int> hidden = [.. pages.Distinct().Where(p => before[p].Dictionary.ContainsKey(N("Annots")))];
            if (hidden.Count == 0) throw;
            var hide = new PdfIncrementalUpdateBuilder(document);
            foreach (int p in hidden) hide.ReplaceObject(before[p].Reference.ObjectNumber, With(before[p].Dictionary, ("Annots", null)));
            byte[] made;
            try { made = add(PdfDocument.Open(hide.Build())); }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e))
            {
                // No era por las anotaciones: se cuenta el primer motivo.
                ExceptionDispatchInfo.Throw(refusal);
                throw;
            }
            PdfDocument after = PdfDocument.Open(made);
            IReadOnlyList<PageNode> now = Pages(after);
            var show = new PdfIncrementalUpdateBuilder(after);
            foreach (int p in hidden)
            {
                IEnumerable<PdfObject> old = Get(document, before[p].Dictionary, "Annots") as PdfArray ?? new PdfArray([]);
                IEnumerable<PdfObject> added = Get(after, now[p].Dictionary, "Annots") as PdfArray ?? new PdfArray([]);
                show.ReplaceObject(now[p].Reference.ObjectNumber, With(now[p].Dictionary, ("Annots", new PdfArray(old.Concat(added)))));
            }
            return show.Build();
        }
    }
}

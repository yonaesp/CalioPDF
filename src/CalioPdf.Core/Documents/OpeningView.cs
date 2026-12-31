using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;

namespace CalioPdf.Core.Documents;

/// <summary>Cómo pide abrirse un PDF: por qué página, a qué tamaño y con qué panel a la vista.</summary>
/// <param name="Zoom">1 es el tamaño real. Null: no lo dice.</param>
/// <param name="Whole">La página entera.</param>
/// <param name="Panel">«marcadores», «miniaturas», «adjuntos», «capas» o vacío.</param>
public sealed record OpeningView(int Page, double? Zoom, bool Whole, string Panel)
{
    public static OpeningView? Read(PdfDocument document)
    {
        try
        {
            if (PdfAccess.Get(document, document.Trailer, "Root") is not PdfDictionary root) return null;
            string panel = (PdfAccess.Get(document, root, "PageMode") as PdfName)?.ValueAsLatin1() switch
            {
                "UseOutlines" => "marcadores", "UseThumbs" => "miniaturas", "UseAttachments" => "adjuntos", "UseOC" => "capas", _ => ""
            };
            PdfObject? opening = PdfAccess.Get(document, root, "OpenAction");
            // Solo los saltos dentro del documento. Un programa, una web o abrir otro fichero no se hacen nunca solos.
            if (opening is PdfDictionary action) opening = (PdfAccess.Get(document, action, "S") as PdfName)?.ValueAsLatin1() == "GoTo" ? PdfAccess.Get(document, action, "D") : null;
            if (opening is not PdfArray { Count: >= 2 } target) return panel.Length > 0 ? new(0, null, false, panel) : null;
            int page = target[0] switch
            {
                PdfIndirectReference own => PdfAccess.Pages(document).ToList().FindIndex(p => p.Reference.ObjectNumber == own.ObjectNumber),
                PdfInteger number => (int)Math.Clamp(number.Value, 0, int.MaxValue),
                _ => 0
            };
            string fit = (PdfAccess.Resolve(document, target[1]) as PdfName)?.ValueAsLatin1() ?? "";
            double zoom = fit == "XYZ" && target.Count >= 5 ? PdfAccess.Number(PdfAccess.Resolve(document, target[4])) : 0;
            return new(Math.Max(0, page), zoom is > 0.05 and < 64 ? zoom : null, fit is "Fit" or "FitB", panel);
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return null; }
    }
}

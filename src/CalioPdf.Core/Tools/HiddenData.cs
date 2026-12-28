using System.Text;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Tools;

/// <summary>Lo que un PDF lleva fuera de sus páginas: acciones que se disparan solas, y textos que repiten lo que dice la página.</summary>
public static class HiddenData
{
    // Lo que hace algo por su cuenta o manda datos fuera. Ir a una página o a una web se queda: es un enlace, y se pulsa a propósito.
    private static readonly HashSet<string> Active = ["JavaScript", "Launch", "SubmitForm", "ImportData", "Rendition", "Movie", "Sound", "RichMediaExecute", "GoToE"];

    /// <summary>Quita el código y las acciones de todo el documento: de las páginas, los comentarios, las casillas y los marcadores, también las encadenadas detrás de otra.</summary>
    public static (byte[] Bytes, int Changed, int Unread) RemoveActions(byte[] source, CancellationToken cancel = default)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        return ObjectWalk.Run(source, document, (owner, key, value) =>
        {
            // Una letra o una imagen de la página también se puede llamar «AA» o «JS»: se mira que sea lo que parece.
            if (owner is not null && key is "AA" or "JS" or "JavaScript" && Runs(document, owner, key, value)) return ObjectWalk.Gone;
            if (key is not ("A" or "PA" or "Next" or "OpenAction" or "")) return null;
            try
            {
                return Resolve(document, value) is PdfDictionary action && Get(document, action, "S") is PdfName kind && Active.Contains(kind.ValueAsLatin1())
                    // Una etiqueta de accesibilidad también dice en «S» de qué clase es.
                    && !action.ContainsKey(N("K")) && !action.ContainsKey(N("Pg")) ? ObjectWalk.Gone : null;
            }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return ObjectWalk.Gone; } // no se sabe qué hace: fuera
        }, cancel);
    }

    private static bool Runs(PdfDocument document, PdfDictionary owner, string key, PdfObject value)
    {
        if (key == "JS") return owner.ContainsKey(N("S"));
        try
        {
            if (Resolve(document, value) is not PdfDictionary inside) return false;
            return key == "JavaScript" ? inside.ContainsKey(N("Names")) || inside.ContainsKey(N("Kids"))
                : inside.Any(p => Resolve(document, p.Value) is PdfDictionary action && action.ContainsKey(N("S")));
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return true; } // no se sabe qué hace: fuera
    }

    /// <summary>Un formulario XFA con su propio código: no son acciones del PDF, va escrito en su XML.</summary>
    public static bool HasFormScript(byte[] source)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        if (Get(document, document.Trailer, "Root") is not PdfDictionary root || Get(document, root, "AcroForm") is not PdfDictionary form || Get(document, form, "XFA") is not { } data) return false;
        foreach (PdfObject part in data is PdfArray parts ? parts : (IEnumerable<PdfObject>)[data])
            if (Resolve(document, part) is PdfStream stream)
                try { if (KillerPdf.Engine.Filters.PdfStreamDecoder.Decode(stream).AsSpan().IndexOf("<script"u8) >= 0) return true; }
                catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return true; } // no se sabe: se avisa
        return false;
    }

    /// <summary>Cambia los textos que no están en el dibujo de las páginas: propiedades, marcadores, descripciones de las imágenes, nombres…</summary>
    /// <param name="change">El texto ya cambiado, o el mismo si no hay nada que quitarle.</param>
    public static (byte[] Bytes, int Changed, int Unread) RewriteTexts(byte[] source, Func<string, string> change, CancellationToken cancel = default)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        return ObjectWalk.Run(source, document, (owner, key, value) =>
        {
            switch (value)
            {
                case PdfString text:
                    // Una firma, una huella o una tabla de colores no son textos.
                    if (key is "ID" or "Lookup" or "CheckSum" or "Cert" or "DA" or "M" or "CreationDate" or "ModDate" or "Lang" || key == "Contents" && owner!.ContainsKey(N("ByteRange")) || text.Bytes.Length > 1_000_000) return null;
                    string old = ReadText(text) ?? "", made = change(old);
                    return made == old ? null : Text(made);
                case PdfArray colors when colors.Count == 4 && colors[0] is PdfName { } space && space.ValueAsLatin1() is "Indexed" or "I": return value;
                // Las propiedades en XML, y los datos de un formulario XFA: si lo dicen, se quitan enteros. Lo de verdad está en otro sitio.
                case PdfIndirectReference when key == "Metadata": return Says(value) ? ObjectWalk.Gone : null;
                case PdfIndirectReference or PdfArray when key == "XFA":
                    return (Resolve(document, value) is PdfArray parts ? parts.Any(Says) : Says(value)) ? ObjectWalk.Gone : null;
                default: return null;
            }
        }, cancel);

        bool Says(PdfObject value)
        {
            if (Resolve(document, value) is not PdfStream stream) return false;
            try
            {
                string xml = Encoding.UTF8.GetString(KillerPdf.Engine.Filters.PdfStreamDecoder.Decode(stream));
                // Partido por las etiquetas: un dato puede ir justo pegado a ellas.
                return change(xml) != xml || xml.Split('<', '>').Any(p => p.Length > 0 && System.Net.WebUtility.HtmlDecode(p) is var plain && change(plain) != plain);
            }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return true; } // no se puede mirar: fuera
        }
    }
}

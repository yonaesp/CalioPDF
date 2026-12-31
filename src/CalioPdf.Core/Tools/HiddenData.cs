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
            // Lo que hace un objeto en 3D al ponerlo en marcha.
            if (key == "OnInstantiate") return ObjectWalk.Gone;
            if (key is not ("A" or "PA" or "Next" or "OpenAction" or "")) return null;
            try
            {
                return Resolve(document, value) is PdfDictionary action && Get(document, action, "S") is PdfName kind && Active.Contains(kind.ValueAsLatin1())
                    // Una etiqueta de accesibilidad también dice en «S» de qué clase es.
                    // Eso solo vale para un objeto suelto: lo que cuelga de «A» o de «Next» es una acción, diga lo que diga.
                    && (key.Length > 0 || !action.ContainsKey(N("K")) && !action.ContainsKey(N("Pg")) || !(Get(document, action, "Type") is PdfName { } type && type.ValueAsLatin1() == "StructElem" || action.ContainsKey(N("P")))) ? ObjectWalk.Gone : null;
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
        // Las partes van seguidas, y la etiqueta puede llevar delante el nombre de su espacio («t:script»).
        var all = new StringBuilder();
        foreach (PdfObject part in data is PdfArray parts ? parts : (IEnumerable<PdfObject>)[data])
            if (Resolve(document, part) is PdfStream stream)
                try { all.Append(Written(KillerPdf.Engine.Filters.PdfStreamDecoder.Decode(stream))); }
                catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return true; } // no se sabe: se avisa
        return System.Text.RegularExpressions.Regex.IsMatch(all.ToString(), @"<(?:[\w.\-]{1,100}:)?script[\s/>]", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    /// <summary>Un XML como texto. Puede venir en UTF-16 o en UTF-32: leído como UTF-8 no se encontraría nada, y parecería que no lo lleva.</summary>
    private static string Written(byte[] xml)
    {
        ReadOnlySpan<byte> d = xml;
        if (d.StartsWith((ReadOnlySpan<byte>)[0, 0, 0xFE, 0xFF]) || d.Length > 3 && d[0] == 0 && d[1] == 0 && d[2] == 0) return new UTF32Encoding(true, true).GetString(xml);
        if (d.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0, 0]) || d.Length > 3 && d[1] == 0 && d[2] == 0 && d[3] == 0) return Encoding.UTF32.GetString(xml);
        if (d.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]) || d.Length > 1 && d[0] == 0) return Encoding.BigEndianUnicode.GetString(xml);
        if (d.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || d.Length > 1 && d[1] == 0) return Encoding.Unicode.GetString(xml);
        return Encoding.UTF8.GetString(xml);
    }

    /// <summary>Cambia los textos que no están en el dibujo de las páginas: propiedades, marcadores, descripciones de las imágenes, nombres…</summary>
    /// <param name="change">El texto ya cambiado, o el mismo si no hay nada que quitarle.</param>
    public static (byte[] Bytes, int Changed, int Unread) RewriteTexts(byte[] source, Func<string, string> change, CancellationToken cancel = default)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        int large = 0;
        var (made_, changed_, unread_) = ObjectWalk.Run(source, document, (owner, key, value) =>
        {
            switch (value)
            {
                case PdfString text:
                    // Una firma, una huella o una tabla de colores no son textos.
                    if (key is "ID" or "Lookup" or "CheckSum" or "Cert" or "DA" or "M" or "CreationDate" or "ModDate" or "Lang" || key == "Contents" && owner!.ContainsKey(N("ByteRange"))) return null;
                    // Tan largo no se busca en él: se dice.
                    if (text.Bytes.Length > 1_000_000) { large++; return null; }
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
        return (made_, changed_, unread_ + large);

        bool Says(PdfObject value)
        {
            if (Resolve(document, value) is not PdfStream stream) return false;
            try
            {
                string xml = Written(KillerPdf.Engine.Filters.PdfStreamDecoder.Decode(stream));
                // Partido por las etiquetas: un dato puede ir justo pegado a ellas.
                return change(xml) != xml || xml.Split('<', '>').Any(p => p.Length > 0 && System.Net.WebUtility.HtmlDecode(p) is var plain && change(plain) != plain);
            }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return true; } // no se puede mirar: fuera
        }
    }
}

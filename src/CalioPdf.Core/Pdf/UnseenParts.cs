using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Pdf;

/// <summary>Para saber si dos versiones de un documento hacen lo mismo, además de verse igual.</summary>
internal static class UnseenParts
{
    /// <summary>Lo que no se ve en las páginas y cambia lo que hace el documento: enlaces, acciones, adjuntos, capas y lo que solo sale al imprimir. Null si es demasiado para mirarlo.</summary>
    /// <param name="laterFields">Casillas de firma que no cuentan: las de quien firmó después.</param>
    /// <param name="notes">También lo que dicen las notas, que en la página son solo un icono.</param>
    public static HashSet<string>? Read(PdfDocument document, IReadOnlySet<string> laterFields, bool notes = false)
    {
        IReadOnlyList<PageNode> pages = Pages(document);
        var place = new Dictionary<int, int>();
        for (int p = 0; p < pages.Count; p++) place[pages[p].Reference.ObjectNumber] = p;
        var found = new HashSet<string>();
        int left = 300_000;
        bool all = true;
        void Take(string where, PdfObject? value)
        {
            if (value is null) return;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Say(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\n"));
            void Write(PdfObject o, int depth, HashSet<int> inside)
            {
                if (--left < 0 || depth > 60) { all = false; return; }
                switch (o)
                {
                    case PdfIndirectReference r when place.TryGetValue(r.ObjectNumber, out int page): Say($"página {page}"); break;
                    case PdfIndirectReference r when !inside.Add(r.ObjectNumber): Say("otra vez"); break;
                    case PdfIndirectReference r: Write(Resolve(document, r), depth + 1, inside); inside.Remove(r.ObjectNumber); break;
                    case PdfStream stream: Write(stream.Dictionary, depth + 1, inside); hash.AppendData(stream.EncodedData.Span); break;
                    case PdfDictionary d:
                        foreach (var e in d.OrderBy(e => e.Key.ValueAsLatin1(), StringComparer.Ordinal))
                        {
                            string key = e.Key.ValueAsLatin1();
                            if (key is "Parent" or "P" or "Pg" or "StructParent" or "Popup" or "M" or "Length") continue;
                            Say(key);
                            Write(e.Value, depth + 1, inside);
                        }
                        Say("fin");
                        break;
                    case PdfArray a: foreach (PdfObject item in a) Write(item, depth + 1, inside); Say("fin"); break;
                    case PdfName n: Say("/" + n.ValueAsLatin1()); break;
                    case PdfString t: hash.AppendData(t.Bytes.Span); Say("texto"); break;
                    case PdfInteger or PdfReal: Say(Number(o).ToString("R", CultureInfo.InvariantCulture)); break;
                    default: Say(o.GetType().Name + (o is PdfBoolean b ? b.Value.ToString() : "")); break;
                }
            }
            Write(value, 0, []);
            found.Add(where + Convert.ToHexString(hash.GetHashAndReset()));
        }
        if (Get(document, document.Trailer, "Root") is PdfDictionary root)
        {
            foreach (string key in new[] { "OpenAction", "AA", "OCProperties", "AF" }) Take(key, Get(document, root, key));
            if (Get(document, root, "Names") is PdfDictionary names) foreach (string key in new[] { "JavaScript", "EmbeddedFiles" }) Take(key, Get(document, names, key));
        }
        for (int p = 0; p < pages.Count && all; p++)
        {
            Take($"{p} AA", Get(document, pages[p].Dictionary, "AA"));
            if (Get(document, pages[p].Dictionary, "Annots") is not PdfArray annots) continue;
            foreach (PdfObject note in annots)
            {
                if (Resolve(document, note) is not PdfDictionary d) continue;
                string kind = (Get(document, d, "Subtype") as PdfName)?.ValueAsLatin1() ?? "";
                if (kind == "Widget" && ReadText(Get(document, d, "T")) is { } name && laterFields.Contains(name)) continue;
                foreach (string key in new[] { "A", "AA", "Dest", "FS" }) Take($"{p} {kind} {key}{(kind == "Link" ? string.Join(' ', NumberArray(document, Get(document, d, "Rect")) ?? []) : "")}", Get(document, d, key));
                if (notes && kind == "Text") Take($"{p} nota", Get(document, d, "Contents"));
                // Ni oculta (2) ni apagada en pantalla (32) se ve, pero la segunda sale en papel.
                if (((long)Number(Get(document, d, "F")) & 34) != 0) Take($"{p} {kind}", d);
            }
        }
        return all ? found : null;
    }
}

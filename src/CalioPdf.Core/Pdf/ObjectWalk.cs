using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Pdf;

/// <summary>Recorre todo aquello a lo que se llega desde el documento y cambia lo que haga falta, esté donde esté.</summary>
public static class ObjectWalk
{
    /// <summary>Lo que se hace con un valor: null lo deja como está, y <see cref="Gone"/> lo quita. <paramref name="owner"/> es el diccionario en el que está.</summary>
    public delegate PdfObject? Change(PdfDictionary? owner, string key, PdfObject value);

    /// <summary>Marca de «esto se quita».</summary>
    public static readonly PdfObject Gone = new PdfName("CalioQuitar"u8);

    /// <returns>El documento cambiado, o el mismo si no había nada, y los objetos que no se han podido leer.</returns>
    public static (byte[] Bytes, int Changed, int Unread) Run(byte[] source, PdfDocument document, Change change, CancellationToken cancel = default)
    {
        PdfIncrementalUpdateBuilder? update = null;
        var seen = new HashSet<int>();
        var waiting = new Stack<int>();
        int changed = 0, unread = 0;
        // Del final del fichero solo cuelgan el documento y sus propiedades: lo demás es cómo está guardado.
        foreach (string key in new[] { "Root", "Info" })
            if (document.Trailer.TryGetValue(N(key), out PdfObject? start) && start is PdfIndirectReference reference && seen.Add(reference.ObjectNumber)) waiting.Push(reference.ObjectNumber);
        // Las propiedades tendrían que ir en su propio objeto, pero los lectores también las leen si están escritas ahí mismo.
        if (document.Trailer.TryGetValue(N("Info"), out PdfObject? written) && written is PdfDictionary info && Fix(info) is var kept && !ReferenceEquals(kept, info))
        {
            update = new PdfIncrementalUpdateBuilder(document);
            update.SetDocumentInformation(update.AddObject(kept));
            changed++;
        }
        while (waiting.TryPop(out int number))
        {
            cancel.ThrowIfCancellationRequested();
            PdfObject old;
            try { old = document.Resolve(number); }
            catch (Exception e) when (Editing.TextEditService.IsEngineRefusal(e)) { unread++; continue; }
            // El propio objeto puede ser un texto suelto o una acción a la que apunta otro.
            PdfObject made = change(null, "", old) ?? Fix(old);
            if (ReferenceEquals(made, old)) continue;
            if (ReferenceEquals(made, Gone)) made = PdfNull.Instance;
            (update ??= new PdfIncrementalUpdateBuilder(document)).ReplaceObject(number, made);
            changed++;
        }
        return (update?.Build() ?? source, changed, unread);

        PdfObject Fix(PdfObject value)
        {
            Limits.Deep();
            switch (value)
            {
                case PdfIndirectReference reference:
                    if (seen.Add(reference.ObjectNumber)) waiting.Push(reference.ObjectNumber);
                    return value;
                case PdfStream stream:
                    var facts = (PdfDictionary)Fix(stream.Dictionary);
                    return ReferenceEquals(facts, stream.Dictionary) ? stream : new PdfStream(facts, stream.EncodedData.Span);
                case PdfDictionary dictionary:
                    Dictionary<PdfName, PdfObject>? entries = null;
                    foreach (var pair in dictionary)
                    {
                        PdfObject now = change(dictionary, pair.Key.ValueAsLatin1(), pair.Value) ?? Fix(pair.Value);
                        if (ReferenceEquals(now, pair.Value)) continue;
                        entries ??= dictionary.ToDictionary(p => p.Key, p => p.Value);
                        if (ReferenceEquals(now, Gone)) entries.Remove(pair.Key); else entries[pair.Key] = now;
                    }
                    return entries is null ? dictionary : new PdfDictionary(entries);
                case PdfArray array:
                    PdfObject[]? items = null;
                    for (int i = 0; i < array.Count; i++)
                    {
                        PdfObject now = change(null, "", array[i]) ?? Fix(array[i]);
                        if (!ReferenceEquals(now, array[i])) (items ??= [.. array])[i] = now;
                    }
                    return items is null ? array : new PdfArray(items.Where(o => !ReferenceEquals(o, Gone)));
                default: return value;
            }
        }
    }
}

using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;

namespace CalioPdf.Core.Documents;

/// <summary>Organizar páginas: girar, borrar, mover, insertar, extraer, dividir y combinar. Cada operación parte de unos
/// bytes y devuelve otros nuevos (una revisión incremental, con el editor de páginas de KillerPdf.Engine), así que
/// Deshacer funciona igual que con el texto. Los índices de página empiezan en 0.</summary>
public static class PageOperations
{
    /// <summary>Gira las páginas 90° a la derecha (<paramref name="clockwise"/>) o a la izquierda.</summary>
    public static byte[] Rotate(byte[] source, IReadOnlyCollection<int> pages, bool clockwise) => Edit(source, editor =>
    {
        foreach (int page in pages.Distinct())
        {
            if (clockwise) editor.RotateClockwise(page);
            else editor.RotateCounterClockwise(page);
        }
    });

    /// <summary>Borra las páginas. No deja un documento sin páginas.</summary>
    public static byte[] Delete(byte[] source, IReadOnlyCollection<int> pages)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        int count = PdfPageInformation.Read(document).Count;
        var doomed = pages.Distinct().Where(p => p >= 0 && p < count).OrderByDescending(p => p).ToList();
        if (doomed.Count == 0) return source;
        if (doomed.Count >= count) throw new NotSupportedException(T("No se pueden eliminar todas las páginas: el PDF se quedaría vacío."));
        return Edit(document, editor => doomed.ForEach(p => editor.RemovePage(p)));
    }

    /// <summary>Lleva las páginas <paramref name="pages"/>, en su orden actual, a la posición <paramref name="before"/>
    /// (índice de la página delante de la que quedan, contado antes de moverlas; el número de páginas = al final).</summary>
    public static byte[] Move(byte[] source, IReadOnlyCollection<int> pages, int before)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        int count = PdfPageInformation.Read(document).Count;
        List<int> order = NewOrder(count, pages, before);
        if (order.SequenceEqual(Enumerable.Range(0, count))) return source;
        return Edit(document, editor =>
        {
            // Se coloca cada posición de izquierda a derecha con la página que le toca.
            var current = Enumerable.Range(0, count).ToList();
            for (int target = 0; target < count; target++)
            {
                int from = current.IndexOf(order[target]);
                if (from == target) continue;
                editor.MovePage(from, target);
                int moved = current[from];
                current.RemoveAt(from);
                current.Insert(target, moved);
            }
        });
    }

    /// <summary>El orden de páginas tras mover <paramref name="pages"/> delante de <paramref name="before"/>.</summary>
    public static List<int> NewOrder(int count, IReadOnlyCollection<int> pages, int before)
    {
        var moving = pages.Distinct().Where(p => p >= 0 && p < count).Order().ToList();
        var rest = Enumerable.Range(0, count).Where(p => !moving.Contains(p)).ToList();
        int insertAt = rest.Count(p => p < before);
        rest.InsertRange(insertAt, moving);
        return rest;
    }

    /// <summary>Inserta una página en blanco en <paramref name="at"/>, del tamaño de <paramref name="sizeLike"/>.</summary>
    public static byte[] InsertBlank(byte[] source, int at, int sizeLike)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        IReadOnlyList<PdfPageInformation> info = PdfPageInformation.Read(document);
        (double width, double height) = (595.28, 841.89); // A4
        if (info.Count > 0)
        {
            PdfPageInformation like = info[Math.Clamp(sizeLike, 0, info.Count - 1)];
            // Como se ve la vecina: si está girada, con el ancho y el alto cambiados.
            (width, height) = like.Rotation % 180 == 0 ? (like.Width, like.Height) : (like.Height, like.Width);
        }
        return Edit(document, editor => editor.InsertBlankPage(Math.Clamp(at, 0, info.Count), width, height));
    }

    /// <summary>Inserta todas las páginas de otro PDF en <paramref name="at"/>.</summary>
    public static byte[] InsertDocument(byte[] source, int at, byte[] other) => Join(source, at, other, bookmarks: false);

    /// <summary>Mete <paramref name="other"/> entero en <paramref name="source"/>. El motor es estricto con lo que trae: 1 de cada 10 PDF reales lleva algo mal escrito
    /// (una fecha, un marcador, una capa repetida) y lo rechaza entero. Entonces se rehace con PDFium el que llega, después los dos, y si no, los junta PDFium, que lo
    /// admite todo pero deja fuera los marcadores del que llega.</summary>
    private static byte[] Join(byte[] source, int at, byte[] other, bool bookmarks)
    {
        // Como Acrobat: las páginas que vienen de un PDF sin etiquetas entran sin estructura de accesibilidad.
        byte[] Engine(byte[] into, byte[] from)
        {
            PdfDocument document = TextEditService.OpenDocument(into);
            PdfDocument insert = Tools.PageCopies.Importable(OpenPlain(from), document);
            int count = PdfPageInformation.Read(document).Count;
            return Edit(document, editor => editor.AllowUntaggedPageImports().InsertImportedDocument(Math.Clamp(at, 0, count), insert, includeBookmarks: bookmarks));
        }
        static byte[] Clean(byte[] bytes)
        {
            using PdfiumDocument render = PdfiumDocument.Open(bytes);
            return render.SaveCopy();
        }
        Exception? first = null;
        foreach (Func<byte[]> way in new Func<byte[]>[] { () => Engine(source, other), () => Engine(source, Clean(other)), () => Engine(Clean(source), Clean(other)), ByPdfium })
            try { return Joined(way()); }
            catch (Exception e) when (e is not (ProtectedPdfException or OutOfMemoryException)) { first ??= e; }
        throw first!;

        // El motor no lee las páginas que trae: si alguna deja de verse, vale más la siguiente manera.
        byte[] Joined(byte[] made)
        {
            using PdfiumDocument render = PdfiumDocument.Open(made), before = PdfiumDocument.Open(other);
            int from = Math.Clamp(at, 0, render.PageCount - before.PageCount);
            for (int p = 0; p < Math.Min(before.PageCount, 3); p++)
                if (Tools.Raster.Ink(before.Render(p, 0.3)) is not null && Tools.Raster.Ink(render.Render(from + p, 0.3)) is null) throw new InvalidDataException(T($"La página {p + 1} se queda en blanco."));
            return made;
        }

        byte[] ByPdfium()
        {
            using PdfiumDocument into = PdfiumDocument.Open(source), from = PdfiumDocument.Open(other);
            return into.Import(from, Math.Clamp(at, 0, into.PageCount)) ? into.SaveCopy() : throw new InvalidDataException(T("PDFium no ha podido traer las páginas."));
        }
    }

    /// <summary>Las páginas en el orden dado (cada número, el puesto que tienen ahora). Las que no estén se quitan.</summary>
    public static byte[] Arrange(byte[] source, IReadOnlyList<int> order)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        var now = Enumerable.Range(0, PdfPageInformation.Read(document).Count).ToList();
        if (order.SequenceEqual(now)) return source;
        return Edit(document, editor =>
        {
            for (int target = 0; target < order.Count; target++)
            {
                int from = now.IndexOf(order[target]);
                if (from == target) continue;
                editor.MovePage(from, target);
                now.RemoveAt(from);
                now.Insert(target, order[target]);
            }
            for (int spare = now.Count - 1; spare >= order.Count; spare--) editor.RemovePage(spare);
        });
    }

    /// <summary>Un PDF nuevo con las páginas elegidas, en ese orden.</summary>
    public static byte[] Extract(byte[] source, IReadOnlyList<int> pages) =>
        PdfDocumentSplitter.Extract(TextEditService.OpenDocument(source), pages.Distinct().ToList());

    /// <summary>Parte el documento en trozos de <paramref name="pagesPerPart"/> páginas.</summary>
    public static IEnumerable<(int First, int Last, byte[] Bytes)> SplitEvery(byte[] source, int pagesPerPart)
    {
        if (pagesPerPart < 1) throw new ArgumentOutOfRangeException(nameof(pagesPerPart));
        PdfDocument document = TextEditService.OpenDocument(source);
        int count = PdfPageInformation.Read(document).Count;
        // Una a una: todas a la vez en memoria serían muchas veces el documento.
        for (int first = 0; first < count; first += pagesPerPart)
        {
            int last = Math.Min(count, first + pagesPerPart) - 1;
            yield return (first, last, PdfDocumentSplitter.Extract(document, Enumerable.Range(first, last - first + 1).ToList()));
        }
    }

    /// <summary>Junta varios PDF en uno, en el orden dado.</summary>
    public static byte[] Combine(IReadOnlyList<byte[]> files)
    {
        if (files.Count == 0) throw new ArgumentException(T("No hay ficheros que combinar."), nameof(files));
        if (files.Count == 1) return files[0];
        try
        {
            // De una vez: juntándolos de uno en uno, el fichero se relee entero cada vez.
            PdfDocument first = TextEditService.OpenDocument(files[0]);
            return Edit(first, editor =>
            {
                editor.AllowUntaggedPageImports();
                foreach (byte[] file in files.Skip(1))
                    editor.InsertImportedDocument(editor.PageCount, Tools.PageCopies.Importable(OpenPlain(file), first), includeBookmarks: true);
            });
        }
        catch (Exception e) when (e is not (ProtectedPdfException or OutOfMemoryException))
        {
            return files.Skip(1).Aggregate(files[0], (all, file) => Join(all, int.MaxValue, file, bookmarks: true));
        }
    }

    private static PdfDocument OpenPlain(byte[] bytes)
    {
        PdfDocument document = TextEditService.OpenDocument(bytes);
        if (document.IsEncrypted) throw new ProtectedPdfException(T("Ese PDF está protegido con contraseña: ábrelo y guárdalo sin contraseña antes de juntarlo."));
        return document;
    }

    private static byte[] Edit(byte[] source, Action<PdfIncrementalPageEditor> change) =>
        Edit(TextEditService.OpenDocument(source), change);

    private static byte[] Edit(PdfDocument document, Action<PdfIncrementalPageEditor> change)
    {
        var editor = new PdfIncrementalPageEditor(document);
        change(editor);
        return editor.Build();
    }
}

/// <summary>Un PDF con contraseña no se junta con otro: perdería su protección sin avisar.</summary>
public sealed class ProtectedPdfException(string message) : NotSupportedException(message);

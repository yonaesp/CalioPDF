using System.Text.Json;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Overlay;

/// <summary>Una marca, o varias juntas, guardada para volver a ponerla.</summary>
public sealed record KeptMark
{
    public string Name { get; set; } = "";
    /// <summary>El tema bajo el que se enseña. Vacío: sin tema.</summary>
    public string Group { get; set; } = "";
    /// <summary>Solo su aspecto: se dibuja otra nueva con ese color, ese trazo y esa partida.</summary>
    public bool Look { get; set; }
    /// <summary>Un PDF de una página con las marcas, y nada del documento de donde salieron.</summary>
    public byte[] Pdf { get; set; } = [];
}

/// <summary>«Mis herramientas»: guardarlas, leerlas y ponerlas. El fichero puede venir de otra persona, y tiene topes.</summary>
public static class KeptMarks
{
    public const int Most = 300, MostObjects = 300;
    public const long MostBytes = 60_000_000;
    private const double Air = 4;

    /// <summary>El PDF de una página con esas marcas. Sin el nombre del autor: lo llevará quien la ponga.</summary>
    public static byte[] Make(byte[] source, IReadOnlyList<OverlayItem> items, PageGeometry page)
    {
        if (items.Count > MostObjects) throw new NotSupportedException(T($"son demasiadas marcas juntas: como mucho, {MostObjects}."));
        var (left, top, right, bottom) = OverlayService.SeenBox(items, page);
        double w = Math.Clamp(right - left + 2 * Air, 10, 14_000), h = Math.Clamp(bottom - top + 2 * Air, 10, 14_000);
        byte[] blank = new PdfDocumentBuilder().AddBlankPage(w, h).Build();
        var (ready, moved) = OverlayService.Prepared(source, items, page, new PageGeometry(0, 0, w, h, 0), Air - left, Air - top, "k");
        byte[] made = OverlayService.Bring(blank, ready, moved, 0, 0, 0);
        PdfDocument document = TextEditService.OpenDocument(made);
        var update = new PdfIncrementalUpdateBuilder(document);
        foreach (OverlayItem item in OverlayService.Read(document))
            update.ReplaceObject(item.ObjectNumber, With((PdfDictionaryOf(document, item)), ("T", null), ("CreationDate", null), ("M", null)));
        // Escrito de una vez: en las versiones de antes seguiría el nombre que se acaba de quitar.
        using PdfiumDocument clean = PdfiumDocument.Open(update.Build());
        return clean.SaveCopy();
    }

    private static KillerPdf.Engine.Objects.PdfDictionary PdfDictionaryOf(PdfDocument document, OverlayItem item) =>
        (KillerPdf.Engine.Objects.PdfDictionary)Resolve(document, document.Resolve(item.ObjectNumber));

    /// <summary>Lo que lleva dentro, y lo que ocupa tal como se ve, en puntos.</summary>
    public static (IReadOnlyList<OverlayItem> Items, double Width, double Height) Read(KeptMark mark)
    {
        IReadOnlyList<OverlayItem> items = OverlayService.Read(TextEditService.OpenDocument(mark.Pdf));
        if (items.Count is 0 or > MostObjects || items.Any(i => i.PageIndex != 0)) throw new InvalidDataException(T("esa herramienta no tiene ninguna marca que poner."));
        var (l, t, r, b) = OverlayService.SeenBox(items, PageOf(mark));
        return (items, r - l, b - t);
    }

    private static PageGeometry PageOf(KeptMark mark)
    {
        using PdfiumDocument render = PdfiumDocument.Open(mark.Pdf);
        return render.GetGeometry(0);
    }

    /// <summary>La pone en una página, con su esquina de arriba a la izquierda en ese punto de lo que se ve.</summary>
    public static byte[] Place(byte[] target, KeptMark mark, int page, PageGeometry to, double x, double y, string author, string seed)
    {
        var (items, _, _) = Read(mark);
        PageGeometry from = PageOf(mark);
        var (left, top, _, _) = OverlayService.SeenBox(items, from);
        var (ready, moved) = OverlayService.Prepared(mark.Pdf, items, from, to, x - left, y - top, seed);
        byte[] made = OverlayService.Bring(target, ready, moved, page, 0, 0);
        return OverlayService.Sign(made, page, items.Count, author);
    }

    // ───────────────────────── El fichero ─────────────────────────

    public static List<KeptMark> Load(string path)
    {
        if (!File.Exists(path)) return [];
        if (new FileInfo(path).Length > MostBytes * 3 / 2) throw new InvalidDataException(T("ese fichero de herramientas es demasiado grande."));
        return Parse(File.ReadAllBytes(path));
    }

    public static List<KeptMark> Parse(byte[] json)
    {
        List<KeptMark>? read;
        try { read = JsonSerializer.Deserialize(json, CoreJson.Default.ListKeptMark); }
        catch (Exception e) when (e is JsonException or FormatException) { throw new InvalidDataException(T("ese fichero no es de herramientas de Calio PDF.")); }
        long room = MostBytes;
        // Lo que no se entienda no impide usar lo demás.
        return [.. (read ?? []).Where(m => m is { Name: not null, Group: not null, Pdf.Length: > 100 } && (room -= m.Pdf.Length) >= 0).Take(Most)
            .Select(m => m with { Name = Short(m.Name, 60), Group = Short(m.Group, 40) })];
    }

    private static string Short(string text, int most)
    {
        text = string.Concat(text.Where(c => !char.IsControl(c))).Trim();
        return text.Length <= most ? text : text[..most];
    }

    public static byte[] Write(IReadOnlyList<KeptMark> marks) => JsonSerializer.SerializeToUtf8Bytes([.. marks], CoreJson.Default.ListKeptMark);

    public static void Save(string path, IReadOnlyList<KeptMark> marks)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".tmp", Write(marks));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}

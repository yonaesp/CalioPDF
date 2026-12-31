using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;

namespace CalioPdf.Core.Tools;

/// <summary>Varios PDF en uno, con lo que los hace un solo documento: portada, índice que se pulsa y un marcador por archivo.</summary>
public static class JoinTools
{
    public static IEnumerable<DocumentTool> All() =>
    [
        new("combinar", T("Páginas"), T("Combinar archivos"), "Combine", T("Varios PDF en uno, con índice y portada si quieres"), Join)
        {
            Creates = true, Accept = T("Combinar"), Words = T("juntar unir fusionar índice portada tabla de contenidos"),
            Fields = [new("ficheros", T("PDF, en su orden"), FieldKind.Files) { Extensions = ["pdf"] }, new("marcadores", T("Un marcador con el nombre de cada archivo"), FieldKind.Check, "sí"), .. Front],
        },
    ];

    /// <summary>Los datos de la portada y el índice, para toda herramienta que junte ficheros.</summary>
    internal static IReadOnlyList<ToolField> Front =>
    [
        new("índice", T("Índice al principio, con enlaces"), FieldKind.Check, "no") { Hint = T("El nombre de cada archivo y sus marcadores, con su página") },
        new("portada", T("Portada"), FieldKind.Check, "no"),
        new("título", T("Título de la portada"), FieldKind.Text) { When = "portada=sí" },
        new("debajo", T("Debajo del título"), FieldKind.Text) { When = "portada=sí", Hint = T("Una fecha, un nombre… o nada") },
    ];

    private static ToolResult Join(ToolInput i)
    {
        string[] files = i.Paths("ficheros");
        if (files.Length < 2) throw new ToolError(T("para combinar hacen falta al menos dos PDF."));
        var parts = new List<(string Name, byte[] Bytes)>();
        foreach (string file in files)
        {
            i.Progress?.Invoke(T($"{parts.Count + 1} de {files.Length}: {Path.GetFileName(file)}"));
            i.Cancel.ThrowIfCancellationRequested();
            parts.Add((Path.GetFileNameWithoutExtension(file), DocumentSession.Readable(File.ReadAllBytes(file))));
        }
        i.Progress?.Invoke(T("Combinando…"));
        byte[] all = Together(parts, i);
        using PdfiumDocument made = PdfiumDocument.Open(all);
        return new ToolResult(all, T($"Combinados {files.Length} archivos ({made.PageCount} páginas).")) { Title = i.On("portada") && i.Text("título").Trim() is { Length: > 0 } title ? title : T("Combinado") };
    }

    /// <summary>Los junta en su orden y pone delante lo que pida el formulario (<see cref="Front"/>).</summary>
    internal static byte[] Together(IReadOnlyList<(string Name, byte[] Bytes)> parts, ToolInput i)
    {
        byte[] body = parts.Count == 1 ? parts[0].Bytes : PageOperations.Combine([.. parts.Select(p => p.Bytes)]);
        bool index = i.On("índice"), cover = i.On("portada"), names = i.On("marcadores") || index;
        string title = Clean(i.Text("título")), under = Clean(i.Text("debajo"));
        if (cover && title.Length == 0) throw new ToolError(T("falta el título de la portada."));
        if (!index && !cover && !names) return body;

        var starts = new int[parts.Count];
        double width, height;
        using (PdfiumDocument render = PdfiumDocument.Open(body)) (width, height) = render.GetGeometry(0).Displayed;
        for (int n = 1; n < parts.Count; n++) { using PdfiumDocument one = PdfiumDocument.Open(parts[n - 1].Bytes); starts[n] = starts[n - 1] + one.PageCount; }
        // La portada y el índice, del tamaño de la primera página, si es un tamaño de papel.
        if (Math.Min(width, height) < 280 || Math.Max(width, height) > 2000) (width, height) = Sheet.Paper("a4");

        List<Entry> entries = Outline(body, parts, starts);
        int front = 0;
        IReadOnlyList<(int Page, PdfContentBounds Zone, int GoTo)> jumps = [];
        if (index || cover)
        {
            // Los números de página cuentan lo que ocupa el propio índice: se compone hasta que cuadra.
            byte[] sheets = [];
            for (int guess = (index ? 1 : 0) + (cover ? 1 : 0), again = 0; again < 4; guess = front, again++)
            {
                var composer = new Composer(i.Fonts, new Sheet { Width = width, Height = height, Title = cover ? title : T("Índice") });
                sheets = composer.Build(Pages(index ? Shown(entries) : null, cover ? title : null, under, guess, height), i.Cancel);
                using (PdfiumDocument made = PdfiumDocument.Open(sheets)) front = made.PageCount;
                jumps = composer.Jumps;
                if (front == guess) break;
            }
            body = PageOperations.InsertDocument(body, 0, sheets);
        }
        if (jumps.Count > 0)
            body = AnnotationAdder.Add(TextEditService.OpenDocument(body), jumps.Select(j => j.Page).Distinct(), d =>
            {
                var editor = new PdfIncrementalAnnotationEditor(d);
                foreach (var (page, zone, to) in jumps) editor.AddPageLink(page, zone.Left, zone.Bottom, zone.Width, zone.Height, to, contents: T($"Ir a la página {to + 1}"));
                return editor.Build();
            });
        if (!names) return body;
        List<PdfBookmarkOutlineItem> marks = index ? [new() { Title = T("Índice"), PageIndex = cover ? 1 : 0, Destination = PdfDestination.FitPage() }] : [];
        marks.AddRange(entries.Select(e => e.Mark with { PageIndex = e.Mark.PageIndex + front }));
        return InfoTools.SetBookmarks(body, marks);
    }

    /// <summary>Un renglón del índice, que es también un marcador: el nombre de un archivo (nivel 0) o lo que traía dentro.</summary>
    private sealed record Entry(PdfBookmarkOutlineItem Mark) { public bool Shown => Mark.PageIndex is not null; }

    /// <summary>El nombre de cada archivo y, debajo, sus marcadores tal como han quedado al juntarlos.</summary>
    private static List<Entry> Outline(byte[] body, IReadOnlyList<(string Name, byte[] Bytes)> parts, int[] starts)
    {
        IReadOnlyList<PdfBookmarkOutlineItem> found = [];
        // Unos marcadores mal hechos no impiden juntar: se quedan los nombres.
        try { found = InfoTools.ReadBookmarks(TextEditService.OpenDocument(body)); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { }
        var inside = new List<PdfBookmarkOutlineItem>[parts.Count];
        for (int n = 0; n < inside.Length; n++) inside[n] = [];
        int part = 0;
        for (int at = 0; at < found.Count; at++)
        {
            // Uno de primer nivel y todo lo que cuelga de él son del mismo archivo: el de la primera página que nombren.
            if (found[at].Level == 0)
                for (int k = at; k < found.Count && (k == at || found[k].Level > 0); k++)
                    if (found[k].PageIndex is { } page) { part = Math.Max(part, Array.FindLastIndex(starts, s => s <= page)); break; }
            if (Clean(found[at].Title) is not { Length: > 0 } title || found[at].PageIndex is null && string.IsNullOrWhiteSpace(found[at].NamedDestination)) continue;
            int level = Math.Min(found[at].Level, inside[part].Count == 0 ? 0 : inside[part][^1].Level + 1);
            inside[part].Add(found[at] with { SourceObjectNumber = null, Title = title, Level = level });
        }
        var all = new List<Entry>();
        for (int n = 0; n < parts.Count; n++)
        {
            all.Add(new(new() { Title = Clean(parts[n].Name) is { Length: > 0 } name ? name : T($"Archivo {n + 1}"), PageIndex = starts[n], Destination = PdfDestination.FitPage() }));
            all.AddRange(inside[n].Select(m => new Entry(m with { Level = m.Level + 1, IsOpen = false })));
        }
        return all;
    }

    /// <summary>Lo que sale en el índice: dos niveles de marcadores; con muchos, uno, y con muchísimos, solo los archivos.</summary>
    private static List<Entry> Shown(List<Entry> all)
    {
        for (int deepest = 2; deepest > 0; deepest--)
            if (all.Where(e => e.Shown && e.Mark.Level <= deepest).ToList() is { Count: <= 400 } some) return some;
        return [.. all.Where(e => e.Mark.Level == 0)];
    }

    private static List<Block> Pages(List<Entry>? index, string? title, string under, int front, double height)
    {
        var blocks = new List<Block>();
        if (title is not null)
        {
            blocks.Add(new Drawing(1, height * 0.24, _ => { }));
            blocks.Add(new Words(title) { Size = 32, Bold = true, Leading = 1.15, After = 14 });
            blocks.Add(new Line("#C00000", 2) { After = 14 });
            if (under.Length > 0) blocks.Add(new Words(under) { Size = 15, Color = "#4B5563" });
            if (index is not null) blocks.Add(new NewPage());
        }
        if (index is null) return blocks;
        blocks.Add(new Words(T("Índice")) { Size = 20, Bold = true, After = 12 });
        blocks.Add(new Grid([.. index.Select(e =>
        {
            int page = e.Mark.PageIndex!.Value + front;
            bool file = e.Mark.Level == 0;
            return new GridRow([
                new([new Words(e.Mark.Title) { Bold = file, Indent = e.Mark.Level * 14, Size = file ? 11 : 10, After = 0 }]),
                new([new Words($"{page + 1}") { Bold = file, Align = TextAlign.Right, Size = file ? 11 : 10, After = 0 }])]) { GoTo = page };
        })]) { Widths = [12, 1.4], Open = true, Lines = "#E3E6EB" });
        return blocks;
    }

    /// <summary>De un nombre de archivo o un marcador ajeno, un renglón que se puede escribir.</summary>
    private static string Clean(string text)
    {
        text = string.Join(' ', new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= 200 ? text : text[..(char.IsHighSurrogate(text[198]) ? 198 : 199)] + "…";
    }
}

using CalioPdf.Core.Fonts;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Formats.Djvu;
using KillerPdf.Engine.Formats.Epub;

namespace CalioPdf.Core.Creation;

/// <summary>Cómo ha de quedar lo que se crea. <see cref="Paper"/>: «a4», «a3», «a5», «carta», «legal» o, para imágenes, «imagen».</summary>
public sealed record ImportOptions(string Paper = "", string Orientation = "auto", double Margin = 0, bool Numbers = true, bool Trusted = false)
{
    /// <summary>No hay nadie delante a quien preguntar (la carpeta vigilada): lo que no se puede mirar por dentro no se abre con otro programa, venga de donde venga.</summary>
    public bool Alone { get; init; }
}

/// <summary>Cualquier fichero que se sepa leer, convertido en PDF.</summary>
public static class Importer
{
    private static readonly string[] Texts = [".txt", ".log", ".ini", ".json", ".xml", ".yaml", ".yml", ".srt"], Marked = [".md", ".markdown"], Tables = [".csv", ".tsv"], Books = [".epub", ".djvu", ".djv"], Mails = [".eml", ".msg"];

    public static IReadOnlyList<string> Extensions { get; } = [.. PictureReader.Extensions, .. Texts, .. Marked, .. Tables, .. Books, .. Mails, .. Programs.Word, .. Programs.Excel, .. Programs.Slides, .. Programs.Web, .. Drawings.Extensions];

    public static bool Knows(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <returns>El PDF y, si no ha salido como una copia fiel, un aviso.</returns>
    public static (byte[] Pdf, string? Note) ToPdf(string path, FontResolver fonts, ImportOptions options, CancellationToken cancel = default)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant(), title = Path.GetFileNameWithoutExtension(path);
        if (PictureReader.Extensions.Contains(ext)) return (Pictures([path], options with { Paper = options.Paper }, cancel), null);
        if (Drawings.Extensions.Contains(ext)) return Drawings.ToPdf(path, fonts, options, title, cancel);
        // Los formatos antiguos no se pueden mirar por dentro antes de dárselos a Office, y una página puede llamar a otro equipo: lo decide el usuario.
        if (!options.Trusted && (Programs.NeedsTrust(path) || options.Alone && Programs.Unreadable(path))) throw new NotSupportedException(Programs.TrustMessage);
        if (Programs.Web.Contains(ext)) return (Programs.Page(path, cancel), Programs.UsesInternet(path) ? T("No se han cargado las imágenes ni los estilos que la página toma de internet.") : null);
        if (Programs.Word.Contains(ext) || Programs.Excel.Contains(ext) || Programs.Slides.Contains(ext))
        {
            if (Programs.Office(path, cancel, out bool cut) is { } made) return (made, cut ? T("No se han cargado las imágenes o los datos que el documento toma de otro sitio.") : null);
            string Rough = OperatingSystem.IsMacOS() ? T("Este Mac no tiene LibreOffice, que es quien conserva el formato: se ha pasado el contenido con el básico.") : T("Este equipo no tiene Office ni LibreOffice: se ha pasado el contenido con su formato básico.");
            if (ext is ".docx" or ".docm" or ".dotx")
            {
                (List<Block> blocks, Sheet sheet) = OfficeReaders.Word(File.ReadAllBytes(path), Page(options, title, false));
                return (new Composer(fonts, sheet with { Foot = null }).Build(Filled(blocks), cancel), Rough);
            }
            if (ext is ".xlsx" or ".xlsm") return (Book(File.ReadAllBytes(path), fonts, options, title, cancel), Rough);
            throw new NotSupportedException(OperatingSystem.IsMacOS() ? T("para este tipo de fichero hace falta tener instalado LibreOffice.") : T("para este tipo de fichero hace falta tener instalado Office o LibreOffice."));
        }
        byte[] data = File.ReadAllBytes(path);
        if (Mails.Contains(ext)) return Mail.ToPdf(data, ext, fonts, options, title, cancel);
        if (ext == ".epub") return Epub(data, fonts, options, title, cancel);
        if (ext is ".djvu" or ".djv") return (DjvuDocument.Open(data, cancel).ConvertToPdf(new DjvuPdfConversionOptions(), new List<DjvuDiagnostic>(), cancel), null);
        string text = TextReaders.Decode(data);
        if (Tables.Contains(ext))
        {
            List<string[]> rows = TextReaders.Rows(text);
            if (rows.Count == 0) throw new NotSupportedException(T("la tabla está vacía."));
            return (Data([(title, rows)], fonts, options, title, cancel), null);
        }
        return (Written(text, Marked.Contains(ext), Path.GetDirectoryName(Path.GetFullPath(path)), fonts, options, title, cancel), null);
    }

    /// <summary>Un texto escrito o pegado, con formato Markdown o sin él.</summary>
    public static byte[] Written(string text, bool markdown, string? folder, FontResolver fonts, ImportOptions options, string title, CancellationToken cancel = default)
    {
        Sheet sheet = Page(options, title, false);
        List<Block> blocks = markdown ? TextReaders.Markdown(text, folder, sheet.Width - sheet.Left - sheet.Right) : TextReaders.Plain(text);
        if (markdown && blocks.OfType<Words>().FirstOrDefault(w => w.Heading == 1) is { } first) sheet = sheet with { Title = string.Concat(first.Runs.Select(r => r.Text)).Trim() is { Length: > 0 } t ? t : title };
        return new Composer(fonts, sheet).Build(Filled(blocks), cancel);
    }

    private static List<Block> Filled(List<Block> blocks) => blocks.Count > 0 ? blocks : throw new NotSupportedException(T("el documento está vacío."));

    private static byte[] Book(byte[] data, FontResolver fonts, ImportOptions options, string title, CancellationToken cancel)
    {
        var sheets = OfficeReaders.Excel(data);
        return sheets.Count > 0 ? Data(sheets, fonts, options, title, cancel) : throw new NotSupportedException(T("el libro no tiene datos."));
    }

    private static byte[] Data(List<(string Name, List<string[]> Rows)> tables, FontResolver fonts, ImportOptions options, string title, CancellationToken cancel)
    {
        int columns = tables.Max(t => t.Rows.Max(r => r.Length));
        var blocks = new List<Block>();
        foreach (var (name, rows) in tables)
        {
            if (blocks.Count > 0) blocks.Add(new NewPage());
            if (tables.Count > 1) blocks.Add(new Words(name) { Heading = 2, After = 8 });
            blocks.Add(TextReaders.Table(rows, rows.Max(r => r.Length) switch { <= 6 => 10, <= 10 => 9, <= 14 => 7.5, <= 20 => 6, _ => 5 }));
        }
        return new Composer(fonts, Page(options, title, columns > 6) with { Left = 36, Right = 36, Top = 42 }).Build(blocks, cancel);
    }

    /// <summary>La hoja que se ha pedido, con número de página al pie.</summary>
    public static Sheet Page(ImportOptions options, string title, bool wide)
    {
        bool landscape = options.Orientation == "horizontal" || options.Orientation == "auto" && wide;
        (double w, double h) = Sheet.Paper(options.Paper, landscape);
        double m = options.Margin > 0 ? options.Margin * 72 / 25.4 : 56.7;
        return new Sheet { Width = w, Height = h, Left = m, Right = m, Top = m, Bottom = Math.Max(m, options.Numbers ? 42 : 0), Title = title,
            Foot = options.Numbers ? (n, all) => all < 2 ? [] : [new Words($"{n} / {all}") { Size = 9, Align = Editing.TextAlign.Center, Color = "#7A808A" }] : null };
    }

    /// <summary>Una página por imagen. Un JPG entra sin recomprimir.</summary>
    public static byte[] Pictures(IReadOnlyList<string> paths, ImportOptions options, CancellationToken cancel = default, Action<string>? progress = null)
    {
        var images = new List<PageImage>();
        for (int i = 0; i < paths.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(T($"Leyendo {i + 1} de {paths.Count}…"));
            try { images.AddRange(PictureReader.Read(File.ReadAllBytes(paths[i]))); }
            // Si es una sola, quien avisa ya dice cuál.
            catch (NotSupportedException ex) when (paths.Count > 1) { throw new NotSupportedException($"«{Path.GetFileName(paths[i])}»: {ex.Message}"); }
        }
        return Pictures(images, options);
    }

    public static byte[] Pictures(IReadOnlyList<PageImage> images, ImportOptions options)
    {
        if (images.Count == 0) throw new NotSupportedException(T("no hay ninguna imagen."));
        var builder = new PdfDocumentBuilder().SetMetadata(new PdfDocumentMetadata { Producer = Brand.Name, Creator = Brand.Name });
        double margin = options.Margin * 72 / 25.4;
        foreach (PageImage i in images)
        {
            double w, h;
            if (options.Paper == "imagen")
            {
                // Sin puntos por pulgada en el fichero, 150: una foto de móvil sale algo mayor que un A4, no de un metro.
                double k = 72 / (i.Dpi > 0 ? i.Dpi : 150);
                (w, h) = (Math.Clamp(i.Width * k, 20, 14000) + 2 * margin, Math.Clamp(i.Height * k, 20, 14000) + 2 * margin);
            }
            else (w, h) = Sheet.Paper(options.Paper, options.Orientation == "horizontal" || options.Orientation == "auto" && i.Width > i.Height);
            double fit = Math.Min((w - 2 * margin) / i.Width, (h - 2 * margin) / i.Height), iw = i.Width * fit, ih = i.Height * fit;
            builder.AddPage(w, h, new PdfContentStreamBuilder().DrawImage(i.Image, (w - iw) / 2, (h - ih) / 2, iw, ih));
        }
        return builder.Build();
    }

    /// <summary>Un libro: lo maqueta el motor, con sus estilos. Si se deja un capítulo (una tabla que no le cabe), se rehace entero con lo nuestro: sin estilos, pero sin perder nada.</summary>
    private static (byte[] Pdf, string? Note) Epub(byte[] data, FontResolver fonts, ImportOptions options, string title, CancellationToken cancel)
    {
        KillerPdf.Engine.Fonts.TrueTypeFont letter = (fonts.Resolve(new FontRequest("Georgia", false, false, "aeiou1"), null) ?? throw new NotSupportedException(T("no hay ninguna fuente instalada."))).Font;
        (double w, double h) = Sheet.Paper(options.Paper);
        EpubDocument book;
        try { book = EpubDocument.Open(data, cancel); }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { throw new NotSupportedException(T("el libro está dañado o lleva protección anticopia.")); }
        bool lost = false;
        try
        {
            byte[] made = book.ConvertToPdf(new EpubPdfConversionOptions(letter)
            {
                PageWidthPoints = w, PageHeightPoints = h, MarginPoints = options.Margin > 0 ? options.Margin * 72 / 25.4 : 56.7, FontSizePoints = 11.5, IsolateChapterFailures = true,
                DiagnosticReported = d => lost |= d.ItemHref is null,
            }, cancel);
            if (!lost) return (made, null);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { }

        Sheet sheet = Page(options, book.Metadata.Title is { Length: > 0 } t ? t : title, false) with { Family = "Georgia" };
        var blocks = new List<Block>();
        int failed = 0;
        foreach (EpubManifestItem item in book.Spine.Where(s => s.IsLinear).Select(s => s.Item).Where(i => i.MediaType.Contains("html", StringComparison.OrdinalIgnoreCase)))
        {
            cancel.ThrowIfCancellationRequested();
            byte[]? Image(string href)
            {
                try { return book.ReadResource(Join(item.Href, href)); }
                catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException) { return null; }
            }
            try
            {
                List<Block> chapter = PageReader.Read(TextReaders.Decode(book.ReadResource(item.Href)), sheet.Width - sheet.Left - sheet.Right, Image);
                if (blocks.Count > 0 && chapter.Count > 0) blocks.Add(new NewPage());
                blocks.AddRange(chapter);
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or KeyNotFoundException) { failed++; }
        }
        return (new Composer(fonts, sheet).Build(Filled(blocks), cancel), failed == 0 ? T("El libro se ha pasado con su formato básico, sin sus estilos.") : T($"No se {(failed == 1 ? T("ha podido leer un capítulo") : T($"han podido leer {failed} capítulos"))} del libro."));
    }

    /// <summary>«OEBPS/c1.xhtml» y «../img/a.png» → «img/a.png».</summary>
    private static string Join(string from, string href)
    {
        var parts = new List<string>(from.Split('/')[..^1]);
        foreach (string p in href.Split('#', '?')[0].Split('/'))
            if (p == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (p is not ("" or ".")) parts.Add(p);
        return string.Join('/', parts);
    }
}

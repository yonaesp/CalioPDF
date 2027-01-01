using CalioPdf.Core.Conversion;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using SkiaSharp;

namespace CalioPdf.Core.Tools;

/// <summary>Pasar el PDF a otros formatos.</summary>
public static class ConvertTools
{
    private static string Group => T("Convertir");
    private static readonly ToolField Pages = new("páginas", T("Páginas"), FieldKind.Pages);
    private static readonly ToolField Resolution = new("ppp", T("Resolución"), FieldKind.Choice, "150") { Choices = [("96", T("96 ppp · pantalla")), ("150", T("150 ppp · normal")), ("300", T("300 ppp · para imprimir")), ("600", T("600 ppp · máxima"))] };

    public static IEnumerable<DocumentTool> All() =>
    [
        new("a-word", Group, T("A Word"), "Word", T("Un .docx editable, con sus párrafos, tablas e imágenes"), ToWord)
        {
            Words = T("docx documento office convertir exportar"), Accept = T("Convertir"),
            Fields =
            [
                new("forma", T("Cómo queda"), FieldKind.Choice, "fluye") { Choices = [("fluye", T("Cómodo para seguir escribiendo")), ("igual", T("Igual que la página, cada cosa en su sitio"))] },
                new("imágenes", T("Con las imágenes"), FieldKind.Check, "sí"), Pages
            ]
        },
        new("a-excel", Group, T("A Excel"), "Table", T("Las tablas, en un .xlsx con los importes como números"), ToExcel)
        {
            Words = T("xlsx hoja cálculo tablas exportar"), Accept = T("Convertir"),
            Fields = [new("qué", T("Qué se pasa"), FieldKind.Choice, "todo") { Choices = [("todo", T("Texto y tablas, una hoja por página")), ("tablas", T("Solo las tablas, una hoja por tabla")), ("una", T("Todo en una sola hoja"))] }, Pages]
        },
        new("a-powerpoint", Group, T("A PowerPoint"), "Slides", T("Una diapositiva por página, con todo editable"), ToSlides) { Words = T("pptx presentación diapositivas exportar"), Accept = T("Convertir"), Fields = [Pages] },
        new("a-imágenes", Group, T("A imágenes"), "Image", T("PNG, JPG, TIFF de varias páginas o SVG"), ToPictures)
        {
            Words = T("png jpg jpeg tiff svg exportar foto"), Accept = T("Convertir"),
            Fields =
            [
                new("formato", T("Formato"), FieldKind.Choice, "png") { Choices = [("png", "PNG"), ("jpg", "JPG"), ("tiff", T("TIFF, todas en un fichero")), ("svg", T("SVG, dibujo vectorial"))] },
                Resolution with { When = "formato=png|jpg|tiff" }, new("calidad", T("Calidad"), FieldKind.Number, "90") { Min = 10, Max = 100, When = "formato=jpg" },
                new("color", T("Color"), FieldKind.Choice, "color") { Choices = [("color", T("En color")), ("grises", T("Escala de grises")), ("bn", T("Blanco y negro"))], When = "formato=png|jpg|tiff" }, Pages
            ]
        },
        new("a-web", Group, T("A web, libro o texto"), "Book", T("HTML, EPUB, Markdown, RTF o texto, de corrido"), ToReading)
        {
            Words = T("html epub markdown md rtf txt ebook kindle libro electrónico exportar"), Accept = T("Convertir"),
            Fields =
            [
                new("formato", T("Formato"), FieldKind.Choice, "html") { Choices = [("html", T("Página web (.html)")), ("epub", T("Libro electrónico (.epub)")), ("md", T("Markdown (.md)")), ("rtf", T("Texto con formato (.rtf)")), ("txt", T("Solo texto (.txt)"))] }, Pages
            ]
        },
        new("tablas-csv", Group, T("Tablas a CSV"), "Table", T("Un .csv por cada tabla"), ToCsv)
        {
            Words = T("csv datos exportar"), Accept = T("Convertir"),
            Fields = [new("separador", T("Separador"), FieldKind.Choice, CsvSeparator.ToString()) { Choices = [(";", T("Punto y coma (Excel en español)")), (",", T("Coma")), ("tab", T("Tabulador"))] }, Pages]
        },
        new("extraer-imágenes", Group, T("Extraer las imágenes"), "Image", T("Las fotos y logotipos del PDF, tal como vienen"), Extract)
        {
            Words = T("fotos sacar guardar"), Accept = T("Extraer"),
            Fields = [new("mínimo", T("Tamaño mínimo (píxeles)"), FieldKind.Number, "32") { Min = 1, Max = 5000 }, Pages]
        }
    ];

    private static string Stem(ToolInput i) => Path.GetFileNameWithoutExtension(i.Name) is { Length: > 0 } s ? s : "documento";
    private static string Many(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
    private static ToolResult One(string name, byte[] data, string message) => new(null, message) { Files = [(name, data)] };

    private static List<FlowPage> Read(ToolInput i)
    {
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        IReadOnlyList<int> pages = i.Pages(render.PageCount);
        if (pages.Count == 0) throw new ToolError(T("no hay páginas que convertir."));
        return [.. EachPage.Read(pages, p => PageLayout.Read(document, render, p, i.Cancel), i.Cancel, n => i.Progress?.Invoke(T($"Leyendo la página {n} de {pages.Count}")))];
    }

    /// <summary>Un escaneo no tiene texto que pasar: se avisa en vez de dar un fichero vacío.</summary>
    private static string Scanned(IReadOnlyList<FlowPage> pages)
    {
        int empty = pages.Count(p => !FlowStyles.Texts(p.Items).Any(t => t.Text.Trim().Length > 0));
        return empty == 0 ? "" : empty == pages.Count ? T(" Este PDF no tiene texto (parece un escaneo): pasa antes «Reconocer texto (OCR)».") : T($" {Many(empty, T("página no tiene"), T("páginas no tienen"))} texto: si son escaneos, pasa antes «Reconocer texto (OCR)».");
    }

    private static ToolResult ToWord(ToolInput i)
    {
        List<FlowPage> pages = Read(i);
        if (i.Text("imágenes") == "no") pages = [.. pages.Select(p => p with { Items = Unpictured(p.Items) })];
        return One(Stem(i) + ".docx", WordWriter.Write(pages, Stem(i), i.Text("forma") == "igual"), T($"Word con {Many(pages.Count, T("página"), T("páginas"))}.{Scanned(pages)}"));
    }

    private static List<FlowItem> Unpictured(IReadOnlyList<FlowItem> items) =>
        [.. items.Where(x => x is not FlowImage).Select(x => x is FlowTable t ? t with { Cells = [.. t.Cells.Select(c => c with { Items = Unpictured(c.Items) })] } : x)];

    private static ToolResult ToSlides(ToolInput i)
    {
        List<FlowPage> pages = Read(i);
        return One(Stem(i) + ".pptx", SlideWriter.Write(pages), T($"PowerPoint con {Many(pages.Count, T("diapositiva"), T("diapositivas"))}.{Scanned(pages)}"));
    }

    private static ToolResult ToExcel(ToolInput i)
    {
        List<FlowPage> pages = Read(i);
        var blocks = pages.Select(p => (Page: p.Index + 1, Blocks: SheetWriter.Blocks(p.Items))).ToList();
        List<(string, IReadOnlyList<SheetBlock>)> sheets = i.Text("qué") switch
        {
            "tablas" => [.. blocks.SelectMany(b => b.Blocks.Where(x => x.Table).Select((x, n) => (T($"Pág {b.Page} · tabla {n + 1}"), (IReadOnlyList<SheetBlock>)[x])))],
            "una" => [(T("Documento"), [.. blocks.SelectMany(b => b.Blocks)])],
            _ => [.. blocks.Where(b => b.Blocks.Count > 0).Select(b => (T($"Página {b.Page}"), (IReadOnlyList<SheetBlock>)b.Blocks))]
        };
        if (sheets.Count == 0 || sheets.All(s => s.Item2.Count == 0)) throw new ToolError(i.Text("qué") == "tablas" ? T("no encuentro ninguna tabla.") : T("no hay texto que pasar.") + Scanned(pages));
        int tables = blocks.Sum(b => b.Blocks.Count(x => x.Table));
        return One(Stem(i) + ".xlsx", SheetWriter.Excel(sheets), T($"Excel con {Many(sheets.Count, T("hoja"), T("hojas"))} y {Many(tables, T("tabla"), T("tablas"))}.{Scanned(pages)}"));
    }

    private static ToolResult ToCsv(ToolInput i)
    {
        char separator = i.Text("separador") switch { "tab" => '\t', "," => ',', ";" => ';', _ => CsvSeparator };
        (string, byte[])[] files = [.. Read(i).SelectMany(p => SheetWriter.Blocks(p.Items).Where(b => b.Table).Select((b, n) => (T($"{Stem(i)}-pág{p.Index + 1}-tabla{n + 1}.csv"), SheetWriter.Csv(b, separator))))];
        return files.Length == 0 ? throw new ToolError(T("no encuentro ninguna tabla.")) : new ToolResult(null, $"{Many(files.Length, T("tabla"), T("tablas"))}.") { Files = files };
    }

    private static ToolResult ToReading(ToolInput i)
    {
        List<FlowPage> pages = Read(i);
        string name = Stem(i), note = Scanned(pages);
        switch (i.Text("formato"))
        {
            case "epub": return One(name + ".epub", WebWriter.Epub(pages, name, ""), T("Libro electrónico hecho.") + note);
            case "rtf": return One(name + ".rtf", WebWriter.Rtf(pages), T("RTF hecho.") + note);
            case "txt": return One(name + ".txt", new System.Text.UTF8Encoding(true).GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(WebWriter.PlainText(pages))).ToArray(), T("Texto hecho.") + note);
            case "md":
                var (text, images) = WebWriter.Markdown(pages, name);
                return new ToolResult(null, (images.Count == 0 ? T("Markdown hecho.") : T($"Markdown hecho, con {Many(images.Count, T("imagen"), T("imágenes"))} aparte.")) + note) { Files = [(name + ".md", System.Text.Encoding.UTF8.GetBytes(text)), .. images] };
            default: return One(name + ".html", WebWriter.Html(pages, name), T("Página web hecha, con las imágenes dentro.") + note);
        }
    }

    private static ToolResult ToPictures(ToolInput i)
    {
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        IReadOnlyList<int> pages = i.Pages(render.PageCount);
        if (pages.Count == 0) throw new ToolError(T("no hay páginas que convertir."));
        string format = i.Text("formato"), color = i.Text("color");
        double dpi = i.Number("ppp", 150);
        string Name(int p, string extension) => pages.Count == 1 ? $"{Stem(i)}.{extension}" : $"{Stem(i)}-{(p + 1).ToString(new string('0', render.PageCount.ToString().Length))}.{extension}";
        void Say(int n) { i.Cancel.ThrowIfCancellationRequested(); i.Progress?.Invoke(T($"Página {n + 1} de {pages.Count}")); }
        if (format == "tiff")
        {
            byte[] all = PictureWriter.Tiff(pages.Select((p, n) => { Say(n); return Raster.ToBitmap(render.Render(p, dpi / 72)); }), dpi, color switch { "grises" => TiffColor.Gray, "bn" => TiffColor.BlackWhite, _ => TiffColor.Color });
            return One(Stem(i) + ".tif", all, T($"TIFF con {Many(pages.Count, T("página"), T("páginas"))}."));
        }
        var files = new List<(string, byte[])>();
        PdfDocument? document = format == "svg" ? TextEditService.OpenDocument(i.Bytes) : null;
        for (int n = 0; n < pages.Count; n++)
        {
            Say(n);
            int p = pages[n];
            if (document is not null) { files.Add((Name(p, "svg"), PictureWriter.Svg(document, render, p))); continue; }
            using SKBitmap page = Raster.ToBitmap(render.Render(p, dpi / 72));
            using SKBitmap shown = color == "color" ? page.Copy() : Raster.Gray(page);
            if (color == "bn") { Span<byte> pixels; unsafe { pixels = new Span<byte>((void*)shown.GetPixels(), shown.ByteCount); } for (int k = 0; k < pixels.Length; k++) pixels[k] = pixels[k] < 160 ? (byte)0 : (byte)255; }
            files.Add((Name(p, format), Raster.Encode(shown, format == "jpg", format == "jpg" ? i.Integer("calidad", 90) : 100)));
        }
        return new ToolResult(null, $"{Many(files.Count, T("imagen"), T("imágenes"))}.") { Files = files };
    }

    private static ToolResult Extract(ToolInput i)
    {
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        double least = i.Number("mínimo", 32);
        var files = new List<(string, byte[])>();
        var seen = new HashSet<string>();
        long room = 1_500_000_000;
        foreach (int p in i.Pages(render.PageCount))
        {
            i.Cancel.ThrowIfCancellationRequested();
            int n = 0;
            IReadOnlyList<PdfiumImage> images = render.GetImages(p);
            foreach (PdfiumImage image in images)
            {
                if (image.Pixels is { } px && (px.Width < least || px.Height < least)) continue;
                byte[] data = image.Jpeg ?? PageLayout.Png(image.Pixels!);
                // El mismo logotipo en cada página se guarda una vez.
                if (!seen.Add(System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)))) continue;
                if ((room -= data.Length) < 0) throw new ToolError(T("las imágenes ocupan demasiado para sacarlas de una vez: hazlo por grupos de páginas."));
                files.Add((T($"{Stem(i)}-pág{p + 1}-{++n}.{(image.Jpeg is null ? "png" : "jpg")}"), data));
            }
        }
        return files.Count == 0 ? throw new ToolError(T("no hay imágenes de ese tamaño.")) : new ToolResult(null, $"{Many(files.Count, T("imagen"), T("imágenes"))}.{(render.ImagesLeftOut > 0 ? T($" Ojo: {Many(render.ImagesLeftOut, T("se ha quedado"), T("se han quedado"))} sin sacar, porque su página no cabe en la memoria.") : "")}") { Files = files };
    }
}

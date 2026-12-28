using CalioPdf.Core.Conversion;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using SkiaSharp;

namespace CalioPdf.Core.Tools;

/// <summary>Pasar el PDF a otros formatos.</summary>
public static class ConvertTools
{
    private const string Group = "Convertir";
    private static readonly ToolField Pages = new("páginas", "Páginas", FieldKind.Pages);
    private static readonly ToolField Resolution = new("ppp", "Resolución", FieldKind.Choice, "150") { Choices = [("96", "96 ppp · pantalla"), ("150", "150 ppp · normal"), ("300", "300 ppp · para imprimir"), ("600", "600 ppp · máxima")] };

    public static IEnumerable<DocumentTool> All() =>
    [
        new("a-word", Group, "A Word", "Word", "Un .docx editable, con sus párrafos, tablas e imágenes", ToWord) { Words = "docx documento office convertir exportar", Accept = "Convertir", Fields = [Pages] },
        new("a-excel", Group, "A Excel", "Table", "Las tablas, en un .xlsx con los importes como números", ToExcel)
        {
            Words = "xlsx hoja cálculo tablas exportar", Accept = "Convertir",
            Fields = [new("qué", "Qué se pasa", FieldKind.Choice, "todo") { Choices = [("todo", "Texto y tablas, una hoja por página"), ("tablas", "Solo las tablas, una hoja por tabla"), ("una", "Todo en una sola hoja")] }, Pages]
        },
        new("a-powerpoint", Group, "A PowerPoint", "Slides", "Una diapositiva por página, con todo editable", ToSlides) { Words = "pptx presentación diapositivas exportar", Accept = "Convertir", Fields = [Pages] },
        new("a-imágenes", Group, "A imágenes", "Image", "PNG, JPG, TIFF de varias páginas o SVG", ToPictures)
        {
            Words = "png jpg jpeg tiff svg exportar foto", Accept = "Convertir",
            Fields =
            [
                new("formato", "Formato", FieldKind.Choice, "png") { Choices = [("png", "PNG"), ("jpg", "JPG"), ("tiff", "TIFF, todas en un fichero"), ("svg", "SVG, dibujo vectorial")] },
                Resolution with { When = "formato=png|jpg|tiff" }, new("calidad", "Calidad", FieldKind.Number, "90") { Min = 10, Max = 100, When = "formato=jpg" },
                new("color", "Color", FieldKind.Choice, "color") { Choices = [("color", "En color"), ("grises", "Escala de grises"), ("bn", "Blanco y negro")], When = "formato=png|jpg|tiff" }, Pages
            ]
        },
        new("a-web", Group, "A web, libro o texto", "Book", "HTML, EPUB, Markdown, RTF o texto, de corrido", ToReading)
        {
            Words = "html epub markdown md rtf txt ebook kindle libro electrónico exportar", Accept = "Convertir",
            Fields =
            [
                new("formato", "Formato", FieldKind.Choice, "html") { Choices = [("html", "Página web (.html)"), ("epub", "Libro electrónico (.epub)"), ("md", "Markdown (.md)"), ("rtf", "Texto con formato (.rtf)"), ("txt", "Solo texto (.txt)")] }, Pages
            ]
        },
        new("tablas-csv", Group, "Tablas a CSV", "Table", "Un .csv por cada tabla", ToCsv)
        {
            Words = "csv datos exportar", Accept = "Convertir",
            Fields = [new("separador", "Separador", FieldKind.Choice, ";") { Choices = [(";", "Punto y coma (Excel en español)"), (",", "Coma"), ("tab", "Tabulador")] }, Pages]
        },
        new("extraer-imágenes", Group, "Extraer las imágenes", "Image", "Las fotos y logotipos del PDF, tal como vienen", Extract)
        {
            Words = "fotos sacar guardar", Accept = "Extraer",
            Fields = [new("mínimo", "Tamaño mínimo (píxeles)", FieldKind.Number, "32") { Min = 1, Max = 5000 }, Pages]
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
        if (pages.Count == 0) throw new ToolError("no hay páginas que convertir.");
        var read = new List<FlowPage>();
        foreach (int p in pages)
        {
            i.Cancel.ThrowIfCancellationRequested();
            i.Progress?.Invoke($"Leyendo la página {read.Count + 1} de {pages.Count}");
            read.Add(PageLayout.Read(document, render, p, i.Cancel));
        }
        return read;
    }

    /// <summary>Un escaneo no tiene texto que pasar: se avisa en vez de dar un fichero vacío.</summary>
    private static string Scanned(IReadOnlyList<FlowPage> pages)
    {
        int empty = pages.Count(p => !FlowStyles.Texts(p.Items).Any(t => t.Text.Trim().Length > 0));
        return empty == 0 ? "" : empty == pages.Count ? " Este PDF no tiene texto (parece un escaneo): pasa antes «Reconocer texto (OCR)»." : $" {Many(empty, "página no tiene", "páginas no tienen")} texto: si son escaneos, pasa antes «Reconocer texto (OCR)».";
    }

    private static ToolResult ToWord(ToolInput i)
    {
        List<FlowPage> pages = Read(i);
        return One(Stem(i) + ".docx", WordWriter.Write(pages, Stem(i)), $"Word con {Many(pages.Count, "página", "páginas")}.{Scanned(pages)}");
    }

    private static ToolResult ToSlides(ToolInput i)
    {
        List<FlowPage> pages = Read(i);
        return One(Stem(i) + ".pptx", SlideWriter.Write(pages), $"PowerPoint con {Many(pages.Count, "diapositiva", "diapositivas")}.{Scanned(pages)}");
    }

    private static ToolResult ToExcel(ToolInput i)
    {
        List<FlowPage> pages = Read(i);
        var blocks = pages.Select(p => (Page: p.Index + 1, Blocks: SheetWriter.Blocks(p.Items))).ToList();
        List<(string, IReadOnlyList<SheetBlock>)> sheets = i.Text("qué") switch
        {
            "tablas" => [.. blocks.SelectMany(b => b.Blocks.Where(x => x.Table).Select((x, n) => ($"Pág {b.Page} · tabla {n + 1}", (IReadOnlyList<SheetBlock>)[x])))],
            "una" => [("Documento", [.. blocks.SelectMany(b => b.Blocks)])],
            _ => [.. blocks.Where(b => b.Blocks.Count > 0).Select(b => ($"Página {b.Page}", (IReadOnlyList<SheetBlock>)b.Blocks))]
        };
        if (sheets.Count == 0 || sheets.All(s => s.Item2.Count == 0)) throw new ToolError(i.Text("qué") == "tablas" ? "no encuentro ninguna tabla." : "no hay texto que pasar." + Scanned(pages));
        int tables = blocks.Sum(b => b.Blocks.Count(x => x.Table));
        return One(Stem(i) + ".xlsx", SheetWriter.Excel(sheets), $"Excel con {Many(sheets.Count, "hoja", "hojas")} y {Many(tables, "tabla", "tablas")}.{Scanned(pages)}");
    }

    private static ToolResult ToCsv(ToolInput i)
    {
        char separator = i.Text("separador") switch { "tab" => '\t', "," => ',', _ => ';' };
        (string, byte[])[] files = [.. Read(i).SelectMany(p => SheetWriter.Blocks(p.Items).Where(b => b.Table).Select((b, n) => ($"{Stem(i)}-pág{p.Index + 1}-tabla{n + 1}.csv", SheetWriter.Csv(b, separator))))];
        return files.Length == 0 ? throw new ToolError("no encuentro ninguna tabla.") : new ToolResult(null, $"{Many(files.Length, "tabla", "tablas")}.") { Files = files };
    }

    private static ToolResult ToReading(ToolInput i)
    {
        List<FlowPage> pages = Read(i);
        string name = Stem(i), note = Scanned(pages);
        switch (i.Text("formato"))
        {
            case "epub": return One(name + ".epub", WebWriter.Epub(pages, name, ""), "Libro electrónico hecho." + note);
            case "rtf": return One(name + ".rtf", WebWriter.Rtf(pages), "RTF hecho." + note);
            case "txt": return One(name + ".txt", new System.Text.UTF8Encoding(true).GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(WebWriter.PlainText(pages))).ToArray(), "Texto hecho." + note);
            case "md":
                var (text, images) = WebWriter.Markdown(pages, name);
                return new ToolResult(null, (images.Count == 0 ? "Markdown hecho." : $"Markdown hecho, con {Many(images.Count, "imagen", "imágenes")} aparte.") + note) { Files = [(name + ".md", System.Text.Encoding.UTF8.GetBytes(text)), .. images] };
            default: return One(name + ".html", WebWriter.Html(pages, name), "Página web hecha, con las imágenes dentro." + note);
        }
    }

    private static ToolResult ToPictures(ToolInput i)
    {
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        IReadOnlyList<int> pages = i.Pages(render.PageCount);
        if (pages.Count == 0) throw new ToolError("no hay páginas que convertir.");
        string format = i.Text("formato"), color = i.Text("color");
        double dpi = i.Number("ppp", 150);
        string Name(int p, string extension) => pages.Count == 1 ? $"{Stem(i)}.{extension}" : $"{Stem(i)}-{(p + 1).ToString(new string('0', render.PageCount.ToString().Length))}.{extension}";
        void Say(int n) { i.Cancel.ThrowIfCancellationRequested(); i.Progress?.Invoke($"Página {n + 1} de {pages.Count}"); }
        if (format == "tiff")
        {
            byte[] all = PictureWriter.Tiff(pages.Select((p, n) => { Say(n); return Raster.ToBitmap(render.Render(p, dpi / 72)); }), dpi, color switch { "grises" => TiffColor.Gray, "bn" => TiffColor.BlackWhite, _ => TiffColor.Color });
            return One(Stem(i) + ".tif", all, $"TIFF con {Many(pages.Count, "página", "páginas")}.");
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
        return new ToolResult(null, $"{Many(files.Count, "imagen", "imágenes")}.") { Files = files };
    }

    private static ToolResult Extract(ToolInput i)
    {
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        double least = i.Number("mínimo", 32);
        var files = new List<(string, byte[])>();
        var seen = new HashSet<string>();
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
                files.Add(($"{Stem(i)}-pág{p + 1}-{++n}.{(image.Jpeg is null ? "png" : "jpg")}", data));
            }
        }
        return files.Count == 0 ? throw new ToolError("no hay imágenes de ese tamaño.") : new ToolResult(null, $"{Many(files.Count, "imagen", "imágenes")}.{(render.ImagesLeftOut > 0 ? $" Ojo: {Many(render.ImagesLeftOut, "se ha quedado", "se han quedado")} sin sacar, porque su página no cabe en la memoria." : "")}") { Files = files };
    }
}

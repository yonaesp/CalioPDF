using System.Globalization;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Core.Tools;

/// <summary>Comprimir, cambiar el color, y tamaño, orden y reparto de las páginas.</summary>
public static class PageTools
{
    private static string Optimize => T("Optimizar");
    private static string Group => T("Páginas");
    private const double Mm = 72 / 25.4;
    private static readonly ToolField PagesField = new("páginas", T("Páginas"), FieldKind.Pages) { Hint = T("Todas. O, por ejemplo: 1-3, 7, 10-") };
    private static readonly (string, string)[] Papers = [("A4", "A4"), ("A3", "A3"), ("A5", "A5"), ("A6", "A6"), ("carta", T("Carta")), ("legal", T("Legal")), ("otro", T("A medida"))];

    public static (double Width, double Height) Paper(string name, double w = 210, double h = 297) => name switch
    {
        "A3" => (297 * Mm, 420 * Mm), "A5" => (148 * Mm, 210 * Mm), "A6" => (105 * Mm, 148 * Mm), "carta" => (612, 792), "legal" => (612, 1008),
        "otro" => (w * Mm, h * Mm), _ => (210 * Mm, 297 * Mm)
    };

    private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";
    public static string Size(long bytes) => bytes >= 1_000_000 ? $"{bytes / 1e6:0.0} MB" : $"{Math.Max(1, bytes / 1000)} KB";

    public static IEnumerable<DocumentTool> All() =>
    [
        new("comprimir", Optimize, T("Comprimir"), "Compress", T("Que ocupe menos, bajando la resolución de las imágenes"), Compress)
        {
            Words = T("reducir tamaño peso optimizar correo"), Accept = T("Comprimir"),
            Fields =
            [
                new("nivel", T("Cuánto"), FieldKind.Choice, "150") { Choices = [("220", T("Poco: para imprimir")), ("150", T("Normal: para leer y enviar")), ("96", T("Mucho: solo para pantalla")), ("medida", T("A medida"))] },
                new("ppp", T("Puntos por pulgada"), FieldKind.Number, "150") { Min = 30, Max = 600, Step = 10, When = "nivel=medida" },
                new("calidad", T("Calidad de las imágenes (%)"), FieldKind.Number, "75") { Min = 10, Max = 100, Step = 5, When = "nivel=medida" },
                new("grises", T("Imágenes en grises"), FieldKind.Check, "no")
            ]
        },
        new("grises", Optimize, T("Escala de grises"), "Gray", T("Pasa el texto, los dibujos y las imágenes a grises"), Gray) { Words = T("blanco y negro color tinta"), Preview = true, Accept = T("Convertir") },
        new("rasterizar", Optimize, T("Convertir las páginas en imagen"), "Picture", T("Cada página pasa a ser una foto de sí misma: el texto ya no se puede copiar ni editar"), i =>
        {
            using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
            byte[] done = Raster.Pages(render, [.. Enumerable.Range(0, render.PageCount)], i.Number("ppp", 200), i.Integer("calidad", 85), i.On("grises"), i.Cancel, i.Progress);
            return ToolResult.Of(done, T($"{Count(render.PageCount, T("página convertida"), T("páginas convertidas"))} en imagen."));
        })
        {
            Words = T("imagen aplanar proteger copiar"), Accept = T("Convertir"),
            Fields = [new("ppp", T("Puntos por pulgada"), FieldKind.Number, "200") { Min = 50, Max = 600, Step = 50 }, new("calidad", T("Calidad (%)"), FieldKind.Number, "85") { Min = 10, Max = 100, Step = 5 }, new("grises", T("En grises"), FieldKind.Check, "no")]
        },
        new("reparar", Optimize, T("Reparar"), "Repair", T("Vuelve a escribir el fichero desde cero: arregla índices rotos y restos de otros programas"), i =>
        {
            using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
            byte[] done = render.SaveCopy(removeSecurity: true);
            using PdfiumDocument check = PdfiumDocument.Open(done);
            if (check.PageCount != render.PageCount) throw new ToolError(T("al rehacerlo se perderían páginas. No se ha tocado nada."));
            return ToolResult.Of(done, T($"Fichero rehecho: {Count(check.PageCount, T("página"), T("páginas"))}, {Size(done.Length)}."));
        }) { Words = T("dañado corrupto recuperar arreglar"), Accept = T("Reparar") },
        new("recortar-márgenes", Group, T("Recortar márgenes"), "Crop", T("Quita el borde blanco, o los milímetros que digas"), Crop)
        {
            Words = T("crop cortar bordes blanco"), Preview = true, Accept = T("Recortar"),
            Fields =
            [
                new("modo", T("Cuánto"), FieldKind.Choice, "blanco") { Choices = [("blanco", T("Todo el borde blanco")), ("igual", T("El borde blanco, igual en todas")), ("medida", T("A medida")), ("deshacer", T("Quitar el recorte"))] },
                new("aire", T("Dejar alrededor (mm)"), FieldKind.Number, "5") { Min = 0, Max = 100, When = "modo=blanco|igual" },
                new("arriba", T("Arriba (mm)"), FieldKind.Number, "10") { Max = 500, When = "modo=medida" }, new("abajo", T("Abajo (mm)"), FieldKind.Number, "10") { Max = 500, When = "modo=medida" },
                new("izquierda", T("Izquierda (mm)"), FieldKind.Number, "10") { Max = 500, When = "modo=medida" }, new("derecha", T("Derecha (mm)"), FieldKind.Number, "10") { Max = 500, When = "modo=medida" }, PagesField
            ]
        },
        new("tamaño", Group, T("Cambiar el tamaño de página"), "Resize", T("Pasa las páginas a A4, A3, Carta… ajustando el contenido"), Resize)
        {
            Words = T("escalar redimensionar papel a4 a3"), Preview = true, Accept = T("Cambiar"),
            Fields =
            [
                new("papel", T("Papel"), FieldKind.Choice, "A4") { Choices = Papers },
                new("ancho", T("Ancho (mm)"), FieldKind.Number, "210") { Min = 10, Max = 5000, When = "papel=otro" }, new("alto", T("Alto (mm)"), FieldKind.Number, "297") { Min = 10, Max = 5000, When = "papel=otro" },
                new("sentido", T("Sentido"), FieldKind.Choice, "auto") { Choices = [("auto", T("El de cada página")), ("vertical", T("Vertical")), ("horizontal", T("Horizontal"))] },
                new("contenido", T("Contenido"), FieldKind.Choice, "ajustar") { Choices = [("ajustar", T("Ajustarlo al papel")), ("igual", T("Dejarlo a su tamaño, centrado"))] },
                new("margen", T("Margen (mm)"), FieldKind.Number, "0") { Max = 100 }, PagesField
            ]
        },
        new("partir", Group, T("Partir páginas por la mitad"), "SplitPage", T("Un escaneo a doble página pasa a ser dos páginas"), Halve)
        {
            Words = T("doble página libro escaneo dividir mitad"), MovesPages = true, Accept = T("Partir"),
            Fields = [new("corte", T("Corte"), FieldKind.Choice, "auto") { Choices = [("auto", T("Por el lado largo")), ("vertical", T("Izquierda y derecha")), ("horizontal", T("Arriba y abajo"))] }, new("derecha", T("Primero la de la derecha"), FieldKind.Check, "no"), PagesField]
        },
        new("varias-por-hoja", Group, T("Varias páginas por hoja"), "NUp", T("2, 4, 6, 9… páginas en cada hoja. Sale en un documento nuevo"), NUp)
        {
            Words = T("n-up ahorrar papel diapositivas"), Accept = T("Crear"),
            Fields =
            [
                new("reparto", T("Páginas por hoja"), FieldKind.Choice, "2x1") { Choices = [("2x1", "2"), ("2x2", "4"), ("3x2", "6"), ("4x2", "8"), ("3x3", "9"), ("4x4", "16")] },
                new("papel", T("Papel"), FieldKind.Choice, "A4") { Choices = Papers[..6] }, new("margen", T("Margen (mm)"), FieldKind.Number, "8") { Max = 50 }, new("hueco", T("Separación (mm)"), FieldKind.Number, "4") { Max = 50 }
            ]
        },
        new("folleto", Group, T("Folleto"), "Booklet", T("Ordena las páginas para imprimir a doble cara, doblar y grapar"), i =>
        {
            PdfDocument document = TextEditService.OpenDocument(Drawn(i.Bytes));
            var (h, w) = Paper(i.Text("papel"));
            var plan = PdfImpositionPlanner.PlanBooklet(PdfPageInformation.Read(document).Count);
            byte[] done = PdfImpositionExporter.Build(document, plan, 2, 1, w, h, i.Number("margen", 5) * Mm, 0, rotateToFit: false);
            return new ToolResult(done, T($"Folleto de {Count((plan.Count + 1) / 2, T("hoja"), T("hojas"))}. Imprímelo a doble cara, girando por el lado corto.")) { OpensNew = true };
        }) { Words = T("cuadernillo revista libro doblar grapar"), Accept = T("Crear"), Fields = [new("papel", T("Papel"), FieldKind.Choice, "A4") { Choices = Papers[..6] }, new("margen", T("Margen (mm)"), FieldKind.Number, "5") { Max = 50 }] },
        new("póster", Group, T("Póster en varias hojas"), "Poster", T("Amplía una página para imprimirla en varias hojas y pegarlas"), Poster)
        {
            Words = T("mosaico ampliar cartel plano"), Accept = T("Crear"),
            Fields =
            [
                new("página", T("Página"), FieldKind.Number, "1") { Min = 1, Max = 100000 }, new("ancho", T("Hojas de ancho"), FieldKind.Number, "2") { Min = 1, Max = 20 },
                new("papel", T("Papel"), FieldKind.Choice, "A4") { Choices = Papers[..6] }, new("margen", T("Margen de cada hoja (mm)"), FieldKind.Number, "8") { Max = 50 },
                new("solape", T("Solape para pegar (mm)"), FieldKind.Number, "5") { Max = 50 }, new("marcas", T("Marcas de corte"), FieldKind.Check, "sí")
            ]
        },
        new("quitar-vacías", Group, T("Quitar las páginas vacías"), "BlankPage", T("Busca las páginas en blanco y las borra"), i =>
        {
            using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
            // Un escaneo en blanco no es blanco del todo: se admite algo de suciedad.
            List<int> blank = [.. Enumerable.Range(0, render.PageCount).Where(p => Dirt(Seen(render, i, p, 0.6)) < (i.On("escaneo") ? 0.004 : 0.00001))];
            if (blank.Count == 0) return new ToolResult(null, T("No hay páginas vacías."));
            if (blank.Count == render.PageCount) return new ToolResult(null, T("Todas las páginas están vacías: no se borra nada."));
            return ToolResult.Of(PageOperations.Delete(i.Bytes, blank), T($"Quitadas {Count(blank.Count, T("página"), T("páginas"))}: {string.Join(", ", blank.Take(20).Select(p => p + 1))}{(blank.Count > 20 ? "…" : "")}."));
        }) { Words = T("blanco vacías escaneo"), MovesPages = true, Accept = T("Quitar"), Fields = [new("escaneo", T("También las escaneadas con algo de suciedad"), FieldKind.Check, "sí")] },
        new("invertir-orden", Group, T("Invertir el orden"), "Reverse", T("La última página pasa a ser la primera"), i => Reorder(i, n => [.. Enumerable.Range(0, n).Reverse()], T("Orden invertido.")))
            { Words = T("al revés ordenar"), MovesPages = true, Accept = T("Invertir") },
        new("intercalar", Group, T("Intercalar dos caras"), "Interleave", T("Junta los anversos de este PDF con los reversos de otro, escaneados aparte"), Interleave)
        {
            Words = T("mezclar pares impares escaneo doble cara"), MovesPages = true, Accept = T("Intercalar"),
            Fields = [new("pdf", T("PDF con los reversos"), FieldKind.File) { Extensions = ["pdf"] }, new("revés", T("Los reversos están en orden contrario"), FieldKind.Check, "sí")]
        },
        new("duplicar", Group, T("Duplicar páginas"), "Duplicate", T("Repite cada página elegida justo detrás"), i =>
        {
            PdfDocument document = TextEditService.OpenDocument(i.Bytes);
            List<int> pages = [.. i.Pages(PdfPageInformation.Read(document).Count).Order()];
            return ToolResult.Of(PageCopies.Duplicate(i.Bytes, pages, Math.Clamp(i.Integer("copias", 1), 1, 100)), $"{Count(pages.Count, T("página duplicada"), T("páginas duplicadas"))}.");
        }) { Words = T("copiar repetir"), MovesPages = true, Accept = T("Duplicar"), Fields = [new("copias", T("Copias"), FieldKind.Number, "1") { Min = 1, Max = 100 }, PagesField] },
        new("reemplazar", Group, T("Reemplazar páginas"), "Replace", T("Cambia unas páginas por las de otro PDF"), i =>
        {
            byte[] other = i.Pdf("pdf");
            int count = PageCount(i.Bytes);
            List<int> old = [.. i.Pages(count).Order()];
            var fresh = PageRange.Parse(i.Text("otras"), PageCount(other));
            // El otro entra entero y luego se quita lo que sobra: de página en página, el motor rechaza las que tienen un enlace a otra que no viene.
            byte[] all = Documents.PageOperations.InsertDocument(i.Bytes, count, other);
            IEnumerable<int> kept = Enumerable.Range(0, count).Except(old);
            List<int> order = [.. kept.Where(p => p < old[0]), .. fresh.Select(p => count + p), .. kept.Where(p => p > old[0])];
            return ToolResult.Of(Documents.PageOperations.Arrange(all, order), T($"{Count(old.Count, T("página cambiada"), T("páginas cambiadas"))} por {fresh.Count}."));
        })
        {
            Words = T("sustituir cambiar"), MovesPages = true, Accept = T("Reemplazar"),
            Fields = [new("páginas", T("Páginas que se quitan"), FieldKind.Pages, "1") { Hint = T("Por ejemplo: 3, o 5-8") }, new("pdf", T("PDF con las nuevas"), FieldKind.File) { Extensions = ["pdf"] }, new("otras", T("Páginas del otro PDF"), FieldKind.Pages) { Hint = T("Todas") }]
        },
        new("dividir", Group, T("Dividir en varios ficheros"), "Split", T("Por número de páginas, por tamaño, por marcadores o en los tramos que digas"), Split)
        {
            Words = T("separar partir trocear extraer capítulos"), Accept = T("Dividir"),
            Fields =
            [
                new("modo", T("Cómo"), FieldKind.Choice, "páginas") { Choices = [("páginas", T("Cada tantas páginas")), ("tamaño", T("Que ninguno pase de un tamaño")), ("marcadores", T("Por los marcadores principales")), ("tramos", T("En estos tramos")), ("vacías", T("En cada página en blanco"))] },
                new("cada", T("Páginas por fichero"), FieldKind.Number, "1") { Min = 1, Max = 100000, When = "modo=páginas" }, new("megas", T("Tamaño máximo (MB)"), FieldKind.Number, "10") { Min = 0.1, Max = 5000, When = "modo=tamaño" },
                new("tramos", T("Tramos"), FieldKind.Text) { Hint = T("Un fichero por tramo: 1-3; 4-10; 11-"), When = "modo=tramos" }
            ]
        },
        new("etiquetas", Group, T("Etiquetas de página"), "PageNumbers", T("Qué número enseña el visor en cada página: i, ii, iii para el prólogo y 1, 2, 3 después"), i =>
        {
            PdfDocument document = TextEditService.OpenDocument(i.Bytes);
            int count = PdfPageInformation.Read(document).Count, from = Math.Clamp(i.Integer("desde", 1), 1, count) - 1;
            var style = i.Text("estilo") switch { "I" => PdfPageLabelStyle.UpperRoman, "i" => PdfPageLabelStyle.LowerRoman, "A" => PdfPageLabelStyle.UpperLetters, "a" => PdfPageLabelStyle.LowerLetters, "no" => PdfPageLabelStyle.None, _ => PdfPageLabelStyle.Decimal };
            var editor = new PdfIncrementalPageEditor(document).ClearPageLabels();
            // Las de antes del cambio van en romanos, como en un libro.
            if (from > 0) editor.AddPageLabelRange(0, i.Text("antes") == "1" ? PdfPageLabelStyle.Decimal : PdfPageLabelStyle.LowerRoman);
            editor.AddPageLabelRange(from, style, i.Text("prefijo") is { Length: > 0 } prefix ? prefix : null, Math.Max(1, i.Integer("primero", 1)));
            return ToolResult.Of(editor.Build(), T("Etiquetas puestas."));
        })
        {
            Words = T("numeración romanos prólogo"), Fields =
            [
                new("desde", T("Desde la página"), FieldKind.Number, "1") { Min = 1, Max = 100000 },
                new("estilo", T("Estilo"), FieldKind.Choice, "1") { Choices = [("1", "1, 2, 3"), ("i", T("i, ii, iii")), ("I", T("I, II, III")), ("a", T("a, b, c")), ("A", "A, B, C"), ("no", T("Solo el prefijo"))] },
                new("prefijo", T("Prefijo"), FieldKind.Text), new("primero", T("Empezar por"), FieldKind.Number, "1") { Min = 1, Max = 100000 },
                new("antes", T("Las de antes"), FieldKind.Choice, "i") { Choices = [("i", T("i, ii, iii")), ("1", "1, 2, 3")] }
            ]
        }
    ];

    private static ToolResult Compress(ToolInput i)
    {
        bool own = i.Text("nivel") == "medida";
        double dpi = own ? i.Number("ppp", 150) : double.Parse(i.Text("nivel") is { Length: > 0 } level ? level : "150", CultureInfo.InvariantCulture);
        int quality = own ? i.Integer("calidad", 75) : dpi switch { >= 200 => 85, >= 120 => 75, _ => 60 };
        var (bytes, images) = ImageRecoder.Run(i.Bytes, new(dpi, Math.Clamp(quality, 10, 100), i.On("grises")), i.Cancel, i.Progress);
        PdfDocument document = TextEditService.OpenDocument(bytes);
        try
        {
            bytes = PdfOptimizer.CreatePlan(document, PdfOptimizationOptions.ForDocument(document) with
                { PruneUnusedPageResources = true, PruneUnreachableObjects = true, CompressUnfilteredStreams = true, RemovePageThumbnails = true, AllowSignatureInvalidation = true }).Apply().Data.ToArray();
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or FormatException)
        {
            // Lo que el motor no sepa reordenar, lo reescribe PDFium.
            using PdfiumDocument render = PdfiumDocument.Open(bytes);
            bytes = render.SaveCopy();
        }
        if (bytes.Length >= i.Bytes.Length * 0.98) return new ToolResult(null, T($"Ya estaba comprimido: {Size(i.Bytes.Length)}. No se ha tocado."));
        return ToolResult.Of(bytes, T($"De {Size(i.Bytes.Length)} a {Size(bytes.Length)}, un {100 - 100.0 * bytes.Length / i.Bytes.Length:0} % menos{(images > 0 ? $" ({Count(images, T("imagen"), T("imágenes"))})" : "")}."));
    }

    private static ToolResult Gray(ToolInput i)
    {
        byte[] bytes = ImageRecoder.Run(GrayConverter.Run(i.Bytes), new(0, 88, true), i.Cancel, i.Progress).Bytes;
        // Lo que quede en color (degradados, tintas, imágenes raras) se ve al pintarlo: esas páginas llevan encima una capa que quita el color.
        using PdfiumDocument render = PdfiumDocument.Open(bytes);
        List<int> left = [.. Enumerable.Range(0, render.PageCount).Where(p => Colored(Seen(render, i, p, 0.5)))];
        if (left.Count > 0)
        {
            var sizes = PageMarks.Sizes(TextEditService.OpenDocument(bytes));
            PageMarks.Drawing Cover(int p, PdfBlendMode mode) => new(p, sizes[p].Width, sizes[p].Height, new PdfContentStreamBuilder().SaveState()
                .SetGraphicsState(new PdfGraphicsState(1, 1, mode)).SetFillRgb(1, 1, 1).Rectangle(0, 0, sizes[p].Width, sizes[p].Height).Fill().RestoreState());
            bytes = PageMarks.Apply(bytes, "grises", [.. left.Select(p => Cover(p, PdfBlendMode.Normal))], true);
            bytes = PageMarks.Apply(bytes, "grises", [.. left.Select(p => Cover(p, PdfBlendMode.Saturation))], false, replace: false);
        }
        return ToolResult.Of(bytes, T("En grises."));
    }

    public static bool Colored(PageBitmap page)
    {
        int count = 0;
        for (int k = 0; k < page.Bgra.Length; k += 4)
        {
            int max = Math.Max(page.Bgra[k], Math.Max(page.Bgra[k + 1], page.Bgra[k + 2])), min = Math.Min(page.Bgra[k], Math.Min(page.Bgra[k + 1], page.Bgra[k + 2]));
            if (max - min > 16 && ++count > 20) return true;
        }
        return false;
    }

    /// <summary>La parte de la página que no es papel, de 0 a 1. El borde no cuenta: los escáneres dejan sombra.</summary>
    private static double Dirt(PageBitmap page)
    {
        int dark = 0, total = 0, mx = page.Width / 25, my = page.Height / 25;
        for (int y = my; y < page.Height - my; y++)
        for (int x = mx; x < page.Width - mx; x++, total++)
        {
            int k = y * page.Stride + 4 * x;
            if (page.Bgra[k] + page.Bgra[k + 1] + page.Bgra[k + 2] < 600) dark++;
        }
        return total == 0 ? 0 : (double)dark / total;
    }

    private static ToolResult Crop(ToolInput i)
    {
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        var editor = new PdfIncrementalPageEditor(document);
        var pages = i.Pages(render.PageCount);
        string mode = i.Text("modo");
        int done = 0;
        if (mode == "deshacer")
        {
            foreach (int p in pages) { editor.ClearPageBox(p, PdfPageBox.Crop); done++; }
            return done == 0 ? new ToolResult(i.Preview is null ? null : i.Bytes, "") : ToolResult.Of(editor.Build(), T("Recorte quitado."));
        }
        double air = i.Number("aire", 5) * Mm;
        var boxes = new Dictionary<int, (double L, double T, double R, double B)>();
        foreach (int p in pages)
        {
            i.Cancel.ThrowIfCancellationRequested();
            var (w, h) = render.GetGeometry(p).Displayed;
            if (mode == "medida") boxes[p] = (i.Number("izquierda") * Mm, i.Number("arriba") * Mm, w - i.Number("derecha") * Mm, h - i.Number("abajo") * Mm);
            else if (Raster.Ink(render.Render(p, 1)) is { } ink) boxes[p] = (Math.Max(0, ink.Left * w - air), Math.Max(0, ink.Top * h - air), Math.Min(w, ink.Right * w + air), Math.Min(h, ink.Bottom * h + air));
        }
        if (mode == "igual" && boxes.Count > 0)
        {
            var all = (boxes.Values.Min(b => b.L), boxes.Values.Min(b => b.T), boxes.Values.Max(b => b.R), boxes.Values.Max(b => b.B));
            foreach (int p in boxes.Keys.ToList())
            {
                var (w, h) = render.GetGeometry(p).Displayed;
                boxes[p] = (all.Item1, all.Item2, Math.Min(w, all.Item3), Math.Min(h, all.Item4));
            }
        }
        foreach (var (p, b) in boxes)
        {
            if (b.R - b.L < 10 || b.B - b.T < 10) throw new ToolError(T("con esos márgenes no quedaría página."));
            SetCrop(editor, render.GetGeometry(p), p, b.L, b.T, b.R, b.B);
            done++;
        }
        return done == 0 ? new ToolResult(i.Preview is null ? null : i.Bytes, T("No hay nada que recortar.")) : ToolResult.Of(editor.Build(), T($"{Count(done, T("página recortada"), T("páginas recortadas"))}. Lo de fuera no se ve, pero sigue en el fichero."));
    }

    /// <summary>Deja visible solo esa caja, dada tal como se ve la página (puntos, con el origen arriba a la izquierda).</summary>
    public static void SetCrop(PdfIncrementalPageEditor editor, PageGeometry geometry, int page, double left, double top, double right, double bottom)
    {
        var (x0, y0) = geometry.ToUser(left, top, 1);
        var (x1, y1) = geometry.ToUser(right, bottom, 1);
        editor.SetPageBox(page, PdfPageBox.Crop, Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0));
    }

    private static ToolResult Resize(ToolInput i)
    {
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        var (pw, ph) = Paper(i.Text("papel"), i.Number("ancho", 210), i.Number("alto", 297));
        double margin = i.Number("margen") * Mm;
        var changes = new Dictionary<int, PdfPageTransform>();
        foreach (int p in i.Pages(render.PageCount))
        {
            PageGeometry g = render.GetGeometry(p);
            var (w, h) = g.Displayed;
            bool wide = i.Text("sentido") switch { "vertical" => false, "horizontal" => true, _ => w > h };
            var (tw, th) = wide == pw > ph ? (pw, ph) : (ph, pw);
            if (margin * 2 >= Math.Min(tw, th)) throw new ToolError(T("el margen es mayor que el papel."));
            double s = i.Text("contenido") == "igual" ? 1 : Math.Min((tw - 2 * margin) / w, (th - 2 * margin) / h);
            Affine m = Affine.Translate(-g.CropLeft, -g.CropBottom).Then(PageMarks.Upright(g.Width, g.Height, g.Rotation * 90)).Then(new Affine(s, 0, 0, s, (tw - w * s) / 2, (th - h * s) / 2));
            changes[p] = new PdfPageTransform(m.A, m.B, m.C, m.D, m.E, m.F, tw, th);
        }
        if (changes.Count == 0) return new ToolResult(i.Preview is null ? null : i.Bytes, T("No hay páginas que cambiar."));
        return ToolResult.Of(PdfPageTransformer.Transform(TextEditService.OpenDocument(i.Bytes), changes), T($"{Count(changes.Count, T("página cambiada"), T("páginas cambiadas"))} a {pw / Mm:0} × {ph / Mm:0} mm."));
    }

    private static ToolResult Halve(ToolInput i)
    {
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        List<int> pages = [.. i.Pages(render.PageCount).Order()];
        var editor = new PdfIncrementalPageEditor(TextEditService.OpenDocument(PageCopies.Duplicate(i.Bytes, pages)));
        for (int n = 0; n < pages.Count; n++)
        {
            PageGeometry g = render.GetGeometry(pages[n]);
            var (w, h) = g.Displayed;
            bool sides = i.Text("corte") switch { "vertical" => true, "horizontal" => false, _ => w > h };
            var first = sides ? (0.0, 0.0, w / 2, h) : (0.0, 0.0, w, h / 2);
            var second = sides ? (w / 2, 0.0, w, h) : (0.0, h / 2, w, h);
            if (sides && i.On("derecha")) (first, second) = (second, first);
            int at = pages[n] + n;
            SetCrop(editor, g, at, first.Item1, first.Item2, first.Item3, first.Item4);
            SetCrop(editor, g, at + 1, second.Item1, second.Item2, second.Item3, second.Item4);
        }
        return ToolResult.Of(editor.Build(), T($"{Count(pages.Count, T("página partida"), T("páginas partidas"))} en dos. Cada mitad guarda dentro la página entera: si la otra parte no debe verla nadie, táchala antes."));
    }

    /// <summary>Una página pintada, dejando parar entre una y otra.</summary>
    private static PageBitmap Seen(PdfiumDocument render, ToolInput i, int page, double scale)
    {
        i.Cancel.ThrowIfCancellationRequested();
        i.Progress?.Invoke(T($"Mirando la página {page + 1} de {render.PageCount}"));
        return render.Render(page, scale);
    }

    /// <summary>Para montar hojas: el motor solo copia el dibujo de cada página, así que antes se fija en ella lo rellenado, los comentarios y los objetos añadidos.</summary>
    private static byte[] Drawn(byte[] bytes)
    {
        foreach (var (objects, forms) in new[] { (true, false), (false, true) })
            try { bytes = ProtectTools.Flat(bytes, objects, forms, out _, out _); }
            catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) { /* Una casilla imposible de fijar no impide montar lo demás. */ }
        return bytes;
    }

    private static ToolResult NUp(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(Drawn(i.Bytes));
        var sizes = PageMarks.Sizes(document);
        int[] grid = [.. (i.Text("reparto") is { Length: 3 } r ? r : "2x1").Split('x').Select(int.Parse)];
        var (columns, rows) = (grid[0], grid[1]);
        bool wide = sizes.Count(s => s.Width > s.Height) * 2 > sizes.Count;
        // Las páginas apaisadas van mejor una debajo de otra.
        if (wide && columns > rows) (columns, rows) = (rows, columns);
        var (w, h) = Paper(i.Text("papel"));
        double aspect = sizes[0].Width / sizes[0].Height;
        if (Fit(h, w) > Fit(w, h)) (w, h) = (h, w);
        var plan = PdfImpositionPlanner.PlanNUp(sizes.Count, columns, rows);
        byte[] done = PdfImpositionExporter.Build(document, plan, columns, rows, w, h, i.Number("margen", 8) * Mm, i.Number("hueco", 4) * Mm, rotateToFit: false);
        return new ToolResult(done, T($"{Count(plan.Count, T("hoja"), T("hojas"))} con {columns * rows} páginas cada una.")) { OpensNew = true };

        double Fit(double sw, double sh) => Math.Min(sw / columns / aspect, sh / rows);
    }

    private static ToolResult Poster(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        var sizes = PageMarks.Sizes(document);
        int page = i.Integer("página", 1) - 1;
        if (page < 0 || page >= sizes.Count) throw new ToolError(T($"la página {page + 1} no existe."));
        var (w, h) = Paper(i.Text("papel"));
        double margin = i.Number("margen", 8) * Mm, overlap = i.Number("solape", 5) * Mm;
        int across = Math.Clamp(i.Integer("ancho", 2), 1, 20);
        double useful = across * (w - 2 * margin) - (across - 1) * overlap;
        if (useful <= 0) throw new ToolError(T("los márgenes no dejan sitio."));
        // Primero se amplía la página al ancho del póster, y luego se reparte.
        double s = useful / sizes[page].Width;
        byte[] single = PageOperations.Extract(Drawn(i.Bytes), [page]);
        using PdfiumDocument render = PdfiumDocument.Open(single);
        PageGeometry g = render.GetGeometry(0);
        Affine m = Affine.Translate(-g.CropLeft, -g.CropBottom).Then(PageMarks.Upright(g.Width, g.Height, g.Rotation * 90)).Then(new Affine(s, 0, 0, s, 0, 0));
        byte[] big = PdfPageTransformer.Transform(TextEditService.OpenDocument(single), new Dictionary<int, PdfPageTransform> { [0] = new(m.A, m.B, m.C, m.D, m.E, m.F, sizes[page].Width * s, sizes[page].Height * s) });
        byte[] done = PdfImpositionExporter.BuildPoster(PdfDocument.Open(big), 0, w, h, margin, overlap, i.On("marcas"));
        return new ToolResult(done, T($"Póster de {sizes[page].Width * s / Mm / 10:0} × {sizes[page].Height * s / Mm / 10:0} cm en {Count(PdfPageInformation.Read(PdfDocument.Open(done)).Count, T("hoja"), T("hojas"))}.")) { OpensNew = true };
    }

    private static ToolResult Reorder(ToolInput i, Func<int, List<int>> order, string message)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        int count = PdfPageInformation.Read(document).Count;
        if (count < 2) return new ToolResult(null, T("Solo hay una página."));
        List<int> wanted = order(count), now = [.. Enumerable.Range(0, count)];
        var editor = new PdfIncrementalPageEditor(document);
        for (int to = 0; to < count; to++)
        {
            int from = now.IndexOf(wanted[to], to);
            if (from == to) continue;
            editor.MovePage(from, to);
            now.RemoveAt(from);
            now.Insert(to, wanted[to]);
        }
        return ToolResult.Of(editor.Build(), message);
    }

    private static int PageCount(byte[] bytes)
    {
        using PdfiumDocument render = PdfiumDocument.Open(bytes);
        return render.PageCount;
    }

    private static ToolResult Interleave(ToolInput i)
    {
        byte[] other = i.Pdf("pdf");
        int count = PageCount(i.Bytes), backs = PageCount(other);
        byte[] all = Documents.PageOperations.InsertDocument(i.Bytes, count, other);
        var order = new List<int>();
        for (int n = 0; n < Math.Max(count, backs); n++)
        {
            if (n < count) order.Add(n);
            if (n < backs) order.Add(count + (i.On("revés") ? backs - 1 - n : n));
        }
        return ToolResult.Of(Documents.PageOperations.Arrange(all, order), count == backs ? T($"Intercaladas {count} hojas.") : T($"Intercaladas. Ojo: hay {count} anversos y {backs} reversos."));
    }

    private static ToolResult Split(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        int count = PdfPageInformation.Read(document).Count;
        string name = Path.GetFileNameWithoutExtension(i.Name);
        var parts = new List<(string Name, IReadOnlyList<int> Pages)>();
        void Cut(IEnumerable<int> starts, Func<int, string>? title = null)
        {
            List<int> from = [.. starts.Append(0).Where(p => p < count).Distinct().Order()];
            for (int n = 0; n < from.Count; n++)
            {
                int end = n + 1 < from.Count ? from[n + 1] : count;
                parts.Add((title?.Invoke(from[n]) ?? $"{name} {from[n] + 1}-{end}", [.. Enumerable.Range(from[n], end - from[n])]));
            }
        }
        switch (i.Text("modo"))
        {
            case "tramos":
                foreach (string range in i.Text("tramos").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) parts.Add(($"{name} {range.Replace(',', '_').Replace(" ", "")}", PageRange.Parse(range, count)));
                if (parts.Count == 0) throw new ToolError(T("escribe los tramos, por ejemplo: 1-3; 4-10; 11-"));
                break;
            case "marcadores":
                var marks = PdfBookmarkReader.Read(document).Where(b => b.DestinationPageIndex is not null).GroupBy(b => b.DestinationPageIndex!.Value).ToDictionary(g => g.Key, g => g.First().Title);
                if (marks.Count == 0) throw new ToolError(T("este PDF no tiene marcadores."));
                int number = 0;
                Cut(marks.Keys, p => $"{++number:00} {(marks.GetValueOrDefault(p) ?? name)}");
                break;
            case "vacías":
                using (PdfiumDocument render = PdfiumDocument.Open(i.Bytes))
                {
                    List<int> blank = [.. Enumerable.Range(0, count).Where(p => Dirt(Seen(render, i, p, 0.6)) < 0.004)];
                    if (blank.Count == 0) throw new ToolError(T("no hay páginas en blanco que separen."));
                    Cut(blank.Select(p => p + 1));
                    parts = [.. parts.Select(p => (p.Name, (IReadOnlyList<int>)[.. p.Pages.Except(blank)])).Where(p => p.Item2.Count > 0)];
                }
                break;
            case "tamaño":
                long limit = (long)(i.Number("megas", 10) * 1e6);
                var files = new List<(string, byte[])>();
                for (int first = 0; first < count;)
                {
                    i.Cancel.ThrowIfCancellationRequested();
                    // Cuántas caben: se duplica hasta pasarse y luego se busca el punto justo.
                    int good = 1, bad = count - first + 1, step = 1;
                    byte[] best = Take(first, 1);
                    while (good + 1 < bad)
                    {
                        int next = bad > count - first ? Math.Min(count - first, good + step) : (good + bad) / 2;
                        if (next == good) break;
                        byte[] trial = Take(first, next);
                        if (trial.Length <= limit) { good = next; best = trial; step *= 2; if (good == count - first) break; }
                        else bad = next;
                    }
                    files.Add(($"{name} {first + 1}-{first + good}.pdf", best));
                    i.Progress?.Invoke(T($"Página {first + good} de {count}"));
                    first += good;
                }
                int large = files.Count(f => f.Item2.Length > limit);
                return new ToolResult(null, $"{Count(files.Count, T("fichero"), T("ficheros"))}.{(large > 0 ? T($" {Count(large, T("pasa"), T("pasan"))} del tamaño: una sola página ya ocupa más.") : "")}") { Files = files };
            default:
                int each = Math.Max(1, i.Integer("cada", 1));
                Cut(Enumerable.Range(0, (count + each - 1) / each).Select(n => n * each));
                break;
        }
        return new ToolResult(null, $"{Count(parts.Count, T("fichero"), T("ficheros"))}.") { Files = [.. parts.Select(p => (Safe(p.Name) + ".pdf", PdfDocumentSplitter.Extract(document, [.. p.Pages])))] };

        byte[] Take(int first, int pages) => PdfDocumentSplitter.Extract(document, [.. Enumerable.Range(first, pages)]);
    }

    /// <summary>Un nombre que Windows acepte.</summary>
    public static string Safe(string name)
    {
        string clean = string.Concat(name.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c)).Trim(' ', '.');
        return clean.Length == 0 ? T("sin nombre") : clean.Length > 120 ? clean[..120].Trim() : clean;
    }
}

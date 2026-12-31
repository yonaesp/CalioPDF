using System.Globalization;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Fonts;
using SkiaSharp;

namespace CalioPdf.Core.Tools;

/// <summary>Marca de agua, fondo, encabezado y pie, y numeración.</summary>
public static class MarkTools
{
    private static string Group => T("Marcas y numeración");
    private const double Mm = 72 / 25.4;
    private static readonly ToolField PagesField = new("páginas", T("Páginas"), FieldKind.Pages) { Hint = T("Todas. O, por ejemplo: 1-3, 7, 10-") };
    private static readonly (string, string)[] Fonts = [("Arial", "Arial"), ("Times New Roman", "Times New Roman"), ("Calibri", "Calibri"), ("Courier New", "Courier New")];
    private static readonly (string, string)[] Places =
        [("ai", T("Arriba a la izquierda")), ("ac", T("Arriba en el centro")), ("ad", T("Arriba a la derecha")), ("bi", T("Abajo a la izquierda")), ("bc", T("Abajo en el centro")), ("bd", T("Abajo a la derecha"))];

    private static ToolField[] Style(string size) =>
    [
        new("letra", T("Letra"), FieldKind.Choice, "Arial") { Choices = Fonts }, new("tamaño", T("Tamaño"), FieldKind.Number, size) { Min = 4, Max = 72 },
        new("color", T("Color"), FieldKind.Color, "#404040"), new("margen", T("Margen (mm)"), FieldKind.Number, "10") { Min = 0, Max = 100 }, PagesField
    ];

    public static IEnumerable<DocumentTool> All() =>
    [
        new("marca-de-agua", Group, T("Marca de agua"), "Watermark", T("Un texto o una imagen en todas las páginas"), Watermark)
        {
            Words = T("sello borrador confidencial copia logotipo"), Preview = true, Accept = T("Poner"),
            Fields =
            [
                new("tipo", T("Qué se pone"), FieldKind.Choice, "texto") { Choices = [("texto", T("Un texto")), ("imagen", T("Una imagen"))] },
                new("texto", T("Texto"), FieldKind.Lines, "BORRADOR") { When = "tipo=texto" },
                new("imagen", T("Imagen"), FieldKind.File) { When = "tipo=imagen", Extensions = ["png", "jpg", "jpeg", "webp", "bmp", "gif"] },
                new("ancho", T("Ancho, en % de la página"), FieldKind.Number, "70") { Min = 5, Max = 100, Step = 5 },
                new("ángulo", T("Giro (grados)"), FieldKind.Number, "45") { Min = -180, Max = 180, Step = 15 },
                new("opacidad", T("Opacidad (%)"), FieldKind.Number, "20") { Min = 2, Max = 100, Step = 5 },
                new("color", T("Color"), FieldKind.Color, "#808080") { When = "tipo=texto" },
                new("letra", T("Letra"), FieldKind.Choice, "Arial") { Choices = Fonts, When = "tipo=texto" },
                new("repetir", T("Repetida por toda la página"), FieldKind.Check, "no"), new("detrás", T("Detrás del texto"), FieldKind.Check, "no"), PagesField
            ]
        },
        new("encabezado", Group, T("Encabezado y pie"), "HeaderFooter", T("Texto arriba y abajo de cada página"), HeaderFooter)
        {
            Words = T("cabecera pie de página fecha título"), Preview = true, Accept = T("Poner"),
            Fields =
            [
                new("ai", T("Arriba, izquierda"), FieldKind.Text) { Hint = T("Vale {página}, {total}, {fecha} y {archivo}") }, new("ac", T("Arriba, centro"), FieldKind.Text), new("ad", T("Arriba, derecha"), FieldKind.Text),
                new("bi", T("Abajo, izquierda"), FieldKind.Text), new("bc", T("Abajo, centro"), FieldKind.Text), new("bd", T("Abajo, derecha"), FieldKind.Text), .. Style("9")
            ]
        },
        new("números", Group, T("Números de página"), "PageNumbers", T("Numera las páginas"), i => Numbers(i, "números"))
        {
            Words = T("paginar numeración foliar"), Preview = true, Accept = T("Numerar"),
            Fields =
            [
                new("formato", T("Formato"), FieldKind.Choice, "{página}") { Choices = [("{página}", "1"), ("{página} / {total}", "1 / 20"), ("Página {página}", T("Página 1")), ("Página {página} de {total}", T("Página 1 de 20")), ("- {página} -", "- 1 -")] },
                new("sitio", T("Sitio"), FieldKind.Choice, "bc") { Choices = Places }, new("primero", T("Empezar por"), FieldKind.Number, "1") { Min = 0, Max = 99999 },
                new("espejo", T("Alternar en páginas pares (para encuadernar)"), FieldKind.Check, "no"), .. Style("10")
            ]
        },
        new("bates", Group, T("Numeración Bates"), "Bates", T("Un número seguido con prefijo, para expedientes y juicios"), i => Numbers(i, "bates"))
        {
            Words = T("expediente juzgado sello folio"), Preview = true, Accept = T("Numerar"),
            Fields =
            [
                new("prefijo", T("Prefijo"), FieldKind.Text, "DOC-"), new("cifras", T("Cifras"), FieldKind.Number, "6") { Min = 1, Max = 12 }, new("primero", T("Empezar por"), FieldKind.Number, "1") { Min = 0, Max = 999999999 },
                new("sufijo", T("Sufijo"), FieldKind.Text), new("sitio", T("Sitio"), FieldKind.Choice, "bd") { Choices = Places }, .. Style("9")
            ]
        },
        new("fondo", Group, T("Fondo o membrete"), "Background", T("Un color, una imagen o el papel con membrete de otro PDF, detrás del contenido"), Background)
        {
            Words = T("plantilla papel carta superponer"), Preview = true, Accept = T("Poner"),
            Fields =
            [
                new("tipo", T("Qué se pone"), FieldKind.Choice, "pdf") { Choices = [("pdf", T("Otro PDF")), ("imagen", T("Una imagen")), ("color", T("Un color"))] },
                new("pdf", "PDF", FieldKind.File) { When = "tipo=pdf", Extensions = ["pdf"] },
                new("imagen", T("Imagen"), FieldKind.File) { When = "tipo=imagen", Extensions = ["png", "jpg", "jpeg", "webp", "bmp", "gif"] },
                new("color", T("Color"), FieldKind.Color, "#FFF8E1") { When = "tipo=color" },
                new("seguidas", T("Cada página con la suya"), FieldKind.Check, "no") { When = "tipo=pdf", Hint = T("Si no, la primera del otro PDF va en todas") },
                new("encima", T("Encima del contenido"), FieldKind.Check, "no") { When = "tipo=pdf" }, PagesField
            ]
        },
        new("invertir-colores", Group, T("Invertir los colores"), "Invert", T("Fondo oscuro y letra clara. Se puede quitar después"), Invert) { Words = T("modo noche oscuro negativo"), Preview = true, Fields = [PagesField] },
        new("quitar-marcas", Group, T("Quitar marcas y numeración"), "Eraser", T("Quita lo que se puso con estas herramientas"), i =>
        {
            var (bytes, pages) = PageMarks.Remove(i.Bytes, i.Text("cuál") is { Length: > 0 } kind ? kind : null);
            return pages == 0 ? new ToolResult(null, T("No hay marcas puestas con este programa.")) : ToolResult.Of(bytes, T($"Quitadas de {pages} {(pages == 1 ? T("página") : T("páginas"))}."));
        })
        {
            Words = T("borrar marca de agua encabezado"), Accept = T("Quitar"),
            Fields = [new("cuál", T("Qué se quita"), FieldKind.Choice) { Choices = [("", T("Todo")), ("marca", T("La marca de agua")), ("encabezado", T("El encabezado y el pie")), ("números", T("Los números de página")), ("bates", T("La numeración Bates")), ("fondo", T("El fondo")), ("invertir", T("Los colores invertidos"))] }]
        }
    ];

    private static TrueTypeFont Font(ToolInput i, string text) => new OverlayService(i.Fonts).FontFor(new OverlaySpec { Family = i.Text("letra") is { Length: > 0 } f ? f : "Arial", Text = text });

    private static PdfImage Picture(string path, out double aspect)
    {
        if (path.Length == 0) throw new ToolError(T("falta elegir la imagen."));
        path = Creation.PhonePhoto.Readable(path);
        using SKBitmap bitmap = SKBitmap.Decode(path, Info(path))
            ?? throw new ToolError(T("no se puede leer esa imagen."));
        aspect = (double)bitmap.Width / bitmap.Height;
        return PdfImage.FromRgba(bitmap.Width, bitmap.Height, bitmap.GetPixelSpan()[..(bitmap.Width * bitmap.Height * 4)].ToArray());

        static SKImageInfo Info(string path)
        {
            using SKCodec codec = SKCodec.Create(path) ?? throw new ToolError(T("no se puede leer esa imagen."));
            if ((long)codec.Info.Width * codec.Info.Height > Limits.Pixels) throw new ToolError(T("esa imagen es demasiado grande: redúcela antes."));
            return new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        }
    }

    private static ToolResult Done(ToolInput i, string kind, List<PageMarks.Drawing> drawings, bool behind, string what) => drawings.Count == 0
        ? new ToolResult(i.Preview is null ? null : i.Bytes, T("No hay ninguna página en la que ponerlo."))
        : ToolResult.Of(PageMarks.Apply(i.Bytes, kind, drawings, behind), T($"{what} en {drawings.Count} {(drawings.Count == 1 ? T("página") : T("páginas"))}."));

    private static ToolResult Watermark(ToolInput i)
    {
        var sizes = PageMarks.Sizes(TextEditService.OpenDocument(i.Bytes));
        bool image = i.Text("tipo") == "imagen";
        string[] lines = i.Text("texto").Replace("\r", "").Split('\n');
        if (!image && lines.All(l => l.Trim().Length == 0)) throw new ToolError(T("falta el texto."));
        double aspect = 1;
        PdfImage? picture = image ? Picture(i.Text("imagen"), out aspect) : null;
        TrueTypeFont? font = image ? null : Font(i, i.Text("texto"));
        PdfRgbColor color = OverlayService.Rgb(i.Text("color"));
        double angle = i.Number("ángulo") * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle), opacity = Math.Clamp(i.Number("opacidad", 20) / 100, 0.02, 1);
        var drawings = new List<PageMarks.Drawing>();
        foreach (int page in i.Pages(sizes.Count))
        {
            var (w, h) = sizes[page];
            // Se da el ancho del dibujo ya girado, para que nunca se salga.
            double unitW = image ? aspect : lines.Max(l => OverlayService.Width(font!, l, 1)), unitH = image ? 1 : lines.Length * 1.15;
            double turnedW = Math.Abs(unitW * cos) + Math.Abs(unitH * sin), turnedH = Math.Abs(unitW * sin) + Math.Abs(unitH * cos);
            bool repeat = i.On("repetir");
            double part = Math.Clamp(i.Number("ancho", 70) / 100, 0.05, 1) * (repeat ? 0.4 : 1);
            double size = Math.Min(w * part / turnedW, h * Math.Max(part, 0.05) / turnedH);
            var c = new PdfContentStreamBuilder().SaveState().SetOpacity(opacity);
            if (!image) c.SetFillRgb(color.Red, color.Green, color.Blue);
            void One(double cx, double cy)
            {
                c.SaveState().Transform(cos, sin, -sin, cos, cx, cy);
                if (picture is not null) c.DrawImage(picture, -unitW * size / 2, -size / 2, unitW * size, size);
                else
                    for (int n = 0; n < lines.Length; n++)
                        if (lines[n].Trim().Length > 0)
                            c.BeginText().SetFont(font!, size).MoveText(-OverlayService.Width(font!, lines[n], size) / 2, ((lines.Length - 1) / 2.0 - n) * size * 1.15 - size * 0.35).ShowUnicodeText(lines[n]).EndText();
                c.RestoreState();
            }
            if (!repeat) One(w / 2, h / 2);
            else
            {
                double stepX = turnedW * size * 1.25, stepY = turnedH * size * 1.25;
                int across = (int)Math.Clamp(Math.Ceiling(w / stepX), 1, 40), down = (int)Math.Clamp(Math.Ceiling(h / stepY), 1, 40);
                for (int y = 0; y < down; y++) for (int x = 0; x < across; x++) One((x + 0.5) * w / across, (y + 0.5) * h / down);
            }
            drawings.Add(new(page, w, h, c.RestoreState()));
        }
        return Done(i, "marca", drawings, i.On("detrás"), T("Marca de agua puesta"));
    }

    private static string Fill(ToolInput i, string text, int page, int total, int number) => Texts.Marks(text)
        .Replace("{página}", number.ToString(CultureInfo.InvariantCulture)).Replace("{pagina}", number.ToString(CultureInfo.InvariantCulture))
        .Replace("{total}", total.ToString(CultureInfo.InvariantCulture)).Replace("{fecha}", Day(DateTime.Now))
        .Replace("{hora}", DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture)).Replace("{archivo}", Path.GetFileNameWithoutExtension(i.Name));

    private static void Write(ToolInput i, PdfContentStreamBuilder c, TrueTypeFont font, string text, string place, double w, double h)
    {
        double size = i.Number("tamaño", 10), margin = i.Number("margen", 10) * Mm, width = OverlayService.Width(font, text, size);
        double x = place[1] switch { 'i' => margin, 'c' => (w - width) / 2, _ => w - margin - width };
        double y = place[0] == 'a' ? h - margin - size * 0.72 : margin;
        c.BeginText().SetFont(font, size).MoveText(x, y).ShowUnicodeText(text).EndText();
    }

    private static ToolResult HeaderFooter(ToolInput i)
    {
        string[] places = ["ai", "ac", "ad", "bi", "bc", "bd"];
        if (places.All(p => i.Text(p).Trim().Length == 0)) throw new ToolError(T("escribe al menos un texto."));
        var sizes = PageMarks.Sizes(TextEditService.OpenDocument(i.Bytes));
        int total = i.Preview?.Total ?? sizes.Count;
        TrueTypeFont font = Font(i, string.Concat(places.Select(i.Text)) + i.Name + "0123456789/:");
        PdfRgbColor color = OverlayService.Rgb(i.Text("color"));
        var drawings = new List<PageMarks.Drawing>();
        foreach (int page in i.Pages(sizes.Count))
        {
            var (w, h) = sizes[page];
            int at = i.Preview?.Index ?? page;
            var c = new PdfContentStreamBuilder().SaveState().SetFillRgb(color.Red, color.Green, color.Blue);
            foreach (string place in places)
                if (i.Text(place).Trim().Length > 0) Write(i, c, font, Fill(i, i.Text(place).Trim(), at, total, at + 1), place, w, h);
            drawings.Add(new(page, w, h, c.RestoreState()));
        }
        return Done(i, "encabezado", drawings, false, T("Encabezado y pie puestos"));
    }

    private static ToolResult Numbers(ToolInput i, string kind)
    {
        var sizes = PageMarks.Sizes(TextEditService.OpenDocument(i.Bytes));
        int total = i.Preview?.Total ?? sizes.Count;
        bool bates = kind == "bates";
        string format = bates ? i.Text("prefijo") + "{página}" + i.Text("sufijo") : i.Text("formato");
        // La cuenta va por las páginas que se numeran: si se salta la portada, la siguiente es la 1.
        List<int> chosen = [.. PageRange.Parse(i.Text("páginas"), total).Order()];
        TrueTypeFont font = Font(i, format + "0123456789");
        PdfRgbColor color = OverlayService.Rgb(i.Text("color"));
        int first = i.Integer("primero", 1);
        var drawings = new List<PageMarks.Drawing>();
        foreach (int page in i.Pages(sizes.Count))
        {
            var (w, h) = sizes[page];
            int order = chosen.IndexOf(i.Preview?.Index ?? page), number = first + order;
            string text = bates ? i.Text("prefijo") + number.ToString(CultureInfo.InvariantCulture).PadLeft(i.Integer("cifras", 6), '0') + i.Text("sufijo")
                : Fill(i, format, page, first + chosen.Count - 1, number);
            string place = i.Text("sitio") is { Length: 2 } p ? p : "bc";
            if (i.On("espejo") && order % 2 == 1) place = $"{place[0]}{place[1] switch { 'i' => 'd', 'd' => 'i', var same => same }}";
            var c = new PdfContentStreamBuilder().SaveState().SetFillRgb(color.Red, color.Green, color.Blue);
            Write(i, c, font, text, place, w, h);
            drawings.Add(new(page, w, h, c.RestoreState()));
        }
        return Done(i, kind, drawings, false, T("Numeración puesta"));
    }

    private static ToolResult Background(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        var sizes = PageMarks.Sizes(document);
        var pages = i.Pages(sizes.Count);
        if (i.Text("tipo") != "pdf")
        {
            double aspect = 1;
            PdfImage? picture = i.Text("tipo") == "imagen" ? Picture(i.Text("imagen"), out aspect) : null;
            PdfRgbColor color = OverlayService.Rgb(i.Text("color"));
            return Done(i, "fondo", [.. pages.Select(p =>
            {
                var (w, h) = sizes[p];
                var c = new PdfContentStreamBuilder().SaveState();
                if (picture is null) c.SetFillRgb(color.Red, color.Green, color.Blue).Rectangle(0, 0, w, h).Fill();
                else
                {
                    // Llena la página sin deformarse; lo que sobra queda fuera.
                    double iw = Math.Max(w, h * aspect), ih = iw / aspect;
                    c.Rectangle(0, 0, w, h).Clip().EndPath().DrawImage(picture, (w - iw) / 2, (h - ih) / 2, iw, ih);
                }
                return new PageMarks.Drawing(p, w, h, c.RestoreState());
            })], true, T("Fondo puesto"));
        }
        PdfDocument other = TextEditService.OpenDocument(i.Pdf("pdf"));
        var from = PageMarks.Sizes(other);
        byte[] clean = PageMarks.Remove(i.Bytes, "fondo").Bytes;
        List<(int Page, int Source)> pairs = [];
        foreach (int p in pages)
        {
            int at = i.On("seguidas") ? i.Preview?.Index ?? p : 0;
            if (at < from.Count) pairs.Add((p, at));
        }
        if (pairs.Count == 0) return new ToolResult(i.Preview is null ? null : i.Bytes, T("El otro PDF no tiene página para esas."));
        byte[] done = PageMarks.Place(TextEditService.OpenDocument(clean), other, pairs, "fondo", !i.On("encima"), n =>
        {
            var (w, h) = sizes[pairs[n].Page];
            var (sw, sh) = from[pairs[n].Source];
            double s = Math.Min(w / sw, h / sh);
            return new Affine(s, 0, 0, s, (w - sw * s) / 2, (h - sh * s) / 2);
        });
        return ToolResult.Of(done, T($"Fondo puesto en {pairs.Count} {(pairs.Count == 1 ? T("página") : T("páginas"))}."));
    }

    private static ToolResult Invert(ToolInput i)
    {
        var sizes = PageMarks.Sizes(TextEditService.OpenDocument(i.Bytes));
        var pages = i.Pages(sizes.Count);
        if (pages.Count == 0) return new ToolResult(i.Bytes, "");
        // Papel blanco detrás y un blanco en «diferencia» delante: cada color sale como su contrario y el texto sigue siendo texto.
        PageMarks.Drawing White(int p, PdfBlendMode mode) => new(p, sizes[p].Width, sizes[p].Height, new PdfContentStreamBuilder().SaveState()
            .SetGraphicsState(new PdfGraphicsState(1, 1, mode)).SetFillRgb(1, 1, 1).Rectangle(0, 0, sizes[p].Width, sizes[p].Height).Fill().RestoreState());
        byte[] bytes = PageMarks.Apply(i.Bytes, "invertir", [.. pages.Select(p => White(p, PdfBlendMode.Normal))], true);
        bytes = PageMarks.Apply(bytes, "invertir", [.. pages.Select(p => White(p, PdfBlendMode.Difference))], false, replace: false);
        return ToolResult.Of(bytes, T("Colores invertidos."));
    }
}

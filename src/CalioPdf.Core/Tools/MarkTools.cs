using System.Globalization;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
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
                new("tipo", T("Qué se pone"), FieldKind.Choice, "texto") { Choices = [("texto", T("Un texto")), ("imagen", T("Una imagen")), ("pdf", T("Una página de otro PDF"))] },
                new("texto", T("Texto"), FieldKind.Lines, "BORRADOR") { When = "tipo=texto" },
                new("imagen", T("Imagen"), FieldKind.File) { When = "tipo=imagen", Extensions = ["png", "jpg", "jpeg", "webp", "bmp", "gif"] },
                new("pdf", "PDF", FieldKind.File) { When = "tipo=pdf", Extensions = ["pdf"] }, new("hoja", T("Qué página"), FieldKind.Number, "1") { Min = 1, Max = 99999, When = "tipo=pdf" },
                new("ancho", T("Ancho, en % de la página"), FieldKind.Number, "70") { Min = 5, Max = 100, Step = 5 },
                new("ángulo", T("Giro (grados)"), FieldKind.Number, "45") { Min = -180, Max = 180, Step = 15 },
                new("opacidad", T("Opacidad (%)"), FieldKind.Number, "20") { Min = 2, Max = 100, Step = 5 },
                new("color", T("Color"), FieldKind.Color, "#808080") { When = "tipo=texto" },
                new("letra", T("Letra"), FieldKind.Choice, "Arial") { Choices = Fonts, When = "tipo=texto" },
                new("repetir", T("Repetida por toda la página"), FieldKind.Check, "no"),
                new("sitio", T("Sitio"), FieldKind.Choice, "cc") { When = "repetir=no", Choices = [("cc", T("En el centro")), .. Places, ("ci", T("A la izquierda")), ("cd", T("A la derecha"))] },
                new("margen", T("Margen (mm)"), FieldKind.Number, "10") { Min = 0, Max = 200, When = "sitio=ai|ac|ad|bi|bc|bd|ci|cd" },
                new("detrás", T("Detrás del texto"), FieldKind.Check, "no"),
                new("ver", T("Cuándo se ve"), FieldKind.Choice, "siempre") { Choices = [("siempre", T("Siempre")), ("papel", T("Solo al imprimir")), ("pantalla", T("Solo en la pantalla"))] }, PagesField
            ]
        },
        new("encabezado", Group, T("Encabezado y pie"), "HeaderFooter", T("Texto arriba y abajo de cada página"), HeaderFooter)
        {
            Words = T("cabecera pie de página fecha título"), Preview = true, Accept = T("Poner"),
            Fields =
            [
                new("ai", T("Arriba, izquierda"), FieldKind.Text) { Hint = T("Vale {página}, {total}, {fecha} y {archivo}") }, new("ac", T("Arriba, centro"), FieldKind.Text), new("ad", T("Arriba, derecha"), FieldKind.Text),
                new("bi", T("Abajo, izquierda"), FieldKind.Text), new("bc", T("Abajo, centro"), FieldKind.Text), new("bd", T("Abajo, derecha"), FieldKind.Text),
                new("fecha", T("La fecha, así"), FieldKind.Choice, "corta") { Choices = [.. Dates.Select(d => (d, DateAs(d)))] },
                new("primero", T("Empezar por el número"), FieldKind.Number, "0") { Min = 0, Max = 99999, Hint = T("0: cada página, con el suyo") },
                new("logo", T("Logotipo"), FieldKind.File) { Extensions = ["png", "jpg", "jpeg", "webp", "bmp", "gif"], Section = T("Logotipo") },
                new("logo-sitio", T("Sitio"), FieldKind.Choice, "ai") { Choices = Places }, new("logo-alto", T("Alto (mm)"), FieldKind.Number, "12") { Min = 2, Max = 100 },
                new("arriba", T("Arriba"), FieldKind.Number, "10") { Max = 200, Section = T("Márgenes (mm)") }, new("abajo", T("Abajo"), FieldKind.Number, "10") { Max = 200 },
                new("izquierda", T("Izquierda"), FieldKind.Number, "10") { Max = 200 }, new("derecha", T("Derecha"), FieldKind.Number, "10") { Max = 200 },
                .. Style("9").Where(f => f.Key != "margen" && f.Key != "páginas").Select((f, n) => n == 0 ? f with { Section = T("Aspecto") } : f),
                new("encoger", T("Encoger la página para no tapar nada"), FieldKind.Check, "no"), new("añadir", T("Sin quitar el que ya hay"), FieldKind.Check, "no"), PagesField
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
            string? kind = i.Text("cuál") is { Length: > 0 } which ? which : null;
            var (bytes, pages) = PageMarks.Remove(i.Bytes, kind);
            if (pages > 0 && kind is null or "encabezado") bytes = PageFit.Restore(bytes);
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

    private static ToolResult Done(ToolInput i, string kind, List<PageMarks.Drawing> drawings, bool behind, string what, bool replace = true, MarkSeen seen = MarkSeen.Always) => drawings.Count == 0
        ? new ToolResult(i.Preview is null ? null : i.Bytes, T("No hay ninguna página en la que ponerlo."))
        : ToolResult.Of(PageMarks.Apply(i.Bytes, kind, drawings, behind, replace, seen), T($"{what} en {drawings.Count} {(drawings.Count == 1 ? T("página") : T("páginas"))}."));

    private static ToolResult Watermark(ToolInput i)
    {
        var sizes = PageMarks.Sizes(TextEditService.OpenDocument(i.Bytes));
        bool image = i.Text("tipo") == "imagen", sheet = i.Text("tipo") == "pdf";
        string[] lines = i.Text("texto").Replace("\r", "").Split('\n');
        if (!image && !sheet && lines.All(l => l.Trim().Length == 0)) throw new ToolError(T("falta el texto."));
        double aspect = 1;
        PdfImage? picture = image ? Picture(i.Text("imagen"), out aspect) : null;
        PdfDocument? other = sheet ? TextEditService.OpenDocument(i.Pdf("pdf")) : null;
        int source = i.Integer("hoja", 1) - 1;
        (double Width, double Height) from = default;
        if (other is not null)
        {
            var theirs = PageMarks.Sizes(other);
            if (source < 0 || source >= theirs.Count) throw new ToolError(T($"ese PDF tiene {theirs.Count} páginas: no hay página {source + 1}."));
            from = theirs[source];
            aspect = from.Width / from.Height;
        }
        TrueTypeFont? font = image || sheet ? null : Font(i, i.Text("texto"));
        PdfRgbColor color = OverlayService.Rgb(i.Text("color"));
        double angle = i.Number("ángulo") * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle), opacity = Math.Clamp(i.Number("opacidad", 20) / 100, 0.02, 1);
        // En la vista previa se enseña siempre: si no, al pedir «solo al imprimir» saldría la página vacía.
        MarkSeen seen = i.Preview is not null ? MarkSeen.Always : i.Text("ver") switch { "papel" => MarkSeen.Print, "pantalla" => MarkSeen.Screen, _ => MarkSeen.Always };
        string site = i.Text("sitio") is { Length: 2 } s2 ? s2 : "cc";
        var drawings = new List<PageMarks.Drawing>();
        var placed = new List<(int Page, int Source)>();
        var fits = new List<Affine>();
        foreach (int page in i.Pages(sizes.Count))
        {
            var (w, h) = sizes[page];
            // Se da el ancho del dibujo ya girado, para que nunca se salga.
            double unitW = image || sheet ? aspect : lines.Max(l => OverlayService.Width(font!, l, 1)), unitH = image || sheet ? 1 : lines.Length * 1.15;
            double turnedW = Math.Abs(unitW * cos) + Math.Abs(unitH * sin), turnedH = Math.Abs(unitW * sin) + Math.Abs(unitH * cos);
            bool repeat = i.On("repetir");
            double part = Math.Clamp(i.Number("ancho", 70) / 100, 0.05, 1) * (repeat ? 0.4 : 1);
            double size = Math.Min(w * part / turnedW, h * Math.Max(part, 0.05) / turnedH), margin = site == "cc" || repeat ? 0 : Math.Min(i.Number("margen", 10) * Mm, Math.Min(w, h) * 0.45);
            size = Math.Min(size, Math.Min((w - 2 * margin) / turnedW, (h - 2 * margin) / turnedH));
            var c = new PdfContentStreamBuilder().SaveState().SetOpacity(opacity);
            if (font is not null) c.SetFillRgb(color.Red, color.Green, color.Blue);
            void One(double cx, double cy)
            {
                if (sheet)
                {
                    double k = size / from.Height;
                    placed.Add((page, source));
                    fits.Add(Affine.Translate(-from.Width / 2, -from.Height / 2).Then(new Affine(k * cos, k * sin, -k * sin, k * cos, cx, cy)));
                    return;
                }
                c.SaveState().Transform(cos, sin, -sin, cos, cx, cy);
                if (picture is not null) c.DrawImage(picture, -unitW * size / 2, -size / 2, unitW * size, size);
                else
                    for (int n = 0; n < lines.Length; n++)
                        if (lines[n].Trim().Length > 0)
                            c.BeginText().SetFont(font!, size).MoveText(-OverlayService.Width(font!, lines[n], size) / 2, ((lines.Length - 1) / 2.0 - n) * size * 1.15 - size * 0.35).ShowUnicodeText(lines[n]).EndText();
                c.RestoreState();
            }
            // El margen se mide hasta las letras, sin el aire de su renglón.
            double inkH = font is null ? unitH : unitH - 0.43, halfW = (Math.Abs(unitW * cos) + Math.Abs(inkH * sin)) * size / 2, halfH = (Math.Abs(unitW * sin) + Math.Abs(inkH * cos)) * size / 2;
            if (!repeat) One(site[1] switch { 'i' => margin + halfW, 'd' => w - margin - halfW, _ => w / 2 }, site[0] switch { 'a' => h - margin - halfH, 'b' => margin + halfH, _ => h / 2 });
            else
            {
                double stepX = turnedW * size * 1.25, stepY = turnedH * size * 1.25;
                int across = (int)Math.Clamp(Math.Ceiling(w / stepX), 1, 40), down = (int)Math.Clamp(Math.Ceiling(h / stepY), 1, 40);
                for (int y = 0; y < down; y++) for (int x = 0; x < across; x++) One((x + 0.5) * w / across, (y + 0.5) * h / down);
            }
            drawings.Add(new(page, w, h, c.RestoreState()));
        }
        if (sheet && placed.Count > 0)
        {
            byte[] clean = PageMarks.Remove(i.Bytes, "marca").Bytes;
            byte[] made = PageMarks.Place(TextEditService.OpenDocument(clean), other!, placed, "marca", i.On("detrás"), n => fits[n], opacity, seen);
            return ToolResult.Of(made, T($"Marca de agua puesta en {drawings.Count} {(drawings.Count == 1 ? T("página") : T("páginas"))}."));
        }
        return Done(i, "marca", drawings, i.On("detrás"), T("Marca de agua puesta"), seen: seen);
    }

    private static string Fill(ToolInput i, string text, int page, int total, int number) => Texts.Marks(text)
        .Replace("{página}", number.ToString(CultureInfo.InvariantCulture)).Replace("{pagina}", number.ToString(CultureInfo.InvariantCulture))
        .Replace("{total}", total.ToString(CultureInfo.InvariantCulture)).Replace("{fecha}", DateAs(i.Text("fecha")))
        .Replace("{hora}", DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture)).Replace("{archivo}", Path.GetFileNameWithoutExtension(i.Name));

    private static readonly string[] Dates = ["corta", "larga", "mes", "año", "iso"];

    private static string DateAs(string how) => how switch
    {
        "larga" => LongDay(DateTime.Now), "mes" => DateTime.Now.ToString("Y", Culture), "año" => DateTime.Now.ToString("yyyy", CultureInfo.InvariantCulture), "iso" => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), _ => Day(DateTime.Now)
    };

    /// <summary>Los márgenes de lo que se pone, en puntos.</summary>
    private readonly record struct Edges(double Top, double Bottom, double Left, double Right);
    private sealed record Logo(PdfImage Picture, double Width, double Height);

    /// <summary>Un texto en su sitio y, si lo lleva, el logotipo a su lado: siempre por la parte de fuera de la página.</summary>
    private static void Write(PdfContentStreamBuilder c, TrueTypeFont font, string text, string place, double w, double h, double size, Edges e, Logo? logo = null)
    {
        double width = text.Length > 0 ? OverlayService.Width(font, text, size) : 0, gap = logo is not null && text.Length > 0 ? size * 0.7 : 0, block = width + gap + (logo?.Width ?? 0);
        double x = place[1] switch { 'i' => e.Left, 'c' => e.Left + (w - e.Left - e.Right - block) / 2, _ => w - e.Right - block };
        double middle = logo is null ? 0 : place[0] == 'a' ? h - e.Top - logo.Height / 2 : e.Bottom + logo.Height / 2;
        if (logo is not null)
        {
            c.DrawImage(logo.Picture, place[1] == 'd' ? x + width + gap : x, middle - logo.Height / 2, logo.Width, logo.Height);
            if (place[1] != 'd') x += logo.Width + gap;
        }
        if (text.Length == 0) return;
        double y = logo is not null ? middle - size * 0.36 : place[0] == 'a' ? h - e.Top - size * 0.72 : e.Bottom;
        c.BeginText().SetFont(font, size).MoveText(x, y).ShowUnicodeText(text).EndText();
    }

    private static ToolResult HeaderFooter(ToolInput i)
    {
        string[] places = ["ai", "ac", "ad", "bi", "bc", "bd"];
        bool pictured = i.Text("logo").Trim().Length > 0;
        if (!pictured && places.All(p => i.Text(p).Trim().Length == 0)) throw new ToolError(T("escribe al menos un texto."));
        double size = i.Number("tamaño", 9);
        string logoAt = i.Text("logo-sitio") is { Length: 2 } site ? site : "ai";
        Logo? logo = null;
        if (pictured) { PdfImage picture = Picture(i.Text("logo").Trim(), out double aspect); double tall = Math.Clamp(i.Number("logo-alto", 12), 1, 300) * Mm; logo = new(picture, tall * aspect, tall); }
        var edges = new Edges(i.Number("arriba", 10) * Mm, i.Number("abajo", 10) * Mm, i.Number("izquierda", 10) * Mm, i.Number("derecha", 10) * Mm);
        bool replace = !i.On("añadir");
        if (i.On("encoger"))
        {
            byte[] bytes = replace ? PageMarks.Remove(i.Bytes, "encabezado").Bytes : i.Bytes;
            HashSet<int> theirs = [.. i.Pages(PageMarks.Sizes(TextEditService.OpenDocument(bytes)).Count)];
            if (replace) bytes = PageFit.Restore(bytes, theirs.Contains);
            bool Any(char row) => places.Any(p => p[0] == row && i.Text(p).Trim().Length > 0) || logo is not null && logoAt[0] == row;
            double Band(char row, double edge) => Any(row) ? edge + Math.Max(size * 1.3, logo is not null && logoAt[0] == row ? logo.Height : 0) + 2 * Mm : 0;
            i = i.With(Shrunk(bytes, i, Band('a', edges.Top), Band('b', edges.Bottom), replace));
        }
        else if (replace) i = i.With(PageFit.Restore(PageMarks.Remove(i.Bytes, "encabezado").Bytes));
        var sizes = PageMarks.Sizes(TextEditService.OpenDocument(i.Bytes));
        int total = i.Preview?.Total ?? sizes.Count, first = i.Integer("primero");
        // Con un número para empezar, la cuenta va por las páginas que lo llevan, igual que en «Números de página».
        List<int> chosen = [.. PageRange.Parse(i.Text("páginas"), total).Order()];
        TrueTypeFont font = Font(i, string.Concat(places.Select(i.Text)) + i.Name + DateAs(i.Text("fecha")) + "0123456789/:");
        PdfRgbColor color = OverlayService.Rgb(i.Text("color"));
        var drawings = new List<PageMarks.Drawing>();
        foreach (int page in i.Pages(sizes.Count))
        {
            var (w, h) = sizes[page];
            int at = i.Preview?.Index ?? page, number = first > 0 ? first + chosen.IndexOf(at) : at + 1;
            var c = new PdfContentStreamBuilder().SaveState().SetFillRgb(color.Red, color.Green, color.Blue);
            foreach (string place in places)
            {
                string text = Fill(i, i.Text(place).Trim(), at, first > 0 ? first + chosen.Count - 1 : total, number);
                if (text.Length > 0 || logo is not null && logoAt == place) Write(c, font, text, place, w, h, size, edges, logoAt == place ? logo : null);
            }
            drawings.Add(new(page, w, h, c.RestoreState()));
        }
        return Done(i, "encabezado", drawings, false, T("Encabezado y pie puestos"), replace);
    }

    /// <summary>La página, más pequeña y del mismo papel, con sitio libre arriba y abajo. Sus enlaces, casillas y comentarios van con ella.</summary>
    private static byte[] Shrunk(byte[] bytes, ToolInput i, double top, double bottom, bool replace)
    {
        using Rendering.PdfiumDocument render = Rendering.PdfiumDocument.Open(bytes);
        var changes = new Dictionary<int, PageFit.Placing>();
        foreach (int page in i.Pages(render.PageCount))
        {
            var (w, h) = render.GetGeometry(page).Displayed;
            double s = (h - top - bottom) / h;
            if (s < 0.3) throw new ToolError(T("el encabezado y el pie no dejan sitio para la página."));
            changes[page] = new(s, (w - w * s) / 2, bottom, w, h);
        }
        // Al cambiar el encabezado se parte de la página como era. Si se añade otro, el que hay es parte de la página y se encoge con ella.
        return replace ? PageFit.MakeRoom(bytes, changes) : PageFit.Apply(bytes, changes);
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
            double margin = i.Number("margen", 10) * Mm;
            Write(c, font, text, place, w, h, i.Number("tamaño", 10), new Edges(margin, margin, margin, margin));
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

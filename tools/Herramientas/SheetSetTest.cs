using System.Globalization;
using System.Text;
using CalioPdf.Core.Compare;
using CalioPdf.Core.Documents;
using KillerPdf.Engine.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using KillerPdf.Engine.Authoring;

/// <summary>«juego»: etiquetas de página, cajetines, revisiones superpuestas y hojas sustituidas, con planos hechos aquí. Los PDF se quedan en la carpeta para los guiones.</summary>
internal static class SheetSetTest
{
    private static int _bad, _seen;

    private static void Is(string what, object? got, object? want)
    {
        _seen++;
        if (Equals(got, want)) return;
        _bad++;
        Console.WriteLine($"FALLO {what}: sale «{got}» y tiene que ser «{want}»");
    }

    /// <summary>Una hoja: medidas del papel sin girar, giro y lo que se dibuja.</summary>
    private sealed record Sheet(double Width, double Height, string Content, int Rotate = 0);

    private static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Say(double x, double y, double size, string text) => $"BT /F1 {N(size)} Tf {N(x)} {N(y)} Td ({text}) Tj ET\n";

    /// <summary>Un PDF escrito a mano: así las pruebas no dependen de cómo escriba el motor, y puede llevar etiquetas mal hechas.</summary>
    private static byte[] Pdf(IReadOnlyList<Sheet> sheets, string root = "")
    {
        var objects = new List<string> { $"<< /Type /Catalog /Pages 2 0 R {root} >>", "", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>" };
        var kids = new List<int>();
        foreach (Sheet s in sheets)
        {
            objects.Add($"<< /Length {Encoding.Latin1.GetByteCount(s.Content)} >>\nstream\n{s.Content}\nendstream");
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(s.Width)} {N(s.Height)}] /Rotate {s.Rotate} /Contents {objects.Count} 0 R /Resources << /Font << /F1 3 0 R >> >> >>");
            kids.Add(objects.Count);
        }
        objects[1] = $"<< /Type /Pages /Count {kids.Count} /Kids [{string.Join(' ', kids.Select(k => $"{k} 0 R"))}] >>";
        var file = new StringBuilder("%PDF-1.7\n");
        var at = new List<int>();
        for (int i = 0; i < objects.Count; i++) { at.Add(file.Length); file.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        int table = file.Length;
        file.Append($"xref\n0 {at.Count + 1}\n0000000000 65535 f \n");
        foreach (int a in at) file.Append($"{a:0000000000} 00000 n \n");
        file.Append($"trailer << /Size {at.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF");
        return Encoding.Latin1.GetBytes(file.ToString());
    }

    private static byte[] Plain(int pages, string root = "") => Pdf([.. Enumerable.Range(1, pages).Select(i => new Sheet(300, 400, Say(40, 200, 40, $"Hoja {i}")))], root);
    private static IReadOnlyList<string>? Read(byte[] bytes) { PdfDocument d = TextEditService.OpenDocument(bytes); return PageLabels.Read(d, PdfPageInformation.Read(d).Count); }
    private static string Show(byte[] bytes) => Read(bytes) is { } l ? string.Join('|', l) : "sin";

    private const string Mixed = "/PageLabels << /Nums [0 << /S /r >> 2 << /S /D >> 4 << /P (E-03) >> 5 << /P (E-) /S /D /St 4 >>] >>";

    private static void Labels(string folder)
    {
        byte[] none = Plain(4), mixed = Plain(8, Mixed);
        File.WriteAllBytes(Path.Combine(folder, "etiquetas.pdf"), mixed);
        File.WriteAllBytes(Path.Combine(folder, "sin-etiquetas.pdf"), none);
        Is("sin etiquetas", Show(none), "sin");
        Is("etiquetas de varias clases", Show(mixed), "i|ii|1|2|E-03|E-4|E-5|E-6");
        Is("las de siempre, escritas", Show(Plain(3, "/PageLabels << /Nums [0 << /S /D >>] >>")), "sin");
        Is("un tramo sin nada enseña el número", Show(Plain(3, "/PageLabels << /Nums [0 << /P (A) >> 1 << >>] >>")), "A|2|3");
        Is("empiezan en la segunda", Show(Plain(3, "/PageLabels << /Nums [1 << /S /A >>] >>")), "1|A|B");
        Is("romanos imposibles", Show(Plain(1, "/PageLabels << /Nums [0 << /S /R /St 999999999 >>] >>")), "999999999");
        Is("letras imposibles", Show(Plain(1, "/PageLabels << /Nums [0 << /S /a /St 999999999 >>] >>")), "999999999");
        Is("número que no cabe", Show(Plain(1, "/PageLabels << /Nums [0 << /P (X) /S /D /St 99999999999999 >>] >>")), "X1");
        Is("un tramo roto no estropea los demás", Show(Plain(3, "/PageLabels << /Nums [0 << /P (A) >> 1 (roto) 2 << /P (C) /S 7 >> 90 << /P (Z) >>] >>")), "A|A|C");
        Is("árbol que se muerde la cola", Show(Plain(2, "/PageLabels 6 0 R")), "sin");
        Is("repartidas en ramas", Show(Plain(3, "/PageLabels << /Kids [<< /Limits [0 0] /Nums [0 << /P (A) >>] >> << /Limits [1 2] /Nums [1 << /P (B) >> 2 << /P (C) >>] >>] >>")), "A|B|C");
        Is("signos que no se ven", PageLabels.Clean(" E\u202e-\n03\t "), "E - 03");

        byte[] put = PageLabels.Set(none, new Dictionary<int, string> { [2] = "E-03" });
        Is("poner una", Show(put), "1|2|E-03|4");
        Is("con tildes", Show(PageLabels.Set(none, new Dictionary<int, string> { [0] = "Índice ñ €" })), "Índice ñ €|2|3|4");
        Is("quitarla", Show(PageLabels.Set(put, new Dictionary<int, string> { [2] = "" })), "sin");
        Is("quitarla no deja el árbol", Encoding.Latin1.GetString(Documents(PageLabels.Set(put, new Dictionary<int, string> { [2] = "  " }))).Contains("PageLabels"), false);
        Is("cambiar una en medio de una serie", Show(PageLabels.Set(mixed, new Dictionary<int, string> { [6] = "E-5 bis" })), "i|ii|1|2|E-03|E-4|E-5 bis|E-6");
        Is("todas", Show(PageLabels.Set(mixed, Enumerable.Range(0, 8).ToDictionary(i => i, i => $"E-{i + 1:00}"))), "E-01|E-02|E-03|E-04|E-05|E-06|E-07|E-08");
        Is("sin cambios, los mismos bytes", ReferenceEquals(PageLabels.Set(none, new Dictionary<int, string> { [1] = "2" }), none), true);
        Is("sobre un árbol roto", Show(PageLabels.Set(Plain(3, "/PageLabels << /Nums [0 << /P (A) >> 1 (roto) 2 << /S 7 >>] >>"), new Dictionary<int, string> { [1] = "B" })), "A|B|3");

        Is("al mover, cada una con su hoja", Show(PageOperations.Move(mixed, [4], 0)), "E-03|i|ii|1|2|E-4|E-5|E-6");
        Is("al borrar", Show(PageOperations.Delete(mixed, [0, 5])), "ii|1|2|E-03|E-5|E-6");
        Is("al extraer", Show(PageOperations.Extract(mixed, [1, 4])), "ii|E-03");
        Is("al girar", Show(PageOperations.Rotate(mixed, [0], true)), "i|ii|1|2|E-03|E-4|E-5|E-6");
        Is("borrar con un árbol roto", Show(PageOperations.Delete(DocumentRepair.Fix(Plain(3, "/PageLabels << /Nums [0 << /P (A) >> 1 (roto)] >>")), [2])), "A|A");
        byte[] sound = Plain(3, "/PageLabels << /Nums [0 << /P (A) >>] >>");
        Is("uno bien escrito no se toca", ReferenceEquals(DocumentRepair.Fix(sound), sound), true);

        string[] some = ["i", "ii", "1", "2", "E-03", "E-04", "E-03", "3"];
        int? Go(string wanted, int from = 0) => PageLabels.Find(some, some.Length, wanted, from);
        Is("buscar E-03", Go("E-03"), 4);
        Is("buscar la segunda E-03", Go("E-03", 4), 6);
        Is("y vuelta a la primera", Go("E-03", 6), 4);
        Is("sin guion ni mayúsculas", Go("e03"), 4);
        Is("la etiqueta antes que el número", Go("2"), 3);
        Is("si no es etiqueta, el número", Go("5"), 4);
        Is("un número que se pasa", Go("99"), 7);
        Is("lo que no está", Go("E-77"), null);
        Is("solo signos", Go("--"), null);
        Is("sin etiquetas", PageLabels.Find(null, 5, "3", 0), 2);
        Is("sin etiquetas, letras", PageLabels.Find(null, 5, "abc", 0), null);
    }

    private const double Mm = 72 / 25.4;
    private static string Box(double x, double y, double w, double h) => $"{N(x)} {N(y)} {N(w)} {N(h)} re S\n";
    private static string Line(double x0, double y0, double x1, double y1) => $"{N(x0)} {N(y0)} m {N(x1)} {N(y1)} l S\n";

    /// <summary>Un plano con marco, cajetín abajo a la derecha y una planta con tabiques. Se dibuja como se ve; si va girada, se gira el papel.</summary>
    /// <param name="move">Lo que se corre la planta, no el marco: una revisión impresa con otro margen lo corre todo, y otra dibujada de nuevo, solo esto.</param>
    private static Sheet Plan(double wide, double high, string number, string title, int rotate = 0, (double X, double Y) move = default, bool all = false, string extra = "", double wall = 0)
    {
        var s = new StringBuilder();
        (double w, double h) = (wide * Mm, high * Mm);
        if (rotate == 90) s.Append($"0 1 -1 0 {N(h)} 0 cm\n");
        if (rotate == 180) s.Append($"-1 0 0 -1 {N(w)} {N(h)} cm\n");
        if (rotate == 270) s.Append($"0 -1 1 0 0 {N(w)} cm\n");
        if (all) s.Append($"1 0 0 1 {N(move.X)} {N(move.Y)} cm\n");
        s.Append("1 w\n").Append(Box(28, 28, w - 56, h - 56)).Append(Box(w - 28 - 340, 28, 340, 90));
        s.Append(Say(w - 28 - 330, 95, 8, "PLANO")).Append(Say(w - 28 - 330, 60, 14, title));
        if (number.Length > 0) s.Append(Say(w - 28 - 110, 50, 26, number));
        s.Append("q\n");
        if (!all) s.Append($"1 0 0 1 {N(move.X)} {N(move.Y)} cm\n");
        double x = w * 0.15, y = h * 0.35, pw = w * 0.6, ph = h * 0.5;
        s.Append("2 w\n").Append(Box(x, y, pw, ph)).Append(Box(x + 4, y + 4, pw - 8, ph - 8));
        s.Append("1 w\n").Append(Line(x + pw * 0.4 + wall, y, x + pw * 0.4 + wall, y + ph)).Append(Line(x + pw * 0.4, y + ph * 0.55, x + pw, y + ph * 0.55)).Append(Line(x, y + ph * 0.3, x + pw * 0.4, y + ph * 0.3));
        s.Append(Say(x + pw * 0.1, y + ph * 0.6, 12, "SALON")).Append(Say(x + pw * 0.6, y + ph * 0.75, 12, "DORMITORIO")).Append(Say(x + pw * 0.6, y + ph * 0.2, 12, $"COCINA {title}"));
        for (int i = 0; i < 30; i++) s.Append("0.3 w ").Append(Line(x + i * pw / 30, y - 20, x + i * pw / 30, y - 12 + i % 3 * 4));
        s.Append(extra).Append("Q\n");
        return rotate % 180 == 0 ? new Sheet(w, h, s.ToString(), rotate) : new Sheet(h, w, s.ToString(), rotate);
    }

    private static void Titles(string folder)
    {
        byte[] set = Pdf([Plan(420, 297, "A-01", "PLANTA BAJA"), Plan(841, 594, "A-02", "ALZADOS", 90), Plan(420, 297, "E-01", "CIMENTACION", 270), Plan(297, 210, "E-02", "FORJADO", 180), Plan(420, 297, "", "DETALLES"), Plan(420, 297, "E-02", "VIGAS")]);
        File.WriteAllBytes(Path.Combine(folder, "juego.pdf"), set);
        using var render = CalioPdf.Core.Rendering.PdfiumDocument.Open(set);
        var g = render.GetGeometry(0);
        var (w, _) = g.Displayed;
        // Lo que se marcaría con el ratón alrededor del número.
        TitleZone zone = TitleZone.Of(g, new PdfContentBounds(w - 28 - 120, 40, w - 30, 82));
        Is("los números, también en hojas giradas y de otro tamaño", string.Join('|', Enumerable.Range(0, 6).Select(i => zone.Read(render, i))), "A-01|A-02|E-01|E-02||E-02");
        for (int i = 0; i < 4; i++) Is($"ida y vuelta en la hoja {i + 1}", zone.On(render.GetGeometry(i)) is { } there && TitleZone.Of(render.GetGeometry(i), there) is var back && Math.Abs(back.Right - zone.Right) + Math.Abs(back.Bottom - zone.Bottom) + Math.Abs(back.Width - zone.Width) < 0.01, true);
        Is("en una hoja muy pequeña, fuera", new TitleZone(500, 10, 50, 20).On(new(0, 0, 300, 200, 0)), null);
    }

    private static void Align(string folder)
    {
        static CalioPdf.Core.Rendering.PdfiumDocument Open(Sheet s) => CalioPdf.Core.Rendering.PdfiumDocument.Open(Pdf([s]));
        // Dónde acaba un punto de la hoja antigua, contra dónde tiene que acabar.
        void Fits(string what, Sheet before, Sheet after, AlignResult want, double times, double x, double y)
        {
            using var a = Open(before); using var b = Open(after);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var (fit, how) = Alignment.Find(a, 0, b, 0, CancellationToken.None);
            clock.Stop();
            Is($"encajar, {what}: resultado", how, want);
            var (gx, gy) = fit.Map(500, 300);
            double off = Math.Max(Math.Abs(gx - (500 * times + x)), Math.Abs(gy - (300 * times + y)));
            Is($"encajar, {what}: se queda a {off:0.00} puntos", off < 0.25, true);
            Console.WriteLine($"        {what}: {how}, a {off:0.000} puntos, {clock.ElapsedMilliseconds} ms");
        }
        Sheet plain = Plan(420, 297, "A-01", "PLANTA BAJA");
        Fits("la misma", plain, plain, AlignResult.Same, 1, 0, 0);
        Fits("corrida entera 7,3 y -4,6", plain, Plan(420, 297, "A-01", "PLANTA BAJA", 0, (7.3, -4.6), all: true), AlignResult.Moved, 1, 7.3, -4.6);
        Fits("corrida y con un tabique movido", plain, Plan(420, 297, "A-01", "PLANTA BAJA", 0, (-31.45, 12.2), all: true, wall: 25), AlignResult.Moved, 1, -31.45, 12.2);
        Fits("un poquito, 0,6", plain, Plan(420, 297, "A-01", "PLANTA BAJA", 0, (0.6, 0.6), all: true), AlignResult.Moved, 1, 0.6, 0.6);
        Fits("la antigua girada en el papel", Plan(420, 297, "A-01", "PLANTA BAJA", 90), Plan(420, 297, "A-01", "PLANTA BAJA", 0, (15, 9), all: true), AlignResult.Moved, 1, 15, 9);
        Fits("un A1 corrido", Plan(841, 594, "A-01", "PLANTA BAJA"), Plan(841, 594, "A-01", "PLANTA BAJA", 0, (-42.3, 18.9), all: true), AlignResult.Moved, 1, -42.3, 18.9);
        Fits("en blanco", new Sheet(1000, 700, ""), plain, AlignResult.Unsure, 1, 0, 0);
        Fits("otro dibujo", new Sheet(1190.55, 841.89, Say(300, 300, 60, "PORTADA") + Say(200, 600, 30, "MEMORIA")), plain, AlignResult.Unsure, 1, 0, 0);
        // El mismo dibujo en A1, reducido a la mitad en A3.
        Sheet big = Plan(840, 594, "A-01", "PLANTA BAJA");
        Fits("reducida a la mitad", big, new Sheet(big.Width / 2, big.Height / 2, "0.5 0 0 0.5 0 0 cm\n" + big.Content), AlignResult.Moved, 0.5, 0, 0);

        var turn = Alignment.ByPoints((0, 0), (100, 0), (50, 20), (50, 220))!.Value;
        var (px, py) = turn.Map(10, 5);
        Is("con dos puntos: giro, escala y sitio", $"{px:0.###} {py:0.###}", $"{40:0.###} {40:0.###}");
        Is("dos puntos en el mismo sitio", Alignment.ByPoints((10, 10), (11, 11), (0, 0), (50, 50)), null);
    }

    /// <summary>El color de un punto, en puntos desde abajo a la izquierda y como se ve: «rojo», «azul», «negro», «blanco» u otro.</summary>
    private static string At(CalioPdf.Core.Rendering.PdfiumDocument d, int page, double x, double y)
    {
        var (_, h) = d.GetGeometry(page).Displayed;
        var part = d.RenderPart(page, 4, (int)(x * 4) - 1, (int)((h - y) * 4) - 1, 3, 3);
        int at = part.Stride + 4, b = part.Bgra[at], g = part.Bgra[at + 1], r = part.Bgra[at + 2];
        return r > 250 && g > 250 && b > 250 ? "blanco" : r < 40 && g < 40 && b < 40 ? "negro" : r > 200 && g < 60 && b < 60 ? "rojo" : r < 40 && g is > 140 and < 180 && b is > 150 and < 195 ? "azul" : $"{r},{g},{b}";
    }

    private static string Black(double x, double y) => $"0 g {N(x)} {N(y)} 40 40 re f\n";

    private static void Over(string folder)
    {
        // Tres cuadros macizos: uno que se quita, uno que se pone y uno que sigue. La nueva, corrida entera.
        string keeps = Black(200, 100), goes = Black(300, 100), comes = Black(400, 100);
        Sheet first = Plan(420, 297, "A-01", "PLANTA BAJA", extra: keeps + goes), second = Plan(420, 297, "A-01", "PLANTA BAJA", 0, (9.4, -5.2), all: true, extra: keeps + comes);
        Sheet turned = Plan(420, 297, "A-02", "ALZADO", 90, extra: keeps + goes), turnedNew = Plan(420, 297, "A-02", "ALZADO", 270, extra: keeps + comes);
        // Una capa apagada en el plano antiguo, que no tiene que salir a la vista.
        byte[] old = Pdf([first, turned, Plan(420, 297, "A-03", "QUITADA")], "/PageLabels << /Nums [0 << /P (A-01) >> 1 << /P (A-02) >> 2 << /P (A-03) >>] >>");
        byte[] now = Pdf([Plan(420, 297, "A-00", "NUEVA"), second, turnedNew], "/PageLabels << /Nums [0 << /P (A-00) >> 1 << /P (a01) >> 2 << /P (A-02) >>] >>");
        string was = Path.Combine(folder, "rev-a.pdf");
        File.WriteAllBytes(was, old);
        File.WriteAllBytes(Path.Combine(folder, "rev-b.pdf"), now);
        var tool = CalioPdf.Core.Tools.ToolCatalog.Find("superponer")!;
        var values = new Dictionary<string, string>(tool.Defaults()) { ["otro"] = was };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = tool.Run(new CalioPdf.Core.Tools.ToolInput(now, "rev-b.pdf", values, new CalioPdf.Core.Fonts.FontResolver(CalioPdf.Core.Fonts.SystemFontIndex.Build())));
        Console.WriteLine($"        superponer: {result.Message} {clock.ElapsedMilliseconds} ms, {result.Document!.Length / 1024} KB");
        byte[] made = result.Document!;
        File.WriteAllBytes(Path.Combine(folder, "superpuesto.pdf"), made);
        Is("superponer: lo que dice", result.Message.StartsWith("2 planos superpuestos; 1 estaba corrido y se ha encajado (hasta 3,8 mm); 1 plano nuevo; 1 plano que ya no está."), true);
        Is("superponer: las etiquetas", Show(made), "A-00|a01|A-02|A-03");
        using (var render = CalioPdf.Core.Rendering.PdfiumDocument.Open(made))
        {
            string Three(int page, double dx, double dy) => string.Join(' ', new[] { 200, 300, 400, 250 }.Select(x => At(render, page, x + 20 + dx, 120 + dy)));
            Is("colores: sigue, quitado, puesto y papel", Three(1, 9.4, -5.2), "negro rojo azul blanco");
            Is("colores en hojas giradas", Three(2, 0, 0), "negro rojo azul blanco");
            Is("una hoja nueva, toda azul", At(render, 0, 28, 400), "azul");
            Is("una hoja quitada, toda roja", At(render, 3, 28, 400), "rojo");
            // El número del cajetín, que el plano dibuja sin decir de qué color: cuánta tinta tiene.
            double Ink(int page, double left, double bottom, double w, double h, Func<int, int, int, bool> color)
            {
                var (_, high) = render.GetGeometry(page).Displayed;
                var part = render.RenderPart(page, 2, (int)(left * 2), (int)((high - bottom - h) * 2), (int)(w * 2), (int)(h * 2));
                int seen = 0;
                for (int y = 0; y < part.Height; y++) for (int x = 0; x < part.Width; x++) { int at = y * part.Stride + x * 4; if (color(part.Bgra[at + 2], part.Bgra[at + 1], part.Bgra[at])) seen++; }
                return 100.0 * seen / part.Width / part.Height;
            }
            double black = Ink(1, 1190.55 - 138 + 9.4, 45 - 5.2, 90, 30, (r, g, b) => r < 60 && g < 60 && b < 60), blue = Ink(0, 1190.55 - 138, 45, 90, 30, (r, g, b) => r < 60 && g > 120 && b > 120);
            Is($"el número común sale en negro ({black:0.0} %) y el de la hoja nueva en azul ({blue:0.0} %)", black > 5 && blue > 5, true);
            Is("el texto se puede buscar", render.GetText(1).Find("DORMITORIO").Count, 2);
        }
        PdfDocument document = TextEditService.OpenDocument(made);
        var layers = CalioPdf.Core.Pdf.LayerView.Read(document);
        Is("dos capas", string.Join('|', layers.Select(l => $"{l.Name}:{l.Visible}")), "Antes:True|Ahora:True");
        using (var hidden = CalioPdf.Core.Rendering.PdfiumDocument.Open(CalioPdf.Core.Pdf.LayerView.Show(document, new Dictionary<int, bool> { [layers[0].Number] = false }, false)))
            Is("sin la capa «Antes»", $"{At(hidden, 1, 229.4, 114.8)} {At(hidden, 1, 329.4, 114.8)} {At(hidden, 1, 429.4, 114.8)}", "azul blanco azul");
        Is("qué páginas se pueden ajustar", string.Join(',', RevisionOverlay.Find(document).Order()), "1,2");
        byte[] adjusted = RevisionOverlay.Adjust(RevisionOverlay.Adjust(made, 1, CalioPdf.Core.Pdf.Affine.Translate(50, 0)), 1, CalioPdf.Core.Pdf.Affine.Translate(0, 60));
        using (var render = CalioPdf.Core.Rendering.PdfiumDocument.Open(adjusted))
            Is("ajustar dos veces: la antigua se mueve y la nueva no", $"{At(render, 1, 279.4, 174.8)} {At(render, 1, 229.4, 114.8)}", "rojo azul");
    }

    private static void Compared(string folder)
    {
        Comparison With(Sheet before, Sheet after)
        {
            byte[] a = Pdf([before]), b = Pdf([after]);
            using var old = CalioPdf.Core.Rendering.PdfiumDocument.Open(a); using var now = CalioPdf.Core.Rendering.PdfiumDocument.Open(b);
            return DocumentComparer.Compare(old, now, false, true, CancellationToken.None, null, a);
        }
        Sheet plain = Plan(420, 297, "A-01", "PLANTA BAJA", extra: Black(200, 100)), corrido = Plan(420, 297, "A-01", "PLANTA BAJA", 0, (9.4, -5.2), all: true, extra: Black(200, 100));
        Comparison c = With(plain, corrido);
        Is("comparar, corrida entera y nada más", $"{c.Changes.Count} cambios, {c.Shifted.Count} corridas de {c.Shifted.FirstOrDefault().Millimetres:0.0} mm", "0 cambios, 1 corridas de 3,8 mm");
        // Un cuadro que se pone en otro sitio: se quita de (300,100) y aparece en (400,100) de la hoja antigua.
        c = With(Plan(420, 297, "A-01", "PLANTA BAJA", extra: Black(300, 100)), Plan(420, 297, "A-01", "PLANTA BAJA", 0, (9.4, -5.2), all: true, extra: Black(400, 100)));
        bool Around(PdfContentBounds b, double x, double y) => Math.Abs(b.Left - x) < 8 && Math.Abs(b.Bottom - y) < 8 && Math.Abs(b.Right - x - 40) < 8 && Math.Abs(b.Top - y - 40) < 8;
        Is("comparar, corrida y con un cuadro cambiado de sitio", $"{c.Changes.Count} cambios, {c.Shifted.Count} corrida", "2 cambios, 1 corrida");
        Is("los dos sitios, en la hoja antigua", c.Changes.Any(x => Around(x.Old[0].Box, 300, 100)) && c.Changes.Any(x => Around(x.Old[0].Box, 400, 100)), true);
        Is("los dos sitios, en la nueva", c.Changes.Any(x => Around(x.New[0].Box, 309.4, 94.8)) && c.Changes.Any(x => Around(x.New[0].Box, 409.4, 94.8)), true);
        c = With(Plan(420, 297, "A-01", "PLANTA BAJA", 90, extra: Black(300, 100)), Plan(420, 297, "A-01", "PLANTA BAJA", 0, (9.4, -5.2), all: true));
        Is("comparar, la antigua girada en el papel", $"{c.Changes.Count} cambio, {c.Shifted.Count} corrida", "1 cambio, 1 corrida");
        c = With(Plan(420, 297, "A-01", "PLANTA BAJA", 270), Plan(420, 297, "A-01", "PLANTA ALTA", 90));
        Is("comparar, dos hojas giradas al revés: solo la palabra que cambia", string.Join(" / ", c.Changes.Where(x => x.Kind == ChangeKind.Replaced).Select(x => $"{x.Before}>{x.After}")), "BAJA>ALTA / BAJA>ALTA");
        // Sin correr, todo como siempre: un tabique movido es un cambio, no un plano corrido.
        c = With(Plan(420, 297, "A-01", "PLANTA BAJA"), Plan(420, 297, "A-01", "PLANTA BAJA", wall: 25));
        Is("comparar, un tabique movido y nada corrido", $"{c.Changes.Count > 0} {c.Shifted.Count}", "True 0");
    }

    private static void Replaced(string folder)
    {
        var fonts = new CalioPdf.Core.Fonts.FontResolver(CalioPdf.Core.Fonts.SystemFontIndex.Build());
        var marks = new OverlayService(fonts);
        var scale = new MeasureScale(0.05, "m", 2);
        // Un juego de tres, con marcas en la primera y en la segunda (que va girada), y un marcador a la primera.
        byte[] Set(Sheet first)
        {
            byte[] made = Pdf([first, Plan(420, 297, "A-02", "ALZADO", 90), Plan(420, 297, "A-03", "SECCION")], "/PageLabels << /Nums [0 << /P (A-01) >> 1 << /P (A-02) >> 2 << /P (A-03) >>] >>");
            made = marks.Add(made, 0, 0, new PdfContentBounds(300, 400, 500, 410), new OverlaySpec { Kind = OverlayKind.Distance, Strokes = [[0, 0.5, 1, 0.5]], Scale = scale, Color = "#0000FF" });
            made = marks.Add(made, 0, 0, new PdfContentBounds(600, 300, 660, 340), new OverlaySpec { Kind = OverlayKind.Rectangle, Color = "#00AA00", Fill = "#00AA00" });
            made = OverlayService.Reply(made, OverlayService.Read(TextEditService.OpenDocument(made)).Last(), "De acuerdo", "Prueba");
            // En el papel girado, x sube y la y va hacia la derecha de como se ve.
            made = marks.Add(made, 1, 1, new PdfContentBounds(300, 600, 340, 660), new OverlaySpec { Kind = OverlayKind.Rectangle, Color = "#00AA00", Fill = "#00AA00" });
            return CalioPdf.Core.Tools.InfoTools.SetBookmarks(made, [new() { Title = "Planta", Level = 0, PageIndex = 0, Destination = PdfDestination.At(null, null) }]);
        }
        static (SheetReplacement Made, IReadOnlyList<OverlayItem> Items, IReadOnlyList<(int? Old, PairedBy By)> Found) Go(byte[] set, byte[] revised, bool keep, CalioPdf.Core.Fonts.FontResolver fonts, bool carry = true)
        {
            using var old = CalioPdf.Core.Rendering.PdfiumDocument.Open(set); using var now = CalioPdf.Core.Rendering.PdfiumDocument.Open(revised);
            var found = SheetPairs.Targets(old, PageLabels.Read(TextEditService.OpenDocument(set), old.PageCount), now, PageLabels.Read(TextEditService.OpenDocument(revised), now.PageCount), CancellationToken.None);
            SheetReplacement made = SheetReplace.Apply(set, revised, [.. found.Select((f, i) => new SheetSwap(i, f.Old))], carry, keep, fonts, CancellationToken.None);
            return (made, OverlayService.Read(TextEditService.OpenDocument(made.Bytes)), found);
        }
        static string Color(CalioPdf.Core.Rendering.PdfiumDocument d, int page, double x, double y)
        {
            var (_, h) = d.GetGeometry(page).Displayed;
            var map = d.Render(page, 1);
            int at = (int)(h - y) * map.Stride + (int)x * 4;
            return map.Bgra[at + 1] > 120 && map.Bgra[at + 2] < 60 && map.Bgra[at] < 60 ? "verde" : map.Bgra[at] > 250 && map.Bgra[at + 2] > 250 ? "blanco" : $"{map.Bgra[at + 2]},{map.Bgra[at + 1]},{map.Bgra[at]}";
        }
        static string Where(OverlayItem i) => $"{N(Math.Round(i.Bounds.Left, 1))} {N(Math.Round(i.Bounds.Bottom, 1))}";

        byte[] set = Set(Plan(420, 297, "A-01", "PLANTA BAJA"));
        var was = OverlayService.Read(TextEditService.OpenDocument(set));
        // Las revisadas, sin etiquetas: el número solo está escrito. La primera, corrida; la segunda ya no va girada; y una que no estaba.
        byte[] revised = Pdf([Plan(420, 297, "A-01", "PLANTA REFORMADA", 0, (9.4, -5.2), all: true), Plan(420, 297, "A-02", "ALZADO NUEVO"), Plan(420, 297, "A-09", "DETALLE")]);
        File.WriteAllBytes(Path.Combine(folder, "marcado.pdf"), set);
        File.WriteAllBytes(Path.Combine(folder, "revisado.pdf"), revised);
        var (r, items, found) = Go(set, revised, keep: true, fonts);
        File.WriteAllBytes(Path.Combine(folder, "sustituido.pdf"), r.Bytes);
        Is("sustituir: las encuentra por el número escrito", string.Join(' ', found.Select(f => $"{f.Old}{f.By}")), "0Written 1Written Nothing");
        Is("sustituir: cuentas", $"{r.Replaced} {r.Added} {r.Marks} corridas {string.Join(',', r.Shifted)} dudosas {string.Join(',', r.Unsure)} fuera {r.Outside}", "2 1 3 corridas 0 dudosas  fuera 0");
        Is("sustituir: etiquetas", Show(r.Bytes), "A-01|A-02|A-03|4|A-01 (anulada)|A-02 (anulada)");
        Is("las marcas, una vez cada una y en su página", string.Join(' ', items.Select(i => $"{i.PageIndex}{i.Spec?.Kind}")), "0Distance 0Rectangle 1Rectangle");
        bool Near(OverlayItem i, double x, double y) => Math.Abs(i.Bounds.Left - x) < 0.1 && Math.Abs(i.Bounds.Bottom - y) < 0.1;
        Is($"la medida se corre con el plano ({Where(was[0])} -> {Where(items[0])})", Near(items[0], was[0].Bounds.Left + 9.4, was[0].Bounds.Bottom - 5.2), true);
        Is("la medida dice lo mismo", Takeoff.Of(items[0].Spec!, items[0].Bounds.Width, items[0].Bounds.Height)?.Label, Takeoff.Of(was[0].Spec!, was[0].Bounds.Width, was[0].Bounds.Height)?.Label);
        Is("la respuesta sigue en su comentario", items[1].Replies.Count == 1 && items[1].Replies[0].Text == "De acuerdo", true);
        using (var d = CalioPdf.Core.Rendering.PdfiumDocument.Open(r.Bytes))
        {
            Is("textos: nuevos delante y antiguos detrás", $"{d.GetText(0).Find("REFORMADA").Count > 0} {d.GetText(1).Find("NUEVO").Count > 0} {d.GetText(4).Find("REFORMADA").Count} {d.GetText(4).Find("BAJA").Count > 0} {d.GetText(4).Find("ANULADO").Count}", "True True 0 True 1");
            Is("el cuadro verde de la corrida", $"{Color(d, 0, 639.4, 314.8)} {Color(d, 0, 604, 337)}", "verde blanco");
            // Girada 90: (x, y) del papel se ve en (y, alto - x). El cuadro de (300..340, 600..660) se ve en (600..660, 501,9..541,9).
            Is("el cuadro verde de la que iba girada se ve en el mismo sitio", $"{Color(d, 1, 630, 521)} {Color(d, 1, 605, 538)} {Color(d, 1, 630, 560)}", "verde verde blanco");
            Is("medidas de las hojas", string.Join(' ', Enumerable.Range(0, d.PageCount).Select(p => $"{d.GetGeometry(p).Displayed.Width:0}x{d.GetGeometry(p).Displayed.Height:0}").Distinct()), "1191x842");
        }
        Is("el marcador lleva a la hoja nueva", CalioPdf.Core.Tools.InfoTools.ReadBookmarks(TextEditService.OpenDocument(r.Bytes)).Single().PageIndex, 0);

        (r, items, _) = Go(set, revised, keep: false, fonts);
        Is("sin guardar las antiguas", $"{Show(r.Bytes)} {items.Count}", "A-01|A-02|A-03|4 3");
        // scripts/juegos.sh mira con qpdf que lo antiguo no siga dentro.
        File.WriteAllBytes(Path.Combine(folder, "sustituido-limpio.pdf"), DocumentSession.Cleaned(r.Bytes).Bytes);
        (r, items, _) = Go(set, revised, keep: false, fonts, carry: false);
        Is("sin pasar las marcas", items.Count, 0);

        // De un A1 a su copia en A3: la medida ocupa la mitad y dice lo mismo.
        Sheet big = Plan(840, 594, "A-01", "PLANTA BAJA");
        set = Set(big);
        was = OverlayService.Read(TextEditService.OpenDocument(set));
        (r, items, _) = Go(set, Pdf([new Sheet(big.Width / 2, big.Height / 2, "0.5 0 0 0.5 0 0 cm\n" + big.Content)]), keep: false, fonts);
        Is("a la mitad: la medida ocupa la mitad", Near(items[0], was[0].Bounds.Left / 2, was[0].Bounds.Bottom / 2) && Math.Abs(items[0].Bounds.Width - was[0].Bounds.Width / 2) < 0.1, true);
        Is("a la mitad: y dice lo mismo", Takeoff.Of(items[0].Spec!, items[0].Bounds.Width, items[0].Bounds.Height)?.Label, Takeoff.Of(was[0].Spec!, was[0].Bounds.Width, was[0].Bounds.Height)?.Label);
        string twice = "";
        try { SheetReplace.Apply(set, revised, [new SheetSwap(0, 0), new SheetSwap(1, 0)], true, false, fonts, CancellationToken.None); } catch (NotSupportedException e) { twice = e.Message; }
        Is("dos hojas a la misma página, no", twice, "dos hojas no pueden sustituir a la misma página.");
    }

    private static void Hidden(string folder)
    {
        // Con una capa apagada en el plano de antes, superpuesto tampoco se ve.
        string root = "/OCProperties << /OCGs [7 0 R] /D << /OFF [7 0 R] >> >>";
        byte[] plan = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(Pdf([new Sheet(400, 300, "/OC /L1 BDC\n" + Black(100, 100) + "EMC\n" + Black(200, 100))], root)));
        // La capa y su nombre en los recursos, con una segunda versión añadida al final.
        PdfDocument d = TextEditService.OpenDocument(plan);
        var update = new KillerPdf.Engine.Writing.PdfIncrementalUpdateBuilder(d);
        var layer = update.AddObject(CalioPdf.Core.Pdf.PdfAccess.Dict(("Type", CalioPdf.Core.Pdf.PdfAccess.N("OCG")), ("Name", CalioPdf.Core.Pdf.PdfAccess.Text("Apagada"))));
        var page = CalioPdf.Core.Pdf.PdfAccess.Pages(d)[0];
        update.ReplaceObject(page.Reference.ObjectNumber, CalioPdf.Core.Pdf.PdfAccess.With(page.Dictionary, ("Resources", CalioPdf.Core.Pdf.PdfAccess.With(page.Resources, ("Properties", CalioPdf.Core.Pdf.PdfAccess.Dict(("L1", layer)))))));
        var at = (KillerPdf.Engine.Objects.PdfIndirectReference)d.Trailer[CalioPdf.Core.Pdf.PdfAccess.N("Root")];
        var list = new KillerPdf.Engine.Objects.PdfArray([layer]);
        update.ReplaceObject(at.ObjectNumber, CalioPdf.Core.Pdf.PdfAccess.With((KillerPdf.Engine.Objects.PdfDictionary)d.Resolve(at), ("OCProperties", CalioPdf.Core.Pdf.PdfAccess.Dict(("OCGs", list), ("D", CalioPdf.Core.Pdf.PdfAccess.Dict(("OFF", list)))))));
        plan = update.Build();
        using (var alone = CalioPdf.Core.Rendering.PdfiumDocument.Open(plan)) Is("la capa apagada, en el plano", $"{At(alone, 0, 120, 120)} {At(alone, 0, 220, 120)}", "blanco negro");
        using var over = CalioPdf.Core.Rendering.PdfiumDocument.Open(RevisionOverlay.Build(plan, Pdf([new Sheet(400, 300, Black(200, 100))]), [new OverlaySheet(0, 0, CalioPdf.Core.Pdf.Affine.Identity)]));
        Is("la capa apagada, superpuesta", $"{At(over, 0, 120, 120)} {At(over, 0, 220, 120)}", "blanco negro");
    }

    /// <summary>Lo último que se ha escrito: la raíz en vigor, sin las versiones de antes.</summary>
    private static byte[] Documents(byte[] bytes)
    {
        PdfDocument d = TextEditService.OpenDocument(bytes);
        return CalioPdf.Core.Pdf.PdfAccess.Get(d, d.Trailer, "Root") is KillerPdf.Engine.Objects.PdfDictionary root ? Encoding.Latin1.GetBytes(string.Join(' ', root.Select(e => e.Key.ValueAsLatin1()))) : [];
    }

    /// <summary>Cada hoja del corpus encima de sí misma: no puede quedar nada rojo ni azul, y tiene que tener la misma tinta que la de verdad.</summary>
    public static int Corpus(string folder, int part, int of)
    {
        int bad = 0, seen = 0, locked = 0;
        string[] files = [.. Directory.EnumerateFiles(folder, "*.pdf", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
        for (int f = part; f < files.Length; f += of)
        {
            string name = Path.GetFileName(files[f]);
            try
            {
                byte[] bytes = DocumentSession.Readable(File.ReadAllBytes(files[f]));
                using var was = CalioPdf.Core.Rendering.PdfiumDocument.Open(bytes);
                // La hoja más grande de las diez primeras.
                int page = Enumerable.Range(0, Math.Min(10, was.PageCount)).MaxBy(i => was.GetGeometry(i).Displayed is var (pw, ph) ? pw * ph : 0);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                byte[] made = RevisionOverlay.Build(bytes, bytes, [new OverlaySheet(page, page, CalioPdf.Core.Pdf.Affine.Identity)]);
                long build = clock.ElapsedMilliseconds;
                using var now = CalioPdf.Core.Rendering.PdfiumDocument.Open(made);
                var (w, h) = was.GetGeometry(page).Displayed;
                double scale = 1400 / Math.Max(w, h);
                clock.Restart(); var a = was.Render(page, scale, annotations: false); long one = clock.ElapsedMilliseconds;
                clock.Restart(); var b = now.Render(0, scale, annotations: false); long two = clock.ElapsedMilliseconds;
                long tinted = 0, off = 0, all = 0;
                // La misma hoja, corrida: el encaje la tiene que devolver a su sitio. Una casi vacía no se puede encajar, y lo dice.
                clock.Restart();
                byte[] shifted = RevisionOverlay.Placed(bytes, page, CalioPdf.Core.Pdf.Affine.Translate(12.3, -7.1), (w, h));
                using (var moved = CalioPdf.Core.Rendering.PdfiumDocument.Open(shifted))
                {
                    var (fit, how) = Alignment.Find(was, page, moved, 0, CancellationToken.None);
                    double away = Math.Max(Math.Abs(fit.E - 12.3), Math.Abs(fit.F + 7.1));
                    if (how == AlignResult.Moved && away > 0.25) { bad++; Console.WriteLine($"FALLO {name} p{page + 1}: encaja mal, a {away:0.00} puntos"); }
                    // Los documentos de verdad (u-) tienen que encajar todos; los de prueba de pdf.js, muchos casi vacíos, no siempre.
                    else if (how != AlignResult.Moved) { if (name.StartsWith("u-")) bad++; Console.WriteLine($"{(name.StartsWith("u-") ? "FALLO" : "     ")} sin encajar: {name} p{page + 1} ({how})"); }
                    if (clock.ElapsedMilliseconds > 4000) Console.WriteLine($"lento {name}: encajar, {clock.ElapsedMilliseconds} ms");
                }
                if (a.Width != b.Width || a.Height != b.Height) { bad++; Console.WriteLine($"FALLO {name}: mide {b.Width}x{b.Height} y es {a.Width}x{a.Height}"); continue; }
                for (int y = 0; y < a.Height; y++)
                    for (int x = 0; x < a.Width; x++)
                    {
                        int p = y * a.Stride + x * 4, q = y * b.Stride + x * 4;
                        int r = b.Bgra[q + 2], g = b.Bgra[q + 1], l = b.Bgra[q];
                        if (Math.Max(r, Math.Max(g, l)) - Math.Min(r, Math.Min(g, l)) > 40) tinted++;
                        // La tinta de verdad, en gris: lo oscuro tiene que seguir oscuro y el papel, blanco.
                        double gray = a.Bgra[p + 2] * 0.3 + a.Bgra[p + 1] * 0.59 + a.Bgra[p] * 0.11, got = r * 0.3 + g * 0.59 + l * 0.11;
                        if (gray < 60 && got > 130 || gray > 250 && got < 200) off++;
                        all++;
                    }
                seen++;
                bool wrong = tinted * 2000 > all || off * 2000 > all;
                if (wrong) bad++;
                if (wrong || build > 3000 || two > 1500) Console.WriteLine($"{(wrong ? "FALLO" : "lento")} {name} p{page + 1}: {100.0 * tinted / all:0.00} % teñido, {100.0 * off / all:0.00} % distinto; hacer {build} ms, pintar {one} -> {two} ms, {bytes.Length / 1024} -> {made.Length / 1024} KB");
            }
            catch (UnauthorizedAccessException) { locked++; }
            catch (Exception e) { bad++; Console.WriteLine($"FALLO {name}: {e.GetType().Name}: {e.Message}"); }
        }
        Console.WriteLine($"{(bad == 0 && seen > 0 ? "bien " : "FALLO")} juego corpus {part + 1}/{of}: {seen} hojas, {bad} mal, {locked} con contraseña sin mirar");
        return bad == 0 ? 0 : 1;
    }

    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("es-ES");
        foreach ((string name, Action<string> part) in new (string, Action<string>)[] { ("etiquetas", Labels), ("cajetín", Titles), ("encajar", Align), ("superponer", Over), ("capas apagadas", Hidden), ("comparar", Compared), ("sustituir", Replaced) })
            try { part(folder); }
            catch (Exception e) { _bad++; Console.WriteLine($"FALLO {name}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}"); }
        Console.WriteLine(_bad == 0 ? $"bien    juego: {_seen} de {_seen}" : $"FALLO   juego: {_bad} mal de {_seen}");
        return _bad == 0 ? 0 : 1;
    }
}

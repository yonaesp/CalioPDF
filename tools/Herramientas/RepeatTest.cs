using System.Text;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using SkiaSharp;

/// <summary>Repetir marcas: en otras páginas, guardadas como herramienta, numeradas, y los trazos nuevos. Deja bench-out/marcas/repetir.pdf y trazos.pdf para mirarlos.</summary>
internal static class RepeatTest
{
    public static int Run(string folder)
    {
        int bad = 0, all = 0;
        void Is(string what, object? got, object? want) { all++; if (Equals(got, want)) return; bad++; Console.WriteLine($"FALLO {what}: «{got}» y se esperaba «{want}»"); }
        void Ok(string what, bool good) => Is(what, good, true);
        Directory.CreateDirectory(folder);
        var service = new OverlayService(new FontResolver(SystemFontIndex.Build()));
        IReadOnlyList<OverlayItem> Items(byte[] b) => OverlayService.Read(TextEditService.OpenDocument(b));
        static PageGeometry Geo(byte[] b, int p) { using PdfiumDocument d = PdfiumDocument.Open(b); return d.GetGeometry(p); }

        // ───── Series ─────
        Is("letras", string.Join(",", new[] { 1, 26, 27, 52, 53, 702, 703 }.Select(v => Sequences.Write(v, true))), "A,Z,AA,AZ,BA,ZZ,AAA");
        foreach (int v in new[] { 1, 26, 27, 703 }) Is($"ida y vuelta de {v}", Sequences.Value("F-" + Sequences.Write(v, true), "F-", out bool l) * (l ? 1 : 0), v);
        Is("número", Sequences.Value("F-012", "F-", out _), 12);
        Is("de otra serie", Sequences.Value("G-3", "F-", out _), 0);
        Is("texto suelto", Sequences.Value("hola", "", out _), 0);
        Is("número imposible", Sequences.Value("99999999999", "", out _), 0);
        OverlayItem Mark(int page, double top, string text, string? prefix = null) => new(page, 0, 0, "Stamp", new(10, top - 20, 30, top), new OverlaySpec { Kind = OverlayKind.Number, Text = text, Prefix = prefix }, "", "", null);
        List<OverlayItem> some = [Mark(0, 500, "1"), Mark(1, 500, "4"), Mark(0, 300, "F-9", "F-"), Mark(2, 700, "4"), Mark(0, 100, "B")];
        Is("la siguiente", Sequences.Next(some, null, false), "5");
        Is("la siguiente de otra serie", Sequences.Next(some, "F-", false), "F-10");
        Is("la siguiente con letras", Sequences.Next(some, "", true), "C");
        Is("la primera", Sequences.Next(some, "X", false, 7), "X7");
        Is("sin huecos", string.Join(" ", Sequences.Renumbered(some, null, false).Select(r => $"{r.Item.PageIndex}:{r.Text}")), "1:2 2:3");

        // ───── Girar la página después de medir ─────
        byte[] blank = new PdfDocumentBuilder().AddBlankPage(400, 600).AddBlankPage(400, 600).AddBlankPage(700, 500).AddBlankPage(300, 300).AddBlankPage(400, 600).Build();
        var scale = new MeasureScale(0.01, "m", 2);
        var distance = new OverlaySpec { Kind = OverlayKind.Distance, Color = "#C00000", Stroke = 1, Size = 9, Scale = scale, Strokes = [[0.05, 0.5, 0.95, 0.5]] };
        var area = new OverlaySpec { Kind = OverlayKind.Area, Color = "#C00000", Stroke = 1, Size = 9, Scale = scale, Strokes = [[0, 0, 1, 0, 1, 1, 0, 0.5]], LabelAt = [0.7, 0.3] };
        byte[] measured = service.Add(service.Add(blank, 0, 0, new(100, 300, 300, 320), distance), 0, 0, new(50, 50, 250, 150), area);
        double[] Numbers(byte[] b) => [.. TakeoffList.Read(Items(b), p => Geo(b, p).Rotation).Select(m => m.Main.Value)];
        double[] before = Numbers(measured);
        Ok("se han medido las dos", before.Length == 2 && Math.Abs(before[0] - 1.8) < 0.01);
        byte[] turned = measured;
        for (int q = 1; q <= 4; q++)
        {
            turned = PageOperations.Rotate(turned, [0], true);
            Is($"con la página girada {q * 90}°, miden lo mismo", string.Join(" ", Numbers(turned).Order().Select(v => v.ToString("0.000"))), string.Join(" ", before.Order().Select(v => v.ToString("0.000"))));
        }
        // Las de antes no lo apuntaban: se sabe por su dibujo.
        foreach (int made in new[] { 0, 1, 2, 3 })
        {
            byte[] sheetThen = blank;
            for (int q = 0; q < made; q++) sheetThen = PageOperations.Rotate(sheetThen, [0], true);
            byte[] old = service.Add(sheetThen, 0, made, made % 2 == 0 ? new(50, 50, 250, 150) : new(50, 50, 150, 250), area);
            old = OverlayService.SetSpecs(old, [.. Items(old).Select(i => (i, i.Spec! with { Turn = null }))]);
            Ok("se ha quitado el apunte", !Encoding.Latin1.GetString(old, old.Length - 3000, 3000).Contains("Turn"));
            double was = Numbers(old)[0];
            for (int q = 1; q < 4; q++) { old = PageOperations.Rotate(old, [0], true); Ok($"una de antes, hecha a {made * 90}° y girada {q * 90}°: {Numbers(old)[0]:0.000} y era {was:0.000}", Math.Abs(Numbers(old)[0] - was) < 0.001 && Math.Abs(was - before[1]) < 0.01); }
        }
        // Volver a dibujarla en la página girada no la mueve de sitio.
        byte[] once = PageOperations.Rotate(measured, [0], true);
        OverlayItem line = Items(once)[0];
        byte[] redone = service.Add(once, 0, 1, line.Bounds, line.Spec! with { Color = "#0000C0", Text = "" }, null, null, line);
        using (PdfiumDocument a = PdfiumDocument.Open(once), b = PdfiumDocument.Open(redone))
        {
            var (x, y) = (a.Render(0, 2), b.Render(0, 2));
            static (int, int, int, int) Box(PageBitmap m) { int l = 9999, t = 9999, r = 0, d = 0; for (int i = 0; i < m.Height; i++) for (int j = 0; j < m.Width; j++) if (m.Bgra[i * m.Stride + j * 4 + 1] < 120 && j < 660 && j > 590) { l = Math.Min(l, j); t = Math.Min(t, i); r = Math.Max(r, j); d = Math.Max(d, i); } return (l, t, r, d); }
            var (p, q) = (Box(x), Box(y));
            Ok($"cambiada de color con la página girada, sigue en su sitio: {p} y {q}", Math.Abs(p.Item1 - q.Item1) <= 2 && Math.Abs(p.Item2 - q.Item2) <= 2 && Math.Abs(p.Item3 - q.Item3) <= 2 && Math.Abs(p.Item4 - q.Item4) <= 2);
        }

        // ───── En otras páginas ─────
        byte[] sheet = new PdfIncrementalPageEditor(PdfDocument.Open(blank)).SetRotation(2, 90).Build();
        sheet = PageOperations.Rotate(PageOperations.Rotate(sheet, [3], true), [3], true);
        sheet = PageOperations.Rotate(sheet, [4], false);
        // La que usa el guion 157: cinco hojas de varios tamaños y giros.
        string sheets = Path.Combine(folder, "..", "app", "pruebas", "hojas.pdf");
        if (Directory.Exists(Path.GetDirectoryName(sheets))) File.WriteAllBytes(sheets, sheet);
        // Verde, con la esquina de arriba a la izquierda en rojo: así se ve si sale tumbada.
        var pixels = new byte[40 * 20 * 4];
        for (int i = 0; i < 800; i++) (pixels[i * 4 + (i % 40 < 10 && i / 40 < 10 ? 0 : 1)], pixels[i * 4 + 3]) = (200, 255);
        PdfImage image = PdfImage.FromRgba(40, 20, pixels);
        var number = new OverlaySpec { Kind = OverlayKind.Number, Text = "F-1", Prefix = "F-", Color = "#C00000", Fill = "#FFFFFF", Size = 14, Group = "g" };
        byte[] marked = service.Add(sheet, 0, 0, new(300, 540, 340, 566), number, null, "Nombre Secreto");
        marked = service.Add(marked, 0, 0, new(300, 500, 380, 540), new OverlaySpec { Kind = OverlayKind.Image, Text = "01/01/2027", Group = "g" }, image, "Nombre Secreto");
        marked = service.Add(marked, 0, 0, new(310, 470, 380, 490), new OverlaySpec { Kind = OverlayKind.Arrow, Color = "#0000C0", Stroke = 2, Strokes = [[0.1, 0.9, 0.9, 0.1]], Group = "g" }, null, "Nombre Secreto");
        IReadOnlyList<OverlayItem> three = Items(marked);
        byte[] repeated = OverlayService.Repeat(marked, three, [0, 1, 2, 3, 4, 9], p => Geo(marked, p), "s1");
        Ok("repetirlo da lo mismo", OverlayService.Repeat(marked, three, [0, 1, 2, 3, 4, 9], p => Geo(marked, p), "s1").AsSpan().SequenceEqual(repeated));
        File.WriteAllBytes(Path.Combine(folder, "repetir.pdf"), repeated);
        IReadOnlyList<OverlayItem> after = Items(repeated);
        Is("tres por página", string.Join(",", after.GroupBy(i => i.PageIndex).Select(g => g.Count())), "3,3,3,3,3");
        Is("cada página, su grupo", after.Select(i => i.Spec!.Group).Distinct().Count(), 5);
        PageBitmap Seen(byte[] b, int p, out (double Left, double Top, double Right, double Bottom) box)
        {
            using PdfiumDocument d = PdfiumDocument.Open(b);
            box = OverlayService.SeenBox([.. Items(b).Where(i => i.PageIndex == p)], d.GetGeometry(p));
            return d.RenderPart(p, 3, (int)Math.Round(box.Left * 3), (int)Math.Round(box.Top * 3), (int)Math.Round((box.Right - box.Left) * 3), (int)Math.Round((box.Bottom - box.Top) * 3));
        }
        static double Differ(PageBitmap a, PageBitmap b)
        {
            if (Math.Abs(a.Width - b.Width) > 1 || Math.Abs(a.Height - b.Height) > 1) return 100;
            int wrong = 0, w = Math.Min(a.Width, b.Width), h = Math.Min(a.Height, b.Height);
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (Math.Abs(a.Bgra[y * a.Stride + x * 4 + 1] - b.Bgra[y * b.Stride + x * 4 + 1]) > 110) wrong++;
            return 100.0 * wrong / (w * h);
        }
        PageBitmap first = Seen(repeated, 0, out var at);
        for (int p = 1; p < 5; p++)
        {
            double off = Differ(first, Seen(repeated, p, out var there));
            Ok($"en la página {p + 1} se ve igual: {off:0.0} % distinto", off < 4);
            var (w, h) = Geo(repeated, p).Displayed;
            // Estaba arriba a la derecha: a la misma distancia de esos dos bordes.
            Ok($"y en el mismo sitio: a {w - there.Right:0.0} y {there.Top:0.0}, y era {400 - at.Right:0.0} y {at.Top:0.0}", Math.Abs(w - there.Right - (400 - at.Right)) < 0.6 && Math.Abs(there.Top - at.Top) < 0.6);
        }
        Is("sin más páginas, no cambia nada", Items(OverlayService.Repeat(marked, three, [0], p => Geo(marked, p), "s")).Count, 3);

        // ───── Mis herramientas ─────
        byte[] kept = KeptMarks.Make(marked, three, Geo(marked, 0));
        Ok($"ocupa poco: {kept.Length}", kept.Length < 400_000);
        Ok("sin el nombre de quien la hizo", Encoding.Latin1.GetString(kept).Contains("Secreto") is false && !Items(kept).Any(i => i.Author.Length > 0));
        var tool = new KeptMark { Name = "Foto", Group = "Obra", Pdf = kept };
        var again = KeptMarks.Parse(KeptMarks.Write([tool, tool with { Look = true }]));
        Is("se guardan y se leen", string.Join(",", again.Select(t => $"{t.Name}/{t.Group}/{t.Look}/{t.Pdf.Length == kept.Length}")), "Foto/Obra/False/True,Foto/Obra/True/True");
        Is("lleva las tres", KeptMarks.Read(again[0]).Items.Count, 3);
        foreach (int p in new[] { 1, 2, 3, 4 })
        {
            byte[] put = KeptMarks.Place(sheet, again[0], p, Geo(sheet, p), 60, 80, "Yo", "z");
            double off = Differ(first, Seen(put, p, out var there));
            Ok($"puesta en la página {p + 1}, se ve igual: {off:0.0} % distinto, en {there.Left:0.0},{there.Top:0.0}", off < 4 && Math.Abs(there.Left - 60) < 0.6 && Math.Abs(there.Top - 80) < 0.6);
            Ok("con el autor de ahora", Items(put).All(i => i.Author == "Yo" && i.Modified is { } when && Math.Abs((DateTimeOffset.Now - when).TotalMinutes) < 5));
        }
        foreach (string junk in new[] { "", "{}", "[1]", "[{\"Name\":null}]", "[{\"Name\":\"x\",\"Group\":\"\",\"Pdf\":\"***\"}]", "[null]" })
            try { Is($"basura «{junk}»", KeptMarks.Parse(Encoding.UTF8.GetBytes(junk)).Count, 0); } catch (InvalidDataException) { all++; }
        try { KeptMarks.Read(new KeptMark { Pdf = blank }); Ok("una sin marcas no vale", false); } catch (InvalidDataException) { all++; }

        // ───── Trazos, puntas, rayados y fichas ─────
        byte[] drawn = new PdfDocumentBuilder().AddBlankPage(420, 560).Build();
        void Put(double x, double y, double w, double h, OverlaySpec spec) => drawn = service.Add(drawn, 0, 0, new(x, y, x + w, y + h), spec);
        LineDash?[] dashes = [null, LineDash.Dashes, LineDash.Dots, LineDash.Axis];
        LineEnd[] ends = Enum.GetValues<LineEnd>();
        for (int i = 0; i < 4; i++) Put(20, 510 - i * 22, 170, 16, new OverlaySpec { Kind = OverlayKind.Line, Stroke = 1 + i * 0.7, Color = "#1473E6", Dash = dashes[i], Strokes = [[0.03, 0.5, 0.97, 0.5]] });
        for (int i = 0; i < ends.Length; i++) Put(220, 510 - i * 22, 170, 16, new OverlaySpec { Kind = OverlayKind.Line, Stroke = 1.5, Color = "#C00000", Tail = ends[i], Head = ends[^(i + 1)], Strokes = [[0.05, 0.5, 0.95, 0.5]] });
        Hatching[] hatches = Enum.GetValues<Hatching>();
        for (int i = 0; i < hatches.Length; i++) Put(20 + i * 78, 330, 68, 50, new OverlaySpec { Kind = i % 2 == 0 ? OverlayKind.Rectangle : OverlayKind.Ellipse, Stroke = 1.5, Color = "#38761D", Hatch = hatches[i], Fill = i == 2 ? "#FFF2A8" : null, Dash = i == 3 ? LineDash.Dashes : null });
        double[] star = [0.1, 0.1, 0.9, 0.15, 0.7, 0.5, 0.95, 0.9, 0.2, 0.85];
        Put(20, 200, 120, 100, new OverlaySpec { Kind = OverlayKind.Cloud, Stroke = 1.5, Color = "#C00000", Strokes = [star], Hatch = Hatching.Rising });
        Put(160, 200, 120, 100, new OverlaySpec { Kind = OverlayKind.Polygon, Stroke = 1.5, Color = "#7030A0", Strokes = [star], Dash = LineDash.Axis });
        Put(300, 200, 100, 100, new OverlaySpec { Kind = OverlayKind.PolyLine, Stroke = 1.5, Color = "#1473E6", Strokes = [star], Dash = LineDash.Dashes, Head = LineEnd.Arrow, Tail = LineEnd.Dot });
        Put(20, 90, 140, 90, new OverlaySpec { Kind = OverlayKind.Area, Stroke = 1, Size = 9, Color = "#C00000", Scale = scale, Fill = "#FFD9B3", Strokes = [[0, 0, 1, 0, 1, 1, 0, 1]], Holes = [[0.6, 0.5, 0.9, 0.5, 0.9, 0.9, 0.6, 0.9]], Hatch = Hatching.Crossed });
        string[] names = ["1", "12", "F-103", "A"];
        for (int i = 0; i < 4; i++)
        {
            var mark = new OverlaySpec { Kind = OverlayKind.Number, Text = names[i], Size = 12, Color = i == 3 ? "#FFFFFF" : "#C00000", Fill = i == 1 ? "#C00000" : i == 3 ? "#1473E6" : "#FFFFFF", Symbol = i == 3 ? OverlayKind.Rectangle : null };
            var (w, h) = service.NumberSize(mark);
            Put(190 + i * 52, 140, w, h, mark);
        }
        drawn = service.Add(drawn, 0, 0, new(190, 80, 270, 80 + 40 * OverlayService.CaptionGrowth("a\nb")), new OverlaySpec { Kind = OverlayKind.Image, Text = "Juan · 01/01/2027 10:42\nplano.pdf" }, image);
        var seal = new OverlaySpec { Kind = OverlayKind.Stamp, Text = "APROBADO\nJuan · 01/01/2027 10:42\nplano-de-planta.pdf", Bold = true, Color = "#C00000" };
        var (sw, sh) = service.StampSize(seal);
        Put(290, 75, sw, sh, seal);
        File.WriteAllBytes(Path.Combine(folder, "trazos.pdf"), drawn);
        using (PdfiumDocument d = PdfiumDocument.Open(drawn))
        {
            PageBitmap m = d.Render(0, 2.4);
            using var shot = SKImage.FromPixelCopy(new SKImageInfo(m.Width, m.Height, SKColorType.Bgra8888, SKAlphaType.Opaque), m.Bgra, m.Stride);
            using var png = shot.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(folder, "trazos.png"), png.ToArray());
        }
        IReadOnlyList<OverlayItem> back = Items(drawn);
        Is("se leen todas con su ficha", back.Count(i => i is { Spec: not null, Foreign: false }), back.Count);
        Is("el trazo vuelve", back[1].Spec!.Dash, LineDash.Dashes);
        Is("el rayado vuelve", back.First(i => i.Spec!.Kind == OverlayKind.Cloud).Spec!.Hatch, Hatching.Rising);
        // Lo que dicen las claves de siempre, para los demás programas: se lee como si no llevara nuestra ficha.
        string[] Look(IEnumerable<OverlaySpec> of) => [.. of.Where(x => x.HasEnds).Select(x => $"{(x.Kind == OverlayKind.PolyLine ? "varias" : "una")} {x.Dash} {x.Ends.Tail} {x.Ends.Head}")];
        string ours = string.Join(" / ", Look(back.Select(i => i.Spec!)));
        byte[] bare = (byte[])drawn.Clone();
        for (int i = 0; i + 10 < bare.Length; i++) if (bare.AsSpan(i, 10).SequenceEqual("/EditorPDF"u8)) bare[i + 1] = (byte)'X';
        IReadOnlyList<OverlayItem> foreign = Items(bare);
        Ok("sin la ficha, son de otro programa", foreign.Count == back.Count && foreign.All(i => i.Foreign));
        // La que solo lleva punta al principio se lee dibujada al revés: es la misma flecha.
        Is("y las líneas se entienden igual", string.Join(" / ", Look(foreign.Select(i => i.Spec).OfType<OverlaySpec>())), ours);
        var (xml, _, _) = CommentExchange.Export(back, "x.pdf");
        Is("y por XFDF, también", string.Join(" / ", Look(CommentExchange.Import(xml).Select(c => c.Spec).OfType<OverlaySpec>())), ours);
        Is("un trazo desconocido no se usa", OverlaySpec.FromJson("{\"Kind\":\"Line\",\"Strokes\":[[0,0,1,1]],\"Dash\":\"Ondas\"}"), null);
        Is("una numerada sin número no vale", OverlaySpec.FromJson("{\"Kind\":\"Number\"}"), null);
        Is("un giro imposible no vale", OverlaySpec.FromJson("{\"Kind\":\"Line\",\"Strokes\":[[0,0,1,1]],\"Turn\":7}"), null);
        Ok("la ficha de siempre no lleva nada nuevo", !new OverlaySpec { Kind = OverlayKind.Line }.ToJson().Contains("Dash") && !new OverlaySpec().ToJson().Contains("Turn"));

        Console.WriteLine(bad == 0 ? $"bien    repetir: {all} comprobaciones" : $"FALLO   repetir: {bad} de {all}");
        return bad == 0 ? 0 : 1;
    }
}

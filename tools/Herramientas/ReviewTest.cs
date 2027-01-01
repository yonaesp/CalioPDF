using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;

/// <summary>Los fallos que encontró la revisión de la 1.5.0 (docs/revision-1.5.0.md) en las marcas y las hojas, con el número de su tabla. Los de las casillas, en tools/Formularios/Review.cs.</summary>
internal static partial class ReviewTest
{
    private static int _bad, _all;
    private static void Is(string what, object? got, object? want) { _all++; if (Equals(got, want)) return; _bad++; Console.WriteLine($"FALLO {what}: «{got}» y se esperaba «{want}»"); }
    private static void Ok(string what, bool good) => Is(what, good, true);
    private static readonly FontResolver Fonts = new(SystemFontIndex.Build());
    private static readonly OverlayService Marks = new(Fonts);

    private static ToolResult Do(string id, byte[] bytes, params string[] values)
    {
        DocumentTool tool = ToolCatalog.Find(id)!;
        Dictionary<string, string> asked = tool.Defaults();
        foreach (string v in values) { string[] kv = v.Split('=', 2); if (!asked.ContainsKey(kv[0])) throw new InvalidOperationException($"{id} no tiene «{kv[0]}»"); asked[kv[0]] = kv[1]; }
        return ToolCatalog.Run(tool, new ToolInput(bytes, "informe.pdf", asked, Fonts));
    }
    private static IReadOnlyList<OverlayItem> Items(byte[] b) => OverlayService.Read(TextEditService.OpenDocument(b));
    private static PageGeometry Geo(byte[] b, int p) { using PdfiumDocument d = PdfiumDocument.Open(b); return d.GetGeometry(p); }
    private static PageBitmap See(byte[] b, int p, double scale = 1) { using PdfiumDocument d = PdfiumDocument.Open(b); return d.Render(p, scale); }
    private static string Measures(byte[] b) { var geometry = new Dictionary<int, int>(); return string.Join(" ", TakeoffList.Read(Items(b), p => geometry.TryGetValue(p, out int r) ? r : geometry[p] = Geo(b, p).Rotation).Select(m => m.Main.Value.ToString("0.000"))); }
    private static byte[] Turned(byte[] b, params int[] quarters) { for (int p = 0; p < quarters.Length; p++) for (int q = 0; q < quarters[p]; q++) b = PageOperations.Rotate(b, [p], true); return b; }
    /// <summary>Una zona dicha como se ve la página, sobre el papel.</summary>
    private static PdfContentBounds Paper(PageGeometry g, double left, double top, double width, double height)
    {
        var (x0, y0) = g.ToUser(left, top, 1); var (x1, y1) = g.ToUser(left + width, top + height, 1);
        return new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
    }
    private static (double L, double T, double R, double B) Seen(PageGeometry g, PdfContentBounds b)
    {
        var (x0, y0) = g.ToDevice(b.Left, b.Bottom, 1); var (x1, y1) = g.ToDevice(b.Right, b.Top, 1);
        return (Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
    }
    /// <summary>Lo distintas que son dos páginas pintadas, de 0 a 255 de media. La segunda se mira en la zona donde tiene que caer la primera.</summary>
    private static double Apart(PageBitmap a, PageBitmap b, double scale = 1, double x = 0, double y = 0)
    {
        double sum = 0; long n = 0;
        for (int i = 2; i < a.Height - 2; i += 2)
            for (int j = 2; j < a.Width - 2; j += 2)
            {
                int u = (int)Math.Round(j * scale + x), v = (int)Math.Round(i * scale + y);
                if (u < 0 || v < 0 || u >= b.Width || v >= b.Height) continue;
                sum += Math.Abs(a.Bgra[i * a.Stride + j * 4 + 1] - b.Bgra[v * b.Stride + u * 4 + 1]); n++;
            }
        return n == 0 ? 255 : sum / n;
    }

    public static int Run(string folder, string? corpus)
    {
        Directory.CreateDirectory(folder);
        void Save(string name, byte[] b) => File.WriteAllBytes(Path.Combine(folder, name + ".pdf"), b);
        var scale = new MeasureScale(0.05, "m", 2);
        // Cuatro páginas, cada una con un giro, con casillas, medidas, una nota con respuesta, un texto y un rayado de los que van sobre el papel.
        var build = new PdfDocumentBuilder();
        for (int p = 0; p < 4; p++) build.AddPage(600, 800, new PdfContentStreamBuilder().SetFillRgb(0.2, 0.4, 0.9).Rectangle(40, 40, 520, 30).Fill().Rectangle(40, 730, 520, 30).Fill());
        byte[] plain = Turned(Striped(build.Build()), 0, 1, 2, 3);
        byte[] full = plain;
        for (int p = 0; p < 4; p++)
        {
            PageGeometry g = Geo(full, p);
            FormField Box(string name, double top, FormKind kind = FormKind.Text) => new() { Name = name + p, Page = p, Kind = kind, Bounds = Paper(g, 100, top, 150, 24), FontSize = 12, Value = kind == FormKind.Text ? "Antes" : "", Border = "#000000", Options = kind == FormKind.Combo ? [("uno", "uno"), ("dos", "dos")] : [] };
            full = FormService.Add(FormService.Add(FormService.Add(full, Box("Texto", 150)), Box("Lista", 190, FormKind.Combo)), Box("Caja", 230, FormKind.Check));
            full = Marks.Add(full, p, g.Rotation, Paper(g, 100, 300, 200, 20), new OverlaySpec { Kind = OverlayKind.Distance, Strokes = [[0, 0.5, 1, 0.5]], Scale = scale, Color = "#C00000", Size = 9 });
            full = Marks.Add(full, p, g.Rotation, Paper(g, 320, 300, 150, 100), new OverlaySpec { Kind = OverlayKind.Area, Strokes = [[0, 0, 1, 0, 1, 1, 0, 0.5]], Scale = scale, Color = "#C00000", Size = 9 });
            full = Marks.Add(full, p, g.Rotation, Paper(g, 100, 450, 200, 40), new OverlaySpec { Kind = OverlayKind.Text, Text = "Una nota escrita", Color = "#000000", Size = 14 });
            full = Marks.Add(full, p, g.Rotation, Paper(g, 400, 450, 20, 20), new OverlaySpec { Kind = OverlayKind.Note, Text = "Mirar esto", Color = "#FFD54A" });
            full = OverlayService.Reply(full, Items(full).Last(), "Visto", "Otra persona");
        }
        full = Zoned(full, 0, [90, 90, 400, 700], 0.05);
        Save("encoger-antes", full);
        string measured = Measures(full);

        // ───── 2. Encoger con todo lo que lleva la página ─────
        byte[] small = Do("encabezado", full, "ac=PRUEBA", "bc=PIE", "encoger=sí").Document!;
        Save("encoger", small);
        IReadOnlyList<FormField> fields = FormService.Read(small);
        Is("2: siguen todas las casillas", fields.Count, 12);
        Is("2: con lo que tenían", string.Join(",", fields.Where(f => f.Kind == FormKind.Text).Select(f => f.Value)), "Antes,Antes,Antes,Antes");
        IReadOnlyList<OverlayItem> then = Items(full), now = Items(small);
        Is("2: y todas las marcas, en su orden", string.Join(",", now.Select(i => $"{i.PageIndex}{i.Spec?.Kind}{i.Replies.Count}{i.Spec?.Text}")), string.Join(",", then.Select(i => $"{i.PageIndex}{i.Spec?.Kind}{i.Replies.Count}{i.Spec?.Text}")));
        Is("2: las medidas dicen lo mismo", Measures(small), measured);
        for (int p = 0; p < 4; p++)
        {
            PageGeometry a = Geo(full, p), b = Geo(small, p);
            Is($"2: el papel y su giro, página {p + 1}", (b.Displayed, b.Rotation), (a.Displayed, a.Rotation));
            double h = a.Displayed.Height, w = a.Displayed.Width, s = PageFit.ScaleOf(TextEditService.OpenDocument(small), PdfAccess.Pages(TextEditService.OpenDocument(small))[p]);
            Ok($"2: se sabe cuánto se ha encogido ({s:0.000})", s is > 0.8 and < 0.97);
            double bottom = 0;
            foreach (var (x, y) in then.Where(i => i.PageIndex == p).Zip(now.Where(i => i.PageIndex == p)))
            {
                var (u, v) = (Seen(a, x.Bounds), Seen(b, y.Bounds));
                bottom = v.B - u.B * s;
                Ok($"2: {x.Spec?.Kind} va con la página {p + 1}", Math.Abs(v.L - (u.L * s + (w - w * s) / 2)) < 0.1 && Math.Abs((v.R - v.L) - (u.R - u.L) * s) < 0.1 && Math.Abs(v.B - u.B * s - bottom) < 0.1);
            }
            foreach (FormField f in FormService.Read(full).Where(f => f.Page == p))
                Ok($"2: la casilla {f.Name}, también", fields.First(x => x.Name == f.Name) is var o && Seen(a, f.Bounds) is var u && Seen(b, o.Bounds) is var v && Math.Abs(v.L - (u.L * s + (w - w * s) / 2)) < 0.1 && Math.Abs(v.B - u.B * s - bottom) < 0.1);
            double apart = Apart(See(full, p), See(small, p), s, (w - w * s) / 2, bottom);
            Ok($"2: se ve igual, más pequeña: página {p + 1}, {apart:0.00}", apart < 3.5);
        }
        byte[] filled = FormService.Fill(small, new Dictionary<string, IReadOnlyList<string>> { ["Texto1"] = ["Después"], ["Lista2"] = ["dos"], ["Caja3"] = ["x"] });
        Is("2: y se siguen rellenando", string.Join(",", new[] { "Texto1", "Lista2", "Caja3" }.Select(n => FormService.Read(filled).First(f => f.Name == n) is var f && f.Kind == FormKind.Check ? f.On.ToString() : f.Value)), "Después,dos,True");
        Is("2: la letra de la casilla va con la página", Math.Round(FormService.Read(small).First(f => f.Name == "Texto0").FontSize / 12, 2), Math.Round(PageFit.ScaleOf(TextEditService.OpenDocument(small), PdfAccess.Pages(TextEditService.OpenDocument(small))[0]), 2));
        PlanScale zones = PlanScale.Read(TextEditService.OpenDocument(small));
        Ok("2: la zona con escala también, y cada punto vale más", zones.Areas.FirstOrDefault(z => z.Zone) is { } zone && Math.Abs(zone.Scale.PerPoint - 0.05 / zones.SizeOf(0)) < 1e-6 && zone.Box.Width < 310);
        // Otro papel: del mismo modo.
        byte[] large = Do("tamaño", full, "papel=A3").Document!;
        Save("papel", large);
        Is("2: al cambiar de papel, las mismas casillas, marcas y medidas", $"{FormService.Read(large).Count} {Items(large).Count} {Measures(large)}", $"12 {then.Count} {measured}");
        Ok("2: y el papel es A3", Enumerable.Range(0, 4).All(p => Geo(large, p).Displayed is var (w, h) && Math.Abs(Math.Max(w, h) - 1190.55) < 1 && Math.Abs(Math.Min(w, h) - 841.89) < 1));
        for (int p = 0; p < 4; p++)
        {
            double s = PageFit.ScaleOf(TextEditService.OpenDocument(large), PdfAccess.Pages(TextEditService.OpenDocument(large))[p]);
            var (w, h) = Geo(full, p).Displayed; var (tw, th) = Geo(large, p).Displayed;
            double apart = Apart(See(full, p), See(large, p), s, (tw - w * s) / 2, (th - h * s) / 2);
            Ok($"2: se ve igual en A3: página {p + 1}, {apart:0.00}", apart < 3.5);
        }

        // ───── 8. Retocar el encabezado no encoge otra vez ─────
        byte[] twice = Do("encabezado", small, "ac=PRUEBA", "bc=PIE", "encoger=sí").Document!;
        for (int p = 0; p < 4; p++) { double apart = Apart(See(small, p), See(twice, p)); Ok($"8: ponerlo dos veces es como ponerlo una: página {p + 1}, {apart:0.00}", apart < 0.6); }
        Is("8: y las medidas, igual", Measures(twice), measured);
        byte[] taller = Do("encabezado", twice, "ac=PRUEBA", "tamaño=30", "encoger=sí").Document!, direct = Do("encabezado", full, "ac=PRUEBA", "tamaño=30", "encoger=sí").Document!;
        for (int p = 0; p < 4; p++) { double apart = Apart(See(direct, p), See(taller, p)); Ok($"8: con otra letra, como si fuera el primero: página {p + 1}, {apart:0.00}", apart < 0.6); }
        byte[] without = Do("quitar-marcas", taller, "cuál=encabezado").Document!;
        for (int p = 0; p < 4; p++) { double apart = Apart(See(full, p), See(without, p)); Ok($"8: al quitarlo, la página vuelve a su tamaño: página {p + 1}, {apart:0.00}", apart < 0.6); }
        Is("8: con todo lo suyo", $"{FormService.Read(without).Count} {Measures(without)}", $"12 {measured}");
        byte[] open = Do("encabezado", small, "ac=PRUEBA", "bc=PIE").Document!, first = Do("encabezado", full, "ac=PRUEBA", "bc=PIE").Document!;
        for (int p = 0; p < 4; p++) { double apart = Apart(See(first, p), See(open, p)); Ok($"8: sin la opción, también vuelve: página {p + 1}, {apart:0.00}", apart < 0.6); }
        byte[] part = Do("encabezado", small, "ac=OTRO", "encoger=sí", "páginas=1").Document!;
        Ok("8: las páginas que se quedan sin encabezado también vuelven", Apart(See(full, 2), See(part, 2)) < 0.6 && Apart(See(full, 0), See(part, 0)) > 0.6);
        byte[] both = Do("encabezado", small, "bi=SEGUNDO", "encoger=sí", "añadir=sí").Document!;
        Ok("8: si se añade otro, el que había se queda", Letters(both, 0).Contains("PRUEBA") && Letters(both, 0).Contains("SEGUNDO"));

        // ───── 4. La hoja nueva va girada de otra manera ─────
        foreach (int a in new[] { 0, 1, 2, 3 })
            foreach (int b in new[] { 0, 1, 2, 3 })
            {
                byte[] old = Turned(Same(), a), fresh = Turned(Same(), b);
                // El mismo dibujo, visto igual: el papel va girado y el dibujo, al revés.
                old = Upright(old, a); fresh = Upright(fresh, b);
                PageGeometry g = Geo(old, 0);
                old = Marks.Add(old, 0, g.Rotation, Paper(g, 150, 200, 100, 12), new OverlaySpec { Kind = OverlayKind.Distance, Strokes = [[0, 0.5, 1, 0.5]], Scale = scale, Color = "#C00000", Size = 9 });
                old = Marks.Add(old, 0, g.Rotation, Paper(g, 150, 300, 200, 80), new OverlaySpec { Kind = OverlayKind.Polygon, Strokes = [[0, 0, 1, 0, 0.5, 1]], Color = "#00A000", Stroke = 2 });
                byte[] made = SheetReplace.Apply(old, fresh, [new SheetSwap(0, 0)], carryMarks: true, keepOld: false, Fonts, CancellationToken.None).Bytes;
                Is($"4: de {a * 90}° a {b * 90}°, la medida dice lo mismo", Measures(made), Measures(old));
                // Al volver a dibujarla no puede cambiar de postura.
                foreach (OverlayItem item in Items(made)) made = Marks.Add(made, 0, Geo(made, 0).Rotation, item.Bounds, item.Spec!, null, null, item);
                double apart = Apart(See(old, 0), See(made, 0));
                Ok($"4: de {a * 90}° a {b * 90}°, se ve igual después de tocarla ({apart:0.00})", apart < 0.8);
            }

        // ───── 5 y 11. Comentarios que van y vienen en páginas giradas ─────
        byte[] marked = plain;
        for (int p = 0; p < 4; p++)
        {
            PageGeometry g = Geo(marked, p);
            (OverlaySpec Spec, double L, double T, double W, double H)[] all =
            [
                (new() { Kind = OverlayKind.Distance, Strokes = [[0, 0.5, 1, 0.5]], Scale = scale, Color = "#C00000", Size = 9 }, 100, 100, 200, 12), (new() { Kind = OverlayKind.Line, Strokes = [[0, 0, 1, 1]], Color = "#0000C0", Stroke = 2 }, 100, 150, 200, 30),
                (new() { Kind = OverlayKind.Polygon, Strokes = [[0, 0, 1, 0, 0.5, 1]], Color = "#00A000", Stroke = 2 }, 350, 100, 150, 60), (new() { Kind = OverlayKind.Ink, Strokes = [[0, 1, 0.3, 0, 1, 0.8]], Color = "#800080", Stroke = 2 }, 350, 200, 150, 50),
                (new() { Kind = OverlayKind.Text, Text = "Derecho", Color = "#000000", Size = 16 }, 100, 220, 150, 30), (new() { Kind = OverlayKind.Rectangle, Color = "#C06000", Stroke = 3 }, 100, 300, 150, 60)
            ];
            foreach (var m in all) marked = Marks.Add(marked, p, g.Rotation, Paper(g, m.L, m.T, m.W, m.H), m.Spec);
        }
        Save("girados", marked);
        var (xml, written, left) = CommentExchange.Export(Items(marked), "girados.pdf");
        Is("5: salen todos", (written, left), (24, 0));
        byte[] brought = CommentExchange.Apply(Marks, plain, CommentExchange.Import(xml)).Document;
        Save("traidos", brought);
        Is("5: las medidas dicen lo mismo en la otra copia", Measures(brought), Measures(marked));
        // Sin nuestra ficha, como los leería otro programa o los habría hecho él.
        byte[] foreign = Bare(marked);
        Is("11: son de otro programa", Items(foreign).All(i => i.Foreign), true);
        byte[] touched = foreign;
        foreach (OverlayItem item in Items(foreign).Where(i => i.Spec is { Kind: OverlayKind.Line or OverlayKind.Polygon or OverlayKind.Ink }).ToArray())
            touched = Marks.Add(touched, item.PageIndex, Geo(touched, item.PageIndex).Rotation, item.Bounds, item.Spec!, null, null, item);
        for (int p = 0; p < 4; p++)
        {
            double a = Apart(See(marked, p), See(brought, p)), b = Apart(See(marked, p), See(touched, p));
            Ok($"5: la página {p + 1} se ve igual en la otra copia ({a:0.00})", a < 0.5);
            Ok($"11: al tocar lo de otro programa, la página {p + 1} se ve igual ({b:0.00})", b < 0.5);
        }

        Boxes(folder);
        Frames(folder);
        if (corpus is not null) Corpus(corpus);
        Console.WriteLine($"{(_bad == 0 ? "bien    " : "FALLO   ")}revision: {_all} comprobaciones, {_bad} fallos");
        return _bad == 0 ? 0 : 1;
    }

    private static string Letters(byte[] b, int page) { using PdfiumDocument d = PdfiumDocument.Open(b); return string.Concat(d.GetText(page).Letters.Select(l => l.Text)).Replace(" ", ""); }

    /// <summary>Páginas de verdad, encogidas y devueltas a su tamaño: se ven como antes y conservan sus casillas.</summary>
    private static void Corpus(string folder)
    {
        int seen = 0;
        foreach (string file in Directory.GetFiles(folder, "*.pdf").Order())
        {
            byte[] bytes = File.ReadAllBytes(file);
            string name = Path.GetFileName(file);
            try
            {
                using (DocumentSession s = DocumentSession.Open(file)) { if (!s.CanModify) continue; bytes = s.Bytes; }
                int count = Geometry(bytes);
                var places = new Dictionary<int, PageFit.Placing>();
                for (int p = 0; p < Math.Min(count, 3); p++) if (Geo(bytes, p).Displayed is var (w, h) && w > 100 && h > 100) { places[p] = new(0.9, w * 0.05, h * 0.05, w, h); }
                byte[] small = PageFit.MakeRoom(bytes, places), back = PageFit.Restore(small);
                int before = FormService.Read(bytes).Count, after = FormService.Read(small).Count;
                Ok($"{name}: {before} casillas y quedan {after}", before == after);
                Is($"{name}: marcas", Items(small).Count, Items(bytes).Count);
                foreach (int p in places.Keys)
                {
                    PageBitmap was = See(bytes, p);
                    double apart = Apart(was, See(back, p));
                    Ok($"{name}, página {p + 1}: vuelve a verse igual ({apart:0.00})", apart < 1.5);
                    var (w, h) = Geo(bytes, p).Displayed;
                    double less = Apart(was, See(small, p), 0.9, w * 0.05, h * 0.05);
                    Ok($"{name}, página {p + 1}: encogida, se ve igual ({less:0.00})", less < 14);
                }
                seen++;
            }
            catch (Exception e) when (e is NotSupportedException or InvalidDataException or FormatException or UnauthorizedAccessException or ToolError) { Console.WriteLine($"   {name}: {Reason.Of(e)}"); }
        }
        Console.WriteLine($"   {seen} PDF de verdad");
    }
    private static int Geometry(byte[] b) { using PdfiumDocument d = PdfiumDocument.Open(b); return d.PageCount; }

    /// <summary>Un dibujo que no se parece a sí mismo girado.</summary>
    private static byte[] Same() => new PdfDocumentBuilder().AddPage(500, 500, new PdfContentStreamBuilder().SetFillRgb(0.1, 0.1, 0.1).Rectangle(30, 30, 300, 12).Fill().Rectangle(30, 30, 12, 200).Fill().Rectangle(380, 400, 60, 40).Fill().Rectangle(200, 120, 40, 25).Fill().Rectangle(60, 440, 120, 10).Fill()).Build();

    /// <summary>El contenido girado al revés que el papel, para que se vea derecho.</summary>
    private static byte[] Upright(byte[] b, int quarters)
    {
        if (quarters == 0) return b;
        Affine back = Spun(quarters).Inverse();
        PdfDocument document = TextEditService.OpenDocument(b);
        PageNode page = PdfAccess.Pages(document)[0];
        var update = new PdfIncrementalUpdateBuilder(document);
        PdfObject start = update.AddObject(PdfAccess.Deflate(System.Text.Encoding.ASCII.GetBytes(FormattableString.Invariant($"{back.A:0} {back.B:0} {back.C:0} {back.D:0} {back.E:0} {back.F:0} cm\n"))));
        update.ReplaceObject(page.Reference.ObjectNumber, PdfAccess.With(page.Dictionary, ("Contents", new PdfArray([start, .. PdfAccess.Get(document, page.Dictionary, "Contents") is PdfArray a ? a : new PdfArray([page.Dictionary[PdfAccess.N("Contents")]])]))));
        return update.Build();
    }

    private static Affine Spun(int quarters) => quarters switch { 1 => new(0, -1, 1, 0, 0, 500), 2 => new(-1, 0, 0, -1, 500, 500), _ => new(0, 1, -1, 0, 500, 0) };

    /// <summary>Cada página, con un degradado de los que van sobre el papel.</summary>
    private static byte[] Striped(byte[] b)
    {
        PdfDocument document = TextEditService.OpenDocument(b);
        var update = new PdfIncrementalUpdateBuilder(document);
        PdfObject fade = PdfAccess.Dict(("PatternType", new PdfInteger(2)), ("Shading", PdfAccess.Dict(("ShadingType", new PdfInteger(2)), ("ColorSpace", PdfAccess.N("DeviceRGB")), ("Coords", PdfAccess.Numbers(50, 0, 550, 0)),
            ("Function", PdfAccess.Dict(("FunctionType", new PdfInteger(2)), ("Domain", PdfAccess.Numbers(0, 1)), ("C0", PdfAccess.Numbers(1, 0, 0)), ("C1", PdfAccess.Numbers(0, 1, 0)), ("N", new PdfInteger(1)))))));
        foreach (PageNode page in PdfAccess.Pages(document))
        {
            PdfObject draw = update.AddObject(PdfAccess.Deflate("\n/Pattern cs /Fade scn 50 620 500 60 re f\n"u8));
            update.ReplaceObject(page.Reference.ObjectNumber, PdfAccess.With(page.Dictionary, ("Resources", PdfAccess.With(page.Resources, ("Pattern", PdfAccess.Dict(("Fade", fade))))), ("Contents", new PdfArray([page.Dictionary[PdfAccess.N("Contents")], draw]))));
        }
        return update.Build();
    }

    private static byte[] Zoned(byte[] b, int page, double[] box, double perPoint)
    {
        PdfDocument document = TextEditService.OpenDocument(b);
        PageNode node = PdfAccess.Pages(document)[page];
        var update = new PdfIncrementalUpdateBuilder(document);
        PdfObject unit = PdfAccess.Dict(("U", PdfAccess.Text("m")), ("C", new PdfReal(perPoint)), ("D", new PdfInteger(100)));
        update.ReplaceObject(node.Reference.ObjectNumber, PdfAccess.With(node.Dictionary, ("VP", new PdfArray([PdfAccess.Dict(("Type", PdfAccess.N("Viewport")), ("BBox", PdfAccess.Numbers(box)), ("Measure", PdfAccess.Dict(("Type", PdfAccess.N("Measure")), ("Subtype", PdfAccess.N("RL")), ("X", new PdfArray([unit])))))]))));
        return update.Build();
    }

    /// <summary>Las mismas anotaciones sin nuestra ficha.</summary>
    private static byte[] Bare(byte[] b)
    {
        PdfDocument document = TextEditService.OpenDocument(b);
        var update = new PdfIncrementalUpdateBuilder(document);
        foreach (OverlayItem item in OverlayService.Read(document)) update.ReplaceObject(item.ObjectNumber, PdfAccess.With((PdfDictionary)PdfAccess.Resolve(document, new PdfIndirectReference(item.ObjectNumber, 0)), ("EditorPDF", null)));
        return update.Build();
    }
}

internal static partial class ReviewTest
{
    private static byte[] Form(params (string Name, string Value, FormKind Kind)[] boxes)
    {
        byte[] b = new PdfDocumentBuilder().AddPage(600, 800, new PdfContentStreamBuilder().Rectangle(40, 40, 520, 30).Fill()).AddPage(600, 800, new PdfContentStreamBuilder().Rectangle(40, 40, 520, 90).Fill()).Build();
        double top = 700;
        foreach (var (name, value, kind) in boxes) b = FormService.Add(b, new FormField { Name = name, Page = 0, Kind = kind, Bounds = new(100, top -= 40, 300, top + 24), FontSize = 12, Value = value, Border = "#000000" });
        return b;
    }

    /// <summary>12. Lo escrito en las casillas de una hoja que se sustituye.</summary>
    private static void Boxes(string folder)
    {
        byte[] old = Form(("Obra", "Casa Norte", FormKind.Text), ("Visado", "", FormKind.Check), ("Solo antes", "Se pierde", FormKind.Text), ("Vacía", "", FormKind.Text), ("Fecha", "1-1-2027", FormKind.Text));
        old = FormService.Fill(old, new Dictionary<string, IReadOnlyList<string>> { ["Visado"] = ["x"] });
        byte[] fresh = Form(("Obra", "", FormKind.Text), ("Visado", "", FormKind.Check), ("Fecha", "2-2-2027", FormKind.Text), ("Nueva", "", FormKind.Text));
        foreach (bool keep in new[] { false, true })
        {
            SheetReplacement made = SheetReplace.Apply(old, fresh, [new SheetSwap(0, 0)], carryMarks: true, keepOld: keep, Fonts, CancellationToken.None);
            File.WriteAllBytes(Path.Combine(folder, $"casillas-{keep}.pdf"), made.Bytes);
            IReadOnlyList<FormField> now = FormService.Read(made.Bytes);
            Is($"12: la hoja nueva, con lo escrito ({keep})", string.Join(",", now.Where(f => f.Page == 0).Select(f => $"{f.Name}={(f.Kind == FormKind.Check ? f.On : f.Value)}")), "Obra=Casa Norte,Visado=True,Fecha=2-2-2027,Nueva=");
            Is($"12: lo que no tiene sitio se dice ({keep})", $"{made.Boxes!.Filled} {string.Join(",", made.Boxes.Lost)} {string.Join(",", made.Boxes.Kept)}", "2 Solo antes Fecha");
            Is($"12: la antigua, como estaba y sin poder escribir ({keep})", string.Join(",", now.Where(f => f.Page == 2).Select(f => $"{f.Name}={(f.Kind == FormKind.Check ? f.On : f.Value)}{(f.Fillable ? " se escribe" : "")}")),
                keep ? "Obra (anulada)=Casa Norte,Visado (anulada)=True,Solo antes (anulada)=Se pierde,Vacía (anulada)=,Fecha (anulada)=1-1-2027" : "");
        }
        // Un total de otra página, que suma lo de la hoja que se cambia.
        byte[] summed = Form(("Precio", "", FormKind.Text), ("Otro", "", FormKind.Text));
        summed = FormService.Add(summed, new FormField { Name = "Total", Page = 1, Kind = FormKind.Text, Bounds = new(100, 500, 300, 524), FontSize = 12 });
        foreach (string name in new[] { "Precio", "Otro" }) summed = FormService.SetScripts(summed, name, new FormScripts(FormFormat.Number, 3));
        summed = FormService.SetScripts(summed, "Total", new FormScripts(FormFormat.Number, 3, FormTotal.Sum) { Of = ["Precio", "Otro"] });
        byte[] next = summed;
        summed = FormService.Fill(FormService.Fill(summed, "Precio", "2,625"), "Otro", "10");
        foreach (bool keep in new[] { false, true })
        {
            byte[] made = SheetReplace.Apply(summed, next, [new SheetSwap(0, 0)], carryMarks: true, keepOld: keep, Fonts, CancellationToken.None).Bytes;
            string Of(string name) => FormService.Read(made).First(f => f.Name == name).Value;
            Is($"12: los números pasan como estaban ({keep})", $"{FormService.StoredNumber(Of("Precio"))} {FormService.StoredNumber(Of("Total"))}", $"{2.625} {12.625}");
            made = FormService.Fill(made, "Otro", "20");
            Is($"12: y el total sigue a la hoja nueva ({keep})", FormService.StoredNumber(Of("Total")), 22.625);
            if (keep) Is("12: la anulada no cambia", FormService.StoredNumber(Of("Otro (anulada)")), 10.0);
        }
        // Un mismo campo en todas las hojas: la que se cambia trae el suyo, y se queda con lo escrito.
        byte[] every = FormService.Fill(FormService.Repeat(Form(("Obra", "", FormKind.Text)), "Obra", 0, [(1, new PdfContentBounds(100, 660, 300, 684))], together: true), "Obra", "Casa Sur");
        SheetReplacement mixed = SheetReplace.Apply(every, Form(("Obra", "", FormKind.Text)), [new SheetSwap(0, 0)], carryMarks: true, keepOld: false, Fonts, CancellationToken.None);
        Is("12: el que está en todas las hojas", string.Join(",", FormService.Read(mixed.Bytes).Select(f => f.Value)) + mixed.Boxes!.Filled, "Casa Sur,Casa Sur1");
    }

    /// <summary>9. Cambiar solo el marco de un enlace no le cambia adónde lleva.</summary>
    private static void Frames(string folder)
    {
        byte[] b = new PdfDocumentBuilder().AddBlankPage(300, 300).AddBlankPage(300, 300).Build();
        b = Links.Add(b, 0, new(20, 240, 120, 270), new LinkGoal(Page: 1), new LinkLook());
        PdfDocument d = TextEditService.OpenDocument(b);
        PageNode[] pages = [.. PdfAccess.Pages(d)];
        var update = new PdfIncrementalUpdateBuilder(d);
        var note = (PdfIndirectReference)((PdfArray)PdfAccess.Get(d, pages[0].Dictionary, "Annots")!)[0];
        // A un punto de la página y con su propio zoom, como los hace Acrobat.
        PdfObject jump = PdfAccess.Dict(("S", PdfAccess.N("GoTo")), ("D", new PdfArray([pages[1].Reference, PdfAccess.N("XYZ"), new PdfInteger(10), new PdfInteger(77), new PdfInteger(2)])));
        update.ReplaceObject(note.ObjectNumber, PdfAccess.With((PdfDictionary)PdfAccess.Resolve(d, note), ("Dest", null), ("A", jump), ("Contents", PdfAccess.Text("Ver el detalle"))));
        b = update.Build();
        File.WriteAllBytes(Path.Combine(folder, "enlace.pdf"), b);
        string Goes(byte[] x) { PdfDocument y = TextEditService.OpenDocument(x); var a = (PdfDictionary)PdfAccess.Resolve(y, note); return $"{string.Join(" ", ((PdfArray)PdfAccess.Get(y, (PdfDictionary)PdfAccess.Get(y, a, "A")!, "D")!).Skip(2).Select(n => ((PdfInteger)n).Value))} {PdfAccess.ReadText(PdfAccess.Get(y, a, "Contents"))}"; }
        byte[] framed = Links.Change(b, 0, 0, null, new LinkLook(LinkFrame.Box, "#FF0000", 2));
        Is("9: sigue llevando al mismo punto, y se llama igual", Goes(framed), "10 77 2 Ver el detalle");
        Is("9: y con su marco", Links.LookOf(TextEditService.OpenDocument(framed), 0, 0), new LinkLook(LinkFrame.Box, "#FF0000", 2));
        byte[] note2 = Marks.Add(new PdfDocumentBuilder().AddBlankPage(300, 300).Build(), 0, 0, new(20, 20, 60, 60), new OverlaySpec { Kind = OverlayKind.Rectangle, Color = "#000000" });
        bool refused = false;
        try { Links.Change(note2, 0, 0, null, new LinkLook()); } catch (NotSupportedException) { refused = true; }
        Is("9: lo que no es un enlace no se toca", refused, true);
    }
}

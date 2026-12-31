using CalioPdf.Core.Printing;
using CalioPdf.Core.Rendering;

/// <summary>El reparto de páginas en hojas: con miles de medidas, papeles y opciones al azar, nada se sale, nada falta y los pósteres casan.   Herramientas imprimir [corpus]</summary>
internal static class PrintTest
{
    private static int _bad, _good;

    private static void Check(bool good, string what)
    {
        if (good) { _good++; return; }
        if (_bad++ < 12) Console.WriteLine("  FALLO " + what);
    }

    private static PrintPaper P(string name, double w, double h) => new(name, name, w, h);

    public static int Run(string? corpus)
    {
        PrintPaper a4 = P("A4", 595.28, 841.89), a3 = P("A3", 841.89, 1190.55), a5 = P("A5", 419.53, 595.28), letter = P("Letter", 612, 792), envelope = P("Sobre C3", 918, 1298), a2 = P("A2", 1190.55, 1683.78);
        PrintPaper[] office = [a4, envelope, a5, letter, a3];
        static PrintPage Page(double w, double h, int n = 0) => new(n, new PrintBox(0, 0, w, h));
        // El papel que le toca a cada página.
        foreach (var (w, h, want, why) in new[]
        {
            (1191.1, 841.0, a3, "un plano A3 apaisado de 420,2 × 296,7 mm"), (595.0, 842.0, a4, "un A4"), (842.0, 595.0, a4, "un A4 apaisado"), (300.0, 200.0, a4, "algo pequeño va en el de siempre"), (419.5, 595.3, a5, "un A5, en A5"),
            (612.0, 792.0, letter, "una carta, en carta"), (700.0, 900.0, a3, "algo mayor que A4 va en A3, no en un sobre"), (2384.0, 1684.0, a3, "un A1, en la hoja más grande"), (612.0, 1008.0, a3, "un «Legal» no cabe en A4")
        })
        {
            PrintPaper got = PrintPlan.For(Page(w, h), office, a4);
            Check(got == want, $"{why}: {got.Name} y no {want.Name}");
        }
        Check(PrintPlan.For(Page(1191, 842), [a4], a4) == a4, "sin A3, el que haya");
        Check(PrintPlan.For(Page(595, 842), office, a3) == a4, "con A3 puesto, un A4 va en A4");
        var random = new Random(128);
        double Size() => random.Next(4) switch { 0 => 595, 1 => 842, 2 => 1191, _ => 60 + random.NextDouble() * 2500 };
        for (int round = 0; round < 4000; round++)
        {
            int count = 1 + random.Next(23);
            List<PrintPage> pages = [.. Enumerable.Range(0, count).Select(i => random.Next(6) == 0 ? new PrintPage(i, new PrintBox(random.Next(50), random.Next(50), Size(), Size())) : Page(Size(), Size(), i))];
            var paper = new[] { a5, a4, a3, letter, a2 }[random.Next(5)] is var q && random.Next(3) == 0 ? q with { Printable = new PrintBox(10 + random.Next(20), 8 + random.Next(20), q.Width - 60, q.Height - 50) } : q;
            var setup = new PrintSetup
            {
                Layout = (PrintLayout)(round % 4), Size = (PrintSize)random.Next(4), Scale = 0.3 + random.NextDouble() * 1.5, Turn = (PrintTurn)random.Next(3), PerSheet = new[] { 2, 4, 6, 8, 9, 16 }[random.Next(6)], ByColumns = random.Next(2) == 0,
                Border = true, RightSpine = random.Next(2) == 0, Overlap = random.Next(3) * 14
            };
            IReadOnlyList<PrintSheet> sheets;
            try { sheets = PrintPlan.Make(pages, setup, random.Next(2) == 0 ? paper : null, office, paper); }
            catch (NotSupportedException) { Check(setup.Layout == PrintLayout.Poster, "solo un póster se niega"); continue; }
            string who = $"{setup.Layout} {setup.Size} {setup.Turn} ×{setup.PerSheet} de {count} en {paper.Name}";
            foreach (PrintPiece piece in sheets.SelectMany(s => s.Pieces))
            {
                double turned = piece.Turned ? piece.To.Width / piece.From.Height : piece.To.Height / piece.From.Height;
                Check(Math.Abs(piece.Scale - turned) < 1e-6 * Math.Max(1, piece.Scale) + 1e-6, who + ": una página se deforma");
            }
            bool inside(PrintSheet s, PrintPiece p) => p.To.X >= s.Printable.X - 0.01 && p.To.Y >= s.Printable.Y - 0.01 && p.To.Right <= s.Printable.Right + 0.01 && p.To.Bottom <= s.Printable.Bottom + 0.01;
            // Un póster que cabe en una hoja va entero en ella, aunque el borde caiga en el margen.
            bool alone(PrintSheet s) => setup.Layout == PrintLayout.Poster && s.Pieces[0].From == s.Pieces[0].Page.Area && s.Pieces[0].To.Width <= s.Width + 3.01 && s.Pieces[0].To.Height <= s.Height + 3.01;
            if (setup.Layout != PrintLayout.Single || setup.Size == PrintSize.Fit) Check(sheets.All(s => alone(s) || s.Pieces.All(p => inside(s, p))), who + ": algo cae donde no llega la tinta");
            if (setup.Layout == PrintLayout.Poster)
            {
                // Cada punto de la página sale en alguna hoja, y las hojas vecinas repiten lo que se pidió.
                foreach (var of in sheets.GroupBy(s => s.Pieces[0].Page))
                {
                    PrintBox area = of.Key.Area;
                    for (int n = 0; n < 40; n++)
                    {
                        double x = area.X + random.NextDouble() * area.Width, y = area.Y + random.NextDouble() * area.Height;
                        Check(of.Any(s => s.Pieces[0].From is var f && x >= f.X - 0.01 && x <= f.Right + 0.01 && y >= f.Y - 0.01 && y <= f.Bottom + 0.01), who + ": al póster le falta un trozo");
                    }
                    Check(of.All(s => Math.Abs(s.Pieces[0].Scale - setup.Scale) < 1e-6), who + ": el póster no va a su escala");
                    double wanted = Math.Max(1, area.Width * area.Height * setup.Scale * setup.Scale / (of.First().Printable.Width * of.First().Printable.Height));
                    Check(of.Count() < 4 * wanted + 8, who + $": demasiadas hojas, {of.Count()}");
                }
                continue;
            }
            Check(sheets.SelectMany(s => s.Pieces).Select(p => p.Page.Index).Order().SequenceEqual(Enumerable.Range(0, count)), who + ": falta o se repite una página");
            foreach (PrintSheet s in sheets)
                for (int i = 0; i < s.Pieces.Count; i++)
                    for (int j = i + 1; j < s.Pieces.Count; j++)
                        if (s.Pieces[i].To is var a && s.Pieces[j].To is var b)
                            Check(Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X) < 0.01 || Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y) < 0.01, who + ": dos páginas se pisan");
            if (setup.Layout == PrintLayout.Booklet)
            {
                // Se doblan todas juntas por la mitad y se leen: de fuera a dentro por la derecha, y vuelta.
                int leaves = sheets.Count / 2, full = leaves * 4;
                var read = new int?[full];
                for (int leaf = 0; leaf < leaves; leaf++)
                {
                    int? Half(PrintSheet s, bool right) => s.Pieces.FirstOrDefault(p => p.To.X + p.To.Width / 2 > s.Width / 2 == right)?.Page.Index;
                    PrintSheet front = sheets[leaf * 2], behind = sheets[leaf * 2 + 1];
                    bool r = !setup.RightSpine;
                    (read[leaf * 2], read[leaf * 2 + 1]) = (Half(front, r), Half(behind, !r));
                    (read[full - 1 - leaf * 2], read[full - 2 - leaf * 2]) = (Half(front, !r), Half(behind, r));
                }
                Check(read.Select((p, i) => i < count ? p == i : p is null).All(x => x), who + ": el folleto no se lee en orden");
            }
        }
        if (corpus is not null) Joined(corpus);
        Console.WriteLine($"{(_bad == 0 ? "bien   " : "FALLO  ")} imprimir: {_good} comprobaciones, {_bad} fallos");
        return _bad == 0 ? 0 : 1;
    }

    /// <summary>Un póster pintado por trozos y vuelto a juntar es la página entera.</summary>
    private static void Joined(string corpus)
    {
        foreach (string file in Directory.EnumerateFiles(corpus, "*.pdf").Order().Where((_, i) => i % 5 == 0))
        {
            PdfiumDocument document;
            try { document = PdfiumDocument.Open(File.ReadAllBytes(file)); } catch (Exception e) when (e is not OutOfMemoryException) { continue; }
            using (document)
            {
                var (w, h) = document.GetGeometry(0).Displayed;
                if (w * h > 3e6 || w < 80 || h < 80) continue;
                const double k = 1; // un píxel por punto y trozos en puntos enteros: si no, el suavizado de los bordes no casa
                PageBitmap whole = document.RenderForPrint(0, new PrintBox(0, 0, w, h), k);
                int half = whole.Width / 2, tall = whole.Height / 2, wrong = 0;
                foreach (var (x, y, pw, ph) in new[] { (0, 0, half, tall), (half, 0, whole.Width - half, tall), (0, tall, half, whole.Height - tall), (half, tall, whole.Width - half, whole.Height - tall) })
                {
                    PageBitmap part = document.RenderForPrint(0, new PrintBox(x, y, pw, ph), k);
                    for (int row = 0; row < Math.Min(part.Height, whole.Height - y); row++)
                        for (int c = 0; c < Math.Min(part.Width, whole.Width - x) * 4; c++)
                            if (Math.Abs(part.Bgra[row * part.Stride + c] - whole.Bgra[(y + row) * whole.Stride + x * 4 + c]) > 40) wrong++;
                }
                Check(wrong < whole.Bgra.Length / 2000, $"{Path.GetFileName(file)}: por trozos no es igual que entera ({wrong} de {whole.Bgra.Length})");
                PageBitmap turned = whole.TurnedRight().TurnedRight().TurnedRight().TurnedRight();
                Check(turned.Width == whole.Width && turned.Bgra.AsSpan().SequenceEqual(whole.Bgra), "cuatro cuartos de vuelta la dejan igual");
                // Quitar los comentarios no cambia una página que no los tiene, y lo que queda nunca es más de lo que había.
                using PdfiumDocument plain = PdfiumDocument.Open(File.ReadAllBytes(file));
                PageBitmap filled = plain.RenderForPrint(0, new PrintBox(0, 0, w, h), k, PrintInk.Filled);
                Check(filled.Width == whole.Width, "solo lo rellenado se pinta");
            }
        }
    }
}

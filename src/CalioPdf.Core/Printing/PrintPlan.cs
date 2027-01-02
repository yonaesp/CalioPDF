namespace CalioPdf.Core.Printing;

public enum PrintLayout { Single, Several, Booklet, Poster }
public enum PrintSize { Fit, Shrink, Actual, Custom }
public enum PrintTurn { Auto, Portrait, Landscape }
public enum PrintSides { One, LongEdge, ShortEdge }
public enum PrintHalf { Both, Front, Back }
/// <summary>Qué se imprime de la página: todo; todo menos los comentarios; o solo las casillas y lo añadido encima, para un impreso que ya está en papel.</summary>
public enum PrintInk { All, NoRemarks, Filled }

/// <summary>Lo que el propio PDF pide para imprimirse: sin escalar (lo llevan muchos planos), por dos caras o tantas copias.</summary>
public sealed record PrintWishes(bool ActualSize, PrintSides? Sides, int Copies);

/// <summary>Una zona en puntos, con la <c>y</c> hacia abajo.</summary>
public readonly record struct PrintBox(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public PrintBox Inset(double by) => new(X + by, Y + by, Math.Max(1, Width - 2 * by), Math.Max(1, Height - 2 * by));
    /// <summary>La misma zona con la hoja apaisada: el borde de arriba pasa a ser el de la izquierda.</summary>
    public PrintBox Turned => new(Y, X, Height, Width);
}

/// <summary>Un papel de la impresora, en puntos y en vertical. <see cref="Id"/> es como lo llama ella.</summary>
public sealed record PrintPaper(string Id, string Name, double Width, double Height)
{
    /// <summary>Hasta dónde llega la tinta, con la hoja en vertical. Si la impresora no lo dice, unos 4 mm menos por cada lado.</summary>
    public PrintBox Printable { get; init; } = new PrintBox(0, 0, Width, Height).Inset(12);
}

/// <summary>Una página que se imprime: entera, o solo una parte. En puntos, tal como se ve.</summary>
public sealed record PrintPage(int Index, PrintBox Area);

/// <summary>Un trozo de página puesto en la hoja. <see cref="Turned"/>: girado un cuarto de vuelta a la derecha.</summary>
public sealed record PrintPiece(PrintPage Page, PrintBox From, PrintBox To, bool Turned = false)
{
    /// <summary>A qué tamaño sale: 1 es el suyo.</summary>
    public double Scale => (Turned ? To.Height : To.Width) / From.Width;
}

/// <summary>Una cara de una hoja, con lo que lleva. <see cref="Lines"/>: marcos y marcas de corte (x1, y1, x2, y2).</summary>
public sealed record PrintSheet(PrintPaper Paper, bool Landscape, IReadOnlyList<PrintPiece> Pieces)
{
    public double Width => Landscape ? Paper.Height : Paper.Width;
    public double Height => Landscape ? Paper.Width : Paper.Height;
    public PrintBox Printable => Landscape ? Paper.Printable.Turned : Paper.Printable;
    public IReadOnlyList<(double X1, double Y1, double X2, double Y2)> Lines { get; init; } = [];
    public string? Label { get; init; }
}

public sealed record PrintSetup
{
    public PrintLayout Layout { get; init; }
    public PrintSize Size { get; init; }
    /// <summary>Con <see cref="PrintSize.Custom"/> y en un póster: 1 es el tamaño de la página.</summary>
    public double Scale { get; init; } = 1;
    public PrintTurn Turn { get; init; }
    public int PerSheet { get; init; } = 2;
    /// <summary>De arriba abajo y luego a la derecha; si no, por filas.</summary>
    public bool ByColumns { get; init; }
    public bool Border { get; init; }
    /// <summary>El folleto se abre al revés: el lomo, a la derecha.</summary>
    public bool RightSpine { get; init; }
    public PrintHalf Half { get; init; }
    /// <summary>Lo que se repite de una hoja a la siguiente en un póster, en puntos.</summary>
    public double Overlap { get; init; } = 14.17;
    public bool Marks { get; init; } = true;
}

/// <summary>Qué va en cada hoja y dónde. No sabe de impresoras ni de ventanas: lo usan la vista previa, Windows y Linux, y así lo que se enseña es lo que sale.</summary>
public static class PrintPlan
{
    /// <summary>De más hojas que estas no se hace un póster: sería un descuido.</summary>
    public const int MostTiles = 400;

    /// <summary>Las caras como las llama Windows (System.Drawing.Printing.Duplex): una, 1; por el borde largo, 2 (Vertical); por el corto, 3 (Horizontal). Aquí y no al imprimir, para probarlo sin Windows.</summary>
    public static int WindowsSides(PrintSides sides) => sides switch { PrintSides.LongEdge => 2, PrintSides.ShortEdge => 3, _ => 1 };

    /// <param name="paper">El papel elegido, o nada para que lo decida el tamaño de cada página.</param>
    public static IReadOnlyList<PrintSheet> Make(IReadOnlyList<PrintPage> pages, PrintSetup setup, PrintPaper? paper, IReadOnlyList<PrintPaper> papers, PrintPaper usual) => setup.Layout switch
    {
        PrintLayout.Several => Several(pages, setup, paper ?? usual),
        PrintLayout.Booklet => Booklet(pages, setup, paper ?? usual),
        PrintLayout.Poster => Posters(pages, setup, paper ?? usual),
        _ => [.. pages.Select(p => Single(p, setup, paper ?? For(p, papers, usual)))]
    };

    private static List<PrintSheet> Posters(IReadOnlyList<PrintPage> pages, PrintSetup setup, PrintPaper paper)
    {
        var all = new List<PrintSheet>();
        foreach (PrintPage page in pages)
        {
            all.AddRange(Poster(page, setup, paper));
            // Cada página tiene su tope; entre todas, también.
            if (all.Count > 10 * MostTiles) throw new NotSupportedException(T($"el póster saldría en {all.Count} hojas. Baja la escala."));
        }
        return all;
    }

    private static readonly (double W, double H)[] Known = [(595.28, 841.89), (612, 792), (612, 1008), (841.89, 1190.55), (792, 1224), (1190.55, 1683.78), (1683.78, 2383.94), (2383.94, 3370.39)];

    /// <summary>El papel que le va a una página: el de siempre si cabe en él; si no, el de su medida, y si tampoco lo hay, el más pequeño en el que quepa entera o, si no cabe en ninguno, el más grande.</summary>
    public static PrintPaper For(PrintPage page, IReadOnlyList<PrintPaper> papers, PrintPaper usual)
    {
        const double slack = 10; // 3,5 mm: un A3 hecho en un programa de planos mide 420,2 × 296,7
        double w = Math.Min(page.Area.Width, page.Area.Height), h = Math.Max(page.Area.Width, page.Area.Height);
        static (double W, double H) Up(PrintPaper p) => (Math.Min(p.Width, p.Height), Math.Max(p.Width, p.Height));
        bool Same(PrintPaper p) => Up(p) is var u && Math.Abs(u.W - w) <= slack && Math.Abs(u.H - h) <= slack;
        bool Holds(PrintPaper p) => Up(p) is var u && u.W >= w - slack && u.H >= h - slack;
        if (Same(usual)) return usual;
        if (papers.Where(Same).OrderBy(p => p.Width > p.Height).ThenBy(p => p.Name.Length).FirstOrDefault() is { } same) return same;
        if (Holds(usual)) return usual;
        // Ni sobres, ni fichas, ni rollos: solo las hojas corrientes.
        var sheets = papers.Append(usual).Where(p => Up(p) is var u && Known.Any(k => Math.Abs(u.W - k.W) < 4 && Math.Abs(u.H - k.H) < 4)).OrderBy(p => p.Width * p.Height).ThenBy(p => p.Width > p.Height).ToList();
        return sheets.FirstOrDefault(Holds) ?? sheets.LastOrDefault() ?? usual;
    }

    private static bool Wide(PrintTurn turn, bool auto) => turn == PrintTurn.Auto ? auto : turn == PrintTurn.Landscape;

    private static PrintSheet Single(PrintPage page, PrintSetup setup, PrintPaper paper)
    {
        var sheet = new PrintSheet(paper, Wide(setup.Turn, page.Area.Width > page.Area.Height != paper.Width > paper.Height), []);
        double fit = Math.Min(sheet.Printable.Width / page.Area.Width, sheet.Printable.Height / page.Area.Height);
        // Una página del tamaño de la hoja no se reduce por los márgenes de la impresora: lo que se pierde es blanco.
        bool holds = page.Area.Width <= sheet.Width + 3 && page.Area.Height <= sheet.Height + 3;
        double scale = setup.Size switch { PrintSize.Fit => fit, PrintSize.Shrink => holds ? 1 : fit, PrintSize.Actual => 1, _ => setup.Scale };
        PrintBox room = setup.Size == PrintSize.Fit || setup.Size == PrintSize.Shrink && !holds ? sheet.Printable : new(0, 0, sheet.Width, sheet.Height);
        return sheet with { Pieces = [new(page, page.Area, Center(room, page.Area.Width * scale, page.Area.Height * scale))] };
    }

    private static PrintBox Center(PrintBox room, double w, double h) => new(room.X + (room.Width - w) / 2, room.Y + (room.Height - h) / 2, w, h);

    /// <summary>La página, lo más grande que quepa en ese hueco; girada solo si así sale bastante mayor.</summary>
    private static PrintPiece Into(PrintPage page, PrintBox room, bool mayTurn)
    {
        double w = page.Area.Width, h = page.Area.Height, straight = Math.Min(room.Width / w, room.Height / h), turned = Math.Min(room.Width / h, room.Height / w);
        return mayTurn && turned > straight * 1.1 ? new(page, page.Area, Center(room, h * turned, w * turned), true) : new(page, page.Area, Center(room, w * straight, h * straight));
    }

    /// <summary>Cuántas columnas y filas, con la hoja en vertical o apaisada: lo que deje más grandes las páginas.</summary>
    internal static (int Columns, int Rows, bool Landscape) Grid(PrintPage typical, PrintSetup setup, PrintPaper paper)
    {
        int n = Math.Clamp(setup.PerSheet, 2, 36);
        int large = Enumerable.Range(1, n).First(c => c * c >= n && n % c == 0 || c == n), small = n / large;
        var best = (Columns: large, Rows: small, Landscape: false);
        double most = -1;
        foreach (bool landscape in setup.Turn == PrintTurn.Auto ? [false, true] : new[] { setup.Turn == PrintTurn.Landscape })
            foreach (var (c, r) in new[] { (large, small), (small, large) })
            {
                PrintBox room = new PrintSheet(paper, landscape, []).Printable;
                double scale = Math.Min(room.Width / c / typical.Area.Width, room.Height / r / typical.Area.Height);
                if (scale > most * 1.0001) (best, most) = ((c, r, landscape), scale);
            }
        return best;
    }

    private static List<PrintSheet> Several(IReadOnlyList<PrintPage> pages, PrintSetup setup, PrintPaper paper)
    {
        // La forma de la mayoría decide el reparto.
        PrintPage typical = pages.GroupBy(p => p.Area.Width > p.Area.Height).OrderByDescending(g => g.Count()).First().First();
        var (columns, rows, landscape) = Grid(typical, setup, paper);
        var sheets = new List<PrintSheet>();
        foreach (PrintPage[] group in pages.Chunk(columns * rows))
        {
            var sheet = new PrintSheet(paper, landscape, []);
            double w = sheet.Printable.Width / columns, h = sheet.Printable.Height / rows;
            var pieces = group.Select((page, i) =>
            {
                var (c, r) = setup.ByColumns ? (i / rows, i % rows) : (i % columns, i / columns);
                return Into(page, new PrintBox(sheet.Printable.X + c * w, sheet.Printable.Y + r * h, w, h).Inset(4), mayTurn: true);
            }).ToList();
            sheets.Add(sheet with { Pieces = pieces, Lines = setup.Border ? [.. pieces.SelectMany(p => Frame(p.To))] : [] });
        }
        return sheets;
    }

    private static IEnumerable<(double, double, double, double)> Frame(PrintBox b) =>
        [(b.X, b.Y, b.Right, b.Y), (b.Right, b.Y, b.Right, b.Bottom), (b.Right, b.Bottom, b.X, b.Bottom), (b.X, b.Bottom, b.X, b.Y)];

    /// <summary>Dos páginas por cara, en el orden que queda bien al doblar todas las hojas juntas por la mitad.</summary>
    private static List<PrintSheet> Booklet(IReadOnlyList<PrintPage> pages, PrintSetup setup, PrintPaper paper)
    {
        int full = (pages.Count + 3) / 4 * 4;
        var sheets = new List<PrintSheet>();
        for (int side = 0; side < full / 2; side++)
        {
            if (setup.Half == PrintHalf.Front && side % 2 == 1 || setup.Half == PrintHalf.Back && side % 2 == 0) continue;
            // Por delante, la última y la primera; por detrás, la segunda y la penúltima.
            int outer = full - 1 - side, inner = side;
            var (left, right) = side % 2 == 0 != setup.RightSpine ? (outer, inner) : (inner, outer);
            var sheet = new PrintSheet(paper, paper.Width < paper.Height, []);
            double half = sheet.Width / 2;
            PrintBox p = sheet.Printable;
            // El lomo no necesita margen: ahí la impresora llega.
            var rooms = new[] { new PrintBox(p.X, p.Y, half - p.X, p.Height), new PrintBox(half, p.Y, p.Right - half, p.Height) };
            var pieces = new List<PrintPiece>();
            foreach (var (n, room) in new[] { (left, rooms[0]), (right, rooms[1]) })
                if (n < pages.Count) pieces.Add(Into(pages[n], room, mayTurn: false));
            sheets.Add(sheet with { Pieces = pieces, Lines = setup.Border ? [.. pieces.SelectMany(x => Frame(x.To))] : [] });
        }
        return sheets;
    }

    /// <summary>Una página en varias hojas, para pegarlas. Se elige la orientación que gasta menos.</summary>
    private static IEnumerable<PrintSheet> Poster(PrintPage page, PrintSetup setup, PrintPaper paper)
    {
        double w = page.Area.Width * setup.Scale, h = page.Area.Height * setup.Scale;
        (bool Landscape, int Columns, int Rows) Tiles(bool landscape)
        {
            PrintBox room = new PrintSheet(paper, landscape, []).Printable;
            double lap = Lap(room);
            static int Count(double size, double room, double lap) => size <= room + 0.5 ? 1 : (int)Math.Ceiling((size - lap - 0.5) / (room - lap));
            return (landscape, Count(w, room.Width, lap), Count(h, room.Height, lap));
        }
        // Lo que cabe en una hoja no se trocea, aunque el borde caiga en el margen de la impresora.
        foreach (bool wide_ in new[] { Wide(setup.Turn, w > h), !Wide(setup.Turn, w > h) })
            if ((setup.Turn == PrintTurn.Auto || wide_ == (setup.Turn == PrintTurn.Landscape)) && new PrintSheet(paper, wide_, []) is var one && w <= one.Width + 3 && h <= one.Height + 3)
            {
                yield return one with { Pieces = [new(page, page.Area, Center(new(0, 0, one.Width, one.Height), w, h))] };
                yield break;
            }
        double Lap(PrintBox room) => Math.Clamp(setup.Overlap, 0, Math.Min(room.Width, room.Height) / 3);
        var (up, wide) = (Tiles(false), Tiles(true));
        var best = Wide(setup.Turn, wide.Columns * wide.Rows < up.Columns * up.Rows || wide.Columns * wide.Rows == up.Columns * up.Rows && w > h) ? wide : up;
        if ((long)best.Columns * best.Rows > MostTiles) throw new NotSupportedException(T($"el póster saldría en {best.Columns * (long)best.Rows} hojas. Baja la escala."));
        var blank = new PrintSheet(paper, best.Landscape, []);
        PrintBox p = blank.Printable;
        double over = Lap(p), stepX = p.Width - over, stepY = p.Height - over;
        // El blanco que sobra, repartido a los dos lados del conjunto.
        double offX = (best.Columns * stepX + over - w) / 2, offY = (best.Rows * stepY + over - h) / 2;
        for (int r = 0; r < best.Rows; r++)
            for (int c = 0; c < best.Columns; c++)
            {
                double x0 = Math.Max(0, c * stepX - offX), x1 = Math.Min(w, c * stepX - offX + p.Width), y0 = Math.Max(0, r * stepY - offY), y1 = Math.Min(h, r * stepY - offY + p.Height);
                var from = new PrintBox(page.Area.X + x0 / setup.Scale, page.Area.Y + y0 / setup.Scale, (x1 - x0) / setup.Scale, (y1 - y0) / setup.Scale);
                var to = new PrintBox(p.X + x0 - (c * stepX - offX), p.Y + y0 - (r * stepY - offY), x1 - x0, y1 - y0);
                bool several = best.Columns * best.Rows > 1;
                yield return blank with
                {
                    Pieces = [new(page, from, to)], Lines = several && setup.Marks ? [.. Cuts(p, over, c, r, best.Columns, best.Rows)] : [],
                    Label = several && setup.Marks ? T($"Página {page.Index + 1} · fila {r + 1}, columna {c + 1}") : null
                };
            }
    }

    /// <summary>Por dónde se corta o se pega: en mitad de lo que se repite, y solo por los lados con otra hoja.</summary>
    private static IEnumerable<(double, double, double, double)> Cuts(PrintBox p, double over, int c, int r, int columns, int rows)
    {
        const double length = 12;
        foreach (double x in new[] { c > 0 ? p.X + over / 2 : -1, c < columns - 1 ? p.Right - over / 2 : -1 })
            if (x >= 0) { yield return (x, p.Y, x, p.Y + length); yield return (x, p.Bottom - length, x, p.Bottom); }
        foreach (double y in new[] { r > 0 ? p.Y + over / 2 : -1, r < rows - 1 ? p.Bottom - over / 2 : -1 })
            if (y >= 0) { yield return (p.X, y, p.X + length, y); yield return (p.Right - length, y, p.Right, y); }
    }
}

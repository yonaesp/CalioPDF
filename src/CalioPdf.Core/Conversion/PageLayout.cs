using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Documents;
using SkiaSharp;

namespace CalioPdf.Core.Conversion;

/// <summary>Un trozo de texto con la misma letra.</summary>
public sealed record FlowRun(string Text, string Family, double Size, bool Bold, bool Italic, string Color)
{
    /// <summary>El color que tiene detrás, si no es el del papel.</summary>
    public string? Back { get; init; }
}

/// <summary>Lo que hay en una página, en el orden en que se lee. Las cajas, en puntos desde la esquina inferior izquierda visible.</summary>
public abstract record FlowItem(PdfContentBounds Box);
public sealed record FlowText(PdfContentBounds Box, IReadOnlyList<FlowRun> Runs, TextAlign Align, bool Justified, int Lines, double Leading) : FlowItem(Box)
{
    /// <summary>El número o el punto de una lista («1.», «•»), que va aparte del texto, y a qué distancia empieza este.</summary>
    public string? Mark { get; init; }
    public double Hang { get; init; }
    public bool Bullet => Mark is { Length: 1 } m && !char.IsLetterOrDigit(m[0]);
    public string Text => string.Concat(Runs.Select(r => r.Text));
    /// <summary>Con su marca delante, para los formatos sin listas.</summary>
    public string Whole => Mark is null ? Text : $"{Mark} {Text}";
    public double Size => Runs.Count == 0 ? 11 : Runs.Count == 1 ? Runs[0].Size : Runs.GroupBy(r => r.Size).MaxBy(g => g.Sum(r => r.Text.Length))!.Key;
}
public sealed record FlowImage(PdfContentBounds Box, byte[] Data, bool Jpeg) : FlowItem(Box);
/// <summary>Varios textos en la misma línea, cada uno en su sitio (tabuladores).</summary>
public sealed record FlowLine(PdfContentBounds Box, IReadOnlyList<FlowText> Parts) : FlowItem(Box);
public sealed record FlowCell(int Row, int Column, int RowSpan, int ColumnSpan, IReadOnlyList<FlowItem> Items, string? Fill);
public enum TableLines { None, Across, Grid }
/// <summary>Una tabla: con rayas, o sin ellas si solo sirve para poner columnas de texto una al lado de otra.</summary>
public sealed record FlowTable(PdfContentBounds Box, IReadOnlyList<double> Columns, IReadOnlyList<double> Rows, IReadOnlyList<FlowCell> Cells, TableLines Lines, string Color = "A6A6A6") : FlowItem(Box)
{
    public bool Ruled => Lines != TableLines.None;
}
/// <summary>Una raya de lado a lado.</summary>
public sealed record FlowRule(PdfContentBounds Box) : FlowItem(Box);

public sealed record FlowPage(int Index, double Width, double Height, IReadOnlyList<FlowItem> Items)
{
    /// <summary>Las rayas cortas (un hueco para escribir, un subrayado): en un texto que fluye estorban, y donde cada cosa va en su sitio hacen falta.</summary>
    public IReadOnlyList<FlowRule> Dashes { get; init; } = [];
}

/// <summary>Entiende la página para convertirla: párrafos, columnas, tablas, imágenes y dibujos. Es la base de Word, Excel, PowerPoint, HTML…</summary>
public static partial class PageLayout
{
    public static FlowPage Read(PdfDocument document, PdfiumDocument render, int page, CancellationToken cancel = default)
    {
        PageGeometry g = render.GetGeometry(page);
        var picture = new Lazy<PageBitmap>(() => render.Render(page, 200 / 72.0, annotations: false));
        PageBitmap Picture() => picture.Value;
        var items = new List<FlowItem>();
        var (across, down, color, boxes, dyed) = PageRules.Visible(render, page);
        // Con fondos o fotos hay que mirar la página pintada, y eso tarda: se pinta mientras se lee el texto. Un texto negro sobre blanco no la necesita.
        if (dyed && g.Rotation == 0) Task.Run(() => picture.Value).ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        List<FlowText> texts = Texts(document, render, page, g, Picture, dyed && g.Rotation == 0, across.ConvertAll(a => (a.X0 - g.CropLeft, a.X1 - g.CropLeft, a.Y - g.CropBottom)));
        cancel.ThrowIfCancellationRequested();
        List<FlowImage> images = Images(render, page, g, texts, Picture);
        for (int i = 0; i < images.Count; i++)
        {
            FlowText[] over = [.. texts.Where(t => Covered(t.Box, images[i].Box) > 0.7)];
            if (over.Length == 0 || g.Rotation != 0) continue;
            images[i] = new FlowImage(images[i].Box, Png(Picture().Crop(images[i].Box.Left / g.Width, 1 - images[i].Box.Top / g.Height, images[i].Box.Right / g.Width, 1 - images[i].Box.Bottom / g.Height)), false);
            texts.RemoveAll(over.Contains);
        }
        // Una foto dentro de una tabla o de un recuadro va en su celda.
        IEnumerable<FlowItem> Photos(PdfContentBounds cell)
        {
            foreach (FlowImage i in images.ToArray())
                if ((i.Box.Left + i.Box.Right) / 2 is var x && (i.Box.Top + i.Box.Bottom) / 2 is var y && x > cell.Left && x < cell.Right && y > cell.Bottom && y < cell.Top && i.Box.Width < cell.Width * 1.05 && i.Box.Height < cell.Height * 1.05) { images.Remove(i); yield return i; }
        }
        cancel.ThrowIfCancellationRequested();
        List<FlowTable> tables = Tables(across, down, texts, g, Picture, color, Photos);
        tables.AddRange(Zebra(boxes.Where(b => b.Fill is not null).Select(b => new PdfContentBounds(b.Box.Left - g.CropLeft, b.Box.Bottom - g.CropBottom, b.Box.Right - g.CropLeft, b.Box.Top - g.CropBottom)), texts, tables, g, Picture, color, Photos));
        // Un recuadro con fondo o con marco y texto dentro (un aviso, un trozo de código): una tabla de una celda.
        foreach (var (at, fill, framed) in boxes.OrderByDescending(b => b.Box.Width * b.Box.Height))
        {
            var box = new PdfContentBounds(at.Left - g.CropLeft, at.Bottom - g.CropBottom, at.Right - g.CropLeft, at.Top - g.CropBottom);
            if (g.Rotation != 0 || box.Height > g.Height * 0.6 || fill is null && !framed || tables.Any(t => Covered(box, t.Box) > 0.01 || Covered(t.Box, box) > 0.01)) continue;
            FlowText[] inside = [.. texts.Where(t => Covered(t.Box, box) > 0.9)];
            if (inside.Length == 0 || inside.Length == 1 && inside[0].Lines == 1 && box.Width < 90 || texts.Any(t => Covered(t.Box, box) is > 0.05 and <= 0.9)) continue;
            string? paper = Paper(Picture(), box, g);
            tables.Add(new FlowTable(box, [box.Left, box.Right], [box.Top, box.Bottom], [new FlowCell(0, 0, 1, 1, Order([.. inside.Select(t => Plain(t, paper)), .. Photos(box)], 1), paper)], framed ? TableLines.Grid : TableLines.None, color));
        }
        cancel.ThrowIfCancellationRequested();
        bool Taken(PdfContentBounds b) => tables.Any(t => Covered(b, t.Box) > 0.6);
        items.AddRange(tables);
        items.AddRange(images);
        items.AddRange(texts.Where(t => !Taken(t.Box)));
        var dashes = new List<FlowRule>();
        foreach (var (x0, x1, y) in across)
        {
            var box = new PdfContentBounds(x0 - g.CropLeft, y - g.CropBottom - 0.5, x1 - g.CropLeft, y - g.CropBottom + 0.5);
            if (x1 - x0 <= g.Width * 0.35) { if (x1 - x0 > 3 && dashes.Count < 2000 && !tables.Any(t => Covered(box, t.Box with { Bottom = t.Box.Bottom - 1, Top = t.Box.Top + 1 }) > 0.5) && !images.Any(i => Covered(box, i.Box) > 0.5)) dashes.Add(new FlowRule(box)); continue; }
            if (!tables.Any(t => box.Bottom > t.Box.Bottom - 3 && box.Top < t.Box.Top + 3) && !items.OfType<FlowImage>().Any(i => Covered(box, i.Box) > 0.5)) items.Add(new FlowRule(box));
        }
        return new FlowPage(page, g.Width, g.Height, Order(items, 0)) { Dashes = dashes };
    }

    private static double Covered(PdfContentBounds a, PdfContentBounds by)
    {
        double w = Math.Min(a.Right, by.Right) - Math.Max(a.Left, by.Left), h = Math.Min(a.Top, by.Top) - Math.Max(a.Bottom, by.Bottom);
        return w <= 0 || h <= 0 ? 0 : w * h / Math.Max(0.01, a.Width * a.Height);
    }

    private static PdfContentBounds Union(IEnumerable<PdfContentBounds> boxes)
    {
        PdfContentBounds[] all = [.. boxes];
        return new(all.Min(b => b.Left), all.Min(b => b.Bottom), all.Max(b => b.Right), all.Max(b => b.Top));
    }

    // ───────────────────────── Texto ─────────────────────────

    /// <summary>El texto de la página. Si el motor no entiende sus letras, lo lee PDFium: sin saber qué fuente es, pero sin perder nada.</summary>
    internal static IReadOnlyList<EditableBlock> Blocks(PdfDocument document, PdfiumDocument render, int page)
    {
        IReadOnlyList<EditableBlock> known = [];
        try { known = TextEditService.GetBlocks(document, page); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { }
        if (known.Count > 0) return known;
        PageGeometry g = render.GetGeometry(page);
        var blocks = new List<EditableBlock>();
        var words = new List<WordBox>();
        var word = new List<PageLetter>();
        foreach (PageLetter l in render.GetText(page).Letters)
        {
            if (l.Text is "\r" or "\n") { Line(); continue; }
            if (string.IsNullOrWhiteSpace(l.Text)) { Word(); continue; }
            if (!l.HasBox) continue;
            double tall = l.Top - l.Bottom;
            if (word.Count > 0 && (Math.Abs(word[^1].Bottom - l.Bottom) > tall * 0.6 || l.Left < word[^1].Left - tall)) Line();
            else if (word.Count > 0 && l.Left - word[^1].Right > tall * 0.18) Word();
            // Un hueco de columna.
            if (word.Count == 0 && words.Count > 0 && (l.Left - g.CropLeft - words[^1].Bounds.Right > tall * 1.3 || l.Left - g.CropLeft < words[^1].Bounds.Left)) Line();
            word.Add(l);
        }
        Line();
        return blocks;

        void Word()
        {
            if (word.Count == 0) return;
            var box = new PdfContentBounds(word.Min(l => l.Left) - g.CropLeft, word.Min(l => l.Bottom) - g.CropBottom, word.Max(l => l.Right) - g.CropLeft, word.Max(l => l.Top) - g.CropBottom);
            words.Add(new WordBox(string.Concat(word.Select(l => l.Text)), box, words.Count, "", Math.Max(1, box.Height / 1.18)));
            word.Clear();
        }

        void Line()
        {
            Word();
            if (words.Count == 0) return;
            PdfContentBounds box = Union(words.Select(w => w.Bounds));
            blocks.Add(new EditableBlock(page, box, [new TextRow(box, string.Join(" ", words.Select(w => w.Text)), "", words.Max(w => w.Size)) { Words = [.. words] }], null));
            words.Clear();
        }
    }

    private static List<FlowText> Texts(PdfDocument document, PdfiumDocument render, int page, PageGeometry g, Func<PageBitmap> picture, bool dyed, List<(double X0, double X1, double Y)> across)
    {
        IReadOnlyList<EditableBlock> blocks = Blocks(document, render, page);
        ILookup<int, (double X, double Y, string Color, double Baseline)> colors = render.GetTextColors(page).ToLookup(c => (int)Math.Floor((c.Y - g.CropBottom) / 8));
        string ColorAt(WordBox w)
        {
            double x0 = w.Bounds.Left + g.CropLeft - 0.5, x1 = w.Bounds.Right + g.CropLeft + 0.5, y0 = w.Bounds.Bottom, y1 = w.Bounds.Top;
            for (int row = (int)Math.Floor(y0 / 8); row <= (int)Math.Floor(y1 / 8); row++)
                foreach (var c in colors[row]) if (c.X >= x0 && c.X <= x1 && c.Y - g.CropBottom >= y0 - 2 && c.Y - g.CropBottom <= y1 + 2) return c.Color;
            return "000000";
        }
        var texts = new List<FlowText>();
        // Los números y los puntos de una lista son un texto aparte, a veces todos juntos en un bloque: se reparten entre sus párrafos.
        List<TextRow> marks = [.. blocks.Where(b => b.Rows.All(r => MarkText().IsMatch(r.Text.Trim()))).SelectMany(b => b.Rows)];
        TextRow? MarkOf(TextRow r) => marks.Where(m => m != r && Math.Abs(m.Bounds.Bottom + m.Bounds.Top - r.Bounds.Bottom - r.Bounds.Top) < r.FontSize * 1.1 && m.Bounds.Right < r.Bounds.Left + 1 && r.Bounds.Left - m.Bounds.Right < 36).MaxBy(m => m.Bounds.Right);
        var used = new HashSet<TextRow>();
        HashSet<string> heavy = g.Rotation != 0 ? [] : [.. blocks.SelectMany(b => b.Rows).SelectMany(r => r.Words).Where(w => w.Font.Length > 0 && FontResolver.IsGeneric(w.Font)).GroupBy(w => w.Font).Where(f => Heavy(picture(), [.. f.Take(200)], g)).Select(f => f.Key)];
        foreach (EditableBlock whole in blocks)
        {
            if (whole.Rows.All(marks.Contains)) continue;
            bool code = FontNames.LooksMono(FontNames.Parse(whole.Rows[0].FontName).FamilyKey);
            var piece = new List<TextRow>();
            TextRow? mark = null;
            foreach (TextRow row in whole.Rows)
            {
                TextRow? own = MarkOf(row) is { } m && used.Add(m) ? m : null;
                if (piece.Count > 0 && (own is not null || code)) { Piece(whole, piece, mark); piece = []; mark = null; }
                if (piece.Count == 0) mark = own;
                piece.Add(row);
            }
            Piece(whole, piece, mark);
        }
        foreach (TextRow m in marks.Where(m => !used.Contains(m))) Piece(new EditableBlock(page, m.Bounds, [m], null), [m], null);
        return Paragraphs(texts, across);

        void Piece(EditableBlock whole, List<TextRow> rows, TextRow? mark)
        {
            EditableBlock block = rows.Count == whole.Rows.Count ? whole : whole with { Rows = rows, Bounds = Union(rows.Select(r => r.Bounds)) };
            var runs = new List<FlowRun>();
            for (int i = 0; i < block.Rows.Count; i++)
            {
                TextRow row = block.Rows[i];
                // Hay PDF que llaman igual a la normal y a la negrita: entonces decide cada línea.
                bool dark = g.Rotation == 0 && FontResolver.IsGeneric(row.FontName) && Heavy(picture(), [.. row.Words], g);
                if (row.Words.Count == 0) { if (row.Text.Trim().Length > 0) Add(row.Text.Trim(), row.FontName, row.FontSize, "000000", null, dark, i > 0); continue; }
                for (int w = 0; w < row.Words.Count; w++)
                {
                    WordBox word = row.Words[w];
                    Add(Spaced(word), word.Font.Length > 0 ? word.Font : row.FontName, word.Size > 0 ? word.Size : row.FontSize, ColorAt(word), dyed ? Behind(picture(), word.Bounds, g) : null, dark, i > 0 || w > 0, i > 0 && w == 0);
                }
            }
            if (runs.Count == 0) return;
            double leading = block.Rows.Count > 1 ? (block.Rows[0].Bounds.Bottom - block.Rows[^1].Bounds.Bottom) / (block.Rows.Count - 1) : 0;
            (TextAlign align, bool justified) = Alignment(block);
            var made = new FlowText(block.Bounds, runs, align, justified, block.Rows.Count, leading);
            if (mark is not null) made = made with { Box = made.Box with { Left = mark.Bounds.Left }, Align = TextAlign.Left, Mark = mark.Text.Trim(), Hang = block.Bounds.Left - mark.Bounds.Left };
            else if (Bullet(made.Text)) made = made with { Mark = made.Text[..1], Hang = rows.Count > 1 && rows[1].Bounds.Left - rows[0].Bounds.Left is > 2 and < 40 and var step ? step : made.Size, Runs = WordWriter.Unmarked(runs) };
            texts.Add(made);

            void Add(string text, string font, double size, string color, string? back, bool dark, bool apart, bool newLine = false)
            {
                ParsedFontName f = FontNames.Parse(font);
                bool bold = f.Bold || heavy.Contains(font) || dark;
                size = Math.Round(size * 2) / 2;
                string family = f.Family.Length > 0 && !FontResolver.IsGeneric(font) ? f.Family : "Arial";
                bool broken = newLine && runs.Count > 0 && runs[^1].Text is var t && t.Length > 1 && t[^1] == '-' && char.IsLetter(t[^2]) && char.IsLower(text[0]);
                if (broken) runs[^1] = runs[^1] with { Text = runs[^1].Text[..^1] };
                string part = (apart && !broken && runs.Count > 0 ? " " : "") + text;
                if (runs.Count > 0 && runs[^1] is var last && last.Family == family && last.Size == size && last.Bold == bold && last.Italic == f.Italic && last.Color == color && last.Back == back)
                    runs[^1] = last with { Text = last.Text + part };
                else runs.Add(new FlowRun(part, family, size, bold, f.Italic, color) { Back = back });
            }
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(\(?\d{1,3}(\.\d{1,2}){0,3}[.)º]?|\(?[a-zA-Z][.)]|[ivxIVX]{1,5}[.)]|[•◦▪■□●○–—·✓➢►▸\-\uF000-\uF0FF])$")]
    private static partial System.Text.RegularExpressions.Regex MarkText();

    /// <summary>El motor pega dos palabras si el hueco es pequeño («dediciembre»): se separan donde una letra se aparta mucho más que las demás.</summary>
    private static string Spaced(WordBox w)
    {
        if (w.Gaps.Count != w.Text.Length - 1 || w.Text.Length < 3 || w.Size <= 0) return w.Text;
        double usual = w.Gaps.Order().ElementAt(w.Gaps.Count / 2), least = Math.Max(0.16 * w.Size, usual + 0.12 * w.Size);
        var text = new System.Text.StringBuilder().Append(w.Text[0]);
        for (int i = 1; i < w.Text.Length; i++) { if (w.Gaps[i - 1] > least) text.Append(' '); text.Append(w.Text[i]); }
        return text.ToString();
    }

    /// <summary>Si una letra cuyo nombre no dice nada («CIDFont+F1») es negrita: por lo gruesos que son sus trazos en la página pintada.</summary>
    private static bool Heavy(PageBitmap p, WordBox[] words, PageGeometry g)
    {
        double k = p.Width / g.Width;
        var wide = new List<double>();
        foreach (WordBox w in words)
        {
            double em = w.Size * k;
            if (em < 14) continue;
            int x0 = Math.Max(0, (int)(w.Bounds.Left * k) - 1), x1 = Math.Min(p.Width - 1, (int)(w.Bounds.Right * k) + 1);
            // A media altura de las minúsculas casi todo son palos verticales.
            foreach (double up in new[] { 0.2, 0.3 })
            {
                int y = (int)((g.Height - w.Bounds.Bottom - w.Size * up) * k);
                if (y < 0 || y >= p.Height) continue;
                double run = 0;
                for (int x = x0; x <= x1; x++)
                {
                    int at = y * p.Stride + 4 * x;
                    double ink = 1 - (p.Bgra[at] * 0.114 + p.Bgra[at + 1] * 0.587 + p.Bgra[at + 2] * 0.299) / 255;
                    if (ink > 0.15) run += ink;
                    else { if (run > 0.5) wide.Add(run / em); run = 0; }
                }
            }
        }
        if (wide.Count < 8) return false;
        wide.Sort();
        return wide[wide.Count * 2 / 5] > 0.115;
    }

    /// <summary>El color que hay detrás de una palabra, si no es blanco: el que más se repite dentro de su caja.</summary>
    private static string? Behind(PageBitmap p, PdfContentBounds b, PageGeometry g)
    {
        if (g.Rotation != 0) return null;
        double k = p.Width / g.Width;
        int x0 = Math.Max(0, (int)((b.Left - 1) * k)), x1 = Math.Min(p.Width - 1, (int)((b.Right + 1) * k)), y0 = Math.Max(0, (int)((g.Height - b.Top - 1) * k)), y1 = Math.Min(p.Height - 1, (int)((g.Height - b.Bottom + 1) * k));
        var seen = new Dictionary<int, int>();
        // Con el borde de la caja basta: por ahí casi no pasa tinta.
        for (int x = x0; x <= x1; x++) { Count(x, y0); Count(x, y1); }
        for (int y = y0; y <= y1; y++) { Count(x0, y); Count(x1, y); }
        if (seen.Count == 0) return null;
        int rgb = seen.MaxBy(s => s.Value).Key;
        return seen[rgb] * 2 < 2 * (x1 - x0 + y1 - y0) || (rgb >> 16) > 247 && (rgb >> 8 & 255) > 247 && (rgb & 255) > 247 ? null : rgb.ToString("X6");
        void Count(int x, int y) { int at = y * p.Stride + 4 * x, c = p.Bgra[at + 2] << 16 | p.Bgra[at + 1] << 8 | p.Bgra[at]; seen[c] = seen.GetValueOrDefault(c) + 1; }
    }

    private static (TextAlign, bool) Alignment(EditableBlock block)
    {
        if (block.Rows.Count < 2) return (block.Align, false);
        double size = Math.Max(1, block.FontSize);
        double Spread(Func<TextRow, double> of, int skip) => block.Rows.SkipLast(skip).Max(of) - block.Rows.SkipLast(skip).Min(of);
        bool left = Spread(r => r.Bounds.Left, 0) < size * 0.35, right = block.Rows.Count > 2 && Spread(r => r.Bounds.Right, 1) < size * 0.35;
        if (left) return (TextAlign.Left, right);
        if (Spread(r => (r.Bounds.Left + r.Bounds.Right) / 2, 0) < size * 0.5) return (TextAlign.Center, false);
        return (Spread(r => r.Bounds.Right, 0) < size * 0.35 ? TextAlign.Right : TextAlign.Left, false);
    }

    /// <summary>Junta en un párrafo las líneas sueltas que claramente siguen: misma letra, mismo margen y la anterior llega hasta el borde.</summary>
    private static List<FlowText> Paragraphs(List<FlowText> texts, List<(double X0, double X1, double Y)> across)
    {
        // Una página con decenas de miles de textos sueltos es un plano, o algo peor: no hay párrafos que juntar.
        if (texts.Count > 8000) return [.. texts];
        var joined = new List<FlowText>();
        // Con una raya en medio son dos filas de una tabla.
        bool Apart(FlowText p, FlowText t) => across.Any(a => a.X0 < t.Box.Right && a.X1 > t.Box.Left && a.Y > (t.Box.Top + t.Box.Bottom) / 2 && a.Y < (p.Box.Top + p.Box.Bottom) / 2 && a.Y < p.Box.Bottom + 3 && a.Y > t.Box.Top - 3);
        foreach (FlowText t in texts.OrderByDescending(t => t.Box.Top))
        {
            bool centered = false;
            int i = t.Mark is not null || FontNames.LooksMono(FontNames.Normalize(t.Runs[0].Family)) ? -1 : joined.FindLastIndex(p => p.Lines >= 1 && p.Mark is null && Math.Abs(p.Size - t.Size) < 0.3 && p.Align == TextAlign.Left && t.Align == TextAlign.Left && Math.Abs(p.Box.Left - t.Box.Left) < 1.5
                && p.Box.Bottom - t.Box.Top is > -3 and var gap && gap < t.Size * 0.55 && p.Runs[^1].Bold == t.Runs[0].Bold && p.Runs[^1].Family == t.Runs[0].Family && p.Runs[^1].Color == t.Runs[0].Color
                && !Ends(p.Text) && !Apart(p, t) && t.Text.Length > 0 && !Bullet(t.Text) && (char.IsLower(t.Text[0]) || p.Lines > 1 && p.Box.Right - t.Box.Left > 200)
                && !texts.Any(o => o != t && Math.Abs(o.Box.Bottom - t.Box.Bottom) < 3 && o.Box.Left > t.Box.Right));
            // Líneas centradas una debajo de otra: mismo centro y distinto margen.
            if (i < 0 && t.Mark is null && t.Lines == 1)
            {
                i = joined.FindLastIndex(p => p.Mark is null && Math.Abs(p.Size - t.Size) < 0.3 && Math.Abs(p.Box.Left + p.Box.Right - t.Box.Left - t.Box.Right) < 3 && Math.Abs(p.Box.Left - t.Box.Left) > 2 && p.Box.Bottom - t.Box.Top is > -3 and var gap && gap < t.Size * 0.55
                    && p.Runs[^1].Bold == t.Runs[0].Bold && p.Runs[^1].Family == t.Runs[0].Family && p.Runs[^1].Color == t.Runs[0].Color && !Ends(p.Text) && !Apart(p, t));
                centered = i >= 0;
            }
            if (i < 0) { joined.Add(t); continue; }
            FlowText was = joined[i];
            FlowRun[] more = [.. t.Runs];
            more[0] = more[0] with { Text = " " + more[0].Text };
            joined[i] = was with { Box = Union([was.Box, t.Box]), Runs = Merge([.. was.Runs, .. more]), Lines = was.Lines + t.Lines, Leading = was.Leading > 0 ? was.Leading : (was.Box.Bottom - t.Box.Bottom) / Math.Max(1, t.Lines), Align = centered ? TextAlign.Center : was.Align };
        }
        return joined;
        static bool Ends(string s) => s.Length > 0 && ".:;?!".Contains(s[^1]);
    }

    public static bool Bullet(string text) => text.Length > 1 && ("•◦▪■●○–—·✓➢".Contains(text[0]) || text[0] == '-' && text[1] == ' ');

    private static List<FlowRun> Merge(IReadOnlyList<FlowRun> runs)
    {
        var made = new List<FlowRun>();
        foreach (FlowRun r in runs)
            if (made.Count > 0 && made[^1] with { Text = "" } == r with { Text = "" }) made[^1] = r with { Text = made[^1].Text + r.Text };
            else made.Add(r);
        return made;
    }

    // ───────────────────────── Tablas ─────────────────────────

    private static List<FlowTable> Tables(List<(double X0, double X1, double Y)> across, List<(double X, double Y0, double Y1)> down, List<FlowText> texts, PageGeometry g, Func<PageBitmap> picture, string color, Func<PdfContentBounds, IEnumerable<FlowItem>> photos)
    {
        var cells = PageRules.Cells(across, down).Where(c => c.Width > 8 && c.Height > 6).Distinct().Select(c => new PdfContentBounds(c.Left - g.CropLeft, c.Bottom - g.CropBottom, c.Right - g.CropLeft, c.Top - g.CropBottom)).ToList();
        var tables = new List<FlowTable>();
        while (cells.Count > 0)
        {
            // Las celdas que se tocan son de la misma tabla.
            var group = new List<PdfContentBounds> { cells[^1] };
            cells.RemoveAt(cells.Count - 1);
            for (int i = 0; i < group.Count; i++)
                for (int n = cells.Count - 1; n >= 0; n--)
                    if (cells[n].Left < group[i].Right + 3 && cells[n].Right > group[i].Left - 3 && cells[n].Bottom < group[i].Top + 3 && cells[n].Top > group[i].Bottom - 3) { group.Add(cells[n]); cells.RemoveAt(n); }
            List<double> xs = Lines(group.SelectMany(c => new[] { c.Left, c.Right })), ys = Lines(group.SelectMany(c => new[] { c.Bottom, c.Top }));
            ys.Reverse();
            if (group.Count < 2 || xs.Count is < 3 or > 60 || ys.Count is < 3 or > 300) continue;
            PdfContentBounds box = Union(group);
            // Una rejilla llena casi toda su caja. Si no, son fondos sueltos detrás de cada línea de texto.
            if (group.Sum(c => c.Width * c.Height) < 0.7 * box.Width * box.Height) continue;
            // Si la cruzan rayas que siguen por los lados, es solo un trozo de una tabla más ancha.
            if (across.Count(a => a.X0 - g.CropLeft < box.Left + 3 && a.X1 - g.CropLeft > box.Right - 3 && a.X1 - a.X0 > box.Width + 20 && a.Y - g.CropBottom > box.Bottom - 6 && a.Y - g.CropBottom < box.Top + 6) > 1) continue;
            FlowText[] inside = [.. texts.Where(t => Covered(t.Box, box) > 0.6)];
            if (inside.Length == 0 || inside.Length < group.Count * 0.15) continue;
            int At(List<double> lines, double v) => Enumerable.Range(0, lines.Count).MinBy(i => Math.Abs(lines[i] - v));
            var placed = new List<FlowCell>();
            var used = new HashSet<(int, int)>();
            foreach (PdfContentBounds c in group.OrderByDescending(c => c.Top).ThenBy(c => c.Left))
            {
                int row = At(ys, c.Top), rows = Math.Max(1, At(ys, c.Bottom) - row), column = At(xs, c.Left), columns = Math.Max(1, At(xs, c.Right) - column);
                bool free = true;
                for (int y = row; y < row + rows; y++) for (int x = column; x < column + columns; x++) free &= !used.Contains((y, x));
                if (!free) continue;
                for (int y = row; y < row + rows; y++) for (int x = column; x < column + columns; x++) used.Add((y, x));
                string? paper = Paper(picture(), c, g);
                placed.Add(new FlowCell(row, column, rows, columns, Order([.. inside.SelectMany(t => Part(t, c)).Select(t => Plain(t, paper)), .. photos(c)], 1), paper));
            }
            // Los huecos que no cierra ninguna raya también son celdas: así la tabla sale rectangular.
            for (int y = 0; y + 1 < ys.Count; y++)
                for (int x = 0; x + 1 < xs.Count; x++)
                    if (used.Add((y, x)))
                    {
                        var hole = new PdfContentBounds(xs[x], ys[y + 1], xs[x + 1], ys[y]);
                        placed.Add(new FlowCell(y, x, 1, 1, Order([.. inside.SelectMany(t => Part(t, hole))], 1), null));
                    }
            tables.Add(new FlowTable(box, xs, ys, [.. placed.OrderBy(c => c.Row).ThenBy(c => c.Column)], TableLines.Grid, color));
        }
        tables.AddRange(Striped(across.ConvertAll(a => (a.X0 - g.CropLeft, a.X1 - g.CropLeft, a.Y - g.CropBottom)), texts, tables, g, picture, color, photos));
        return tables;

        static List<double> Lines(IEnumerable<double> all)
        {
            var lines = new List<double>();
            foreach (double v in all.Order()) if (lines.Count == 0 || v - lines[^1] > 3) lines.Add(v);
            return lines;
        }
        static IEnumerable<FlowText> Part(FlowText t, PdfContentBounds cell) =>
            (t.Box.Left + t.Box.Right) / 2 is var x && (t.Box.Top + t.Box.Bottom) / 2 is var y && x > cell.Left && x < cell.Right && y > cell.Bottom && y < cell.Top ? [t] : [];
    }

    /// <summary>El color de detrás ya lo pone la celda.</summary>
    private static FlowText Plain(FlowText t, string? paper) => paper is null ? t : t with { Runs = Merge([.. t.Runs.Select(r => r.Back == paper ? r with { Back = null } : r)]) };

    /// <summary>Las tablas que solo llevan rayas horizontales, como casi todas las facturas de hoy: las columnas salen de cómo se alinean los textos.</summary>
    private static List<FlowTable> Striped(List<(double X0, double X1, double Y)> across, List<FlowText> texts, List<FlowTable> known, PageGeometry g, Func<PageBitmap> picture, string color, Func<PdfContentBounds, IEnumerable<FlowItem>> photos)
    {
        var made = new List<FlowTable>();
        var free = across.Where(a => a.X1 - a.X0 > 120 && !known.Any(t => a.Y > t.Box.Bottom - 3 && a.Y < t.Box.Top + 3)).OrderByDescending(a => a.Y).ToList();
        while (free.Count > 1)
        {
            var (x0, x1, _) = free[0];
            var same = free.Where(a => Math.Abs(a.X0 - x0) < 4 && Math.Abs(a.X1 - x1) < 4).ToList();
            free.RemoveAll(same.Contains);
            if (same.Count < 2) continue;
            bool Inside(FlowText t) => t.Box.Left > x0 - 4 && t.Box.Right < x1 + 4 && !known.Any(k => Covered(t.Box, k.Box) > 0.5);
            List<double> ys = [.. same.Select(a => a.Y)];
            // Un tramo demasiado alto o sin columnas corta la tabla en dos.
            for (int from = 0; from + 1 < ys.Count;)
            {
                int to = from;
                while (to + 1 < ys.Count && ys[to] - ys[to + 1] < g.Height * 0.4 && !Alone(ys[to], ys[to + 1])) to++;
                if (to > from) Build(ys[from..(to + 1)]);
                from = to + 1;
            }

            // Entre dos rayas hay un párrafo a todo lo ancho, no una fila.
            bool Alone(double top, double bottom)
            {
                FlowText[] row = [.. texts.Where(t => Inside(t) && Middle(t) < top && Middle(t) > bottom)];
                return row.Length > 0 && row.Any(t => t.Box.Width > (x1 - x0) * 0.6) && row.Select(t => t.Box.Left).Distinct().Count() < 3 && !row.Any(t => row.Any(o => o.Box.Left > t.Box.Right && Math.Abs(Middle(o) - Middle(t)) < t.Size));
            }

            void Build(List<double> lines)
            {
                List<FlowText> inside = [.. texts.Where(t => Inside(t) && Middle(t) < lines[0] && Middle(t) > lines[^1])];
                // La cabecera suele ir encima de la primera raya.
                List<FlowText> head = [.. texts.Where(t => Inside(t) && t.Box.Bottom > lines[0] - 2 && t.Box.Bottom < lines[0] + 16 && t.Box.Height < 30)];
                if (head.Count > 1) { inside.AddRange(head); lines = [head.Max(t => t.Box.Top) + 2, .. lines]; }
                if (inside.Count < 4) return;
                var columns = Columns([.. inside.Select(t => t.Box)]);
                if (columns.Count is < 2 or > 40) return;
                // Si casi todo cabe en su columna es una tabla; si no, son párrafos entre dos rayas.
                if (inside.Count(t => columns.Count(c => c.Left < t.Box.Right - 1 && c.Right > t.Box.Left + 1) > 1) > inside.Count * 0.1) return;
                int Of(FlowText t) => Enumerable.Range(0, columns.Count).MaxBy(i => Math.Min(columns[i].Right, t.Box.Right) - Math.Max(columns[i].Left, t.Box.Left));
                // Entre dos rayas puede haber varias filas: cada línea que trae la primera columna y alguna más empieza una.
                var rows = new List<double> { lines[0] };
                for (int i = 0; i + 1 < lines.Count; i++)
                {
                    List<List<FlowItem>> bands = Bands([.. inside.Where(t => Middle(t) < lines[i] && Middle(t) > lines[i + 1])]);
                    if (bands.Count == 0 && lines[i] - lines[i + 1] < 5) { rows[^1] = i == 0 ? rows[^1] : (rows[^1] + lines[i + 1]) / 2; continue; }
                    for (int b = 1; b < bands.Count; b++)
                        if (bands[b].Select(t => Of((FlowText)t)).Distinct().Count() is > 1 && bands[b].Any(t => Of((FlowText)t) == 0)) rows.Add((bands[b - 1].Min(t => t.Box.Bottom) + bands[b].Max(t => t.Box.Top)) / 2);
                    rows.Add(lines[i + 1]);
                }
                var xs = new List<double> { x0 };
                for (int c = 1; c < columns.Count; c++) xs.Add((columns[c - 1].Right + columns[c].Left) / 2);
                xs.Add(x1);
                var cells = new List<FlowCell>();
                int full = 0;
                for (int r = 0; r + 1 < rows.Count; r++)
                {
                    FlowText[] row = [.. inside.Where(t => Middle(t) < rows[r] && Middle(t) > rows[r + 1])];
                    if (row.Select(Of).Distinct().Count() > 1) full++;
                    for (int c = 0; c < columns.Count; c++)
                    {
                        var bounds = new PdfContentBounds(xs[c], rows[r + 1], xs[c + 1], rows[r]);
                        string? paper = Paper(picture(), bounds, g);
                        cells.Add(new FlowCell(r, c, 1, 1, Order([.. row.Where(t => Of(t) == c).Select(t => Plain(t, paper))], 1), paper));
                    }
                }
                if (full < 2 || full * 2 < rows.Count - 1) return;
                for (int i = 0; i < cells.Count; i++)
                    if (photos(new PdfContentBounds(xs[cells[i].Column], rows[cells[i].Row + 1], xs[cells[i].Column + 1], rows[cells[i].Row])).ToArray() is { Length: > 0 } inCell) cells[i] = cells[i] with { Items = Order([.. cells[i].Items, .. inCell], 1) };
                made.Add(new FlowTable(new(x0, rows[^1], x1, rows[0]), xs, rows, cells, TableLines.Across, color));
            }
        }
        return made;
        static double Middle(FlowText t) => (t.Box.Top + t.Box.Bottom) / 2;
    }

    /// <summary>Las columnas que forman unos textos: lo que no se pisa en vertical va en columnas distintas.</summary>
    public static List<(double Left, double Right)> Columns(IReadOnlyCollection<PdfContentBounds> boxes)
    {
        // Primero, sin contar los que pisan varias: si son pocos, son títulos o renglones largos y no mandan sobre las columnas.
        List<(double Left, double Right)> narrow = Join(false), all = Join(true);
        if (narrow.Count > 1 && boxes.Count(b => narrow.Count(c => c.Left < b.Right - 1 && c.Right > b.Left + 1) > 1) <= boxes.Count * 0.08) return narrow;
        return all.Count > 1 ? all : narrow;

        List<(double Left, double Right)> Join(bool every)
        {
            var columns = new List<(double Left, double Right)>();
            foreach (PdfContentBounds b in boxes.OrderBy(b => b.Width))
            {
                var touching = columns.Where(c => c.Left < b.Right - 1 && c.Right > b.Left + 1).ToList();
                if (touching.Count > 1 && !every) continue;
                columns.RemoveAll(touching.Contains);
                columns.Add((touching.Select(c => c.Left).Append(b.Left).Min(), touching.Select(c => c.Right).Append(b.Right).Max()));
            }
            columns.Sort();
            return columns;
        }
    }

    /// <summary>El color de fondo de una celda, mirando la página pintada; null si es blanco.</summary>
    private static string? Paper(PageBitmap p, PdfContentBounds c, PageGeometry g)
    {
        double k = p.Width / (g.Rotation % 2 == 0 ? g.Width : g.Height);
        if (g.Rotation != 0) return null;
        var seen = new Dictionary<int, int>();
        for (int i = 1; i < 20; i++)
        {
            int x = (int)((c.Left + 2 + (c.Width - 4) * i / 20) * k), y = (int)((g.Height - c.Top + 2.2) * k);
            if (x < 0 || y < 0 || x >= p.Width || y >= p.Height) continue;
            int at = y * p.Stride + 4 * x, rgb = p.Bgra[at + 2] << 16 | p.Bgra[at + 1] << 8 | p.Bgra[at];
            seen[rgb] = seen.GetValueOrDefault(rgb) + 1;
        }
        if (seen.Count == 0) return null;
        var (color, times) = seen.MaxBy(s => s.Value);
        return times < 10 || (color >> 16) > 250 && (color >> 8 & 255) > 250 && (color & 255) > 250 ? null : color.ToString("X6");
    }

    // ───────────────────────── Imágenes y dibujos ─────────────────────────

    private static List<FlowImage> Images(PdfiumDocument render, int page, PageGeometry g, List<FlowText> texts, Func<PageBitmap> picture)
    {
        var found = new List<FlowImage>();
        var loose = new List<PdfContentBounds>();
        // Las giradas se recortan de la página: mil en el mismo sitio son un solo recorte, y entre todas no pasan de treinta páginas.
        var cuts = new Dictionary<PdfContentBounds, byte[]>();
        double room = 30 * g.Width * g.Height;
        PdfContentBounds Own(double l, double b, double r, double t) => new(Math.Max(0, l - g.CropLeft), Math.Max(0, b - g.CropBottom), Math.Min(g.Width, r - g.CropLeft), Math.Min(g.Height, t - g.CropBottom));
        bool Used(PdfContentBounds box) => box.Width >= 4 && box.Height >= 4 && g.Rotation == 0 && !(box.Width * box.Height > 0.7 * g.Width * g.Height && texts.Any(t => Covered(t.Box, box) > 0.5));
        // De la que no se va a usar, o se va a recortar de la página pintada, no se leen los puntos.
        foreach (PdfiumImage i in render.GetImages(page, i => i.Upright && !i.Cut && Used(Own(i.Left, i.Bottom, i.Right, i.Top))))
        {
            PdfContentBounds box = Own(i.Left, i.Bottom, i.Right, i.Top);
            if (!Used(box)) continue;
            bool turned = !i.Upright || i.Cut;
            if (turned && !cuts.ContainsKey(box))
            {
                if ((room -= box.Width * box.Height) < 0) continue;
                cuts[box] = Png(picture().Crop(box.Left / g.Width, 1 - box.Top / g.Height, box.Right / g.Width, 1 - box.Bottom / g.Height));
            }
            byte[]? data = turned ? cuts[box] : i.Jpeg ?? (i.Pixels is { } p ? Png(p) : null);
            if (data is not null) found.Add(new FlowImage(box, data, i.Jpeg is not null && !turned));
        }
        // Un logotipo o una gráfica dibujados con trazos se llevan como imagen, recortados de la página.
        foreach (PdfiumObject o in render.GetObjects(page).Take(6000))
            if (o.Type is 2 or 4 or 5 && Own(o.Left, o.Bottom, o.Right, o.Top) is { Width: > 1.5, Height: > 1.5 } b && b.Width * b.Height < 0.5 * g.Width * g.Height) loose.Add(b);
        foreach (List<PdfContentBounds> group in Groups(loose))
        {
            PdfContentBounds box = Union(group);
            if (box.Width < 14 || box.Height < 10 || group.Count < 4 || box.Width * box.Height > 0.6 * g.Width * g.Height || g.Rotation != 0) continue;
            if (texts.Any(t => Covered(t.Box, box) > 0.5) || found.Any(f => Covered(box, f.Box) > 0.5)) continue;
            PageBitmap crop = picture().Crop(box.Left / g.Width, 1 - box.Top / g.Height, box.Right / g.Width, 1 - box.Bottom / g.Height);
            if (Raster.Ink(crop) is not null) found.Add(new FlowImage(box, Png(crop), false));
        }
        return found;
    }

    private static List<List<PdfContentBounds>> Groups(List<PdfContentBounds> boxes)
    {
        // Un plano trae miles: cada grupo guarda su caja y crece, sin volver a contar lo que ya tenía.
        var groups = new List<(PdfContentBounds Box, List<PdfContentBounds> All)>();
        foreach (PdfContentBounds b in boxes)
        {
            List<PdfContentBounds>? all = null;
            PdfContentBounds box = b;
            int kept = 0;
            for (int i = 0; i < groups.Count; i++)
            {
                var o = groups[i];
                if (!(o.Box.Left < b.Right + 4 && o.Box.Right > b.Left - 4 && o.Box.Bottom < b.Top + 4 && o.Box.Top > b.Bottom - 4)) { groups[kept++] = o; continue; }
                box = new(Math.Min(box.Left, o.Box.Left), Math.Min(box.Bottom, o.Box.Bottom), Math.Max(box.Right, o.Box.Right), Math.Max(box.Top, o.Box.Top));
                if (all is null) all = o.All; else all.AddRange(o.All);
            }
            groups.RemoveRange(kept, groups.Count - kept);
            (all ??= []).Add(b);
            groups.Add((box, all));
        }
        return [.. groups.Select(o => o.All)];
    }

    public static byte[] Png(PageBitmap p)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(p.Width, p.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        for (int y = 0; y < p.Height; y++) System.Runtime.InteropServices.Marshal.Copy(p.Bgra, y * p.Stride, bitmap.GetPixels() + y * bitmap.RowBytes, p.Stride);
        return Raster.Encode(bitmap, false, 100);
    }

    // ───────────────────────── Orden de lectura ─────────────────────────

    /// <summary>De arriba abajo por franjas. Lo que cae en la misma franja va en una línea con tabuladores; si son columnas de texto corrido, en una tabla sin rayas.</summary>
    private static List<FlowItem> Order(IReadOnlyList<FlowItem> items, int depth)
    {
        if (items.Count < 2) return [.. items];
        List<List<FlowItem>> bands = Bands(items);
        var ordered = new List<FlowItem>();
        for (int i = 0; i < bands.Count; i++)
        {
            if (depth < 3 && Columns(bands, i) is var (last, columns) && columns is not null)
            {
                PdfContentBounds box = Union(columns.SelectMany(c => c).Select(c => c.Box));
                var xs = new List<double> { box.Left };
                for (int c = 1; c < columns.Count; c++) xs.Add((columns[c - 1].Max(o => o.Box.Right) + columns[c].Min(o => o.Box.Left)) / 2);
                xs.Add(box.Right);
                ordered.Add(new FlowTable(box, xs, [box.Top, box.Bottom], [.. columns.Select((c, n) => new FlowCell(0, n, 1, 1, Order(c, depth + 1), null))], TableLines.None));
                i = last;
                continue;
            }
            List<FlowItem> band = [.. bands[i].OrderBy(o => o.Box.Left)];
            if (band.Count == 1) ordered.Add(band[0]);
            else if (band.All(o => o is FlowText { Lines: 1 }) && band.Zip(band.Skip(1)).All(p => p.Second.Box.Left > p.First.Box.Right - 1)) ordered.Add(new FlowLine(Union(band.Select(o => o.Box)), [.. band.Cast<FlowText>()]));
            else if (depth < 3 && Split(band, band.Any(o => o is FlowImage) ? -2 : 5) is { Count: > 1 } beside)
            {
                PdfContentBounds box = Union(band.Select(o => o.Box));
                var xs = new List<double> { box.Left };
                for (int c = 1; c < beside.Count; c++) xs.Add(beside[c].Min(o => o.Box.Left) - 2);
                xs.Add(box.Right);
                ordered.Add(new FlowTable(box, xs, [box.Top, box.Bottom], [.. beside.Select((c, n) => new FlowCell(0, n, 1, 1, Order(c, depth + 1), null))], TableLines.None));
            }
            else ordered.AddRange(band.OrderByDescending(o => o.Box.Top));
        }
        return ordered;
    }

    private static List<List<FlowItem>> Bands(IReadOnlyList<FlowItem> items)
    {
        var bands = new List<(double Bottom, double Top, List<FlowItem> Items)>();
        foreach (FlowItem item in items.OrderByDescending(i => i.Box.Top))
        {
            double slack = Math.Min(3, item.Box.Height * 0.25);
            // Una raya va siempre sola: si se juntara con la fila que roza, la fila dejaría de poder partirse en columnas.
            int at = item is FlowRule ? -1 : bands.FindIndex(b => b.Items[0] is not FlowRule && item.Box.Top - slack > b.Bottom && item.Box.Bottom + slack < b.Top);
            if (at < 0) bands.Add((item.Box.Bottom, item.Box.Top, [item]));
            else { bands[at].Items.Add(item); bands[at] = (Math.Min(bands[at].Bottom, item.Box.Bottom), Math.Max(bands[at].Top, item.Box.Top), bands[at].Items); }
        }
        return [.. bands.OrderByDescending(b => b.Top).Select(b => b.Items)];
    }

    /// <summary>Lo que se puede separar en vertical sin partir nada.</summary>
    private static List<List<FlowItem>> Split(IReadOnlyList<FlowItem> items, double gutter = 5)
    {
        var columns = new List<List<FlowItem>>();
        double right = double.NegativeInfinity;
        foreach (FlowItem item in items.OrderBy(i => i.Box.Left))
        {
            if (item.Box.Left > right + gutter) columns.Add([]);
            columns[^1].Add(item);
            right = Math.Max(right, item.Box.Right);
        }
        return columns;
    }

    /// <summary>Si desde esta franja empieza texto en columnas, hasta dónde llega y qué hay en cada una.</summary>
    private static (int Last, List<List<FlowItem>>? Columns) Columns(List<List<FlowItem>> bands, int from)
    {
        (int, List<List<FlowItem>>?) best = (from, null);
        var run = new List<FlowItem>();
        for (int i = from; i < bands.Count; i++)
        {
            run.AddRange(bands[i]);
            List<List<FlowItem>> columns = Split(run, 9);
            if (columns.Count < 2) { if (i > from + 1) break; continue; }
            if (columns.Count > 4) break;
            // Texto corrido en todas: varias líneas que casi llenan su ancho. Unos datos en dos columnas no lo son.
            bool prose = columns.All(c =>
            {
                double width = c.Max(o => o.Box.Right) - c.Min(o => o.Box.Left);
                return width > 90 && c.OfType<FlowText>().Sum(t => t.Lines) >= 5 && c.OfType<FlowText>().Where(t => t.Box.Width > width * 0.75).Sum(t => t.Lines) >= c.OfType<FlowText>().Sum(t => t.Lines) * 0.5;
            });
            if (prose) best = (i, columns);
        }
        return best;
    }
}

using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Editing;

/// <summary>Una línea de texto de la página, en puntos sin girar relativos a la esquina de la caja visible.</summary>
public sealed record TextRow(PdfContentBounds Bounds, string Text, string FontName, double FontSize)
{
    /// <summary>Las palabras de la línea, de izquierda a derecha, con su recuadro. <see cref="Text"/> es su unión con
    /// un espacio, para que cada palabra del cuadro de edición corresponda a una palabra de la página.</summary>
    public IReadOnlyList<WordBox> Words { get; init; } = [];
    /// <summary>La línea entera, si esta es un trozo que se separó por la letra o por lo dibujado, no por un hueco de columna.</summary>
    internal TextRow? Line { get; init; }
    /// <summary>La separación entre letras medida en las palabras que se van a cambiar, si se sabe (<see cref="Of"/>).</summary>
    private double? Measured { get; init; }

    /// <summary>Un trozo de esta línea, para reescribirlo solo. Su separación entre letras es la media de las suyas: la palabra nueva sale con el
    /// ancho que le toca aunque el PDF coloque cada letra a mano.</summary>
    internal TextRow Of(IReadOnlyList<WordBox> part, PdfContentBounds bounds)
    {
        double size = Math.Max(1, part[0].Size);
        var gaps = part.SelectMany(w => w.Gaps).Where(g => Math.Abs(g) < size * 0.3).ToList();
        double mean = gaps.Count >= 3 ? gaps.Average() : Tracking;
        return new TextRow(bounds, string.Join(" ", part.Select(w => w.Text)), part[0].Font, part[0].Size)
            { Words = part, Measured = Math.Abs(mean) < size * 0.003 ? 0 : mean };
    }

    /// <summary>La separación entre letras de la línea, en puntos, si la hay en toda ella (muchas webs juntan un poco las de los
    /// títulos). El PDF suele llevarla letra a letra y el motor la perdía: la palabra nueva salía más ancha. Se toma la media,
    /// porque un navegador redondea el ancho de cada letra y no hay dos iguales; y casi todas tienen que ir en el mismo sentido:
    /// en un texto normal solo se apartan unas pocas parejas («AV»).</summary>
    public double Tracking
    {
        get
        {
            if (Measured is { } measured) return measured;
            var gaps = Words.SelectMany(w => w.Gaps).Order().ToList();
            if (gaps.Count < 4) return 0;
            int trim = gaps.Count / 10;
            double mean = gaps.Skip(trim).Take(gaps.Count - 2 * trim).Average(), size = Math.Max(1, FontSize);
            int same = gaps.Count(g => Math.Sign(g) == Math.Sign(mean) && Math.Abs(g) > size * 0.002);
            return same >= gaps.Count * 0.8 && Math.Abs(mean) >= size * 0.01 && Math.Abs(mean) < size ? mean : 0;
        }
    }
}

public sealed record WordBox(string Text, PdfContentBounds Bounds, int Order = 0, string Font = "", double Size = 0)
{
    /// <summary>Lo que cada letra se aparta de donde la dejaría su fuente, en puntos.</summary>
    internal IReadOnlyList<double> Gaps { get; init; } = [];
    /// <summary>Dónde empieza la primera letra y dónde acaba la última, con su margen. El recuadro no lo incluye, y cada letra tiene uno
    /// distinto: medir con él mueve «21» 1,2 puntos al cambiarlo por «12».</summary>
    internal double Start { get; init; } = Bounds.Left;
    internal double End { get; init; } = Bounds.Right;
}

/// <summary>Un bloque editable: un párrafo que el motor sabe reajustar, o una línea suelta.</summary>
public sealed record EditableBlock(int PageIndex, PdfContentBounds Bounds, IReadOnlyList<TextRow> Rows,
    PdfParagraphCandidate? Paragraph)
{
    /// <summary>Cómo está alineada una línea suelta con sus vecinas de columna: una cifra alineada a la derecha se queda
    /// alineada a la derecha al cambiarla.</summary>
    public TextAlign Align { get; init; }
    /// <summary>Las líneas de otros recuadros impresas encima de este. Si hay alguna, no vale elegir el texto por la zona que ocupa: se
    /// cogerían los dos.</summary>
    public IReadOnlyList<TextRow> Over { get; init; } = [];
    public string Text => string.Join("\n", Rows.Select(r => r.Text));
    public string FontName => Paragraph?.FontName ?? Rows[0].FontName;
    public double FontSize => Paragraph?.FontSize ?? Rows[0].FontSize;
}

public enum TextAlign { Left, Center, Right }

/// <summary>El formato que pide el usuario. Lo que va a null se deja como en el PDF.</summary>
public sealed record TextFormat
{
    public string? Family { get; init; }
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }
    public double? Size { get; init; }
    public PdfRgbColor? Color { get; init; }
    public bool Underline { get; init; }
    public bool Strike { get; init; }
    public double? Spacing { get; init; }
    public TextAlign? Align { get; init; }
    /// <summary>Las fuentes del documento, si <see cref="Family"/> es una de ellas: se escribe con el programa que trae el PDF.</summary>
    public DocumentFonts? DocumentFonts { get; init; }
    /// <summary><see cref="Family"/> es la que tenía este texto al abrir el PDF, y se quiere esa misma.</summary>
    public bool OriginalFont { get; init; }
    /// <summary>Interlineado, como múltiplo del que tenía el párrafo.</summary>
    public double? Leading { get; init; }

    public static readonly TextFormat None = new();
    public bool IsEmpty => this == None;
    /// <summary>Cambia la fuente: hay que escribir con otra que no es la del PDF.</summary>
    public bool ChangesFont => Family is not null || Bold is not null || Italic is not null;
    /// <summary>Cambia lo que ocupa el texto: un párrafo se tiene que reajustar.</summary>
    public bool ChangesLayout => ChangesFont || Size is not null || Leading is not null || Align is not null;
}

/// <summary>Cómo quedó una edición: el documento nuevo y con qué letra se escribió.</summary>
public sealed record EditOutcome(byte[] Document, FontMatch Match, string FontDescription, bool Reflowed, int RowsChanged)
{
    public string Summary => RowsChanged == 0
        ? T("Sin cambios")
        : (Reflowed ? T("Párrafo reajustado") : RowsChanged == 1 ? T("Línea editada") : T($"{RowsChanged} líneas editadas"))
          + $" · {ResolvedFont.Label(Match)}" + (FontDescription.Length > 0 ? $" ({FontDescription})" : "");
}

/// <summary>Lo que se sabe de la letra de un bloque antes de editarlo, para el panel de propiedades y el cuadro
/// de edición.</summary>
public sealed record BlockStyle(string PdfFontName, string DisplayFamily, double FontSize, bool Bold, bool Italic,
    bool Embedded, bool Subset, string Note)
{
    /// <summary>El programa de fuente incrustado (TrueType u OpenType), solo si dibuja todas las letras del bloque: con él
    /// el cuadro de edición se ve con la letra exacta del PDF.</summary>
    public ReadOnlyMemory<byte>? Program { get; init; }

    /// <summary>La familia de verdad, aunque no esté instalada. <see cref="DisplayFamily"/> puede ser una equivalente.</summary>
    public string Family { get; init; } = DisplayFamily;
}

/// <summary>Edición de texto sobre KillerPdf.Engine. Primero intenta cambiar solo las líneas tocadas, en su fuente
/// original (lo más fiel: ni se mueve ni cambia nada más); si hace falta reajustar el párrafo, usa la mejor fuente
/// que encuentre <see cref="FontResolver"/>.</summary>
public sealed class TextEditService(FontResolver fonts)
{
    public FontResolver Fonts { get; } = fonts;

    public static IReadOnlyList<EditableBlock> GetBlocks(PdfDocument document, int pageIndex)
    {
        // Son dos lecturas de la misma página que no se necesitan una a otra: a la vez, los recuadros salen casi en la mitad.
        Task<IReadOnlyList<PdfParagraphCandidate>> finding = Aside(() => PdfParagraphEditor.FindParagraphs(document, pageIndex));
        PdfPageContent content = new PdfPageContentReader(document).Read(pageIndex);
        // Una página de verdad no pasa de unos miles de palabras, y agruparlas las compara entre sí: con muchísimas más no acabaría.
        if (content.Words.Count > 40_000 || (long)content.Words.Count * content.Lines.Count > 100_000_000) return [];
        // Lo dibujado que puede separar dos textos de la misma línea: un icono, el borde de una celda o de una etiqueta.
        List<PdfContentBounds> drawn = [.. content.Paths.Where(p => !p.IsClippingPath && p.PaintOperator != "n").Select(p => p.BoundingBox),
            .. content.Images.Select(i => i.BoundingBox)];
        if (drawn.Count > 20_000) drawn.RemoveRange(20_000, drawn.Count - 20_000);
        List<WordBox> words = Boxes(content.Words);
        // Lo que de verdad cuesta es comparar entre sí las palabras de cada línea: con letras enormes, una encima de otra, cada línea las recoge todas.
        long work = 0;
        var lines = content.Lines
            .Where(l => l.WritingDirection == PdfWritingDirection.LeftToRight && l.Text.Any(Shows))
            .Select(l => (Line: l, Row: work > 60_000_000 ? null : MakeRow(l, words, ref work))).Where(l => l.Row is { Words.Count: < 5000 }).Select(l => (l.Line, Row: l.Row!))
            .SelectMany(l => SplitLayers(l.Row).SelectMany(r => SplitColumns(r, l.Line, drawn)))
            .ToList();
        IReadOnlyList<PdfParagraphCandidate> candidates;
        try { candidates = finding.GetAwaiter().GetResult(); }
        catch (Exception e) when (IsEngineRefusal(e)) { candidates = []; }

        var blocks = new List<EditableBlock>();
        var used = new HashSet<TextRow>();
        foreach (PdfParagraphCandidate candidate in candidates)
        {
            var rows = lines.Where(r => !used.Contains(r) && Inside(candidate.SourceRegion, r.Bounds))
                .OrderByDescending(r => r.Bounds.Top).ToList();
            if (rows.Count == 0) continue;
            // Un hueco suelto en unas pocas líneas («PLDI’09,   June 15–20» al pie de un texto) no deshace el párrafo entero.
            var whole = rows.Select(r => r.Line ?? r).Distinct().ToList();
            if (whole.Count < rows.Count && whole.Count(w => rows.Any(r => ReferenceEquals(r.Line, w))) * 2 < whole.Count
                && whole.All(w => Inside(candidate.SourceRegion, w.Bounds)))
            {
                foreach (TextRow part in rows.Where(r => r.Line is not null)) used.Add(part);
                rows = whole;
            }
            // Dos trozos a la misma altura: es una tabla, no un párrafo. Cada celda se edita por separado.
            if (rows.Where((r, i) => rows.Skip(i + 1).Any(o => SameLine(r.Bounds, o.Bounds) || Covers(r, o))).Any()) continue;
            rows.ForEach(r => used.Add(r));
            blocks.Add(new EditableBlock(pageIndex, Union(rows.Select(r => r.Bounds).Append(candidate.SourceRegion)), rows, candidate));
        }
        foreach (TextRow row in lines.Where(r => !used.Contains(r)))
            blocks.Add(new EditableBlock(pageIndex, row.Bounds, [row], null) { Align = ColumnAlign(row, lines) });
        for (int i = 0; i < blocks.Count; i++)
        {
            var over = lines.Where(r => Overlap(r.Bounds, blocks[i].Bounds) > 0 && !blocks[i].Rows.Any(own => ReferenceEquals(own, r) || ReferenceEquals(own, r.Line))
                && blocks[i].Rows.Any(own => Covers(own, r))).ToList();
            if (over.Count > 0) blocks[i] = blocks[i] with { Over = over };
        }
        return blocks.OrderByDescending(b => Math.Round(b.Bounds.Top)).ThenBy(b => b.Bounds.Left).ToList();
    }

    /// <summary>Si ese signo se ve. Word deja líneas con solo un espacio, un signo de control o el espacio de Symbol (U+F020).</summary>
    private static bool Shows(char c) => !char.IsWhiteSpace(c) && !char.IsControl(c) && c is not ('\uFEFF' or '\u00AD' or '\uF020' or '\u2060' or >= '\u200B' and <= '\u200F');

    /// <summary>Dos líneas con alguna palabra impresa encima de otra, no solo rozándose.</summary>
    private static bool Covers(TextRow a, TextRow b) => a.Words.Any(x => b.Words.Any(y => Stacked(x, y) && Overlap(x.Bounds, y.Bounds) > 0.3));

    private static bool Stacked(WordBox a, WordBox b)
    {
        // Una letra con un signo encima (el © de LaTeX es una «c» y un círculo; un acento suelto) es un solo signo, no dos textos.
        if (a.Text.Length == 1 && b.Text.Length == 1 && !(char.IsLetterOrDigit(a.Text[0]) && char.IsLetterOrDigit(b.Text[0]))) return false;
        double shared = Math.Min(a.Bounds.Right, b.Bounds.Right) - Math.Max(a.Bounds.Left, b.Bounds.Left);
        return shared > 1.5 && shared > 0.3 * Math.Min(a.Bounds.Right - a.Bounds.Left, b.Bounds.Right - b.Bounds.Left);
    }

    /// <summary>Separa los textos impresos uno encima de otro en la misma línea: cada uno se lee por su lado. Una palabra sigue con la que se
    /// dibujó justo antes, salvo que caiga encima de ella.</summary>
    private static IEnumerable<TextRow> SplitLayers(TextRow row)
    {
        if (!row.Words.Where((w, i) => row.Words.Skip(i + 1).Any(o => Stacked(w, o))).Any()) return [row];
        var layers = new List<List<WordBox>>();
        List<WordBox>? last = null;
        foreach (WordBox word in row.Words.OrderBy(w => w.Order))
        {
            bool Free(List<WordBox> layer) => !layer.Any(w => Stacked(w, word));
            List<WordBox>? home = last is not null && Free(last) ? last : layers.FirstOrDefault(Free);
            if (home is null) layers.Add(home = []);
            home.Add(word);
            last = home;
        }
        return layers.Select(l =>
        {
            var words = l.OrderBy(w => w.Bounds.Left).ToList();
            return new TextRow(Union(words.Select(w => w.Bounds)), string.Join(" ", words.Select(w => w.Text)), words[0].Font.Length > 0 ? words[0].Font : row.FontName,
                words[0].Size > 0 ? words[0].Size : row.FontSize) { Words = words };
        });
    }

    /// <summary>Las palabras de la página con sus medidas. Se hace una vez: repetirlo por cada línea era casi todo el trabajo en una página con mucho texto.</summary>
    private static List<WordBox> Boxes(IReadOnlyList<PdfExtractedWord> pageWords) =>
        [.. pageWords.Select((w, i) => new WordBox(w.Text.Trim(), w.BoundingBox, i, FontFile(w.Letters.FirstOrDefault()?.FontName ?? ""), w.Letters.FirstOrDefault()?.PointSize ?? 0)
            { Gaps = [.. w.Letters.Zip(w.Letters.Skip(1), (l, next) => next.StartBaseLine.X - l.EndBaseLine.X)],
              Start = w.Letters.Count > 0 ? w.Letters[0].StartBaseLine.X : w.BoundingBox.Left, End = w.Letters.Count > 0 ? w.Letters[^1].EndBaseLine.X : w.BoundingBox.Right }).Where(w => w.Text.Length > 0)];

    private static TextRow? MakeRow(PdfExtractedLine line, List<WordBox> all, ref long work)
    {
        PdfContentBounds b = line.BoundingBox;
        // Solo las palabras de los tramos de esta línea: el rectángulo de una fila de tabla («25/11/2022» … «294,64») puede
        // abarcar también las de otra celda, que es otra línea.
        var runs = line.Runs.Where(r => r.Text.Trim().Length > 0).Select(r => r.BoundingBox).ToList();
        var words = all.Where(w => runs.Any(r => Holds(r, w.Bounds))).ToList();
        if (words.Count == 0) words = all.Where(w => Holds(b, w.Bounds)).ToList();
        work += (long)words.Count * words.Count + (long)runs.Count * all.Count / 8;
        if (words.Count >= 5000 || work > 60_000_000) return null;
        words = [.. words.OrderBy(w => w.Bounds.Left)];
        words = WithoutOverprint(words);
        string text = words.Count > 0 ? string.Join(" ", words.Select(w => w.Text)) : line.Text;
        return new TextRow(b, text, line.Runs[0].FontName, line.Runs[0].PointSize) { Words = words };
    }

    private static bool Holds(PdfContentBounds box, PdfContentBounds word)
    {
        double cx = (word.Left + word.Right) / 2, cy = (word.Bottom + word.Top) / 2;
        return cx >= box.Left - 0.5 && cx <= box.Right + 0.5 && cy >= box.Bottom - 0.5 && cy <= box.Top + 0.5;
    }

    /// <summary>El nombre sin el prefijo del subconjunto: «ABCDEF+Arial» y «GHIJKL+Arial» son la misma letra.</summary>
    private static string FontFile(string name) => name.Length > 7 && name[6] == '+' ? name[7..] : name;

    /// <summary>«•», «1.», «a)», «3.2.», y «o», la viñeta de segundo nivel de Word: va con el texto que lo sigue, aunque lleve otra letra y el hueco sea grande.</summary>
    private static bool IsListMark(string word) => word.Length == 1 && !char.IsDigit(word[0])
        || word.Length is 2 or 3 && word[^1] is '.' or ')' or 'º' && word[..^1].All(char.IsLetterOrDigit)
        || word.Contains('.') && word.TrimEnd('.').Split('.').All(n => n.Length is 1 or 2 && n.All(char.IsDigit));

    private static bool IsUnit(string word) => word is "€" or "$" or "£" or "%" or "EUR" or "USD" or "GBP";

    /// <summary>Parte una línea en recuadros aparte:
    /// donde hay un hueco de columna («AGUA (1)» … «27,82»);
    /// donde el hueco es bastante mayor que los demás («16/02/2026» «107km», dos columnas muy juntas);
    /// donde es algo mayor que un espacio y además cambia la letra o hay algo dibujado en medio («FACTURA ES45…», un icono,
    /// «Pedido 26…»). Una negrita dentro de una frase va separada por un espacio normal y sigue junta;
    /// donde el PDF dibuja primero lo de la derecha: son dos celdas, y al editarlas juntas el texto caería en la otra.</summary>
    private static IEnumerable<TextRow> SplitColumns(TextRow row, PdfExtractedLine line, IReadOnlyList<PdfContentBounds> drawn)
    {
        IReadOnlyList<WordBox> words = row.Words;
        if (words.Count < 2) return [row];
        var gaps = new List<double>(words.Count - 1);
        double reach = words[0].Bounds.Right;
        for (int i = 1; i < words.Count; i++) { gaps.Add(Math.Max(0, words[i].Bounds.Left - reach)); reach = Math.Max(reach, words[i].Bounds.Right); }
        double size = Math.Max(1, row.FontSize), smallest = gaps.Min();
        double column = Math.Max(size * 1.5, Math.Min(smallest, size * 0.5) * 3);
        // Una línea justificada muy abierta tiene todos los huecos parecidos: no son columnas.
        bool Backwards(int i) => words[i].Order < words[i - 1].Order;
        bool jumps = Enumerable.Range(1, words.Count - 1).Any(Backwards);
        // Pero con huecos enormes es una fila de tabla con las columnas a la misma distancia.
        if (!jumps && gaps.Count >= 3 && smallest > size * 0.5 && gaps.Max() < Math.Min(smallest * 1.6, size * 2.5)) return [row];
        var parts = new List<TextRow>();
        int start = 0;
        bool columns = false;
        // Lo que separa las palabras en esta línea, sin contar los huecos de columna.
        var narrow = gaps.Where(g => g < column).Order().ToList();
        double middle = narrow.Count > 0 ? narrow[(narrow.Count - 1) / 2] : 0;
        bool Apart(int i)
        {
            WordBox a = words[i - 1], b = words[i];
            double letter = Math.Max(1, Math.Min(a.Size, b.Size)), gap = gaps[i - 1];
            // Con uno o dos huecos no se sabe cuál es el normal: lo que mide un espacio.
            double usual = Math.Min(middle, letter * (narrow.Count >= 3 ? 0.5 : 0.35));
            if (gap < Math.Max(letter * 0.5, usual * 1.8) || i - start == 1 && IsListMark(a.Text) || a.Text.EndsWith('/')
                || IsUnit(b.Text) && (char.IsDigit(a.Text[^1]) || a.Text == "-")
                || IsLeader(a.Text.TrimEnd(',', ';', ':')) || IsLeader(b.Text.TrimEnd(',', ';', ':'))) return false;
            if (Math.Abs(a.Size - b.Size) > 0.1 * letter || a.Font != b.Font && FontNames.Parse(a.Font).FamilyKey != FontNames.Parse(b.Font).FamilyKey) return true;
            if (gap < letter * 0.7) return false;
            if (a.Font != b.Font) return true;
            // «HÍDRICOS, MEJORA» y «representado por» son el final de una línea justificada, no dos columnas.
            bool sentence = a.Text.EndsWith(',') || words.Count == 2 && char.IsLower(b.Text[0]);
            if (gap >= Math.Max(letter * 0.8, usual * 2.3) && !sentence) return true;
            double left = b.Bounds.Left - gap, right = b.Bounds.Left, bottom = Math.Max(a.Bounds.Bottom, b.Bounds.Bottom), top = Math.Min(a.Bounds.Top, b.Bounds.Top);
            return drawn.Any(d => (d.Left > left && d.Left < right || d.Right > left && d.Right < right)
                && Math.Min(d.Top, top) - Math.Max(d.Bottom, bottom) > 0.5 * (top - bottom));
        }
        for (int i = 1; i <= words.Count; i++)
        {
            if (i < words.Count && !Backwards(i) && !Apart(i) && (gaps[i - 1] < column || IsLeader(words[i].Text) || IsLeader(words[i - 1].Text))) continue;
            columns |= i < words.Count && (Backwards(i) || gaps[i - 1] >= column);
            var part = words.Skip(start).Take(i - start).ToList();
            start = i;
            PdfContentBounds box = Union(part.Select(w => w.Bounds));
            if (parts.Count == 0 && i == words.Count) return [row];
            PdfExtractedTextRun? run = line.Runs.FirstOrDefault(r => r.Text.Trim().Length > 0
                && r.BoundingBox.Right > box.Left + 0.1 && r.BoundingBox.Left < box.Right - 0.1);
            parts.Add(new TextRow(box, string.Join(" ", part.Select(w => w.Text)), run?.FontName ?? row.FontName, run?.PointSize ?? row.FontSize) { Words = part });
        }
        return columns ? parts : parts.Select(p => p with { Line = row });
    }

    private static bool SameLine(PdfContentBounds a, PdfContentBounds b)
    {
        double shared = Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom);
        return shared > 0.6 * Math.Min(a.Top - a.Bottom, b.Top - b.Bottom) && (a.Right <= b.Left || b.Right <= a.Left);
    }

    private static TextAlign ColumnAlign(TextRow row, IReadOnlyList<TextRow> all)
    {
        PdfContentBounds b = row.Bounds;
        double reach = Math.Max(1, row.FontSize) * 12;
        var near = all.Where(o => !ReferenceEquals(o, row) && Math.Abs(o.Bounds.Bottom - b.Bottom) < reach
            && Math.Abs((o.Bounds.Right - o.Bounds.Left) - (b.Right - b.Left)) > 0.8).ToList();
        int right = near.Count(o => Math.Abs(o.Bounds.Right - b.Right) < 0.8), left = near.Count(o => Math.Abs(o.Bounds.Left - b.Left) < 0.8);
        if (right > left) return TextAlign.Right;
        bool number = row.Text.Any(char.IsDigit) && row.Text.All(c => char.IsDigit(c) || " .,-+%€$()".Contains(c));
        return number && left == 0 && all.Any(o => SameLine(o.Bounds, b) && o.Bounds.Right <= b.Left) ? TextAlign.Right : TextAlign.Left;
    }

    /// <summary>Quita las palabras dibujadas dos veces casi en el mismo sitio (negrita simulada o sombra: el mismo texto
    /// con un desplazamiento de décimas de punto). Si no, el cuadro de edición enseñaría «DETALLE DETALLE DE DE».</summary>
    private static List<WordBox> WithoutOverprint(List<WordBox> words)
    {
        var kept = new List<WordBox>(words.Count);
        foreach (WordBox word in words)
        {
            int copy = kept.FindIndex(k => k.Text == word.Text && Overlap(k.Bounds, word.Bounds) >= 0.6);
            if (copy < 0) kept.Add(word);
            // De las dos cuenta la primera que se dibujó: si no, el orden parecería ir a saltos.
            else if (word.Order < kept[copy].Order) kept[copy] = kept[copy] with { Order = word.Order };
        }
        return kept;
    }

    /// <summary>La parte de la caja más pequeña que cubre la intersección (0 a 1).</summary>
    private static double Overlap(PdfContentBounds a, PdfContentBounds b)
    {
        double w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        double h = Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom);
        if (w <= 0 || h <= 0) return 0;
        double smaller = Math.Min((a.Right - a.Left) * (a.Top - a.Bottom), (b.Right - b.Left) * (b.Top - b.Bottom));
        return smaller <= 0 ? 0 : w * h / smaller;
    }

    public BlockStyle DescribeStyle(PdfDocument document, EmbeddedFonts embedded, EditableBlock block)
    {
        TextRow first = block.Rows[0];
        PdfTextLineInspection? inspection = null;
        try { inspection = PdfTextLineEditor.Inspect(document, block.PageIndex, Grow(first.Bounds)); }
        catch (Exception e) when (IsEngineRefusal(e)) { }
        string pdfName = inspection?.FontName is { Length: > 0 } n ? n : block.FontName;
        ParsedFontName parsed = FontNames.Parse(inspection?.ProgramName is { Length: > 0 } p && FontResolver.IsGeneric(pdfName) ? p : pdfName);
        EmbeddedFont? described = embedded.Find(pdfName);
        string family = Fonts.InstalledFamilyName(parsed.FamilyKey) ?? parsed.Family;
        string note = described?.Program is null ? T("no incrustada") : parsed.Subset ? T("incrustada (subconjunto)") : T("incrustada completa");
        if (inspection is { CanEdit: false }) note += $" · {Refusal(inspection.Blocker)}";
        ReadOnlyMemory<byte>? program = null;
        if (embedded.LoadProgram(pdfName) is { } loaded && FontResolver.Covers(loaded, block.Text.Replace("\n", ""), strict: true))
            program = loaded.FontData;
        return new BlockStyle(parsed.WithoutSubset, family, inspection?.FontSize ?? block.FontSize,
            inspection?.Bold == true || parsed.Bold, inspection?.Italic == true || parsed.Italic,
            described?.Program is not null, parsed.Subset, note) { Program = program, Family = Fonts.TrueName(parsed) };
    }

    /// <summary>El mismo bloque en otra versión de la página: el que dice lo mismo más cerca de donde estaba. Si su letra ha
    /// cambiado de ancho, basta con que coincida uno de sus bordes o su centro.</summary>
    public static EditableBlock? FindAgain(byte[] bytes, EditableBlock block) => FindAgain(GetBlocks(OpenDocument(bytes), block.PageIndex), block);

    public static EditableBlock? FindAgain(IReadOnlyList<EditableBlock> page, EditableBlock block)
    {
        string wanted = Solid(block.Text);
        PdfContentBounds b = block.Bounds;
        double Distance(PdfContentBounds o) => Math.Abs(o.Top - b.Top)
            + Math.Min(Math.Min(Math.Abs(o.Left - b.Left), Math.Abs(o.Right - b.Right)), Math.Abs(o.Left + o.Right - b.Left - b.Right) / 2);
        EditableBlock? found = page.Where(o => Solid(o.Text) == wanted).MinBy(o => Distance(o.Bounds));
        return found is not null && Distance(found.Bounds) <= 1.5 * Math.Max(4, block.FontSize) ? found : null;
    }

    /// <summary>Aplica el texto nuevo de un bloque. <paramref name="forceReflow"/> pide reajustar el párrafo aunque
    /// cada línea pudiera cambiarse sola; <paramref name="format"/>, el formato para todo el bloque.</summary>
    public EditOutcome Apply(byte[] source, EditableBlock block, string newText, bool forceReflow = false, TextFormat? format = null)
    {
        using IDisposable? reads = PageReads.Begin();
        format ??= TextFormat.None;
        try { return ApplyHere(source, block, newText, forceReflow, format); }
        catch (Exception e) when (block.Over.Count == 0 && Enclosed(e))
        {
            var (done, tight) = ApplyFreed(source, block, newText, forceReflow, format);
            if (done is not null) return done;
            if (tight) throw new NotSupportedException(T("a la derecha ya no queda sitio para el texto nuevo. Acórtalo, ponlo más pequeño o repártelo en más líneas."));
            throw;
        }
    }

    /// <summary>El motor dice que el texto nuevo quedaría recortado, o debajo de lo que se dibuja después.</summary>
    private static bool Enclosed(Exception e) => IsEngineRefusal(e) && (e.Message.Contains("cut off by the area") || e.Message.Contains("extends past the clipped") || e.Message.Contains("Content painted after"));

    /// <summary>Otra vez, con el texto ya libre (<see cref="PageSurgeon.Free"/>). Lo escrito no puede pasarse del hueco que había: sin recorte, el motor ya no avisa de que pisa una raya.</summary>
    private (EditOutcome? Done, bool Tight) ApplyFreed(byte[] source, EditableBlock block, string newText, bool forceReflow, TextFormat format)
    {
        bool tight = false;
        try
        {
            double size = Math.Max(format.Size ?? 0, block.FontSize), right = Math.Max(block.Bounds.Right, block.Rows.Max(r => FreeRight(source, block.PageIndex, r, size)));
            bool taller = block.Paragraph is not null && block.Rows.Count > 1;
            var need = new PdfContentBounds(block.Bounds.Left - 1, block.Bounds.Bottom - (taller ? 1.5 * size : 0.3 * (size - block.FontSize)) - 0.5, right, block.Bounds.Top + size - block.FontSize + 0.5);
            foreach (byte[] freed in PageSurgeon.Free(source, block, need))
            {
                // Las letras no se han movido: si ahora el recuadro se agrupa de otra forma, vale el de antes, línea a línea.
                EditableBlock again = FindAgain(freed, block) is { Over.Count: 0 } found ? found : block with { Paragraph = null };
                try
                {
                    EditOutcome done = ApplyHere(freed, block.Paragraph is null ? again with { Paragraph = null } : again, newText, forceReflow, format, freed: true);
                    double edge = WrittenRight(freed, done.Document, block, newText);
                    if (edge <= right + 0.3 * size) return (done, false);
                    tight = true;
                }
                catch (Exception e) when (IsEngineRefusal(e)) { tight |= e.Message.Contains("land on other text"); } // la siguiente forma, o lo que dijo el motor al principio
            }
        }
        catch (Exception e) when (IsEngineRefusal(e)) { }
        return (null, tight);
    }

    /// <summary>Hasta dónde llega lo escrito: la última palabra de las líneas del bloque que sea del texto nuevo. Las que ya estaban en ese mismo sitio son de otra celda: en una fila puede haber varios «€».</summary>
    private static double WrittenRight(byte[] before, byte[] bytes, EditableBlock block, string text)
    {
        var there = PageReads.Page(before, block.PageIndex).Words.Where(w => w.BoundingBox.Left > block.Bounds.Right).ToList();
        var mine = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        return PageReads.Page(bytes, block.PageIndex).Words.Where(w => mine.Contains(w.Text) && w.BoundingBox.Left >= block.Bounds.Left - 1
            && w.BoundingBox.Bottom < block.Bounds.Top && w.BoundingBox.Top > block.Bounds.Bottom
            && !there.Any(o => o.Text == w.Text && Math.Abs(o.BoundingBox.Left - w.BoundingBox.Left) < 0.5 && Math.Abs(o.BoundingBox.Bottom - w.BoundingBox.Bottom) < 0.5)).Select(w => w.BoundingBox.Right).DefaultIfEmpty(0).Max();
    }

    private EditOutcome ApplyHere(byte[] source, EditableBlock block, string newText, bool forceReflow, TextFormat format, bool freed = false)
    {
        if (block.Over.Count > 0) return ApplyUnder(source, block, newText, forceReflow, format);
        newText = newText.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] newRows = newText.Split('\n');
        bool sameShape = newRows.Length == block.Rows.Count;
        if (!forceReflow && newText == block.Text && format.Color is { } color && format with { Color = null } == TextFormat.None)
        {
            try
            {
                return new EditOutcome(PageSurgeon.PaintText(source, block.PageIndex, [.. block.Rows.Select(r => r.Bounds)], color), FontMatch.Original,
                    FontNames.Parse(block.FontName).WithoutSubset, false, block.Rows.Count);
            }
            catch (Exception e) when (IsEngineRefusal(e)) { } // lo hace el motor, reescribiendo las líneas
        }
        if (block.Paragraph is null || !forceReflow && sameShape && !format.ChangesLayout)
        {
            try { return ApplyLines(source, block, newRows, sameShape, format); }
            catch (NotSupportedException e) when (block.Paragraph is not null)
            {
                // Una línea que no se puede reescribir sola (la taparía algo, la recortaría su zona): si es la única, se libera antes de partirla; si no, se reajusta el párrafo.
                if (!freed && block.Rows.Count == 1 && Enclosed(e) && ApplyFreed(source, block, newText, forceReflow, format).Done is { } done) return done;
            }
        }
        if (block.Paragraph is null)
            throw new NotSupportedException(T("Este texto no forma un párrafo que se pueda reajustar: edítalo línea a línea."));
        return ApplyParagraph(source, block, newRows, format);
    }

    /// <summary>Con otro texto impreso encima: se aparta ese otro fuera de la página, se escribe este y se devuelve a su sitio.</summary>
    private EditOutcome ApplyUnder(byte[] source, EditableBlock block, string newText, bool forceReflow, TextFormat format)
    {
        const double Away = 5000;
        byte[] alone;
        try { alone = PageSurgeon.MoveOver(source, block, Away); }
        catch (NotSupportedException) { throw new NotSupportedException(T("hay otro texto impreso encima. Arrastra uno de los dos a un lado y edítalo después.")); }
        EditOutcome outcome = Apply(alone, block with { Over = [] }, newText, forceReflow, format);
        PdfContentBounds zone = Union(block.Over.Select(r => r.Bounds));
        return outcome with { Document = PageSurgeon.MoveBack(outcome.Document, block.PageIndex, zone, Away) };
    }

    private EditOutcome ApplyLines(byte[] source, EditableBlock block, string[] newRows, bool sameShape, TextFormat format)
    {
        byte[] current = source;
        FontMatch worst = FontMatch.Original;
        string description = "";
        int changed = 0;
        if (!sameShape)
        {
            // Una sola línea de origen con saltos nuevos: el motor escribe las líneas nuevas debajo, en la misma letra.
            var (doc, match, desc) = ReplaceRow(current, block.PageIndex, block.Rows[0], string.Join("\n", newRows), null, format);
            for (int i = 1; i < block.Rows.Count; i++)
                (doc, _, _) = ReplaceRow(doc, block.PageIndex, block.Rows[i], "");
            return new EditOutcome(doc, match, desc, false, Math.Max(1, block.Rows.Count));
        }
        for (int i = 0; i < newRows.Length; i++)
        {
            if (newRows[i] == block.Rows[i].Text && format.IsEmpty) continue;
            byte[] before = current;
            TextRow row = block.Rows[i];
            string text = newRows[i];
            var (doc, match, desc) = Whole(before, block.PageIndex, row, text,
                () => format.IsEmpty ? ReplaceWords(before, block, row, text) : null,
                () => ReplaceByStyle(before, block.PageIndex, row, text, format),
                () => format.IsEmpty ? ReplaceChangedPart(before, block.PageIndex, row, text) : ReplaceRow(before, block.PageIndex, row, text, null, format));
            TextAlign align = format.Align ?? (block.Paragraph is null ? block.Align : TextAlign.Left);
            if (align != TextAlign.Left) doc = KeepAligned(doc, block.PageIndex, block.Rows[i], newRows[i], align);
            current = doc;
            changed++;
            if (match >= worst) { worst = match; description = desc; }
        }
        return new EditOutcome(current, worst, description, false, changed);
    }

    /// <summary>La primera forma de escribir la línea que no se lleva por delante ningún texto. Se cuentan las letras de la página: si falta alguna que nadie
    /// ha quitado, se prueba la siguiente, y si todas pierden algo, no se cambia nada.</summary>
    private static (byte[] Document, FontMatch Match, string Description) Whole(byte[] source, int pageIndex, TextRow row, string text,
        params Func<(byte[] Document, FontMatch Match, string Description)?>[] ways)
    {
        Dictionary<char, int> Letters(string of)
        {
            var count = new Dictionary<char, int>();
            foreach (char c in of.Normalize(System.Text.NormalizationForm.FormKD)) if (char.IsLetterOrDigit(c)) count[c] = count.GetValueOrDefault(c) + 1;
            return count;
        }
        Dictionary<char, int> OnPage(byte[] bytes) => Letters(string.Concat(PageReads.Page(bytes, pageIndex).Letters.Select(l => l.Value)));
        // Se cuentan mientras se escribe: lo uno no espera a lo otro.
        Task<Dictionary<char, int>> counting = Aside(() => OnPage(source));
        Dictionary<char, int> old = Letters(row.Text), wanted = Letters(text);
        foreach (var way in ways)
        {
            if (way() is not { } made) continue;
            Dictionary<char, int> after = OnPage(made.Document);
            // Lo que se ha quitado a propósito puede faltar; lo recién escrito puede no leerse (una letra sin su código), y no es una pérdida.
            Dictionary<char, int> before = counting.GetAwaiter().GetResult();
            if (before.All(b => after.GetValueOrDefault(b.Key) >= b.Value - Math.Max(0, old.GetValueOrDefault(b.Key) - wanted.GetValueOrDefault(b.Key)))) return made;
        }
        throw new NotSupportedException(T("El cambio se llevaría parte del texto de al lado."));
    }

    /// <summary>Algo que se puede hacer a la vez. Si al final no hace falta y además falla, no es un fallo de nadie.</summary>
    private static Task<T> Aside<T>(Func<T> work)
    {
        Task<T> task = Task.Run(work);
        task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    /// <summary>Reescribe solo las palabras que cambian y corre lo que va detrás lo que hayan crecido o menguado, sin volver a escribirlo: así
    /// conserva su letra y sus huecos (un texto justificado, una negrita). Null si hay que reescribir hasta el final de la línea: cambian
    /// palabras de distinta letra, hay un relleno, no cabe donde estaba o el PDF no deja mover lo de detrás.</summary>
    private (byte[] Document, FontMatch Match, string Description)? ReplaceWords(byte[] source, EditableBlock block, TextRow row, string text)
    {
        IReadOnlyList<WordBox> words = row.Words;
        string[] neu = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Count == 0 || neu.Length == 0 || words.Any(w => IsLeader(w.Text))) return null;
        int a = 0, tail = 0;
        while (a < words.Count && a < neu.Length && words[a].Text == neu[a]) a++;
        while (tail < words.Count - a && tail < neu.Length - a && words[words.Count - 1 - tail].Text == neu[neu.Length - 1 - tail]) tail++;
        int b = words.Count - tail, end = neu.Length - tail;
        if (a == b && a == end) return null;
        if (a == b || a == end) // solo se insertan o solo se borran palabras: hace falta una vecina para tener dónde escribir
        {
            if (a > 0) a--;
            else if (b < words.Count) { b++; end++; }
            else return null;
        }
        var part = words.Skip(a).Take(b - a).ToList();
        if (b == words.Count && a == 0 || part.Any(w => w.Font != part[0].Font || Math.Abs(w.Size - part[0].Size) > 0.02 * w.Size)) return null;
        PdfContentBounds box = Union(part.Select(w => w.Bounds));
        var region = new PdfContentBounds(box.Left - 0.3, row.Bounds.Bottom - 0.5, box.Right + 0.3, row.Bounds.Top + 0.5);
        string old = string.Join(" ", part.Select(w => w.Text)), wanted = string.Join(" ", neu[a..end]);
        TextRow piece = row.Of(part, box);
        try
        {
            // Se corre lo que hay hasta el siguiente hueco de columna; lo de más allá no se mueve.
            int last = b == words.Count ? b - 1 : SegmentEnd(words, b - 1, row.FontSize) - 1;
            // La palabra nueva y la partida de lo de detrás salen del mismo original: se hacen a la vez.
            Task<byte[]>? splitting = last < b ? null : Aside(() => ReplaceRow(source, block.PageIndex, piece, old, region).Document);
            var written = ReplaceRow(source, block.PageIndex, piece, wanted, region);
            if (b == words.Count) return written;
            var rest = new PdfContentBounds(words[b].Bounds.Left - 0.3, row.Bounds.Bottom - 0.5, words[Math.Max(b, last)].Bounds.Right + 0.3, row.Bounds.Top + 0.5);
            // El motor separa lo de detrás en otra orden al escribir. Con el texto viejo primero, para que al apartarlo no haya nada encima.
            byte[] split = splitting?.GetAwaiter().GetResult() ?? source;
            // Una negrita hecha dibujando dos veces la misma línea: el motor la lee una vez, pero escribe la palabra una sola y deja lo demás doble.
            if (last >= b && PageReads.Page(split, block.PageIndex).Letters.Where(l => Holds(rest, l.BoundingBox)).Sum(l => Solid(l.Value).Length)
                != words.Skip(b).Take(last - b + 1).Sum(w => Solid(w.Text).Length)) return null;
            WordBox? now = FindWritten(written.Document, block.PageIndex, piece, Solid(wanted), box.Left);
            // Si ha quedado encima de lo de detrás, no se distingue: se mide sin ello.
            if (now is null && last >= b)
                now = FindWritten(ReplaceRow(PageSurgeon.DeleteText(split, block.PageIndex, rest), block.PageIndex, piece, wanted, region).Document, block.PageIndex, piece, Solid(wanted), box.Left);
            if (now is null) return null;
            double grown = now.End - part[^1].End;
            if (last < b) return grown < words[b].Bounds.Left - box.Right ? written : null;
            if (Math.Abs(grown) < 0.05) grown = 0;
            double edge = words[last].Bounds.Right + grown;
            bool beyond = last == words.Count - 1 && edge > Math.Max(row.Bounds.Right, block.Bounds.Right);
            if (last < words.Count - 1 && edge > words[last + 1].Bounds.Left - row.FontSize * 0.5
                || beyond && edge > RoomAhead(source, block.PageIndex, row, words[last].Bounds)) return null;
            // Si crece, primero se aparta lo de detrás. Si mengua, primero se escribe: al revés, lo de detrás caería en la zona que se va a reescribir y se borraría.
            (byte[] Document, FontMatch Match, string Description) done;
            if (grown >= 0) done = ReplaceRow(PageSurgeon.MoveTail(split, block.PageIndex, box, rest, grown, row.FontSize), block.PageIndex, piece, wanted, region);
            else
            {
                done = ReplaceRow(split, block.PageIndex, piece, wanted, region);
                done.Document = PageSurgeon.MoveTail(done.Document, block.PageIndex, now.Bounds, rest, grown, row.FontSize);
            }
            if (beyond)
            {
                // El motor es quien sabe si ahí lo recorta el diseño de la página: se le pide escribir la última palabra donde ha quedado, y se tira.
                PdfContentBounds lastBox = words[last].Bounds;
                var there = new PdfContentBounds(lastBox.Left + grown, lastBox.Bottom, lastBox.Right + grown, lastBox.Top);
                ReplaceRow(done.Document, block.PageIndex, row.Of([words[last] with { Bounds = there }], there), words[last].Text, Grow(there));
            }
            return done;
        }
        catch (Exception e) when (IsEngineRefusal(e)) { return null; }
    }

    /// <summary>Hasta dónde puede crecer una línea por la derecha: la palabra siguiente a su altura, o el borde de la página.</summary>
    private static double RoomAhead(byte[] source, int pageIndex, TextRow row, PdfContentBounds last)
    {
        using PdfiumDocument page = PdfiumDocument.Open(source);
        double limit = page.GetGeometry(pageIndex).Width - row.FontSize;
        foreach (PdfExtractedWord w in PageReads.Page(source, pageIndex).Words)
            if (w.BoundingBox.Left >= last.Right - 0.5 && Math.Min(w.BoundingBox.Top, last.Top) - Math.Max(w.BoundingBox.Bottom, last.Bottom) > 0.2 * (last.Top - last.Bottom))
                limit = Math.Min(limit, w.BoundingBox.Left - row.FontSize * 0.3);
        return limit;
    }

    /// <summary>Hasta dónde llega el hueco a la derecha de una línea: la raya o el recuadro que tenga delante, o el borde de la página con un margen. Del texto de al lado ya se cuida el motor.</summary>
    public static double FreeRight(byte[] source, int pageIndex, TextRow row, double size)
    {
        PdfPageContent content = PageReads.Page(source, pageIndex);
        PdfContentBounds at = row.Bounds;
        List<PdfContentBounds>? blanks = null;
        double middle = (at.Top + at.Bottom) / 2, limit = content.Width - Math.Min(36, Math.Max(at.Left, size * 0.5));
        foreach (PdfContentBounds d in content.Paths.Where(p => !p.IsClippingPath && p.PaintOperator != "n").Select(p => p.BoundingBox).Concat(content.Images.Select(i => i.BoundingBox)))
        {
            if (d.Bottom > middle || d.Top < middle || d.Right < at.Right - 0.5 || d.Left < at.Right - 0.5 && d.Right >= limit || Blank(d)) continue;
            // Si la línea está dentro de un recuadro, cuenta su borde derecho; si lo tiene delante, el izquierdo.
            foreach (double edge in new[] { d.Left, d.Right })
                if (edge > at.Right - 0.5) { limit = Math.Min(limit, edge - size * 0.25); break; }
        }
        return limit;

        // Un relleno blanco sin borde no se ve: no es ninguna raya.
        bool Blank(PdfContentBounds d)
        {
            if (blanks is null)
            {
                using PdfiumDocument page = PdfiumDocument.Open(source);
                PageGeometry g = page.GetGeometry(pageIndex);
                blanks = [.. page.GetPaths(pageIndex).Where(p => p.Stroke is null && p.Fill == "#FFFFFF").Select(p => new PdfContentBounds(p.Object.Left - g.CropLeft, p.Object.Bottom - g.CropBottom, p.Object.Right - g.CropLeft, p.Object.Top - g.CropBottom))];
            }
            return blanks.Any(b => Math.Abs(b.Left - d.Left) < 1 && Math.Abs(b.Right - d.Right) < 1 && Math.Abs(b.Top - d.Top) < 1 && Math.Abs(b.Bottom - d.Bottom) < 1);
        }
    }

    /// <summary>Una línea con más de una letra («<b>Fecha:</b> 31/10/2023»): cada tramo se reescribe con la suya, y lo que va detrás se corre
    /// lo que el tramo haya crecido. El motor escribiría la línea entera con la letra de la primera palabra. Null si la línea lleva una sola
    /// letra o no se puede hacer por tramos.</summary>
    private (byte[] Document, FontMatch Match, string Description)? ReplaceByStyle(byte[] source, int pageIndex, TextRow row, string text, TextFormat format)
    {
        IReadOnlyList<WordBox> words = row.Words;
        var starts = Enumerable.Range(0, words.Count).Where(i => i == 0 || words[i].Font != words[i - 1].Font
            || Math.Abs(words[i].Size - words[i - 1].Size) > 0.02 * words[i].Size).Append(words.Count).ToList();
        if (starts.Count < 3 || words.Any(w => IsLeader(w.Text)) || TextByStyle(words, starts, text) is not { } texts) return null;
        try
        {
            byte[] current = source;
            FontMatch worst = FontMatch.Original;
            string description = "";
            double right = words.Max(w => w.Bounds.Right);
            for (int s = texts.Length - 1; s >= 0; s--)
            {
                var part = words.Skip(starts[s]).Take(starts[s + 1] - starts[s]).ToList();
                string old = string.Join(" ", part.Select(w => w.Text));
                if (texts[s] == old && format.IsEmpty) continue;
                PdfContentBounds box = Union(part.Select(w => w.Bounds));
                TextRow piece = row.Of(part, box);
                (byte[] Document, FontMatch Match, string Description) Write(byte[] on) => format.IsEmpty && texts[s].Length > 0
                    ? ReplaceChangedPart(on, pageIndex, piece, texts[s]) : ReplaceRow(on, pageIndex, piece, texts[s], null, format);
                var written = Write(current);
                bool last = s == texts.Length - 1;
                double grown;
                if (texts[s].Length == 0) grown = last ? 0 : box.Left - words[starts[s + 1]].Bounds.Left;
                else if (FindWritten(written.Document, pageIndex, piece, Solid(texts[s]), box.Left) is { } now) grown = now.End - part[^1].End;
                else return null;
                if (!last && Math.Abs(grown) > 0.05)
                {
                    // Si crece, primero se aparta lo de detrás: si no, el texto nuevo quedaría encima y se moverían juntos. Si mengua, primero se escribe: si no,
                    // lo de detrás caería en la zona que se va a reescribir y se borraría.
                    var tail = new PdfContentBounds(words[starts[s + 1]].Bounds.Left - 0.3, row.Bounds.Bottom - 0.5, right + 0.3, row.Bounds.Top + 0.5);
                    if (grown > 0) written = Write(PageSurgeon.MoveText(current, pageIndex, tail, grown, 0));
                    else written.Document = PageSurgeon.MoveText(written.Document, pageIndex, tail, grown, 0);
                }
                right += grown;
                current = written.Document;
                if (written.Match >= worst) { worst = written.Match; description = written.Description; }
            }
            return (current, worst, description);
        }
        catch (Exception e) when (IsEngineRefusal(e)) { return null; }
    }

    /// <summary>Reparte el texto nuevo entre los tramos de distinta letra: lo que no cambia se queda en el suyo; lo añadido va con la palabra
    /// de antes; y si cambia lo de varios tramos, cada uno se queda tantas palabras como tenía y el último, el resto.</summary>
    private static string[]? TextByStyle(IReadOnlyList<WordBox> old, IReadOnlyList<int> starts, string text)
    {
        string[] neu = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int a = 0, tail = 0;
        while (a < old.Count && a < neu.Length && old[a].Text == neu[a]) a++;
        while (tail < old.Count - a && tail < neu.Length - a && old[old.Count - 1 - tail].Text == neu[neu.Length - 1 - tail]) tail++;
        int b = old.Count - tail;
        var changed = new Queue<string>(neu[a..(neu.Length - tail)]);
        int final = Enumerable.Range(0, starts.Count - 1).Last(s => starts[s] < Math.Max(b, 1) && (a < b || starts[s] < Math.Max(a, 1)));
        var texts = new string[starts.Count - 1];
        for (int s = 0; s < texts.Length; s++)
        {
            var part = new List<string>();
            for (int i = starts[s]; i < Math.Min(starts[s + 1], a); i++) part.Add(old[i].Text);
            int own = Math.Max(0, Math.Min(starts[s + 1], b) - Math.Max(starts[s], a));
            for (int n = s == final ? changed.Count : Math.Min(own, changed.Count); n > 0; n--) part.Add(changed.Dequeue());
            for (int i = Math.Max(starts[s], b); i < starts[s + 1]; i++) part.Add(old[i].Text);
            texts[s] = string.Join(" ", part);
        }
        return changed.Count == 0 && texts.Any(t => t.Length > 0) ? texts : null;
    }

    /// <summary>Tras cambiar una línea, la recoloca para que su borde derecho (o su centro) siga donde estaba. Si no se puede,
    /// se queda alineada a la izquierda, como la deja el motor.</summary>
    private static byte[] KeepAligned(byte[] edited, int pageIndex, TextRow old, string text, TextAlign align)
    {
        try
        {
            if (FindWritten(edited, pageIndex, old, Solid(text), old.Bounds.Left) is not { } now) return edited;
            double left = old.Words.Count > 0 ? old.Words[0].Start : old.Bounds.Left, right = old.Words.Count > 0 ? old.Words[^1].End : old.Bounds.Right;
            double shift = align == TextAlign.Right ? right - now.End : (left + right - now.Start - now.End) / 2;
            return Math.Abs(shift) < 0.05 ? edited : PageSurgeon.MoveText(edited, pageIndex, now.Bounds, shift, 0);
        }
        catch (Exception e) when (IsEngineRefusal(e)) { return edited; }
    }

    /// <summary>Dónde ha quedado el texto recién escrito: las palabras seguidas que lo forman, empezando cerca de
    /// <paramref name="left"/>. Al crecer puede quedar pegado a la celda de al lado, así que no vale buscar una línea que diga
    /// justo eso.</summary>
    private static WordBox? FindWritten(byte[] edited, int pageIndex, TextRow old, string wanted, double left)
    {
        PdfPageContent content = PageReads.Page(edited, pageIndex);
        foreach (PdfExtractedLine line in content.Lines)
        {
            if (line.WritingDirection != PdfWritingDirection.LeftToRight || Math.Abs(line.BoundingBox.Bottom - old.Bounds.Bottom) > 1.5 * old.FontSize) continue;
            long work = 0;
            IReadOnlyList<WordBox> words = MakeRow(line, Boxes(content.Words), ref work)?.Words ?? [];
            for (int first = 0; first < words.Count; first++)
            {
                if (Math.Abs(words[first].Bounds.Left - left) > 1.5 * old.FontSize || Math.Abs(words[first].Bounds.Bottom - old.Bounds.Bottom) > old.FontSize) continue;
                string text = "";
                for (int i = first; i < words.Count && text.Length < wanted.Length; i++)
                {
                    text += Solid(words[i].Text);
                    if (text == wanted) return new WordBox(text, Union(words.Skip(first).Take(i - first + 1).Select(w => w.Bounds))) { Start = words[first].Start, End = words[i].End };
                }
            }
        }
        return null;
    }

    /// <summary>Reescribe solo lo que cambió: desde la primera palabra distinta hasta el final de su tramo (un tramo
    /// acaba donde hay un hueco grande, como un tabulador o una columna). Lo de antes y los demás tramos no se tocan.</summary>
    private (byte[] Document, FontMatch Match, string Description) ReplaceChangedPart(byte[] source, int pageIndex, TextRow row, string text)
    {
        var span = ChangedSpan(row, text);
        if (span is not { } part) return ReplaceRow(source, pageIndex, row, text);
        try { return ReplaceRow(source, pageIndex, row, part.Text, part.Region); }
        catch (NotSupportedException) when (part.Region != row.Bounds)
        {
            // Si el trozo no se puede reescribir solo, se prueba con la línea entera.
            return ReplaceRow(source, pageIndex, row, text);
        }
    }

    /// <summary>La zona de la página y el texto nuevo que la sustituye, o null si hay que reescribir la línea entera.</summary>
    public static (PdfContentBounds Region, string Text)? ChangedSpan(TextRow row, string newText)
    {
        IReadOnlyList<WordBox> old = row.Words;
        string[] neu = newText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (old.Count == 0 || neu.Length == 0) return null;
        int prefix = 0;
        while (prefix < old.Count && prefix < neu.Length && old[prefix].Text == neu[prefix]) prefix++;
        int suffix = 0;
        while (suffix < old.Count - prefix && suffix < neu.Length - prefix
               && old[old.Count - 1 - suffix].Text == neu[neu.Length - 1 - suffix]) suffix++;
        int a = prefix, b = old.Count - suffix, newEnd = neu.Length - suffix;
        if (a == b && a == newEnd) return null; // nada cambió
        if (a == b || a == newEnd)
        {
            // Solo se insertan o solo se borran palabras: se toma la anterior (o la siguiente) para tener dónde escribir.
            if (a > 0) a--;
            else if (b < old.Count) { b++; newEnd++; }
            else return null;
        }
        // Hasta el final del tramo: lo que sigue en el mismo tramo se recoloca con el texto nuevo.
        int segmentEnd = SegmentEnd(old, Math.Max(a, b - 1), row.FontSize);
        // Si antes del final del tramo hay un relleno (____ o ....), el relleno absorbe la diferencia de largo y lo que
        // va detrás (un importe, un número de página) se queda donde estaba, como en el original.
        for (int leader = b; leader < segmentEnd; leader++)
        {
            if (!IsLeader(old[leader].Text)) continue;
            if (AdjustLeader(old, a, leader, neu[a..(newEnd + leader - b)]) is { } withLeader)
            {
                var leaderRegion = new PdfContentBounds(old[a].Bounds.Left - 0.3, row.Bounds.Bottom - 0.5, old[leader].Bounds.Right + 0.3, row.Bounds.Top + 0.5);
                return (leaderRegion, withLeader);
            }
            break;
        }
        if (segmentEnd > b) { newEnd += segmentEnd - b; b = segmentEnd; }
        if (a == 0 && b == old.Count) return null; // es la línea entera
        var region = new PdfContentBounds(old[a].Bounds.Left - 0.3, row.Bounds.Bottom - 0.5, old[b - 1].Bounds.Right + 0.3, row.Bounds.Top + 0.5);
        return (region, string.Join(" ", neu[a..newEnd]));
    }

    private static bool IsLeader(string word) => word.Length >= 3 && word.All(c => c is '_' or '.' or '·' or '-' or '…');

    /// <summary>El texto nuevo de las palabras <paramref name="a"/> a <paramref name="leader"/> (sin incluirlo) seguido del
    /// relleno, con tantos caracteres como hagan falta para acabar donde acababa. Las medidas se estiman con el ancho medio
    /// de las letras de esa misma línea. Null si no queda sitio para un relleno de al menos 3 caracteres.</summary>
    private static string? AdjustLeader(IReadOnlyList<WordBox> old, int a, int leader, string[] newWords)
    {
        if (leader <= a || newWords.Length == 0) return null;
        string oldText = string.Join(" ", old.Skip(a).Take(leader - a).Select(w => w.Text));
        string newText = string.Join(" ", newWords);
        double oldWidth = old[leader - 1].Bounds.Right - old[a].Bounds.Left;
        if (oldText.Length == 0 || oldWidth <= 0) return null;
        double charWidth = oldWidth / oldText.Length;
        WordBox fill = old[leader];
        double fillCharWidth = (fill.Bounds.Right - fill.Bounds.Left) / fill.Text.Length;
        double gap = Math.Max(0, fill.Bounds.Left - old[leader - 1].Bounds.Right);
        double room = fill.Bounds.Right - (old[a].Bounds.Left + newText.Length * charWidth + gap);
        // El ancho de esas letras lo dice el PDF: con uno casi nulo saldrían millones.
        if (!double.IsFinite(room / fillCharWidth) || room / fillCharWidth > 1000) return null;
        int count = (int)Math.Floor(room / fillCharWidth);
        if (count < 3) return null;
        return newText + " " + new string(fill.Text[0], count);
    }

    /// <summary>Índice (exclusivo) de la última palabra del tramo que contiene la palabra <paramref name="index"/>.</summary>
    private static int SegmentEnd(IReadOnlyList<WordBox> words, int index, double fontSize)
    {
        var gaps = new List<double>();
        for (int i = 1; i < words.Count; i++) gaps.Add(words[i].Bounds.Left - words[i - 1].Bounds.Right);
        double typical = gaps.Count == 0 ? fontSize * 0.3 : gaps.OrderBy(g => g).ElementAt(gaps.Count / 2);
        double big = Math.Max(fontSize * 1.0, typical * 2.5);
        int end = index + 1;
        while (end < words.Count && words[end].Bounds.Left - words[end - 1].Bounds.Right <= big) end++;
        return end;
    }

    private (byte[] Document, FontMatch Match, string Description) ReplaceRow(byte[] source, int pageIndex, TextRow row, string text,
        PdfContentBounds? part = null, TextFormat? format = null)
    {
        format ??= TextFormat.None;
        PdfDocument document = OpenDocument(source);
        PdfContentBounds region = part ?? Grow(row.Bounds);
        PdfTextLineInspection inspection = PageReads.Line(source, pageIndex, region);
        if (!inspection.CanEdit) throw new NotSupportedException(Refusal(inspection.Blocker));
        var embedded = new EmbeddedFonts(document);
        var request = new FontRequest(inspection.FontName, inspection.Bold, inspection.Italic, text, inspection.ProgramName);
        ResolvedFont? substitute = format.ChangesFont ? Styled(request, format) : Fonts.Resolve(request, embedded);
        double tracking = row.Tracking * (format.Size is { } size ? size / Math.Max(1, row.FontSize) : 1);
        var edit = new PdfTextLineEdit(pageIndex, region, text)
        {
            Substitute = substitute?.Font, UseSubstitute = format.ChangesFont,
            FontSize = format.Size, FillColor = format.Color, CharacterSpacing = format.Spacing ?? (tracking == 0 ? null : tracking),
            Underline = format.Underline, Strike = format.Strike
        };
        PdfTextLineEditResult result = PdfTextLineEditor.Replace(document, edit);
        double start = part is { } p ? p.Left + 0.3 : row.Words.Count > 0 ? row.Words[0].Bounds.Left : row.Bounds.Left;
        byte[] edited = KeepStart(result.Document, pageIndex, row, start, text);
        return result.Font == PdfTextLineFont.Original
            ? (edited, FontMatch.Original, FontNames.Parse(inspection.FontName).WithoutSubset)
            : (edited, substitute!.Match, substitute.Description);
    }

    /// <summary>El texto nuevo tiene que empezar donde el viejo. El motor se salta la primera letra si otra celda dibuja encima un
    /// espacio en blanco, y entonces escribe una letra más a la derecha: si ha pasado, se devuelve a su sitio.</summary>
    private static byte[] KeepStart(byte[] edited, int pageIndex, TextRow row, double start, string text)
    {
        string wanted = Solid(text);
        if (wanted.Length == 0 || text.Contains('\n')) return edited;
        try
        {
            if (FindWritten(edited, pageIndex, row, wanted, start) is not { } now) return edited;
            WordBox? was = row.Words.FirstOrDefault(w => Math.Abs(w.Bounds.Left - start) < 0.01);
            // Sin la palabra vieja, menos de un cuarto de letra es el margen propio de cada letra («1» empieza más adentro que «2»).
            double shift = was is null ? start - now.Bounds.Left : was.Start - now.Start;
            return Math.Abs(shift) < (was is null ? 0.25 : 0.05) * row.FontSize ? edited : PageSurgeon.MoveText(edited, pageIndex, now.Bounds, shift, 0);
        }
        catch (Exception e) when (IsEngineRefusal(e)) { return edited; }
    }

    private static string Solid(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>La fuente que pide el formato: otra familia, o la misma en negrita o cursiva.</summary>
    private ResolvedFont Styled(FontRequest request, TextFormat format)
    {
        ParsedFontName parsed = FontNames.Parse(request.ProgramName.Length > 0 && FontResolver.IsGeneric(request.PdfFontName) ? request.ProgramName : request.PdfFontName);
        bool bold = format.Bold ?? (request.Bold || parsed.Bold), italic = format.Italic ?? (request.Italic || parsed.Italic);
        ResolvedFont? found = format.Family is { } family
            ? format.DocumentFonts?.Find(family, bold, italic, request.Text) ?? Fonts.Find(family, bold, italic, request.Text)
              // Es del documento, pero le faltan letras y no está instalada: la que más se le parezca.
              ?? (format.DocumentFonts is null ? null : Fonts.Resolve(new FontRequest(family, bold, italic, request.Text), null, allowEmbedded: false, exactStyle: true))
            : Fonts.Resolve(new FontRequest(parsed.Family, bold, italic, request.Text), null, allowEmbedded: false, exactStyle: true);
        return found ?? throw new NotSupportedException(format.Family is null
            ? T("no hay ninguna fuente instalada con ese estilo que tenga todas las letras.")
            : T($"«{format.Family}» no tiene todas las letras de este texto o no permite incrustarse."));
    }

    private EditOutcome ApplyParagraph(byte[] source, EditableBlock block, string[] newRows, TextFormat format)
    {
        PdfDocument document = OpenDocument(source);
        PdfParagraphCandidate candidate = block.Paragraph!;
        string text = JoinRows(newRows);
        PdfTextLineInspection? inspection = null;
        try { inspection = PdfTextLineEditor.Inspect(document, block.PageIndex, Grow(block.Rows[0].Bounds)); }
        catch (Exception e) when (IsEngineRefusal(e)) { }
        var embedded = new EmbeddedFonts(document);
        var request = new FontRequest(candidate.FontName, inspection?.Bold == true, inspection?.Italic == true, text, inspection?.ProgramName ?? "");
        ResolvedFont font = (format.ChangesFont ? Styled(request, format) : Fonts.Resolve(request, embedded))
            ?? throw new NotSupportedException(T("No hay ninguna fuente que pueda escribir este texto."));
        PdfPageContent content = PageReads.Page(source, block.PageIndex);
        double size = format.Size ?? candidate.FontSize;
        double leading = candidate.Leading * (size / candidate.FontSize) * (format.Leading ?? 1);
        PdfParagraphAlignment alignment = format.Align switch
        {
            TextAlign.Left => PdfParagraphAlignment.Left,
            TextAlign.Center => PdfParagraphAlignment.Center,
            TextAlign.Right => PdfParagraphAlignment.Right,
            _ => GuessAlignment(block)
        };
        // Un título de una línea no es una columna: el motor lo encajaba en su ancho de antes, y al agrandar la letra lo partía por medio («HOJ / A2»).
        if (block.Rows.Count == 1 && newRows.Length == 1 && alignment == PdfParagraphAlignment.Left)
            candidate = candidate with { TextRight = Math.Max(candidate.TextRight, FreeRight(source, block.PageIndex, block.Rows[0], size)) };
        PdfParagraphPlan plan = PdfParagraphEditor.PlanFitted(document, block.PageIndex, candidate, content.Width, content.Height,
            text, font.Font, size, leading, alignment);
        if (plan.HasOverflow) throw new NotSupportedException(T($"El texto no cabe: {plan.OverflowReason}"));
        byte[] result = PdfParagraphEditor.Apply(document, plan);
        // El motor reajusta el párrafo con su color de siempre: color, subrayado y tachado se ponen después, línea a línea.
        var paint = new TextFormat { Color = format.Color, Underline = format.Underline, Strike = format.Strike, Spacing = format.Spacing };
        if (!paint.IsEmpty)
            foreach (PdfParagraphLine line in plan.Lines.Where(l => l.Text.Trim().Length > 0))
            {
                var bounds = new PdfContentBounds(line.X, line.Baseline - size * 0.2, line.X + line.Width, line.Baseline + size * 0.75);
                result = ReplaceRow(result, block.PageIndex, new TextRow(bounds, line.Text, font.Family, size), line.Text, null, paint).Document;
            }
        return new EditOutcome(result, font.Match, font.Description, true, block.Rows.Count);
    }

    /// <summary>Abre con el lector estricto y, si el PDF está algo roto, con el que repara.</summary>
    public static PdfDocument OpenDocument(byte[] bytes) => PageReads.Open(bytes);

    internal static PdfDocument OpenFresh(byte[] bytes)
    {
        try { return PdfDocument.Open(bytes); }
        catch (Exception e) when (IsEngineRefusal(e) || e.GetType().Name.Contains("Syntax")) { return PdfDocument.OpenWithCompatibilityRecovery(bytes); }
    }

    public static string JoinRows(IEnumerable<string> rows)
    {
        var parts = rows.Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < parts.Count; i++)
        {
            string part = parts[i];
            bool hyphenJoin = i + 1 < parts.Count && part.EndsWith('-') && part.Length > 1 && char.IsLetter(part[^2])
                && char.IsLower(parts[i + 1][0]);
            sb.Append(hyphenJoin ? part[..^1] : part);
            if (i + 1 < parts.Count && !hyphenJoin) sb.Append(' ');
        }
        return sb.ToString();
    }

    private static PdfParagraphAlignment GuessAlignment(EditableBlock block)
    {
        if (block.Rows.Count < 2) return PdfParagraphAlignment.Left;
        var rows = block.Rows.Take(block.Rows.Count - 1).ToList();
        double size = Math.Max(1, block.FontSize);
        double lefts = rows.Max(r => r.Bounds.Left) - rows.Min(r => r.Bounds.Left);
        double rights = rows.Max(r => r.Bounds.Right) - rows.Min(r => r.Bounds.Right);
        double centers = rows.Max(r => (r.Bounds.Left + r.Bounds.Right) / 2) - rows.Min(r => (r.Bounds.Left + r.Bounds.Right) / 2);
        if (lefts < size * 0.3) return PdfParagraphAlignment.Left;
        if (centers < size * 0.3) return PdfParagraphAlignment.Center;
        if (rights < size * 0.3) return PdfParagraphAlignment.Right;
        return PdfParagraphAlignment.Left;
    }

    public static string Refusal(PdfTextLineBlocker blocker) => blocker switch
    {
        PdfTextLineBlocker.NoText => T("aquí no hay texto que se pueda leer"),
        PdfTextLineBlocker.InvisibleText => T("es texto invisible (la capa de OCR de un escaneo)"),
        PdfTextLineBlocker.ZeroSizeText => T("el texto tiene tamaño cero"),
        PdfTextLineBlocker.UnreadableText => T("la fuente de este texto no se puede descodificar"),
        _ => ""
    };

    public static bool IsEngineRefusal(Exception e) => e is NotSupportedException or InvalidOperationException
        or FormatException or ArgumentException or KeyNotFoundException or InvalidDataException or OverflowException
        or KillerPdf.Engine.Filters.PdfFilterException or System.Text.RegularExpressions.RegexMatchTimeoutException or System.Xml.XmlException;

    private static PdfContentBounds Grow(PdfContentBounds b) => new(b.Left - 0.5, b.Bottom - 0.5, b.Right + 0.5, b.Top + 0.5);

    private static bool Inside(PdfContentBounds outer, PdfContentBounds inner)
    {
        double cx = (inner.Left + inner.Right) / 2, cy = (inner.Bottom + inner.Top) / 2;
        return cx >= outer.Left && cx <= outer.Right && cy >= outer.Bottom && cy <= outer.Top;
    }

    private static PdfContentBounds Union(IEnumerable<PdfContentBounds> boxes)
    {
        var list = boxes.ToList();
        return new PdfContentBounds(list.Min(b => b.Left), list.Min(b => b.Bottom), list.Max(b => b.Right), list.Max(b => b.Top));
    }
}

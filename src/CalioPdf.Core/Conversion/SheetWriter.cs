using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CalioPdf.Core.Editing;
using KillerPdf.Engine.Documents;
using static CalioPdf.Core.Conversion.Package;

namespace CalioPdf.Core.Conversion;

/// <summary>Una celda ya puesta en su fila y su columna.</summary>
public sealed record SheetCell(string Text, bool Bold = false, string? Fill = null, bool Right = false, int Rows = 1, int Columns = 1)
{
    /// <summary>El número, cuando se sabe: «1,250» es uno en castellano y otro en inglés.</summary>
    public (double Value, string Format)? Known { get; init; }
    /// <summary>Es texto aunque parezca un número: el código de una partida, «12.10».</summary>
    public bool Words { get; init; }
}
/// <summary>Una tabla de la página, con rayas o reconocida por cómo se alinean sus textos.</summary>
public sealed record SheetBlock(IReadOnlyList<IReadOnlyList<SheetCell?>> Rows, IReadOnlyList<double> Widths, bool Ruled, bool Table);

/// <summary>Excel y CSV. Los importes y las fechas entran como números, no como texto, para poder sumarlos.</summary>
public static partial class SheetWriter
{
    /// <summary>La página en bloques: cada tabla, por un lado, y las líneas con columnas alineadas, por otro.</summary>
    public static List<SheetBlock> Blocks(IReadOnlyList<FlowItem> items)
    {
        var blocks = new List<SheetBlock>();
        var lines = new List<IReadOnlyList<FlowText>>();
        foreach (FlowItem item in items)
        {
            if (item is FlowLine l) { lines.Add(l.Parts); continue; }
            if (item is FlowText { Lines: 1 } t) { lines.Add([t]); continue; }
            // Unos datos en columnas sin rayas: se leen por filas. Si es texto corrido, cada columna por su lado.
            if (item is FlowTable { Ruled: false } loose && !loose.Cells.SelectMany(c => c.Items).Any(i => i is FlowTable { Ruled: true })
                && FlowStyles.Texts([loose]).ToList() is { Count: > 3 } texts && texts.All(x => x.Lines <= 2))
            {
                var rows = new List<List<FlowText>>();
                foreach (FlowText x in texts.OrderByDescending(x => x.Box.Bottom + x.Box.Top))
                    if (rows.Count > 0 && Math.Abs(rows[^1][0].Box.Bottom + rows[^1][0].Box.Top - x.Box.Bottom - x.Box.Top) < x.Size) rows[^1].Add(x);
                    else rows.Add([x]);
                foreach (List<FlowText> row in rows) lines.Add([.. row.OrderBy(x => x.Box.Left)]);
                continue;
            }
            Flush();
            if (item is FlowText p) blocks.Add(new([[new SheetCell(p.Whole, p.Runs.All(r => r.Bold))]], [p.Box.Width], false, false));
            else if (item is FlowTable { Ruled: true } table) blocks.Add(Ruled(table));
            else if (item is FlowTable columns) foreach (FlowCell c in columns.Cells) blocks.AddRange(Blocks(c.Items));
        }
        Flush();
        return blocks;

        void Flush()
        {
            // Una línea con un solo texto corta la tabla si es más ancha que una columna (un título).
            var run = new List<IReadOnlyList<FlowText>>();
            foreach (var line in lines)
            {
                if (line.Count == 1 && run.Count > 0 && run.Any(r => r.Count > 1) && Crosses(line[0], run)) { blocks.Add(Aligned(run)); run = []; }
                run.Add(line);
            }
            if (run.Count > 0) blocks.Add(Aligned(run));
            lines.Clear();
        }
        static bool Crosses(FlowText t, List<IReadOnlyList<FlowText>> run) => run.Any(r => r.Count(p => p.Box.Left < t.Box.Right && p.Box.Right > t.Box.Left) > 1);
    }

    private static SheetBlock Ruled(FlowTable t)
    {
        int rows = t.Rows.Count - 1, columns = t.Columns.Count - 1;
        var grid = Enumerable.Range(0, rows).Select(_ => new SheetCell?[columns]).ToArray();
        foreach (FlowCell c in t.Cells)
        {
            FlowText[] texts = [.. FlowStyles.Texts(c.Items)];
            grid[c.Row][c.Column] = new SheetCell(string.Join("\n", c.Items.Select(Plain).Where(s => s.Length > 0)), texts.Length > 0 && texts.All(x => x.Runs.All(r => r.Bold)), c.Fill,
                texts.Length > 0 && texts.All(x => x.Align == TextAlign.Right), c.RowSpan, c.ColumnSpan);
        }
        return new(grid, [.. Enumerable.Range(0, columns).Select(i => t.Columns[i + 1] - t.Columns[i])], true, rows > 1 || columns > 1);
    }

    /// <summary>Las columnas salen de lo que se solapa en vertical: lo que nunca se pisa va en columnas distintas.</summary>
    private static SheetBlock Aligned(List<IReadOnlyList<FlowText>> lines)
    {
        // Las líneas con más trozos mandan; un texto suelto y ancho no puede unir dos columnas.
        List<(double Left, double Right)> columns = PageLayout.Columns([.. lines.Where(l => l.Count > 1).SelectMany(l => l).Select(t => t.Box)]);
        // Más de las que admite una hoja de cálculo no son columnas: cada línea, en una casilla.
        if (columns.Count > 1000 || (long)columns.Count * lines.Count > 3_000_000)
            return new([.. lines.Select(l => (IReadOnlyList<SheetCell?>)[new SheetCell(string.Join(" ", l.Select(t => t.Whole)), false, null, false)])], [lines.Max(l => l[0].Box.Width)], false, false);
        if (columns.Count == 0) return new([.. lines.Select(l => (IReadOnlyList<SheetCell?>)[Cell(l[0])])], [lines.Max(l => l[0].Box.Width)], false, false);
        var rows = new List<IReadOnlyList<SheetCell?>>();
        foreach (var line in lines)
        {
            var row = new SheetCell?[columns.Count];
            int from = 0;
            foreach (FlowText t in line)
            {
                int at = Enumerable.Range(0, columns.Count).MaxBy(i => Math.Min(columns[i].Right, t.Box.Right) - Math.Max(columns[i].Left, t.Box.Left));
                at = Math.Clamp(at, Math.Min(from, columns.Count - 1), columns.Count - 1);
                row[at] = row[at] is { } was ? was with { Text = was.Text + " " + t.Whole } : Cell(t);
                from = at + 1;
            }
            rows.Add(row);
        }
        return new(rows, [.. columns.Select(c => c.Right - c.Left)], false, rows.Count > 1 && columns.Count > 1);
        static SheetCell Cell(FlowText t) => new(t.Whole, t.Runs.All(r => r.Bold), null, t.Align == TextAlign.Right);
    }

    // ───────────────────────── Una zona de la página ─────────────────────────

    /// <summary>Lo que hay en una zona, como una sola tabla: las filas y las columnas cuyo centro cae dentro. Null si no hay texto.</summary>
    public static SheetBlock? Zone(FlowPage page, PdfContentBounds zone)
    {
        List<SheetBlock> blocks = Blocks([.. page.Items.Select(i => Inside(i, zone)).OfType<FlowItem>()]);
        if (blocks.Count == 0) return null;
        if (blocks.Count == 1) return blocks[0];
        int wide = blocks.Max(b => b.Widths.Count);
        return new([.. blocks.SelectMany(b => b.Rows).Select(r => (IReadOnlyList<SheetCell?>)[.. r, .. Enumerable.Repeat<SheetCell?>(null, wide - r.Count)])], blocks.First(b => b.Widths.Count == wide).Widths, blocks.All(b => b.Ruled), true);
    }

    private static FlowItem? Inside(FlowItem item, PdfContentBounds zone)
    {
        bool Holds(PdfContentBounds b) => (b.Bottom + b.Top) / 2 is var y && y > zone.Bottom && y < zone.Top && (b.Left + b.Right) / 2 is var x && x > zone.Left && x < zone.Right;
        switch (item)
        {
            case FlowText t: return Holds(t.Box) ? t : null;
            case FlowLine l: return l.Parts.Where(p => Holds(p.Box)).ToList() is { Count: > 0 } some ? l with { Parts = some } : null;
            case FlowTable { Ruled: false } loose:
                return loose.Cells.Select(c => c with { Items = [.. c.Items.Select(i => Inside(i, zone)).OfType<FlowItem>()] }).Where(c => c.Items.Count > 0).ToList() is { Count: > 0 } kept ? loose with { Cells = kept } : null;
            case FlowTable t:
                int[] columns = [.. Enumerable.Range(0, t.Columns.Count - 1).Where(i => (t.Columns[i] + t.Columns[i + 1]) / 2 is var x && x > zone.Left && x < zone.Right)];
                int[] rows = [.. Enumerable.Range(0, t.Rows.Count - 1).Where(i => (t.Rows[i] + t.Rows[i + 1]) / 2 is var y && y > zone.Bottom && y < zone.Top)];
                if (columns.Length == 0 || rows.Length == 0) return null;
                var cells = new List<FlowCell>();
                foreach (FlowCell c in t.Cells)
                {
                    // Una celda unida que asoma se queda con la parte que está dentro.
                    int c0 = Math.Max(c.Column, columns[0]), c1 = Math.Min(c.Column + c.ColumnSpan - 1, columns[^1]), r0 = Math.Max(c.Row, rows[0]), r1 = Math.Min(c.Row + c.RowSpan - 1, rows[^1]);
                    if (c0 <= c1 && r0 <= r1) cells.Add(c with { Column = c0 - columns[0], Row = r0 - rows[0], ColumnSpan = c1 - c0 + 1, RowSpan = r1 - r0 + 1 });
                }
                return t with { Columns = [.. t.Columns.Skip(columns[0]).Take(columns.Length + 1)], Rows = [.. t.Rows.Skip(rows[0]).Take(rows.Length + 1)], Cells = cells };
            default: return null;
        }
    }

    /// <summary>Con tabuladores, como lo copia Excel: al pegarlo, cada dato cae en su celda.</summary>
    public static string Tabbed(SheetBlock block) => string.Join("\r\n", block.Rows.Select(r => string.Join('\t', r.Select(c =>
    {
        string text = c?.Text ?? "", safe = Cell(text, '\t');
        // Las comillas de un separador que aquí no lo es sobran.
        return safe.StartsWith('"') && text.IndexOfAny(['\t', '\r', '\n', '"']) < 0 ? safe[1..^1] : safe;
    }))));

    public static string Plain(FlowItem item) => item switch
    {
        FlowText t => t.Whole,
        FlowLine l => string.Join(" ", l.Parts.Select(p => p.Whole)),
        FlowTable t => string.Join("\n", t.Cells.SelectMany(c => c.Items).Select(Plain).Where(s => s.Length > 0)),
        _ => ""
    };

    // ───────────────────────── CSV ─────────────────────────

    /// <summary>Un texto que empieza como una fórmula no puede ejecutarse al abrir el fichero en Excel. Va siempre entre comillas si lleva algo que otro
    /// programa podría tomar por un separador: si no, la fórmula empezaría en la celda siguiente.</summary>
    public static string Cell(string text, char separator = ';')
    {
        // Otro programa puede separar por un signo distinto, y entonces lo que va detrás de una coma empieza celda.
        if (text.AsSpan().IndexOfAny(";,\t\r\n") >= 0) text = AfterMark().Replace(text, m => m.Groups[1].Value + (Forms.FormService.ParseNumber(m.Groups[2].Value) is null && m.Groups[2].Value.AsSpan(1).IndexOfAny("(|![=@") >= 0 ? "'" : "") + m.Groups[2].Value);
        string start = text.TrimStart(' ', '\u00a0');
        if (start.Length > 0 && "=+-@＝＋－＠\t\r\n".Contains(start[0]) && Forms.FormService.ParseNumber(text) is null
            // Un guion suelto o «-15 kg» no hacen nada: una fórmula que llame a algo lleva paréntesis, barra, admiración o corchete.
            && !(start[0] is '+' or '-' && start.IndexOfAny(['(', '|', '!', '[', '=', '@']) < 0)) text = "'" + text;
        return text.IndexOfAny([separator, ';', ',', '\t', '"', '\r', '\n']) < 0 ? text : "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    [GeneratedRegex(@"([;,\t\r\n][ \u00a0""]*)([=+\-@＝＋－＠][^;,\t\r\n]*)")] private static partial Regex AfterMark();

    public static byte[] Csv(SheetBlock block, char separator)
    {
        var s = new StringBuilder();
        foreach (var row in block.Rows)
            s.AppendJoin(separator, row.Select(c => Cell(c?.Text ?? "", separator))).Append("\r\n");
        // Con la marca del principio Excel lee bien los acentos.
        return [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(s.ToString())];
    }

    // ───────────────────────── Excel ─────────────────────────

    [GeneratedRegex(@"^\(?-?([1-9]\d{0,2}(\.\d{3})+|\d+)(,\d+)?\)?$")] private static partial Regex Spanish();
    [GeneratedRegex(@"^\(?-?([1-9]\d{0,2}(,\d{3})+|\d+)\.\d{1,2}\)?$|^-?0\.\d+$")] private static partial Regex English();
    [GeneratedRegex(@"^(\d{1,2})(?:[/-](\d{1,2})[/-](\d{4}|\d{2})|\.(\d{1,2})\.(\d{4}))$")] private static partial Regex Day();
    [GeneratedRegex(@"^\(?-?[1-9]\d{0,2}(,\d{3})+(\.\d+)?\)?$")] private static partial Regex EnglishThousands();
    [GeneratedRegex(@"^\(?-?([1-9]\d{0,2}(,\d{3})+\.\d+|\d+\.\d{1,2})\)?$")] private static partial Regex OnlyEnglish();
    [GeneratedRegex(@"^\(?-?(([1-9]\d{0,2}(\.\d{3})+|\d+),\d+|[1-9]\d{0,2}(\.\d{3}){2,})\)?$")] private static partial Regex OnlySpanish();

    /// <summary>La tabla está en inglés: hay cifras que solo se entienden así («2,430.50») y ninguna que solo se entienda en castellano. «1,250», que vale en los dos, depende de las demás.</summary>
    private static bool InEnglish(SheetBlock block)
    {
        string[] said = [.. block.Rows.SelectMany(r => r).Where(c => c is { Known: null, Words: false }).Select(c => Bare(c!.Text))];
        // «1.01» en la primera columna, o con un cero delante, es el número de la partida, no una cantidad.
        string[] sums = [.. block.Rows.SelectMany(r => r.SkipWhile(c => string.IsNullOrWhiteSpace(c?.Text)).Skip(1)).Where(c => c is { Known: null, Words: false }).Select(c => Bare(c!.Text)).Where(t => !ZeroFirst().IsMatch(t))];
        return (said.Any(t => EnglishThousands().IsMatch(t) && t.Contains('.')) || sums.Any(t => OnlyEnglish().IsMatch(t))) && !said.Any(t => OnlySpanish().IsMatch(t) && !EnglishThousands().IsMatch(t));
    }
    [GeneratedRegex(@"^\(?-?0\d")] private static partial Regex ZeroFirst();
    [GeneratedRegex(@"^\(?-?\d+\.\d+\)?$")] private static partial Regex Point();
    private static string Bare(string text) => text.Replace("€", "").Replace("$", "").Replace("£", "").Trim().TrimEnd('%').Trim();

    /// <summary>El número que hay escrito y con qué formato se enseña; null si es texto. Un código que empieza por cero, un teléfono o una cuenta se quedan como texto.</summary>
    /// <param name="english">La tabla en la que va está en inglés: «1,250» son mil doscientos cincuenta.</param>
    public static (double Value, string Format)? Number(string text, bool english = false)
    {
        string t = text.Trim();
        if (Day().Match(t) is { Success: true } d && int.Parse(d.Groups[2].Value + d.Groups[4].Value) is >= 1 and <= 12 and var month && int.Parse(d.Groups[1].Value) is >= 1 and var day)
        {
            int year = int.Parse(d.Groups[3].Value + d.Groups[5].Value);
            if (year < 100) year += year < 70 ? 2000 : 1900;
            if (year > 1900 && day <= DateTime.DaysInMonth(year, month)) return (new DateTime(year, month, day).ToOADate(), "dd/mm/yyyy");
        }
        string money = t.Contains('€') ? " \"€\"" : "";
        bool percent = t.EndsWith('%');
        t = t.Replace("€", "").TrimEnd('%').Replace("\u00a0", "").Replace("\u202f", "").Trim();
        if (t.StartsWith("- ", StringComparison.Ordinal)) t = "-" + t[2..];
        if (t.Contains(' ') || t.Length == 0 || t.Count(char.IsDigit) > 14) return null;
        double value; int decimals;
        if (english && EnglishThousands().IsMatch(t)) { string whole = t.Trim('(', ')'); decimals = whole.Contains('.') ? whole.Length - whole.LastIndexOf('.') - 1 : 0; value = Parse(whole.Replace(",", "")); if (t[0] == '(') value = -Math.Abs(value); }
        else if (!(english && Point().IsMatch(t)) && Spanish().IsMatch(t)) { decimals = t.TrimEnd(')').Split(',') is [_, var tail] ? tail.Length : 0; value = Parse(t.Trim('(', ')').Replace(".", "").Replace(',', '.')); if (t[0] == '(') value = -Math.Abs(value); }
        else if (English().IsMatch(t) || english && Point().IsMatch(t)) { string whole = t.Trim('(', ')'); decimals = whole.Length - whole.LastIndexOf('.') - 1; value = Parse(whole.Replace(",", "")); if (t[0] == '(') value = -Math.Abs(value); }
        else return null;
        string digits = t.TrimStart('-', '(');
        if (digits.Length > 1 && digits[0] == '0' && digits[1] is not (',' or '.')) return null;
        bool grouped = digits.Count(c => c is '.' or ',') > (decimals > 0 ? 1 : 0) || money.Length > 0;
        string format = (grouped ? "#,##0" : "0") + (decimals > 0 ? "." + new string('0', Math.Min(8, decimals)) : "");
        return percent ? (value / 100, format + "%") : (value, format == "0" ? "" : format + money);
        static double Parse(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    public static byte[] Excel(IReadOnlyList<(string Name, IReadOnlyList<SheetBlock> Blocks)> sheets)
    {
        var zip = new Package();
        var formats = new List<string> { "" };
        var fills = new List<string>();
        var looks = new List<(int Format, int Fill, bool Bold, bool Border, bool Right, bool Wrap)> { (0, 0, false, false, false, false) };
        int Look(string format, string? fill, bool bold, bool border, bool right, bool wrap)
        {
            int At(List<string> all, string v) { int i = all.IndexOf(v); if (i < 0) { all.Add(v); i = all.Count - 1; } return i; }
            var look = (At(formats, format), fill is null ? 0 : At(fills, fill) + 1, bold, border, right, wrap);
            int found = looks.IndexOf(look);
            if (found < 0) { looks.Add(look); found = looks.Count - 1; }
            return found;
        }
        var names = new List<string>();
        for (int n = 0; n < sheets.Count; n++)
        {
            string name = InvalidName().Replace(sheets[n].Name, " ").Trim();
            name = name.Length == 0 ? T($"Hoja {n + 1}") : name.Length > 31 ? name[..31] : name;
            for (int k = 2; names.Contains(name, StringComparer.OrdinalIgnoreCase); k++) name = $"{(name.Length > 26 ? name[..26] : name)} ({k})";
            names.Add(name);
            var rows = new StringBuilder();
            var merges = new List<string>();
            var widths = new List<double>();
            int row = 0;
            foreach (SheetBlock block in sheets[n].Blocks)
            {
                if (row > 0) row++;
                if (block.Table) for (int c = 0; c < block.Widths.Count; c++) { if (widths.Count <= c) widths.Add(0); widths[c] = Math.Max(widths[c], block.Widths[c]); }
                bool english = InEnglish(block);
                foreach (var line in block.Rows)
                {
                    row++;
                    rows.Append($"<row r=\"{row}\">");
                    for (int c = 0; c < line.Count; c++)
                    {
                        if (line[c] is not { } cell) { if (block.Ruled) rows.Append($"<c r=\"{Ref(c, row)}\" s=\"{Look("", null, false, true, false, false)}\"/>"); continue; }
                        if (cell.Rows > 1 || cell.Columns > 1) merges.Add($"{Ref(c, row)}:{Ref(c + cell.Columns - 1, row + cell.Rows - 1)}");
                        if ((cell.Known ?? (cell.Words ? null : Number(cell.Text, english))) is { } number) rows.Append($"<c r=\"{Ref(c, row)}\" s=\"{Look(number.Format, cell.Fill, cell.Bold, block.Ruled, false, false)}\"><v>{number.Value.ToString("R", CultureInfo.InvariantCulture)}</v></c>");
                        else
                        {
                            string text = cell.Text.Length > 32000 ? cell.Text[..32000] : cell.Text;
                            rows.Append($"<c r=\"{Ref(c, row)}\" t=\"inlineStr\" s=\"{Look("", cell.Fill, cell.Bold, block.Ruled, cell.Right, block.Table && text.Contains('\n'))}\"><is><t xml:space=\"preserve\">{Esc(text)}</t></is></c>");
                        }
                    }
                    rows.Append("</row>");
                }
            }
            string cols = widths.Count == 0 ? "" : "<cols>" + string.Concat(widths.Select((w, i) => $"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{N(Math.Clamp(w / 5.2 + 2, 6, 80))}\" customWidth=\"1\"/>")) + "</cols>";
            zip.Add($"xl/worksheets/sheet{n + 1}.xml", Xml + $"<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">{cols}<sheetData>{rows}</sheetData>"
                + (merges.Count > 0 ? $"<mergeCells count=\"{merges.Count}\">{string.Concat(merges.Select(m => $"<mergeCell ref=\"{m}\"/>"))}</mergeCells>" : "") + "</worksheet>");
        }
        zip.Add("[Content_Types].xml", Xml + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>"
            + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>"
            + string.Concat(names.Select((_, i) => $"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>")) + "</Types>");
        zip.Add("_rels/.rels", Xml + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        zip.Add("xl/workbook.xml", Xml + "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>"
            + string.Concat(names.Select((name, i) => $"<sheet name=\"{Esc(name)}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>")) + "</sheets></workbook>");
        zip.Add("xl/_rels/workbook.xml.rels", Xml + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            + string.Concat(names.Select((_, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>"))
            + $"<Relationship Id=\"rId{names.Count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
        string side = " style=\"thin\"><color rgb=\"FF808080\"/>";
        zip.Add("xl/styles.xml", Xml + "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">"
            + (formats.Count > 1 ? $"<numFmts count=\"{formats.Count - 1}\">{string.Concat(formats.Skip(1).Select((f, i) => $"<numFmt numFmtId=\"{165 + i}\" formatCode=\"{Esc(f)}\"/>"))}</numFmts>" : "")
            + "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>"
            + $"<fills count=\"{fills.Count + 2}\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>{string.Concat(fills.Select(f => $"<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF{f}\"/><bgColor indexed=\"64\"/></patternFill></fill>"))}</fills>"
            + $"<borders count=\"2\"><border><left/><right/><top/><bottom/><diagonal/></border><border><left{side}</left><right{side}</right><top{side}</top><bottom{side}</bottom><diagonal/></border></borders>"
            + "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>"
            + $"<cellXfs count=\"{looks.Count}\">" + string.Concat(looks.Select(l => $"<xf numFmtId=\"{(l.Format == 0 ? 0 : 164 + l.Format)}\" fontId=\"{(l.Bold ? 1 : 0)}\" fillId=\"{(l.Fill == 0 ? 0 : l.Fill + 1)}\" borderId=\"{(l.Border ? 1 : 0)}\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\">"
                + $"<alignment vertical=\"top\"{(l.Right ? " horizontal=\"right\"" : "")}{(l.Wrap ? " wrapText=\"1\"" : "")}/></xf>")) + "</cellXfs></styleSheet>");
        return zip.Close();
    }

    [GeneratedRegex(@"[\\/?*\[\]:']")] private static partial Regex InvalidName();
    private static string Ref(int column, int row)
    {
        string s = "";
        for (int c = column + 1; c > 0; c = (c - 1) / 26) s = (char)('A' + (c - 1) % 26) + s;
        return s + row;
    }
}

using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using CalioPdf.Core.Editing;

namespace CalioPdf.Core.Creation;

/// <summary>Word y Excel cuando en el equipo no hay Office ni LibreOffice: el contenido con su formato básico, no una copia exacta.</summary>
public static class OfficeReaders
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main", R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
        S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", A = "http://schemas.openxmlformats.org/drawingml/2006/main", Rel = "http://schemas.openxmlformats.org/package/2006/relationships",
        Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";

    private static XDocument? Xml(ZipArchive zip, string path)
    {
        if (zip.GetEntry(path) is not { } entry) return null;
        if (entry.Length > 80_000_000) throw new NotSupportedException("el documento es demasiado grande.");
        using Stream s = entry.Open();
        using var reader = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }

    private static Dictionary<string, string> Links(ZipArchive zip, string path) =>
        Xml(zip, path)?.Root?.Elements(Rel + "Relationship").ToDictionary(e => (string?)e.Attribute("Id") ?? "", e => (string?)e.Attribute("Target") ?? "") ?? [];

    // ---------- Word ----------

    public static (List<Block> Blocks, Sheet Sheet) Word(byte[] data, Sheet sheet)
    {
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        XElement body = Xml(zip, "word/document.xml")?.Root?.Element(W + "body") ?? throw new NotSupportedException("no es un documento de Word (.docx).");
        Dictionary<string, string> links = Links(zip, "word/_rels/document.xml.rels");
        var styles = (Xml(zip, "word/styles.xml")?.Root?.Elements(W + "style") ?? []).GroupBy(s => Val(s, "styleId") ?? "").ToDictionary(g => g.Key, g => g.First());
        XElement? numbering = Xml(zip, "word/numbering.xml")?.Root;
        XElement? defaults = Xml(zip, "word/styles.xml")?.Root?.Element(W + "docDefaults")?.Element(W + "rPrDefault")?.Element(W + "rPr");
        double basic = Half(defaults) ?? 11;
        var counters = new Dictionary<(string, int), int>();

        if (body.Element(W + "sectPr") is { } section)
        {
            double Twips(string name, string key, double fallback) => double.TryParse(Val(section.Element(W + name), key), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 ? v / 20 : fallback;
            sheet = sheet with { Width = Twips("pgSz", "w", sheet.Width), Height = Twips("pgSz", "h", sheet.Height), Left = Twips("pgMar", "left", sheet.Left), Right = Twips("pgMar", "right", sheet.Right),
                Top = Twips("pgMar", "top", sheet.Top), Bottom = Twips("pgMar", "bottom", sheet.Bottom) };
        }
        string? family = Val(defaults?.Element(W + "rFonts"), "ascii");
        sheet = sheet with { Size = basic, Family = family ?? sheet.Family };
        double wide = sheet.Width - sheet.Left - sheet.Right;
        var blocks = new List<Block>();
        Read(body, blocks);
        return (blocks, sheet);

        static string? Val(XElement? e, string name = "val") => (string?)e?.Attribute(W + name);
        static double? Half(XElement? rPr) => double.TryParse(Val(rPr?.Element(W + "sz")), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v / 2 : null;
        static bool On(XElement? rPr, string name) => rPr?.Element(W + name) is { } e && Val(e) is not ("0" or "false" or "none");

        // El estilo y aquellos en los que se basa, del más cercano al más lejano.
        IEnumerable<XElement> Chain(string? id)
        {
            for (int i = 0; id is not null && i < 12 && styles.TryGetValue(id, out XElement? s); i++, id = Val(s.Element(W + "basedOn"))) yield return s;
        }

        void Read(XElement container, List<Block> to)
        {
            Limits.Deep();
            Limits.Deep();
            foreach (XElement e in container.Elements())
                if (e.Name == W + "p") Paragraph(e, to);
                else if (e.Name == W + "tbl") Table(e, to);
                else if (e.Name == W + "sdt" && e.Element(W + "sdtContent") is { } content) Read(content, to);
        }

        void Paragraph(XElement p, List<Block> to)
        {
            XElement? pPr = p.Element(W + "pPr");
            List<XElement> chain = [.. Chain(Val(pPr?.Element(W + "pStyle")))];
            int heading = 0;
            foreach (XElement s in chain)
            {
                string name = (Val(s.Element(W + "name")) ?? "").ToLowerInvariant();
                if (name == "title") heading = 1;
                else if (name.StartsWith("heading ", StringComparison.Ordinal) && int.TryParse(name[8..], out int level)) heading = Math.Min(level, 6);
                if (heading > 0) break;
            }
            if (pPr?.Element(W + "pageBreakBefore") is not null) to.Add(new NewPage());
            XElement[] looks = [.. chain.Select(s => s.Element(W + "rPr")).OfType<XElement>()];
            var runs = new List<Run>();
            var after = new List<Block>();
            double size = looks.Select(Half).FirstOrDefault(v => v is not null) ?? basic;
            Collect(p, null);

            string? mark = null;
            double indent = 0;
            XElement? numPr = pPr?.Element(W + "numPr") ?? chain.Select(s => s.Element(W + "pPr")?.Element(W + "numPr")).FirstOrDefault(n => n is not null);
            if (numPr is not null && Val(numPr.Element(W + "numId")) is { } id && id != "0")
            {
                int level = int.TryParse(Val(numPr.Element(W + "ilvl")), out int l) ? l : 0;
                string? abstractId = Val(numbering?.Elements(W + "num").FirstOrDefault(n => Val(n, "numId") == id)?.Element(W + "abstractNumId"));
                XElement? lvl = numbering?.Elements(W + "abstractNum").FirstOrDefault(n => Val(n, "abstractNumId") == abstractId)?.Elements(W + "lvl").FirstOrDefault(n => Val(n, "ilvl") == level.ToString(CultureInfo.InvariantCulture));
                counters[(id, level)] = counters.GetValueOrDefault((id, level), int.TryParse(Val(lvl?.Element(W + "start")), out int start) ? start - 1 : 0) + 1;
                foreach (var deeper in counters.Keys.Where(k => k.Item1 == id && k.Item2 > level).ToArray()) counters.Remove(deeper);
                mark = Val(lvl?.Element(W + "numFmt")) switch
                {
                    null or "bullet" => level % 2 == 0 ? "•" : "◦",
                    "none" => null,
                    _ => System.Text.RegularExpressions.Regex.Replace(Val(lvl?.Element(W + "lvlText")) ?? $"%{level + 1}.", "%([1-9])", m =>
                    {
                        int at = m.Groups[1].Value[0] - '1', n = counters.GetValueOrDefault((id, at), 1);
                        return at == level ? Count(n, Val(lvl!.Element(W + "numFmt"))!) : n.ToString(CultureInfo.InvariantCulture);
                    }),
                };
                indent = 18 * level;
            }
            else if (double.TryParse(Val(pPr?.Element(W + "ind"), "left") ?? Val(pPr?.Element(W + "ind"), "start"), NumberStyles.Float, CultureInfo.InvariantCulture, out double left)) indent = Math.Clamp(left / 20, 0, wide * 0.6);

            XElement? spacing = pPr?.Element(W + "spacing") ?? chain.Select(s => s.Element(W + "pPr")?.Element(W + "spacing")).FirstOrDefault(s => s is not null);
            double Space(string name, double fallback) => double.TryParse(Val(spacing, name), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? Math.Min(v / 20, 60) : fallback;
            TextAlign align = (Val(pPr?.Element(W + "jc")) ?? chain.Select(s => Val(s.Element(W + "pPr")?.Element(W + "jc"))).FirstOrDefault(v => v is not null)) switch { "center" => TextAlign.Center, "right" or "end" => TextAlign.Right, _ => TextAlign.Left };
            if (runs.Any(r => r.Text.Trim().Length > 0))
                to.Add(new Words(runs) { Size = size, Heading = heading, Align = align, Mark = mark, Indent = indent, Before = Space("before", 0), After = Space("after", heading > 0 ? 4 : 6), Leading = 1.22, Keep = heading > 0 });
            else if (after.Count == 0) to.Add(new Words(" ") { Size = size, After = Space("after", 2), Leading = 1.1 });
            to.AddRange(after);

            void Collect(XElement from, string? link)
            {
                Limits.Deep();
                foreach (XElement e in from.Elements())
                {
                    if (e.Name == W + "hyperlink") Collect(e, (string?)e.Attribute(R + "id") is { } rid && links.TryGetValue(rid, out string? target) ? target : null);
                    else if (e.Name == W + "ins" || e.Name == W + "smartTag" || e.Name == W + "sdtContent" || e.Name == W + "sdt" || e.Name == W + "fldSimple") Collect(e, link);
                    else if (e.Name == W + "r")
                    {
                        XElement? own = e.Element(W + "rPr");
                        XElement?[] all = [own, .. Chain(Val(own?.Element(W + "rStyle"))).Select(s => s.Element(W + "rPr")), .. looks];
                        bool Is(string name) => all.FirstOrDefault(x => x?.Element(W + name) is not null) is { } x && On(x, name);
                        string? color = all.Select(x => Val(x?.Element(W + "color"))).FirstOrDefault(c => c is not null);
                        var style = new Run("")
                        {
                            Bold = Is("b"), Italic = Is("i"), Underline = Is("u") && link is null, Strike = Is("strike"), Link = link, Scale = (Half(own) ?? size) / size,
                            Color = color is { Length: 6 } && color.All(Uri.IsHexDigit) ? "#" + color : null,
                        };
                        foreach (XElement t in e.Elements())
                            if (t.Name == W + "t") runs.Add(style with { Text = t.Value });
                            else if (t.Name == W + "tab") runs.Add(style with { Text = "\t" });
                            else if (t.Name == W + "noBreakHyphen") runs.Add(style with { Text = "-" });
                            else if (t.Name == W + "br") { if (Val(t, "type") == "page") after.Add(new NewPage()); else runs.Add(style with { Text = "\n" }); }
                            else if (t.Name == W + "drawing" || t.Name == W + "pict") { if (Image(t) is { } picture) after.Add(picture); }
                    }
                }
            }
        }

        Picture? Image(XElement drawing)
        {
            string? id = (string?)drawing.Descendants(A + "blip").FirstOrDefault()?.Attribute(R + "embed");
            if (id is null || !links.TryGetValue(id, out string? target) || zip.GetEntry(target.StartsWith('/') ? target[1..] : "word/" + target) is not { Length: < 120_000_000 } entry) return null;
            try
            {
                using var memory = new MemoryStream();
                using (Stream s = entry.Open()) s.CopyTo(memory);
                PageImage image = PictureReader.Read(memory.ToArray())[0];
                XElement? extent = drawing.Descendants(Wp + "extent").FirstOrDefault();
                double w = double.TryParse((string?)extent?.Attribute("cx"), out double cx) ? cx / 12700 : image.Width * 0.75, h = double.TryParse((string?)extent?.Attribute("cy"), out double cy) ? cy / 12700 : image.Height * 0.75;
                if (w <= 1 || h <= 1) return null;
                return new Picture(image.Image, w, h) { After = 6, Alt = (string?)drawing.Descendants(Wp + "docPr").FirstOrDefault()?.Attribute("descr") is { Length: > 0 } alt ? alt : "Imagen" };
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidDataException or ArgumentException) { return null; }
        }

        void Table(XElement tbl, List<Block> to)
        {
            Limits.Deep();
            double[] widths = [.. (tbl.Element(W + "tblGrid")?.Elements(W + "gridCol") ?? []).Select(c => double.TryParse(Val(c, "w"), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v / 20 : 0)];
            var rows = new List<GridRow>();
            foreach (XElement tr in tbl.Elements(W + "tr"))
            {
                var cells = new List<GridCell>();
                foreach (XElement tc in tr.Elements(W + "tc"))
                {
                    var inside = new List<Block>();
                    XElement? tcPr = tc.Element(W + "tcPr");
                    if (tcPr?.Element(W + "vMerge") is not { } merge || Val(merge) == "restart") Read(tc, inside);
                    if (inside.Count > 0) inside[^1] = inside[^1] with { After = 0 };
                    string? fill = Val(tcPr?.Element(W + "shd"), "fill");
                    cells.Add(new GridCell([.. inside.Where(b => b is not NewPage)]) { Span = int.TryParse(Val(tcPr?.Element(W + "gridSpan")), out int span) ? Math.Clamp(span, 1, 63) : 1, Fill = fill is { Length: 6 } && fill != "FFFFFF" && fill.All(Uri.IsHexDigit) ? "#" + fill : null });
                }
                if (cells.Count > 0) rows.Add(new GridRow(cells));
            }
            if (rows.Count == 0) return;
            int columns = rows.Max(r => r.Cells.Sum(c => c.Span));
            bool ruled = tbl.Element(W + "tblPr")?.Element(W + "tblBorders")?.Elements().Any(b => Val(b) is not ("none" or "nil")) == true || Chain(Val(tbl.Element(W + "tblPr")?.Element(W + "tblStyle"))).Any(s => s.Descendants(W + "tblBorders").Any());
            to.Add(new Grid(rows) { Widths = widths.Length == columns && widths.All(w => w > 0) ? widths : null, Lines = ruled ? "#9AA1AB" : null, After = 8, Pad = 3.5 });
        }
    }

    private static string Count(int n, string format) => format switch
    {
        _ when n < 1 => n.ToString(CultureInfo.InvariantCulture),
        "lowerLetter" => ((char)('a' + (n - 1) % 26)).ToString(), "upperLetter" => ((char)('A' + (n - 1) % 26)).ToString(),
        "lowerRoman" => Roman(n).ToLowerInvariant(), "upperRoman" => Roman(n), _ => n.ToString(CultureInfo.InvariantCulture),
    };

    private static string Roman(int n)
    {
        if (n is < 1 or > 3999) return n.ToString(CultureInfo.InvariantCulture);
        string s = "";
        foreach (var (v, t) in new[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") })
            while (n >= v) { s += t; n -= v; }
        return s;
    }

    // ---------- Excel ----------

    /// <summary>Cada hoja con datos: su nombre y sus filas, con los números, los importes y las fechas escritos como se leen en español.</summary>
    public static List<(string Name, List<string[]> Rows)> Excel(byte[] data)
    {
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        XElement book = Xml(zip, "xl/workbook.xml")?.Root ?? throw new NotSupportedException("no es un libro de Excel (.xlsx).");
        Dictionary<string, string> links = Links(zip, "xl/_rels/workbook.xml.rels");
        string[] shared = [.. (Xml(zip, "xl/sharedStrings.xml")?.Root?.Elements(S + "si") ?? []).Select(si => string.Concat(si.Descendants(S + "t").Where(t => t.Parent?.Name != S + "rPh").Select(t => t.Value)))];
        XElement? styles = Xml(zip, "xl/styles.xml")?.Root;
        var custom = (styles?.Element(S + "numFmts")?.Elements() ?? []).ToDictionary(f => (int?)f.Attribute("numFmtId") ?? 0, f => (string?)f.Attribute("formatCode") ?? "");
        int[] formats = [.. (styles?.Element(S + "cellXfs")?.Elements(S + "xf") ?? []).Select(x => (int?)x.Attribute("numFmtId") ?? 0)];
        DateTime origin = (string?)book.Element(S + "workbookPr")?.Attribute("date1904") is "1" or "true" ? new(1904, 1, 1) : new(1899, 12, 30);
        CultureInfo es = CultureInfo.GetCultureInfo("es-ES");
        var sheets = new List<(string, List<string[]>)>();
        foreach (XElement sheet in book.Element(S + "sheets")?.Elements(S + "sheet") ?? [])
        {
            if ((string?)sheet.Attribute("state") is "hidden" or "veryHidden" || !links.TryGetValue((string?)sheet.Attribute(R + "id") ?? "", out string? target)) continue;
            var cells = new SortedDictionary<int, SortedDictionary<int, string>>();
            int line = 0;
            foreach (XElement row in Xml(zip, target.StartsWith('/') ? target[1..] : "xl/" + target)?.Root?.Element(S + "sheetData")?.Elements(S + "row") ?? [])
            {
                line = (int?)row.Attribute("r") ?? line + 1;
                int column = -1;
                foreach (XElement c in row.Elements(S + "c"))
                {
                    column = (string?)c.Attribute("r") is { } at ? at.TakeWhile(char.IsLetter).Aggregate(0, (n, x) => n * 26 + (x - 'A' + 1)) - 1 : column + 1;
                    string text = Value(c);
                    if (text.Length == 0) continue;
                    if (!cells.TryGetValue(line, out var here)) cells[line] = here = [];
                    here[column] = text;
                }
            }
            if (cells.Count == 0) continue;
            int from = cells.Values.Min(r => r.Keys.First()), to = Math.Min(from + 60, cells.Values.Max(r => r.Keys.Last()));
            sheets.Add(((string?)sheet.Attribute("name") ?? "Hoja", [.. cells.Values.Select(r => Enumerable.Range(from, to - from + 1).Select(i => r.GetValueOrDefault(i, "")).ToArray())]));
        }
        return sheets;

        string Value(XElement c)
        {
            string raw = c.Element(S + "v")?.Value ?? "";
            switch ((string?)c.Attribute("t"))
            {
                case "s": return int.TryParse(raw, out int n) && n >= 0 && n < shared.Length ? shared[n] : "";
                case "inlineStr": return string.Concat(c.Descendants(S + "t").Select(t => t.Value));
                case "b": return raw == "1" ? "Sí" : "No";
                case "str" or "e": return raw;
            }
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return raw;
            int style = (int?)c.Attribute("s") ?? 0, id = style < formats.Length ? formats[style] : 0;
            string code = custom.GetValueOrDefault(id, "") is { Length: <= 255 } known ? known : "";
            string bare = System.Text.RegularExpressions.Regex.Replace(code.Split(';')[0], "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", "").ToLowerInvariant();
            if (id is >= 14 and <= 17 or 22 || bare.Contains('d') || bare.Contains("yy")) return Date(v, v % 1 != 0 && (id == 22 || bare.Contains('h')) ? "dd/MM/yyyy HH:mm" : "dd/MM/yyyy");
            if (id is >= 18 and <= 21 or 45 or 46 or 47 || bare.Contains('h')) return Date(v % 1, "HH:mm");
            bool percent = id is 9 or 10 || bare.Contains('%');
            int decimals = id switch { 2 or 4 or 10 or 39 or 40 or 44 or 43 or 7 or 8 => 2, 1 or 3 or 9 or 37 or 38 or 5 or 6 or 41 or 42 => 0, _ => bare.Split('.') is [_, var d, ..] ? d.TakeWhile(x => x is '0' or '#').Count() : bare.Contains('0') ? 0 : -1 };
            string sign = percent ? " %" : code.Contains('€') || id is 7 or 8 or 44 or 5 or 6 or 42 ? " €" : code.Contains("[$$") ? " $" : "";
            if (percent) v *= 100;
            return decimals < 0 ? v.ToString("G15", es) : v.ToString((id is 3 or 4 || bare.Contains(',') || sign == " €" ? "N" : "F") + Math.Min(decimals, 8), es) + sign;
        }

        string Date(double days, string format) => days is < -600000 or > 2900000 ? "" : origin.AddDays(days).ToString(format, es);
    }
}

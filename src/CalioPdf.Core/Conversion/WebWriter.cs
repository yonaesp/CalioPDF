using System.Globalization;
using System.Text;
using CalioPdf.Core.Editing;
using static CalioPdf.Core.Conversion.Package;

namespace CalioPdf.Core.Conversion;

/// <summary>El documento de corrido, para leer: página web, libro electrónico, Markdown, RTF y texto.</summary>
public static class WebWriter
{
    private const string Css = "body{font-family:%F%,sans-serif;line-height:1.5;max-width:50rem;margin:2rem auto;padding:0 1rem;color:#1a1a1a}img{max-width:100%;height:auto}table{border-collapse:collapse;margin:1em 0;width:100%}"
        + "td,th{border:1px solid #999;padding:.3em .5em;text-align:left;vertical-align:top}table.columnas,table.columnas>tbody>tr>td{border:0}.d{text-align:right}.c{text-align:center}hr{border:0;border-top:1px solid #999}";

    // ───────────────────────── HTML ─────────────────────────

    public static byte[] Html(IReadOnlyList<FlowPage> pages, string title)
    {
        var styles = new FlowStyles(pages);
        string body = Body(FlowStyles.Flowing(pages), styles, i => $"data:image/{(i.Jpeg ? "jpeg" : "png")};base64,{System.Convert.ToBase64String(i.Data)}");
        return Encoding.UTF8.GetBytes($"<!doctype html>\n<html lang=\"{Texts.Language}\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n<title>{Esc(title)}</title>\n<style>{Css.Replace("%F%", $"'{styles.Family.Replace("'", "")}'")}</style>\n</head>\n<body>\n{body}</body>\n</html>\n");
    }

    private static string Body(IReadOnlyList<FlowItem> items, FlowStyles styles, Func<FlowImage, string> source)
    {
        var s = new StringBuilder();
        for (int i = 0; i < items.Count; i++)
            switch (items[i])
            {
                case FlowText t when styles.Level(t) is > 0 and var level: s.Append($"<h{level}>{Lead(t)}{Inline(t.Runs, styles, plainBold: true)}</h{level}>\n"); break;
                case FlowText { Bullet: true }:
                    s.Append("<ul>\n");
                    for (; i < items.Count && items[i] is FlowText { Bullet: true } b; i++) s.Append($"<li>{Inline(b.Runs, styles)}</li>\n");
                    i--;
                    s.Append("</ul>\n");
                    break;
                case FlowText t: s.Append($"<p{Class(t.Align)}>{Lead(t)}{Inline(t.Runs, styles)}</p>\n"); break;
                case FlowLine:
                {
                    // Varias líneas seguidas con sus trozos alineados son una tabla sin rayas; una sola, un párrafo.
                    int to = i;
                    while (to < items.Count && items[to] is FlowLine) to++;
                    if (to - i == 1) s.Append($"<p>{string.Join(" &emsp; ", ((FlowLine)items[i]).Parts.Select(p => Lead(p) + Inline(p.Runs, styles)))}</p>\n");
                    else foreach (SheetBlock block in SheetWriter.Blocks([.. items.Skip(i).Take(to - i)]))
                        s.Append("<table class=\"columnas\"><tbody>\n").Append(string.Concat(block.Rows.Select(r => $"<tr>{string.Concat(r.Select(c => $"<td{(c is { Right: true } ? " class=\"d\"" : "")}>{(c is { Bold: true } ? $"<strong>{Esc(c.Text)}</strong>" : Esc(c?.Text ?? ""))}</td>"))}</tr>\n"))).Append("</tbody></table>\n");
                    i = to - 1;
                    break;
                }
                case FlowImage m: s.Append($"<p><img src=\"{source(m)}\" alt=\"\" width=\"{I(m.Box.Width * 4 / 3)}\"/></p>\n"); break;
                case FlowRule: s.Append("<hr/>\n"); break;
                case FlowTable { Ruled: false } c: foreach (FlowCell cell in c.Cells) s.Append(Body(cell.Items, styles, source)); break;
                case FlowTable t:
                    s.Append("<table><tbody>\n");
                    foreach (var row in t.Cells.GroupBy(c => c.Row))
                        s.Append("<tr>").Append(string.Concat(row.Select(c => $"<td{(c.RowSpan > 1 ? $" rowspan=\"{c.RowSpan}\"" : "")}{(c.ColumnSpan > 1 ? $" colspan=\"{c.ColumnSpan}\"" : "")}{(c.Fill is { } f ? $" style=\"background:#{f}\"" : "")}{(FlowStyles.Texts(c.Items).ToArray() is { Length: > 0 } all && all.All(x => x.Align == TextAlign.Right) ? " class=\"d\"" : "")}>"
                            + string.Join("<br/>", c.Items.SelectMany(x => x is FlowImage m ? [$"<img src=\"{source(m)}\" alt=\"\"/>"] : FlowStyles.Texts([x]).Select(y => Lead(y) + Inline(y.Runs, styles)))) + "</td>"))).Append("</tr>\n");
                    s.Append("</tbody></table>\n");
                    break;
            }
        return s.ToString();
        static string Lead(FlowText t) => t.Mark is null ? "" : Esc(t.Mark) + " ";
        static string Class(TextAlign a) => a switch { TextAlign.Right => " class=\"d\"", TextAlign.Center => " class=\"c\"", _ => "" };
    }

    private static string Inline(IReadOnlyList<FlowRun> runs, FlowStyles styles, bool plainBold = false) => string.Concat(runs.Select(r =>
    {
        string text = Esc(r.Text);
        if (r.Back is not null) text = $"<span style=\"color:#{r.Color};background:#{r.Back}\">{text}</span>";
        else if (r.Color != "000000" && !Dark(r.Color)) text = $"<span style=\"color:#{r.Color}\">{text}</span>";
        if (r.Italic) text = $"<em>{text}</em>";
        return r.Bold && !plainBold ? $"<strong>{text}</strong>" : text;
    }));

    private static bool Dark(string rgb) => System.Convert.ToInt32(rgb[..2], 16) < 64 && System.Convert.ToInt32(rgb[2..4], 16) < 64 && System.Convert.ToInt32(rgb[4..], 16) < 64;

    // ───────────────────────── EPUB ─────────────────────────

    public static byte[] Epub(IReadOnlyList<FlowPage> pages, string title, string author)
    {
        var styles = new FlowStyles(pages);
        // Un capítulo por cada título grande; sin títulos, uno por cada 10 páginas más o menos.
        var chapters = new List<(string Title, List<FlowItem> Items)>();
        int size = 0;
        foreach (FlowItem item in FlowStyles.Flowing(pages))
        {
            int level = item is FlowText t ? styles.Level(t) : 0;
            if (chapters.Count == 0 || level == 1 && chapters[^1].Items.Any(i => i is not FlowText x || styles.Level(x) == 0) || size > 40_000 && level > 0 || size > 120_000)
            {
                chapters.Add((level > 0 ? ((FlowText)item).Text : chapters.Count == 0 ? title : T($"Parte {chapters.Count + 1}"), []));
                size = 0;
            }
            chapters[^1].Items.Add(item);
            size += SheetWriter.Plain(item).Length;
        }
        var zip = new Package();
        // El primero, sin comprimir: así lo pide la norma, para reconocer el fichero por sus primeros bytes.
        zip.Add("mimetype", "application/epub+zip", store: true);
        zip.Add("META-INF/container.xml", Xml + "<container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\"><rootfiles><rootfile full-path=\"OEBPS/libro.opf\" media-type=\"application/oebps-package+xml\"/></rootfiles></container>");
        var manifest = new StringBuilder();
        int images = 0;
        // Sin un capítulo no hay libro: ningún lector abriría el fichero.
        if (chapters.Count == 0) throw new CalioPdf.Core.Tools.ToolError(T("este PDF no tiene texto ni imágenes que pasar a un libro."));
        for (int n = 0; n < chapters.Count; n++)
        {
            string body = Body(chapters[n].Items, styles, i =>
            {
                string file = $"imagen{++images}.{(i.Jpeg ? "jpg" : "png")}";
                zip.Add("OEBPS/" + file, i.Data, store: true);
                manifest.Append($"<item id=\"i{images}\" href=\"{file}\" media-type=\"image/{(i.Jpeg ? "jpeg" : "png")}\"/>");
                return file;
            });
            zip.Add($"OEBPS/c{n + 1}.xhtml", Page(chapters[n].Title, body.Replace("&emsp;", "&#8195;")));
            manifest.Append($"<item id=\"c{n + 1}\" href=\"c{n + 1}.xhtml\" media-type=\"application/xhtml+xml\"/>");
        }
        string index = string.Concat(chapters.Select((c, n) => $"<li><a href=\"c{n + 1}.xhtml\">{Esc(c.Title)}</a></li>"));
        zip.Add("OEBPS/indice.xhtml", Page(T("Índice"), $"<nav epub:type=\"toc\"><h1>{T("Índice")}</h1><ol>{index}</ol></nav>"));
        zip.Add("OEBPS/estilo.css", "body{margin:5%}img{max-width:100%}table{border-collapse:collapse}td{border:1px solid #999;padding:.3em}table.columnas td{border:0}.d{text-align:right}.c{text-align:center}");
        zip.Add("OEBPS/libro.opf", Xml + $"<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"id\" xml:lang=\"{Texts.Language}\"><metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\">"
            + $"<dc:identifier id=\"id\">urn:uuid:{Guid.NewGuid()}</dc:identifier><dc:title>{Esc(title)}</dc:title><dc:language>{Texts.Language}</dc:language>{(author.Length > 0 ? $"<dc:creator>{Esc(author)}</dc:creator>" : "")}<meta property=\"dcterms:modified\">{DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)}</meta></metadata>"
            + $"<manifest><item id=\"nav\" href=\"indice.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/><item id=\"css\" href=\"estilo.css\" media-type=\"text/css\"/>{manifest}</manifest><spine>{string.Concat(chapters.Select((_, n) => $"<itemref idref=\"c{n + 1}\"/>"))}</spine></package>");
        return zip.Close();
        static string Page(string title, string body) => Xml + $"<!DOCTYPE html><html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\" xml:lang=\"{Texts.Language}\" lang=\"{Texts.Language}\"><head><title>{Esc(title)}</title><link rel=\"stylesheet\" type=\"text/css\" href=\"estilo.css\"/></head><body>{body}</body></html>";
    }

    // ───────────────────────── Markdown y texto ─────────────────────────

    /// <summary>Con imágenes, van aparte y con el nombre que se enlaza aquí.</summary>
    public static (string Text, List<(string Name, byte[] Data)> Images) Markdown(IReadOnlyList<FlowPage> pages, string name)
    {
        var styles = new FlowStyles(pages);
        var images = new List<(string, byte[])>();
        var s = new StringBuilder();
        Write(FlowStyles.Flowing(pages));
        return (s.ToString().TrimEnd() + "\n", images);

        void Write(IReadOnlyList<FlowItem> items)
        {
            for (int i = 0; i < items.Count; i++)
                switch (items[i])
                {
                    case FlowText t when styles.Level(t) is > 0 and var level: s.Append(new string('#', level)).Append(' ').Append(Plain(t.Whole)).Append("\n\n"); break;
                    case FlowText { Mark: not null } t:
                        s.Append(t.Bullet ? "-" : t.Mark).Append(' ').Append(Inline(t.Runs)).Append(i + 1 < items.Count && items[i + 1] is FlowText { Mark: not null } ? "\n" : "\n\n");
                        break;
                    case FlowText t: s.Append(Inline(t.Runs)).Append("\n\n"); break;
                    case FlowRule: s.Append("---\n\n"); break;
                    case FlowImage m:
                        string file = $"{name}-imagen{images.Count + 1}.{(m.Jpeg ? "jpg" : "png")}";
                        images.Add((file, m.Data));
                        s.Append($"![]({Uri.EscapeDataString(file)})\n\n");
                        break;
                    case FlowTable { Ruled: false } c: foreach (FlowCell cell in c.Cells) Write(cell.Items); break;
                    case FlowLine:
                    {
                        int to = i;
                        while (to < items.Count && items[to] is FlowLine) to++;
                        if (to - i == 1) s.Append(string.Join(" — ", ((FlowLine)items[i]).Parts.Select(p => (p.Mark is null ? "" : p.Mark + " ") + Inline(p.Runs)))).Append("\n\n");
                        else foreach (SheetBlock b in SheetWriter.Blocks([.. items.Skip(i).Take(to - i)])) Grid(b);
                        i = to - 1;
                        break;
                    }
                    case FlowTable t: foreach (SheetBlock b in SheetWriter.Blocks([t])) Grid(b); break;
                }
        }
        void Grid(SheetBlock b)
        {
            for (int r = 0; r < b.Rows.Count; r++)
            {
                s.Append("| ").AppendJoin(" | ", b.Rows[r].Select(c => Plain(c?.Text ?? "").Replace("|", "\\|").Replace("\n", "<br>"))).Append(" |\n");
                if (r == 0) s.Append('|').Append(string.Concat(b.Rows[0].Select((_, c) => b.Rows.Skip(1).Any(x => x[c] is { Right: true }) ? " ---: |" : " --- |"))).Append('\n');
            }
            s.Append('\n');
        }
        static string Plain(string text)
        {
            var o = new StringBuilder();
            foreach (char c in text) { if (c is '*' or '_' or '`' or '\\' or '[' or ']' or '<') o.Append('\\'); o.Append(c); }
            return o.Length > 0 && o[0] is '#' or '>' or '+' ? "\\" + o : o.ToString();
        }
        static string Inline(IReadOnlyList<FlowRun> runs) => string.Concat(runs.Select(r =>
        {
            string core = r.Text.Trim(), mark = r.Bold && r.Italic ? "***" : r.Bold ? "**" : r.Italic ? "*" : "";
            if (core.Length == 0 || mark.Length == 0) return Plain(r.Text);
            int at = r.Text.IndexOf(core, StringComparison.Ordinal);
            return r.Text[..at] + mark + Plain(core) + mark + r.Text[(at + core.Length)..];
        }));
    }

    public static string PlainText(IReadOnlyList<FlowPage> pages) => string.Join("\r\n\r\n", FlowStyles.Flowing(pages).Select(Line).Where(t => t.Length > 0)) + "\r\n";
    private static string Line(FlowItem i) => i switch
    {
        FlowLine l => string.Join("\t", l.Parts.Select(p => p.Whole)),
        FlowTable { Ruled: true } t => string.Join("\r\n", SheetWriter.Blocks([t])[0].Rows.Select(r => string.Join("\t", r.Select(c => (c?.Text ?? "").Replace("\n", " "))))),
        FlowTable t => string.Join("\r\n\r\n", t.Cells.SelectMany(c => c.Items).Select(Line)),
        _ => SheetWriter.Plain(i)
    };

    // ───────────────────────── RTF ─────────────────────────

    public static byte[] Rtf(IReadOnlyList<FlowPage> pages)
    {
        var fonts = new List<string>();
        var colors = new List<string>();
        var s = new StringBuilder();
        FlowPage first = pages[0];
        var boxes = pages.SelectMany(p => p.Items).Select(i => i.Box).ToList();
        double left = boxes.Count == 0 ? 56 : Math.Clamp(boxes.Min(b => b.Left), 0, first.Width / 2), right = boxes.Count == 0 ? first.Width - 56 : Math.Clamp(boxes.Max(b => b.Right), Math.Min(left + 50, first.Width), first.Width);
        for (int n = 0; n < pages.Count; n++)
        {
            if (n > 0) s.Append("\\page\n");
            Items(pages[n].Items, left, pages[n].Height - 40, false);
        }
        var head = new StringBuilder("{\\rtf1\\ansi\\ansicpg1252\\deff0{\\fonttbl");
        for (int i = 0; i < Math.Max(1, fonts.Count); i++) head.Append($"{{\\f{i}\\fnil {(fonts.Count == 0 ? "Arial" : Text(fonts[i]))};}}");
        head.Append("}{\\colortbl;").Append(string.Concat(colors.Select(c => $"\\red{System.Convert.ToInt32(c[..2], 16)}\\green{System.Convert.ToInt32(c[2..4], 16)}\\blue{System.Convert.ToInt32(c[4..], 16)};"))).Append('}')
            .Append($"\\paperw{I(first.Width * 20)}\\paperh{I(first.Height * 20)}\\margl{I(left * 20)}\\margr{I((first.Width - right) * 20)}\\margt800\\margb600\n").Append(s).Append('}');
        return Encoding.ASCII.GetBytes(head.ToString());

        void Items(IReadOnlyList<FlowItem> items, double from, double y, bool cell)
        {
            for (int n = 0; n < items.Count; n++)
            {
                FlowItem item = items[n];
                double before = Math.Clamp(y - item.Box.Top, 0, 400);
                string end = cell ? n + 1 < items.Count ? "\\par\n" : "" : "\\par\n", start = $"\\pard{(cell ? "\\intbl" : "")}\\sb{I(before * 20)}\\li{I(Math.Max(0, item.Box.Left - from) * 20)}";
                switch (item)
                {
                    case FlowText t:
                        s.Append(start).Append(t.Leading > 0 ? $"\\sl{-I(t.Leading * 20)}\\slmult0" : "").Append(t.Justified ? "\\qj" : t.Align switch { TextAlign.Center => "\\li0\\qc", TextAlign.Right => "\\li0\\qr", _ => "\\ql" }).Append(t.Mark is null ? "" : $"\\li{I(Math.Max(0, t.Box.Left - from + t.Hang) * 20)}\\fi-{I(t.Hang * 20)}\\tx{I(Math.Max(0, t.Box.Left - from + t.Hang) * 20)}").Append(' ');
                        if (t.Mark is not null) { Runs([t.Runs[0] with { Text = t.Mark }]); s.Append("\\tab "); }
                        Runs(t.Runs); s.Append(end); break;
                    case FlowLine l:
                        s.Append(start).Append(string.Concat(l.Parts.Skip(1).Select(p => p.Align == TextAlign.Right ? $"\\tqr\\tx{I((p.Box.Right - from) * 20)}" : $"\\tx{I((p.Box.Left - from) * 20)}"))).Append(' ');
                        for (int p = 0; p < l.Parts.Count; p++) { if (p > 0) s.Append("\\tab "); Runs(l.Parts[p].Runs); }
                        s.Append(end); break;
                    case FlowImage i:
                        s.Append(start).Append($" {{\\pict\\{(i.Jpeg ? "jpegblip" : "pngblip")}\\picwgoal{I(i.Box.Width * 20)}\\pichgoal{I(i.Box.Height * 20)}\n").Append(System.Convert.ToHexString(i.Data)).Append('}').Append(end); break;
                    case FlowRule: s.Append($"\\pard\\sb{I(before * 20)}\\brdrb\\brdrs\\brdrw10 \\par\n"); break;
                    case FlowTable t when !cell: Table(t, from, before); break;
                    // Una tabla dentro de otra: el RTF la admite mal, así que va su texto.
                    case FlowTable t: Items([.. t.Cells.SelectMany(c => c.Items)], from, y, true); break;
                }
                y = item.Box.Bottom;
            }
        }
        void Table(FlowTable t, double from, double before)
        {
            if (before > 2) s.Append($"\\pard\\sl{-I(before * 20)}\\slmult0\\par\n");
            for (int r = 0; r + 1 < t.Rows.Count; r++)
            {
                string line = t.Lines == TableLines.Across ? "\\clbrdrt\\brdrs\\brdrw5\\clbrdrb\\brdrs\\brdrw5" : t.Ruled ? "\\clbrdrt\\brdrs\\brdrw5\\clbrdrl\\brdrs\\brdrw5\\clbrdrb\\brdrs\\brdrw5\\clbrdrr\\brdrs\\brdrw5" : "";
                var columns = new List<(FlowCell? Cell, double Left, double Right)>();
                for (int c = 0; c + 1 < t.Columns.Count;)
                {
                    FlowCell? found = t.Cells.FirstOrDefault(x => r >= x.Row && r < x.Row + x.RowSpan && c >= x.Column && c < x.Column + x.ColumnSpan);
                    int to = Math.Min(t.Columns.Count - 1, c + (found?.ColumnSpan ?? 1));
                    columns.Add((found, t.Columns[c], t.Columns[to]));
                    c = to;
                }
                s.Append($"\\trowd\\trgaph0\\trleft{I((t.Box.Left - from) * 20)}\\trrh{I((t.Rows[r] - t.Rows[r + 1]) * 20)}");
                foreach (var (c, _, x) in columns) s.Append(c is { RowSpan: > 1 } ? c.Row == r ? "\\clvmgf" : "\\clvmrg" : "").Append(line).Append(c?.Fill is { } f ? $"\\clcbpat{Color(f)}" : "").Append($"\\cellx{I((x - from) * 20)}");
                s.Append('\n');
                foreach (var (c, x, _) in columns)
                {
                    if (c is null || c.Row != r || c.Items.Count == 0) s.Append("\\pard\\intbl ");
                    else Items(c.Items, x, t.Rows[r], true);
                    s.Append("\\cell\n");
                }
                s.Append("\\row\n");
            }
        }
        void Runs(IReadOnlyList<FlowRun> runs)
        {
            foreach (FlowRun r in runs)
            {
                string name = FlowStyles.FontName(r.Family);
                int font = fonts.IndexOf(name);
                if (font < 0) { fonts.Add(name); font = fonts.Count - 1; }
                s.Append($"{{\\f{font}\\fs{I(r.Size * 2)}{(r.Bold ? "\\b" : "")}{(r.Italic ? "\\i" : "")}{(r.Color == "000000" ? "" : $"\\cf{Color(r.Color)}")}{(r.Back is null ? "" : $"\\chshdng0\\chcbpat{Color(r.Back)}")} {Text(r.Text)}}}");
            }
        }
        int Color(string rgb) { int i = colors.IndexOf(rgb); if (i < 0) { colors.Add(rgb); i = colors.Count - 1; } return i + 1; }
        static string Text(string text) => string.Concat(text.Select(c => c is '\\' or '{' or '}' ? "\\" + c : c is >= ' ' and < (char)127 ? c.ToString() : c == '\n' ? "\\line " : c < ' ' ? "" : $"\\u{(short)c}?"));
    }
}

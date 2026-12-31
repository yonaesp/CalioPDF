using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using CalioPdf.Core.Editing;

namespace CalioPdf.Core.Creation;

/// <summary>Un capítulo de un libro electrónico (XHTML) pasado a bloques: títulos, párrafos, listas, tablas, citas, código e imágenes. Sin hojas de estilo.</summary>
public static partial class PageReader
{
    /// <param name="load">Da los bytes de una imagen por su dirección, o null si no está.</param>
    public static List<Block> Read(string xhtml, double width, Func<string, byte[]?> load)
    {
        // Las entidades con nombre (&nbsp;, &eacute;) no son de XML: se cambian por su letra, menos las cinco que sí lo son.
        string text = Entity().Replace(Doctype().Replace(xhtml, ""), m => m.Groups[1].Value is "amp" or "lt" or "gt" or "quot" or "apos" ? m.Value : WebUtility.HtmlDecode(m.Value) is var c && c != m.Value ? c : "&amp;" + m.Groups[1].Value + ";");
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = false });
        return Read(XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root!, width, load);
    }

    public static List<Block> Read(XElement root, double width, Func<string, byte[]?> load)
    {
        var blocks = new List<Block>();
        Inside(root.Descendants().FirstOrDefault(e => Name(e) == "body") ?? root, blocks, width, 0, null, load);
        return blocks;
    }

    private static string Name(XElement e) => e.Name.LocalName.ToLowerInvariant();

    private static bool IsBlock(XElement e) => Name(e) is "p" or "div" or "section" or "article" or "main" or "header" or "footer" or "aside" or "nav" or "figure" or "figcaption" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6"
        or "ul" or "ol" or "li" or "dl" or "dt" or "dd" or "table" or "blockquote" or "pre" or "hr" or "address" or "center" or "form" or "fieldset";

    private static void Inside(XElement parent, List<Block> to, double width, double indent, string? bar, Func<string, byte[]?> load)
    {
        Limits.Deep();
        var runs = new List<Run>();
        foreach (XNode node in parent.Nodes())
        {
            // Un contenedor suelto dentro de una línea que lleva bloques dentro (un <a> con un <div>) se trata como un bloque.
            if (node is XElement e && (IsBlock(e) || e.Descendants().Any(IsBlock))) { Flush(); Add(e, to, width, indent, bar, load); }
            else Collect(node, runs, new Run(""), to, width, load);
        }
        Flush();

        void Flush()
        {
            if (Tidy(runs) is { Count: > 0 } clean) to.Add(new Words(clean) { Indent = indent, Bar = bar, After = 7, Align = Align(parent) });
            runs.Clear();
        }
    }

    private static TextAlign Align(XElement e)
    {
        string style = ((string?)e.Attribute("style") ?? "") + " " + (string?)e.Attribute("align");
        return style.Contains("center", StringComparison.OrdinalIgnoreCase) ? TextAlign.Center : style.Contains("right", StringComparison.OrdinalIgnoreCase) && !style.Contains("margin-right", StringComparison.OrdinalIgnoreCase) && !style.Contains("padding-right", StringComparison.OrdinalIgnoreCase) ? TextAlign.Right : TextAlign.Left;
    }

    private static void Add(XElement e, List<Block> to, double width, double indent, string? bar, Func<string, byte[]?> load)
    {
        Limits.Deep();
        string name = Name(e);
        switch (name)
        {
            case "script" or "style" or "head" or "template": return;
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                var title = new List<Run>();
                foreach (XNode n in e.Nodes()) Collect(n, title, new Run(""), to, width, load);
                if (Tidy(title) is { Count: > 0 } clean) to.Add(new Words(clean) { Heading = name[1] - '0', Indent = indent, Align = Align(e) });
                return;
            case "hr": to.Add(new Line { Before = 4, After = 8 }); return;
            case "pre":
                to.Add(new Words([new Run(e.Value.Trim('\n', '\r')) { Mono = true }]) { Size = 9.5, Fill = "#F3F4F6", Indent = indent, After = 10 });
                return;
            case "blockquote": Inside(e, to, width, indent, "#B9C2CF", load); return;
            case "ul" or "ol":
                int number = int.TryParse((string?)e.Attribute("start"), out int start) ? start : 1;
                foreach (XElement li in e.Elements())
                {
                    if (Name(li) != "li") { Add(li, to, width, indent + 18, bar, load); continue; }
                    int first = to.Count;
                    Inside(li, to, width, indent, bar, load);
                    string mark = name == "ol" ? $"{number++}." : "•";
                    for (int i = first; i < to.Count; i++)
                        if (to[i] is Words w) to[i] = i == first ? w with { Mark = mark, After = 3 } : w.Mark is null ? w with { Indent = w.Indent + 18 } : w;
                }
                return;
            case "table": Table(e, to, width, load); return;
            default: Inside(e, to, width, indent + (name == "dd" ? 18 : 0), bar, load); return;
        }
    }

    private static void Table(XElement table, List<Block> to, double width, Func<string, byte[]?> load)
    {
        Limits.Deep();
        XElement[] lines = [.. table.Descendants().Where(r => Name(r) == "tr" && r.Ancestors().First(a => Name(a) == "table") == table)];
        if (lines.Length == 0) { Inside(table, to, width, 0, null, load); return; }
        var rows = new List<GridRow>();
        int columns = 1;
        foreach (XElement tr in lines)
        {
            var cells = new List<GridCell>();
            foreach (XElement cell in tr.Elements().Where(c => Name(c) is "td" or "th"))
            {
                var inside = new List<Block>();
                Inside(cell, inside, width / 2, 0, null, load);
                cells.Add(new GridCell(inside) { Span = int.TryParse((string?)cell.Attribute("colspan"), out int span) ? Math.Clamp(span, 1, 60) : 1 });
            }
            if (cells.Count == 0) continue;
            rows.Add(new GridRow(cells) { Fill = tr.Elements().All(c => Name(c) == "th") ? "#E8ECF2" : null });
            columns = Math.Max(columns, cells.Sum(c => c.Span));
        }
        double size = columns switch { <= 4 => 10, <= 7 => 8.5, <= 10 => 7, _ => 5.5 };
        rows = [.. rows.Select(r => r with { Cells = [.. r.Cells.Select(c => c with { Blocks = [.. c.Blocks.Select((b, i) => b is Words w ? w with { Size = size, Heading = 0, Bold = w.Bold || w.Heading > 0, After = i == c.Blocks.Count - 1 ? 0 : 2 } : b)] })] })];
        to.Add(new Grid(rows) { Header = rows.TakeWhile(r => r.Fill is not null).Count() is var h && h < rows.Count ? h : 0, After = 10, Pad = columns > 7 ? 2.5 : 4 });
    }

    private static void Collect(XNode node, List<Run> runs, Run style, List<Block> to, double width, Func<string, byte[]?> load)
    {
        Limits.Deep();
        if (node is XText text) { runs.Add(style with { Text = Spaces().Replace(text.Value, " ") }); return; }
        if (node is not XElement e) return;
        switch (Name(e))
        {
            case "script" or "style": return;
            case "br": runs.Add(style with { Text = "\n" }); return;
            case "img" or "image":
                string? source = (string?)e.Attribute("src") ?? (string?)e.Attributes().FirstOrDefault(a => a.Name.LocalName == "href");
                if (source is not null && load(Uri.UnescapeDataString(source)) is { } data)
                    try
                    {
                        PageImage image = PictureReader.Read(data)[0];
                        double w = Math.Min(width, image.Width * 0.75);
                        to.Add(new Picture(image.Image, w, w * image.Height / image.Width) { After = 8, Alt = (string?)e.Attribute("alt") is { Length: > 0 } alt ? alt : T("Imagen") });
                    }
                    catch (NotSupportedException) { }
                return;
        }
        Run inner = Name(e) switch
        {
            "b" or "strong" or "th" => style with { Bold = true },
            "i" or "em" or "cite" or "dfn" => style with { Italic = true },
            "u" or "ins" => style with { Underline = true },
            "s" or "del" or "strike" => style with { Strike = true },
            "code" or "kbd" or "samp" or "tt" => style with { Mono = true },
            "small" or "sub" or "sup" => style with { Scale = style.Scale * 0.8 },
            "a" => style with { Link = (string?)e.Attribute("href") },
            _ => style,
        };
        foreach (XNode child in e.Nodes()) Collect(child, runs, inner, to, width, load);
    }

    /// <summary>Como en una página web: los espacios seguidos valen por uno, y los de los extremos sobran.</summary>
    private static List<Run> Tidy(List<Run> runs)
    {
        var clean = new List<Run>();
        bool space = true;
        foreach (Run r in runs)
        {
            string t = space ? r.Text.TrimStart(' ') : r.Text;
            if (t.Length == 0) continue;
            clean.Add(r with { Text = t });
            space = t[^1] is ' ' or '\n';
        }
        while (clean.Count > 0 && clean[^1].Text.TrimEnd() is var end && end.Length < clean[^1].Text.Length)
            if (end.Length == 0) clean.RemoveAt(clean.Count - 1); else clean[^1] = clean[^1] with { Text = end };
        return clean;
    }

    [GeneratedRegex(@"&([A-Za-z][A-Za-z0-9]*);")]
    private static partial Regex Entity();
    [GeneratedRegex(@"<!DOCTYPE[^>\[]*(\[[^\]]*\])?[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Doctype();
    [GeneratedRegex(@"[ \t\r\n\f]+")]
    private static partial Regex Spaces();
}

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CalioPdf.Core.Editing;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace CalioPdf.Core.Creation;

/// <summary>Texto, Markdown y CSV pasados a bloques.</summary>
public static partial class TextReaders
{
    /// <summary>El texto de un fichero: con su marca si la lleva, UTF-8 si es válido y, si no, el de Windows en español.</summary>
    public static string Decode(byte[] data)
    {
        if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return Encoding.UTF8.GetString(data.AsSpan(3));
        if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(data.AsSpan(2));
        if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(data.AsSpan(2));
        try { return new UTF8Encoding(false, true).GetString(data); }
        catch (DecoderFallbackException) { return CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(data); }
    }

    /// <summary>Texto sin formato. Si va en columnas o es código, con letra de ancho fijo para que no se descuadre.</summary>
    public static List<Block> Plain(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = text.Split('\n');
        int filled = lines.Count(l => l.Trim().Length > 0), aligned = lines.Count(l => Aligned().IsMatch(l));
        bool mono = filled > 0 && aligned > Math.Max(2, filled * 0.2);
        var blocks = new List<Block>();
        // Un salto de página del texto (^L) lo es también en el PDF.
        foreach (string page in text.Split('\f'))
        {
            if (blocks.Count > 0) blocks.Add(new NewPage());
            foreach (string part in BlankLines().Split(page.Trim('\n')))
                if (part.Trim().Length > 0) blocks.Add(new Words([new Run(part.TrimEnd()) { Mono = mono }]) { Size = mono ? 10 : 0, After = mono ? 10 : 8, Leading = mono ? 1.2 : 1.3 });
        }
        return blocks;
    }

    // ---------- CSV ----------

    public static List<string[]> Rows(string text)
    {
        char separator = new[] { ';', '\t', ',', '|' }.OrderByDescending(c => Score(text, c)).First();
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i <= text.Length; i++)
        {
            char c = i < text.Length ? text[i] : '\n';
            if (quoted && i < text.Length)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
            }
            else if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == separator) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n')
            {
                row.Add(cell.ToString().TrimEnd('\r'));
                cell.Clear();
                if (row.Count > 1 || row[0].Length > 0) rows.Add([.. row]);
                row.Clear();
            }
            else cell.Append(c);
        }
        return rows;
    }

    // El separador que sale el mismo número de veces en las primeras líneas.
    private static double Score(string text, char c)
    {
        int[] counts = [.. text.Split('\n').Where(l => l.Trim().Length > 0).Take(20).Select(l => l.Count(x => x == c))];
        return counts.Length == 0 || counts.Max() == 0 ? 0 : counts.Average() * counts.Count(n => n == counts[0]) / counts.Length;
    }

    /// <summary>Una tabla con la primera fila de cabecera y los números a la derecha.</summary>
    public static Grid Table(IReadOnlyList<string[]> rows, double size, bool header = true)
    {
        int columns = rows.Max(r => r.Length);
        if ((long)columns * rows.Count > 2_000_000 || columns > 2000) throw new NotSupportedException(T("la tabla es demasiado grande para pasarla a PDF."));
        bool[] numeric = [.. Enumerable.Range(0, columns).Select(c => rows.Skip(header ? 1 : 0).Select(r => c < r.Length ? r[c].Trim() : "").Where(v => v.Length > 0).Take(200).ToList() is { Count: > 0 } v && v.All(x => Number().IsMatch(x)))];
        return new Grid([.. rows.Select((r, n) => new GridRow([.. Enumerable.Range(0, columns).Select(c =>
            new GridCell([new Words(c < r.Length ? r[c] : "") { Size = size, After = 0, Align = numeric[c] ? TextAlign.Right : TextAlign.Left }]))]) { Fill = header && n == 0 ? "#E8ECF2" : n % 2 == 0 ? "#F8F9FB" : null })])
            { Header = header ? 1 : 0, Pad = 3.5 };
    }

    // ---------- Markdown ----------

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseGridTables().UseTaskLists().UseEmphasisExtras().UseAutoLinks().UseYamlFrontMatter().Build();

    /// <param name="folder">De dónde salen las imágenes del documento. Las de internet no se descargan: queda su enlace.</param>
    public static List<Block> Markdown(string text, string? folder, double width)
    {
        var blocks = new List<Block>();
        foreach (Markdig.Syntax.Block b in Markdig.Markdown.Parse(text, Pipeline)) Add(b, 0, blocks, folder, width, null);
        return blocks;
    }

    private static void Add(Markdig.Syntax.Block block, double indent, List<Block> to, string? folder, double width, string? bar)
    {
        Limits.Deep();
        switch (block)
        {
            case HeadingBlock h: to.Add(new Words(Inline(h.Inline)) { Heading = Math.Clamp(h.Level, 1, 6), Indent = indent, Bar = bar }); break;
            case ParagraphBlock p:
                foreach (LinkInline i in (p.Inline?.Descendants<LinkInline>() ?? []).Where(l => l.IsImage))
                    if (Load(i, folder, width - indent) is { } picture) to.Add(picture);
                List<Run> runs = Inline(p.Inline, folder);
                if (runs.Any(r => r.Text.Trim().Length > 0)) to.Add(new Words(runs) { Indent = indent, Bar = bar, After = 8, Color = bar is null ? null : "#4A4F57" });
                break;
            case Markdig.Extensions.Yaml.YamlFrontMatterBlock: break;
            case CodeBlock c:
                to.Add(new Words([new Run(c.Lines.ToString().TrimEnd('\n')) { Mono = true }]) { Size = 9.8, Fill = "#F3F4F6", Indent = indent, After = 10, Leading = 1.3 });
                break;
            case QuoteBlock q: foreach (Markdig.Syntax.Block b in q) Add(b, indent, to, folder, width, "#B9C2CF"); break;
            case ListBlock l:
                int n = int.TryParse(l.OrderedStart, out int start) ? start : 1;
                foreach (ListItemBlock item in l.OfType<ListItemBlock>())
                {
                    string mark = l.IsOrdered ? $"{n++}." : "•";
                    bool first = true;
                    foreach (Markdig.Syntax.Block b in item)
                    {
                        if (first && b is ParagraphBlock p)
                        {
                            if (p.Inline?.FirstChild is TaskList task) mark = task.Checked ? "☑" : "☐";
                            to.Add(new Words(Inline(p.Inline, folder)) { Indent = indent, Mark = mark, After = l.IsLoose ? 6 : 3, Bar = bar });
                        }
                        else Add(b, indent + 18, to, folder, width, bar);
                        first = false;
                    }
                }
                if (to.Count > 0) to[^1] = to[^1] with { After = 8 };
                break;
            case Table t:
                to.Add(new Grid([.. t.OfType<TableRow>().Select(r => new GridRow([.. r.OfType<TableCell>().Select((c, k) =>
                {
                    var inside = new List<Block>();
                    foreach (Markdig.Syntax.Block b in c) Add(b, 0, inside, folder, width, null);
                    TextAlign align = k < t.ColumnDefinitions.Count ? t.ColumnDefinitions[k].Alignment switch { TableColumnAlign.Center => TextAlign.Center, TableColumnAlign.Right => TextAlign.Right, _ => TextAlign.Left } : TextAlign.Left;
                    return new GridCell([.. inside.Select(b => b is Words w ? w with { Align = align, After = 0, Size = 10 } : b)]) { Span = Math.Max(1, c.ColumnSpan) };
                })]) { Fill = r.IsHeader ? "#E8ECF2" : null }).Where(r => r.Cells.Count > 0)]) { Header = t.OfType<TableRow>().TakeWhile(r => r.IsHeader).Count(), After = 12 });
                break;
            case ThematicBreakBlock: to.Add(new Line { Before = 6, After = 10 }); break;
            case HtmlBlock html:
                string plain = System.Net.WebUtility.HtmlDecode(Tags().Replace(html.Lines.ToString(), "")).Trim();
                if (plain.Length > 0) to.Add(new Words(plain) { Indent = indent, After = 8 });
                break;
            case ContainerBlock many: foreach (Markdig.Syntax.Block b in many) Add(b, indent, to, folder, width, bar); break;
            case LeafBlock { Inline: { } inline }: to.Add(new Words(Inline(inline)) { Indent = indent }); break;
        }
    }

    /// <summary>Fuera de la carpeta del documento y de la de encima, que es donde suelen estar sus imágenes: un texto ajeno podría meter en el PDF una foto tuya de otro sitio.</summary>
    private static bool Away(string path, string folder)
    {
        string own = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), home = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        string? above = Path.GetDirectoryName(own);
        // La de encima no vale si es la del usuario o la raíz: ahí está todo.
        if (above is null || Path.GetDirectoryName(above) is null || home.Length > 0 && (home.Equals(above, StringComparison.OrdinalIgnoreCase) || home.StartsWith(Path.TrimEndingDirectorySeparator(above) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) above = own;
        return !path.StartsWith(Path.TrimEndingDirectorySeparator(above) + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    private static Picture? Load(LinkInline link, string? folder, double width)
    {
        if (folder is null || link.Url is not { Length: > 0 } url || url.Contains("://") || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            string path = Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(url).Replace('/', Path.DirectorySeparatorChar)));
            // Una dirección a otro equipo (\\servidor\…) haría que Windows se identificase allí con la cuenta del usuario.
            if (!string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase) || !File.Exists(path) || Away(path, folder) || new FileInfo(path).Length is 0 or > 400_000_000) return null;
            PageImage image = PictureReader.Read(File.ReadAllBytes(path))[0];
            double k = 72 / (image.Dpi > 0 ? image.Dpi : 96), w = Math.Min(width, image.Width * k);
            return new Picture(image.Image, w, w * image.Height / image.Width) { After = 8, Alt = link.FirstChild?.ToString() is { Length: > 0 } alt ? alt : T("Imagen") };
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    private static List<Run> Inline(ContainerInline? container, string? folder = null)
    {
        var runs = new List<Run>();
        if (container is not null) Walk(container, new Run(""));
        return runs;

        void Walk(ContainerInline inside, Run style)
        {
            Limits.Deep();
            foreach (Inline i in inside)
                switch (i)
                {
                    case LiteralInline l: runs.Add(style with { Text = l.Content.ToString() }); break;
                    case CodeInline c: runs.Add(style with { Text = c.Content, Mono = true, Color = "#8A2C4B" }); break;
                    case LineBreakInline b: runs.Add(style with { Text = b.IsHard ? "\n" : " " }); break;
                    case HtmlEntityInline e: runs.Add(style with { Text = e.Transcoded.ToString() }); break;
                    case AutolinkInline a: runs.Add(style with { Text = a.Url, Link = a.IsEmail ? "mailto:" + a.Url : a.Url }); break;
                    case HtmlInline h: if (h.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase)) runs.Add(style with { Text = "\n" }); break;
                    case TaskList: break;
                    case LinkInline { IsImage: true } image when Load(image, folder, 10) is not null: break;
                    case LinkInline link: Walk(link, style with { Link = link.Url }); break;
                    case EmphasisInline em:
                        Walk(em, em.DelimiterChar switch
                        {
                            '~' when em.DelimiterCount == 2 => style with { Strike = true },
                            '+' => style with { Underline = true },
                            '~' or '^' or '=' => style,
                            _ => em.DelimiterCount >= 2 ? style with { Bold = true } : style with { Italic = true },
                        });
                        break;
                    case ContainerInline c: Walk(c, style); break;
                }
        }
    }

    [GeneratedRegex(@"\S {3,}\S|^\s{4,}\S|\t")]
    private static partial Regex Aligned();
    [GeneratedRegex(@"\n[ \t]*\n")]
    private static partial Regex BlankLines();
    [GeneratedRegex(@"^[-+]?[\d.,\s]+\s*(€|%|\$|£)?$")]
    private static partial Regex Number();
    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();
}

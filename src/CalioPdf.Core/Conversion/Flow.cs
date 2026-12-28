using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using CalioPdf.Core.Fonts;

namespace CalioPdf.Core.Conversion;

/// <summary>Lo común a todos los formatos: títulos, nombres de letra, y el documento seguido, sin los cortes de página.</summary>
public sealed partial class FlowStyles
{
    private readonly double[] _titles;
    public double Body { get; }
    public string Family { get; }

    public FlowStyles(IReadOnlyList<FlowPage> pages)
    {
        FlowText[] texts = [.. pages.SelectMany(p => Texts(p.Items))];
        var runs = texts.SelectMany(t => t.Runs).ToList();
        Body = runs.Count == 0 ? 11 : runs.GroupBy(r => r.Size).MaxBy(g => g.Sum(r => r.Text.Length))!.Key;
        Family = runs.Count == 0 ? "Arial" : FontName(runs.GroupBy(r => r.Family).MaxBy(g => g.Sum(r => r.Text.Length))!.Key);
        _titles = [.. pages.SelectMany(p => Texts(p.Items, tables: false)).Where(IsTitle).Select(t => t.Size).Distinct().OrderDescending().Take(3)];
    }

    private bool IsTitle(FlowText t) => !t.Bullet && t.Lines <= 3 && t.Text.Length is > 1 and < 160 && t.Size >= Body * 1.15 && t.Text.Any(char.IsLetter);

    /// <summary>1 a 3 si es un título; 0 si es texto normal.</summary>
    public int Level(FlowText t) => IsTitle(t) ? Array.IndexOf(_titles, t.Size) + 1 is > 0 and var n ? n : 3 : 0;

    public static IEnumerable<FlowText> Texts(IEnumerable<FlowItem> items, bool tables = true)
    {
        foreach (FlowItem item in items)
            if (item is FlowText t) yield return t;
            else if (item is FlowLine l) { foreach (FlowText p in l.Parts) yield return p; }
            else if (item is FlowTable b && (tables || !b.Ruled)) foreach (FlowText p in Texts(b.Cells.SelectMany(c => c.Items), tables)) yield return p;
    }

    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["timesnewroman"] = "Times New Roman", ["times"] = "Times New Roman", ["timesroman"] = "Times New Roman", ["helvetica"] = "Arial", ["helveticaneue"] = "Helvetica Neue", ["arial"] = "Arial",
        ["arialnarrow"] = "Arial Narrow", ["arialblack"] = "Arial Black", ["couriernew"] = "Courier New", ["courier"] = "Courier New", ["segoeui"] = "Segoe UI", ["trebuchet"] = "Trebuchet MS",
        ["bookantiqua"] = "Book Antiqua", ["bookmanoldstyle"] = "Bookman Old Style", ["centurygothic"] = "Century Gothic", ["comicsans"] = "Comic Sans MS", ["dejavusans"] = "DejaVu Sans",
        ["dejavuserif"] = "DejaVu Serif", ["dejavusansmono"] = "DejaVu Sans Mono", ["opensans"] = "Open Sans", ["sourcesanspro"] = "Source Sans Pro", ["palatinolinotype"] = "Palatino Linotype"
    };

    /// <summary>El nombre con el que Word conoce la letra: en el PDF va pegado («TimesNewRoman»).</summary>
    public static string FontName(string family)
    {
        if (Names.TryGetValue(FontNames.Normalize(family), out string? known)) return known;
        string name = family.Split(',', '+')[^1].Replace('_', ' ').Trim();
        name = name.Contains(' ') ? name : CamelCase().Replace(name.Split('-')[0], "$1 $2");
        // El nombre lo pone el PDF y acaba dentro de una hoja de estilos o de un XML: solo letras, cifras y poco más.
        name = string.Concat(name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-')).Trim();
        return name.Length is 0 or > 100 ? "Arial" : name;
    }
    [GeneratedRegex("([a-z])([A-Z])")] private static partial Regex CamelCase();
    [GeneratedRegex(@"\d+")] internal static partial Regex Digits();

    /// <summary>Lo que identifica una cabecera o un pie: su texto sin las cifras, o su imagen, y a qué altura va.</summary>
    public static string Key(FlowItem i) => i switch
    {
        FlowText t => Digits().Replace(t.Whole, "#").Trim(),
        FlowLine l => Digits().Replace(string.Join("|", l.Parts.Select(p => p.Text)), "#").Trim(),
        FlowImage m => $"imagen {m.Data.Length} {Package.I(m.Box.Left / 4)} {Package.I(m.Box.Width / 4)} {Package.I(m.Box.Bottom / 4)}",
        FlowTable { Ruled: false } t => string.Join("¦", t.Cells.SelectMany(c => c.Items).Select(Key)),
        _ => ""
    };
    public static bool IsEdge(FlowItem i, FlowPage p) => i.Box.Bottom > p.Height * 0.84 || i.Box.Top < p.Height * (i is FlowImage ? 0.2 : 0.13);

    /// <summary>Las cabeceras y los pies: lo que sale en el borde de la mayoría de las páginas.</summary>
    public static HashSet<string> Repeated(IReadOnlyList<FlowPage> pages, int least = 3) => pages.Count < least ? [] :
        [.. pages.SelectMany(p => p.Items.Where(i => IsEdge(i, p)).Select(Key).Where(k => k.Length > 0).Distinct()).GroupBy(k => k).Where(g => g.Count() >= Math.Max(least, pages.Count * 0.6)).Select(g => g.Key)];

    /// <summary>El documento de corrido: sin las cabeceras y pies que se repiten, y con los párrafos que partió el salto de página unidos.</summary>
    public static List<FlowItem> Flowing(IReadOnlyList<FlowPage> pages)
    {
        HashSet<string> repeated = Repeated(pages);
        var all = new List<FlowItem>();
        foreach (FlowPage page in pages)
        {
            bool first = true;
            foreach (FlowItem item in page.Items)
            {
                if (IsEdge(item, page) && repeated.Contains(Key(item))) continue;
                if (first && item is FlowText { Mark: null } now && all.Count > 0 && all[^1] is FlowText last && last.Lines > 1 && last.Text.Length > 0 && now.Text.Length > 0
                    && char.IsLower(now.Text[0]) && !".:;?!".Contains(last.Text[^1]) && Math.Abs(last.Size - now.Size) < 0.3)
                    all[^1] = last with { Runs = [.. last.Runs, now.Runs[0] with { Text = " " + now.Runs[0].Text }, .. now.Runs.Skip(1)] };
                else all.Add(item);
                first = false;
            }
        }
        return all;
    }
}

/// <summary>Un fichero comprimido con XML dentro: lo que son un Word, un Excel, un PowerPoint y un EPUB.</summary>
internal sealed class Package
{
    private readonly MemoryStream _stream = new();
    private readonly ZipArchive _zip;
    public Package() => _zip = new ZipArchive(_stream, ZipArchiveMode.Create, true);

    public void Add(string name, string text, bool store = false) => Add(name, new UTF8Encoding(false).GetBytes(text), store);
    public void Add(string name, byte[] data, bool store = false)
    {
        using Stream s = _zip.CreateEntry(name, store ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open();
        s.Write(data);
    }
    public byte[] Close() { _zip.Dispose(); return _stream.ToArray(); }

    public const string Xml = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";

    /// <summary>El texto, sin lo que el XML no admite.</summary>
    public static string Esc(string text)
    {
        var s = new StringBuilder(text.Length + 8);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { s.Append(c).Append(text[++i]); continue; }
            if (char.IsSurrogate(c) || c < 0x20 && c is not ('\t' or '\n') || c is '\uFFFE' or '\uFFFF') continue;
            s.Append(c switch { '&' => "&amp;", '<' => "&lt;", '>' => "&gt;", '"' => "&quot;", _ => c.ToString() });
        }
        return s.ToString();
    }
    public static string N(double v, int decimals = 2) => Math.Round(v, decimals).ToString("0.######", CultureInfo.InvariantCulture);
    public static int I(double v) => (int)Math.Round(v);
}

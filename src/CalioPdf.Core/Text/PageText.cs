using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Rendering;

/// <summary>Una letra con su caja, en el espacio de usuario PDF. Los saltos de línea que añade PDFium no tienen caja.</summary>
public readonly record struct PageLetter(string Text, double Left, double Bottom, double Right, double Top)
{
    public bool HasBox => Right > Left && Top > Bottom;
}

/// <summary>El texto de una página en orden de lectura: seleccionar, copiar y buscar.</summary>
public sealed class PageText(IReadOnlyList<PageLetter> letters)
{
    public static readonly PageText Empty = new([]);
    public IReadOnlyList<PageLetter> Letters { get; } = letters;

    /// <summary>La letra bajo el punto o, si no hay, la más cercana de la línea más cercana. -1 si la página no tiene texto o,
    /// con <paramref name="reach"/>, si queda más lejos.</summary>
    public int Hit(double x, double y, double reach = double.MaxValue)
    {
        int best = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < Letters.Count; i++)
        {
            PageLetter l = Letters[i];
            if (!l.HasBox) continue;
            double dx = Math.Max(0, Math.Max(l.Left - x, x - l.Right)), dy = Math.Max(0, Math.Max(l.Bottom - y, y - l.Top));
            if (Math.Max(dx, dy) > reach) continue;
            double score = dx + dy * 4; // manda la línea
            if (score < bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    public string Copy(int from, int to)
    {
        (from, to) = (Math.Min(from, to), Math.Max(from, to));
        if (from < 0 || Letters.Count == 0) return "";
        return string.Concat(Letters.Skip(from).Take(to - from + 1).Select(l => l.Text)).Replace("\r\n", "\n").Replace('\r', '\n');
    }

    /// <summary>El texto de una zona, en orden de lectura: las letras con el centro dentro.</summary>
    public string Copy(PdfContentBounds area)
    {
        var sb = new StringBuilder();
        // Lo que separa dos letras de dentro: un salto, si entre medias acaba el renglón; si no, un espacio.
        bool line = false, space = false;
        foreach (PageLetter l in Letters)
        {
            if (l.Text.AsSpan().ContainsAny('\r', '\n')) { line = true; continue; }
            double x = (l.Left + l.Right) / 2, y = (l.Bottom + l.Top) / 2;
            if (string.IsNullOrWhiteSpace(l.Text) || !l.HasBox || x < area.Left || x > area.Right || y < area.Bottom || y > area.Top) { space = true; continue; }
            if (sb.Length > 0 && (line || space)) sb.Append(line ? '\n' : ' ');
            line = space = false;
            sb.Append(l.Text);
        }
        return sb.ToString();
    }

    public (int From, int To) WordAt(int index)
    {
        if (index < 0 || index >= Letters.Count) return (index, index);
        bool Word(int i) => Letters[i].HasBox && !string.IsNullOrWhiteSpace(Letters[i].Text);
        int a = index, b = index;
        while (a > 0 && Word(a - 1)) a--;
        while (b < Letters.Count - 1 && Word(b + 1)) b++;
        return (a, b);
    }

    /// <summary>Las cajas de un tramo, una por línea.</summary>
    public IReadOnlyList<PdfContentBounds> Boxes(int from, int to)
    {
        (from, to) = (Math.Min(from, to), Math.Max(from, to));
        var boxes = new List<PdfContentBounds>();
        PdfContentBounds? current = null;
        for (int i = Math.Max(0, from); i <= to && i < Letters.Count; i++)
        {
            PageLetter l = Letters[i];
            if (!l.HasBox) continue;
            if (current is { } c)
            {
                double shared = Math.Min(c.Top, l.Top) - Math.Max(c.Bottom, l.Bottom), height = l.Top - l.Bottom;
                if (shared > height * 0.5 && l.Left >= c.Left - height && l.Left - c.Right < height * 3)
                {
                    current = new(Math.Min(c.Left, l.Left), Math.Min(c.Bottom, l.Bottom), Math.Max(c.Right, l.Right), Math.Max(c.Top, l.Top));
                    continue;
                }
                boxes.Add(c);
            }
            current = new(l.Left, l.Bottom, l.Right, l.Top);
        }
        if (current is { } last) boxes.Add(last);
        return boxes;
    }

    private (string Text, List<int> Map)? _folded;

    /// <summary>Busca sin distinguir mayúsculas ni tildes, y aunque la frase siga en la línea de abajo.</summary>
    public IReadOnlyList<(int From, int To)> Find(string query, bool wholeWord = false, bool matchCase = false)
    {
        if (matchCase) return Find(Fold(Letters.Select(l => l.Text), true), query, wholeWord, true);
        _folded ??= Fold(Letters.Select(l => l.Text), false);
        return Find(_folded.Value, query, wholeWord, false);
    }

    /// <summary>¿Lleva comodines? «?» vale por una letra y «*» por varias, o por ninguna.</summary>
    public static bool HasWildcards(string query) => query.AsSpan().IndexOfAny('*', '?') >= 0 && query.Any(char.IsLetterOrDigit);

    /// <summary>Como <see cref="Find(string, bool, bool)"/>, con comodines. En medio, «*» salta hasta 80 caracteres, también espacios; en una punta, llega hasta donde acaba la palabra.</summary>
    public IReadOnlyList<(int From, int To)> FindWild(string query)
    {
        if (!HasWildcards(query)) return Find(query);
        string wanted = Fold(query.Select(c => c.ToString()), false).Text.Trim();
        var pattern = new StringBuilder();
        for (int i = 0; i < wanted.Length; i++)
        {
            if (wanted[i] == '*' && i > 0 && wanted[i - 1] == '*') continue;
            pattern.Append(wanted[i] switch { '?' => @"\S", '*' when wanted[..i].Trim('*').Length == 0 || wanted[i..].Trim('*').Length == 0 => @"\S*", '*' => ".{0,80}?", var c => Regex.Escape(c.ToString()) });
        }
        _folded ??= Fold(Letters.Select(l => l.Text), false);
        var (text, index) = _folded.Value;
        // NonBacktracking: por muchos asteriscos que lleve, tarda lo que mide el texto.
        var found = new List<(int, int)>();
        foreach (ValueMatch m in Regex.EnumerateMatches(text, pattern.ToString(), RegexOptions.NonBacktracking | RegexOptions.CultureInvariant))
            if (m.Length > 0) found.Add((index[m.Index], index[m.Index + m.Length - 1]));
        return found;
    }

    /// <summary>Lo mismo en un texto suelto: el primer y el último carácter de cada aparición.</summary>
    public static IReadOnlyList<(int From, int To)> FindIn(string text, string query, bool wholeWord = false, bool matchCase = false) =>
        Find(Fold(text.Select(c => c.ToString()), matchCase), query, wholeWord, matchCase);

    private static List<(int From, int To)> Find((string Text, List<int> Map) folded, string query, bool wholeWord, bool matchCase)
    {
        string wanted = Fold(query.Select(c => c.ToString()), matchCase).Text.Trim();
        if (wanted.Length == 0) return [];
        var (text, index) = folded;
        var found = new List<(int, int)>();
        for (int at = text.IndexOf(wanted, StringComparison.Ordinal); at >= 0; at = text.IndexOf(wanted, at + wanted.Length, StringComparison.Ordinal))
        {
            int end = at + wanted.Length;
            bool Letter(int i) => i >= 0 && i < text.Length && char.IsLetterOrDigit(text[i]);
            if (!wholeWord || !Letter(at - 1) && !Letter(end)) found.Add((index[at], index[end - 1]));
        }
        return found;
    }

    /// <summary>Sin tildes ni mayúsculas (salvo que se pida distinguirlas) y con los blancos seguidos en uno. El mapa dice de qué pieza sale cada carácter.</summary>
    private static (string Text, List<int> Map) Fold(IEnumerable<string> pieces, bool exact)
    {
        var sb = new StringBuilder();
        var map = new List<int>();
        int i = -1;
        foreach (string piece in pieces)
        {
            i++;
            foreach (char c in exact ? piece : piece.Normalize(NormalizationForm.FormKD))
            {
                if (!exact && CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format) continue;
                char folded = char.IsWhiteSpace(c) ? ' ' : exact ? c : char.ToLowerInvariant(c);
                if (folded == ' ' && sb.Length > 0 && sb[^1] == ' ') continue;
                sb.Append(folded);
                map.Add(i);
            }
        }
        return (sb.ToString(), map);
    }
}

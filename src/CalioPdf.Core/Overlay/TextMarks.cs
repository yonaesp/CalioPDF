using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using KillerPdf.Engine.Fonts;

namespace CalioPdf.Core.Overlay;

/// <summary>Un trozo de texto que se está escribiendo, y lo que hay seleccionado.</summary>
public readonly record struct Written(string Text, int From, int To);

/// <summary>Viñetas, numeración, superíndices y subíndices de los textos que se añaden. Todo es texto normal: se copia y se vuelve a editar en cualquier programa.</summary>
public static partial class TextMarks
{
    // ───────────────────────── Viñetas y números ─────────────────────────

    // Una letra sola con punto no cuenta: «A. García» no es una lista.
    [GeneratedRegex(@"^([ \t]*)(?:([•◦▪–*-])|(\d{1,2})([.)])|([a-z])(\)))[ \t]+", RegexOptions.CultureInvariant)]
    private static partial Regex Start();

    /// <summary>Lo que ocupa la viñeta o el número con que empieza una línea; cero si no lleva.</summary>
    public static int Prefix(string line) => Start().Match(line) is { Success: true } m ? m.Length : 0;

    private static string? After(string line)
    {
        if (Start().Match(line) is not { Success: true } m) return null;
        if (m.Groups[2].Success) return m.Value;
        string gap = m.Value[(m.Groups[3].Success ? m.Groups[4] : m.Groups[6]).Index..][1..];
        if (m.Groups[3].Success) return $"{m.Groups[1].Value}{int.Parse(m.Groups[3].ValueSpan, CultureInfo.InvariantCulture) + 1}{m.Groups[4].Value}{gap}";
        return m.Groups[5].Value == "z" ? null : $"{m.Groups[1].Value}{(char)(m.Groups[5].Value[0] + 1)}){gap}";
    }

    /// <summary>Con saltos de una sola letra. En Windows el cuadro de texto los pone de dos, y el cursor cuenta las dos.</summary>
    private static Written Plain(Written at)
    {
        if (!at.Text.Contains('\r')) return at;
        int Moved(int place) => Math.Clamp(place, 0, at.Text.Length) is var p ? p - at.Text.AsSpan(0, p).Count('\r') : 0;
        return new Written(at.Text.Replace("\r\n", "\n").Replace("\r", ""), Moved(at.From), Moved(at.To));
    }

    /// <summary>Intro dentro de una lista: pone la siguiente viñeta o el siguiente número y corre los de detrás; en una vacía, acaba la lista. Fuera de una lista, null.</summary>
    public static Written? Enter(Written at)
    {
        at = Plain(at);
        string text = at.Text;
        int from = Math.Clamp(Math.Min(at.From, at.To), 0, text.Length), to = Math.Clamp(Math.Max(at.From, at.To), 0, text.Length);
        int start = from == 0 ? 0 : text.LastIndexOf('\n', from - 1) + 1, end = text.IndexOf('\n', to);
        if (end < 0) end = text.Length;
        string line = text[start..end];
        // «- » recién escrito, sin nada detrás, también es una viñeta.
        int prefix = Prefix(line);
        if (prefix == 0 || from - start < prefix) return null;
        if (line.Length == prefix || line[prefix..].Trim().Length == 0) return new Written(text[..start] + text[end..], start, start);
        if (After(line) is not { } next) return null;
        string head = text[..from] + "\n" + next, tail = text[to..];
        return new Written(head + Shifted(tail, next), head.Length, head.Length);
    }

    /// <summary>Los números que siguen a uno nuevo, uno más cada uno, hasta que se corta la lista.</summary>
    private static string Shifted(string tail, string last)
    {
        string[] lines = tail.Split('\n');
        for (int i = 1; i < lines.Length; i++)
        {
            if (Start().Match(lines[i]) is not { Success: true } m || m.Groups[2].Success || Start().Match(last) is not { Success: true } before || before.Groups[1].Value != m.Groups[1].Value || before.Groups[2].Success) break;
            // Solo si repite el que se acaba de poner: una numeración con saltos se respeta.
            if (before.Groups[3].Value != m.Groups[3].Value || before.Groups[5].Value != m.Groups[5].Value || After(last) is not { } next) break;
            lines[i] = next + lines[i][m.Length..];
            last = next;
        }
        return string.Join('\n', lines);
    }

    /// <summary>Pone o quita las viñetas, o los números, de las líneas seleccionadas.</summary>
    public static Written Listed(Written at, bool numbered)
    {
        at = Plain(at);
        string text = at.Text;
        int from = Math.Clamp(Math.Min(at.From, at.To), 0, text.Length), to = Math.Clamp(Math.Max(at.From, at.To), 0, text.Length);
        int start = from == 0 ? 0 : text.LastIndexOf('\n', from - 1) + 1, end = text.IndexOf('\n', to > from && text[to - 1] == '\n' ? to - 1 : to);
        if (end < 0) end = text.Length;
        string[] lines = text[start..end].Split('\n');
        bool Has(string l) => Start().Match(l) is { Success: true } m && (numbered ? !m.Groups[2].Success : m.Groups[2].Success);
        bool all = lines.Any(l => l.Trim().Length > 0) && lines.All(l => l.Trim().Length == 0 || Has(l));
        int number = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Trim().Length == 0 && lines.Length > 1) continue;
            string bare = lines[i][Prefix(lines[i])..];
            lines[i] = all ? bare : (numbered ? $"{++number}. " : "• ") + bare;
        }
        string done = string.Join('\n', lines);
        return new Written(text[..start] + done + text[end..], lines.Length == 1 ? start + done.Length : start, start + done.Length);
    }

    // ───────────────────────── Superíndices y subíndices ─────────────────────────

    private const string Flat = "0123456789+-=()abcdefghijklmnoprstuvwxyz", High = "⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻⁼⁽⁾ᵃᵇᶜᵈᵉᶠᵍʰⁱʲᵏˡᵐⁿᵒᵖʳˢᵗᵘᵛʷˣʸᶻ";
    private const string FlatLow = "0123456789+-=()aehijklmnoprstuvx", Low = "₀₁₂₃₄₅₆₇₈₉₊₋₌₍₎ₐₑₕᵢⱼₖₗₘₙₒₚᵣₛₜᵤᵥₓ";

    /// <summary>Lo seleccionado, subido o bajado; si ya lo estaba, vuelve a su sitio. Lo que no tiene su letra pequeña se queda como está.</summary>
    public static Written Raised(Written at, bool up)
    {
        int from = Math.Clamp(Math.Min(at.From, at.To), 0, at.Text.Length), to = Math.Clamp(Math.Max(at.From, at.To), 0, at.Text.Length);
        string part = at.Text[from..to], marks = up ? High : Low, flat = up ? Flat : FlatLow;
        bool back = part.Any(marks.Contains) && part.All(c => marks.Contains(c) || char.IsWhiteSpace(c));
        string Turn(char c)
        {
            char plain = Plain(c)?.Letter ?? c;
            int i = back ? -1 : flat.IndexOf(plain);
            return (i >= 0 ? marks[i] : plain).ToString();
        }
        string made = string.Concat(part.Select(Turn));
        return new Written(at.Text[..from] + made + at.Text[to..], from, from + made.Length);
    }

    /// <summary>La letra normal de un superíndice o de un subíndice.</summary>
    private static (char Letter, bool Up)? Plain(char c) => c < '²' || c < 'ʰ' && c is not ('²' or '³' or '¹') ? null
        : High.IndexOf(c) is >= 0 and int h ? (Flat[h], true) : Low.IndexOf(c) is >= 0 and int l ? (FlatLow[l], false) : null;

    /// <summary>El mismo texto con letras normales: para pedir una fuente que las tenga, si la suya no tiene las pequeñas.</summary>
    internal static string Flattened(string text) => text.Any(c => Plain(c) is not null) ? string.Concat(text.Select(c => Plain(c)?.Letter ?? c)) : text;

    /// <summary>A la fuente le falta alguna de las pequeñas: se dibujan todas encogiendo las normales, para que sean iguales.</summary>
    internal static bool Drawn(TrueTypeFont font, string text) => text.Any(c => Plain(c) is not null && font.GetGlyphId(c) == 0);

    private const double Small = 0.62;

    /// <summary>Lo que avanza una letra, en unidades de la fuente.</summary>
    internal static long Units(TrueTypeFont font, Rune r, bool drawn) =>
        drawn && r.IsBmp && Plain((char)r.Value) is { } p ? (long)Math.Round(font.GetAdvanceWidth(font.GetGlyphId(p.Letter)) * Small) : font.GetAdvanceWidth(font.GetGlyphId(r.Value));

    /// <summary>La línea, en trozos del mismo tamaño y a la misma altura. El tamaño y la altura, en proporción a la letra.</summary>
    internal static IEnumerable<(string Text, double Size, double Rise)> Pieces(string line, bool drawn)
    {
        if (!drawn) { yield return (line, 1, 0); yield break; }
        var piece = new StringBuilder();
        bool? level = null;
        foreach (char c in line)
        {
            var plain = Plain(c);
            if (piece.Length > 0 && plain?.Up != level) { yield return Of(); piece.Clear(); }
            level = plain?.Up;
            piece.Append(plain?.Letter ?? c);
        }
        if (piece.Length > 0) yield return Of();
        (string, double, double) Of() => (piece.ToString(), level is null ? 1 : Small, level switch { true => 0.34, false => -0.14, _ => 0 });
    }
}

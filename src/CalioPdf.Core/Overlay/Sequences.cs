using System.Globalization;

namespace CalioPdf.Core.Overlay;

/// <summary>Las marcas numeradas: cuál es la siguiente de una serie, y volver a numerarlas sin huecos. Una serie son las que llevan delante lo mismo.</summary>
public static class Sequences
{
    private const int Most = 99_999;

    /// <summary>1, 2, 3… o, con letras, A, B… Z, AA, AB…</summary>
    public static string Write(int value, bool letters)
    {
        if (!letters) return value.ToString(CultureInfo.InvariantCulture);
        string text = "";
        for (int v = Math.Max(1, value); v > 0; v = (v - 1) / 26) text = (char)('A' + (v - 1) % 26) + text;
        return text;
    }

    /// <summary>El número de «F-12», o el de «B», sin lo de delante. Cero si no es de ninguna serie.</summary>
    public static int Value(string text, string? prefix, out bool letters)
    {
        letters = false;
        prefix ??= "";
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) return 0;
        string own = text[prefix.Length..];
        if (own.Length is 0 or > 5) return 0;
        if (own.All(char.IsAsciiDigit)) return int.Parse(own, CultureInfo.InvariantCulture);
        if (own.Length > 3 || !own.All(c => c is >= 'A' and <= 'Z')) return 0;
        letters = true;
        return own.Aggregate(0, (sum, c) => sum * 26 + (c - 'A' + 1));
    }

    private static IEnumerable<(OverlayItem Item, int Value)> Of(IEnumerable<OverlayItem> items, string? prefix, bool letters) =>
        from item in items
        where item.Spec is { Kind: OverlayKind.Number } spec && (spec.Prefix ?? "") == (prefix ?? "")
        let value = Value(item.Spec!.Text, prefix, out bool own) is var v && own == letters ? v : 0
        where value > 0
        select (item, value);

    /// <summary>El texto de la siguiente: una más que la más alta que haya, o la primera que se pida.</summary>
    public static string Next(IEnumerable<OverlayItem> items, string? prefix, bool letters, int start = 1)
    {
        int last = Of(items, prefix, letters).Select(i => i.Value).DefaultIfEmpty(0).Max();
        return (prefix ?? "") + Write(Math.Min(Most, last == 0 ? Math.Max(1, start) : last + 1), letters);
    }

    /// <summary>Las que cambian al quitar los huecos y las repetidas, en su orden: por su número y, a igual número, por su página y de arriba abajo.</summary>
    public static IReadOnlyList<(OverlayItem Item, string Text)> Renumbered(IEnumerable<OverlayItem> items, string? prefix, bool letters)
    {
        var all = Of(items, prefix, letters).OrderBy(i => i.Value).ThenBy(i => i.Item.PageIndex).ThenByDescending(i => i.Item.Bounds.Top).ThenBy(i => i.Item.Bounds.Left).ToList();
        if (all.Count == 0) return [];
        int first = all[0].Value;
        return [.. all.Select((i, n) => (i.Item, Text: (prefix ?? "") + Write(first + n, letters))).Where(i => i.Text != i.Item.Spec!.Text)];
    }
}

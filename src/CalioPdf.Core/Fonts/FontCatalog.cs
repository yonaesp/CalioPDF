using System.Globalization;
using System.Text;

namespace CalioPdf.Core.Fonts;

public enum FontKind { Sans, Serif, Mono, Script, Symbol }

/// <summary>Una fuente que se puede elegir. Una familia con más pesos o anchos que el normal y la negrita da una por cada uno
/// («Segoe UI», «Segoe UI Light», «Segoe UI Semibold»).</summary>
public sealed record FontChoice(string Name, string Family, int Weight, int Width, FontKind Kind)
{
    public string Key { get; } = FontNames.Normalize(Name);
    internal string[] Words { get; } = FontSearch.Split(Name);
    internal string Initials { get; } = FontSearch.InitialsOf(Name);

    public static FontKind KindOf(string family, SfntInfo? info)
    {
        string key = FontNames.Normalize(family);
        if (info?.Symbol == true || key.Contains("wingdings", StringComparison.Ordinal) || key is "symbol" or "webdings" or "zapfdingbats") return FontKind.Symbol;
        if (info?.FixedPitch == true || FontNames.LooksMono(key)) return FontKind.Mono;
        if (info?.Script == true) return FontKind.Script;
        return info?.Serif == true || FontNames.LooksSerif(key) ? FontKind.Serif : FontKind.Sans;
    }

    /// <summary>Las fuentes que ofrecen unas caras instaladas, por orden alfabético.</summary>
    public static IReadOnlyList<FontChoice> From(IEnumerable<SystemFontFace> faces)
    {
        var choices = new Dictionary<string, FontChoice>();
        foreach (var family in faces.Where(f => !f.Info.Locked && f.Info.Family.Length > 0 && f.Info.Family[0] is not ('.' or '@')).GroupBy(f => f.FamilyKey))
        {
            // La normal da el nombre de la familia; si no hay, la que más se acerque.
            SystemFontFace plain = family.MinBy(f => Math.Abs(f.Info.Width - 5) * 1000 + Math.Abs(f.Info.Weight - 400) + (f.Info.Italic ? 50 : 0))!;
            FontKind kind = KindOf(plain.Info.Family, plain.Info);
            int plainWeight = Usual(plain.Info.Weight) ? 400 : plain.Info.Weight;
            choices[family.Key] = new FontChoice(plain.Info.Family, plain.Info.Family, plainWeight, plain.Info.Width, kind);
            foreach (SystemFontFace face in family)
            {
                int weight = Usual(face.Info.Weight) ? 400 : face.Info.Weight;
                if (weight == plainWeight && face.Info.Width == plain.Info.Width) continue;
                string style = string.Join(' ', face.Info.Subfamily.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Where(w => w.ToLowerInvariant() is not ("regular" or "book" or "roman" or "normal" or "italic" or "oblique") && !(weight == 400 && w.Equals("bold", StringComparison.OrdinalIgnoreCase))));
                if (style.Length == 0) continue;
                var choice = new FontChoice($"{plain.Info.Family} {style}", plain.Info.Family, weight, face.Info.Width, kind);
                choices.TryAdd(choice.Key, choice);
            }
        }
        return [.. choices.Values.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>La normal y la negrita de siempre: se eligen con el botón de negrita, no como fuentes aparte.</summary>
    private static bool Usual(int weight) => weight is >= 350 and <= 450 or 700;
}

/// <summary>Busca fuentes por lo que se escribe: trozos del nombre en cualquier orden, iniciales, con erratas, por una
/// equivalente («helvetica» encuentra Arial) o por su aspecto («manuscrita», «sin remate»).</summary>
public static class FontSearch
{
    private static readonly (string[] Words, Func<FontChoice, bool> Is)[] Looks =
    [
        (["conremate", "remate", "serif", "serifa", "romana"], c => c.Kind == FontKind.Serif),
        (["sinremate", "sans", "paloseco"], c => c.Kind == FontKind.Sans),
        (["monoespaciada", "mono", "maquina", "codigo", "fija"], c => c.Kind == FontKind.Mono),
        (["manuscrita", "caligrafica", "caligrafia", "script", "mano", "firma"], c => c.Kind == FontKind.Script),
        (["simbolos", "iconos"], c => c.Kind == FontKind.Symbol),
        (["estrecha", "condensada", "narrow", "condensed"], c => c.Width < 5 || c.Key.Contains("narrow", StringComparison.Ordinal) || c.Key.Contains("condensed", StringComparison.Ordinal)),
        (["fina", "ligera", "light", "thin"], c => c.Weight < 350),
        (["gruesa", "black", "heavy"], c => c.Weight > 750 || c.Key.Contains("black", StringComparison.Ordinal))
    ];

    /// <summary>Lo bien que responde una fuente a la búsqueda (más es mejor), o null si no tiene que salir.</summary>
    public static double? Score(FontChoice font, string query)
    {
        string plain = Plain(query);
        foreach (var (phrase, word) in new[] { ("sin remate", "sinremate"), ("sin serifa", "sinremate"), ("sans serif", "sinremate"), ("con remate", "conremate"), ("palo seco", "paloseco") })
            plain = plain.Replace(phrase, word, StringComparison.Ordinal);
        string[] tokens = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return 0;
        string whole = string.Concat(tokens);
        double total = font.Key == whole ? 100 : font.Key.StartsWith(whole, StringComparison.Ordinal) ? 60 : 0;
        // «timesnew» o «tnr» de una vez, y las erratas que juntan o parten palabras.
        double joined = font.Initials.Length > 1 && font.Initials.StartsWith(whole, StringComparison.Ordinal) ? 40 : font.Key.Contains(whole, StringComparison.Ordinal) ? 30 : 0;
        foreach (string token in tokens)
        {
            double best = joined;
            foreach (string word in font.Words)
                best = Math.Max(best, word == token ? 25 : word.StartsWith(token, StringComparison.Ordinal) ? 20 : token.Length >= 2 && word.Contains(token, StringComparison.Ordinal) ? 10 : 0);
            if (best == 0 && token.Length >= 3 && Looks.Any(l => l.Words.Any(w => w == token || token.Length >= 4 && w.StartsWith(token, StringComparison.Ordinal)) && l.Is(font))) best = 15;
            if (best == 0 && token.Length >= 4 && Equivalents(font.Key).Any(e => e.StartsWith(token, StringComparison.Ordinal))) best = 8;
            if (best == 0 && token.Length >= 4)
            {
                int allowed = token.Length >= 7 ? 2 : 1;
                if (font.Words.Append(font.Key).Any(w => Distance(token, w, allowed) <= allowed)) best = 5;
            }
            if (best == 0) return null;
            total += best;
        }
        return total;
    }

    private static IEnumerable<string> Equivalents(string key) =>
        (FontNames.MetricCompatible.TryGetValue(key, out string[]? same) ? same : [])
        .Concat(FontNames.MetricCompatible.Where(p => p.Value.Contains(key)).Select(p => p.Key));

    /// <summary>Sin tildes ni mayúsculas; lo que no es letra ni cifra separa palabras.</summary>
    public static string Plain(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        return sb.ToString().Trim();
    }

    /// <summary>Las palabras del nombre, también las que van juntas («DejaVuSans» → deja, vu, sans).</summary>
    internal static string[] Split(string name)
    {
        var sb = new StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1])) sb.Append(' ');
            sb.Append(name[i]);
        }
        return [.. Plain(sb.ToString()).Split(' ', StringSplitOptions.RemoveEmptyEntries).Concat(Plain(name).Split(' ', StringSplitOptions.RemoveEmptyEntries)).Distinct()];
    }

    internal static string InitialsOf(string name) => string.Concat(Plain(name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w[0]));

    /// <summary>Letras que hay que cambiar, poner, quitar o intercambiar con la de al lado para que <paramref name="typed"/> sea el
    /// principio de <paramref name="word"/>. Deja de contar al pasar de <paramref name="limit"/>.</summary>
    private static int Distance(string typed, string word, int limit)
    {
        if (word.Length < typed.Length - limit || typed[0] != word[0] && (typed.Length < 2 || word.Length < 2 || typed[1] != word[1] && typed[1] != word[0])) return limit + 1;
        int n = Math.Min(word.Length, typed.Length + limit);
        var d = new int[typed.Length + 1, n + 1];
        for (int i = 0; i <= typed.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= n; j++) d[0, j] = j;
        for (int i = 1; i <= typed.Length; i++)
            for (int j = 1; j <= n; j++)
            {
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (typed[i - 1] == word[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && typed[i - 1] == word[j - 2] && typed[i - 2] == word[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        int best = limit + 1;
        for (int j = Math.Max(0, typed.Length - limit); j <= n; j++) best = Math.Min(best, d[typed.Length, j]);
        return best;
    }
}

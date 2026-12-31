using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>Las tablas de traducción frente a los textos del código: que no falte ninguna, que quepa lo que va en los huecos y que se nombre cada botón como se llama.</summary>
internal static partial class Tables
{
    public static readonly string[] Languages = ["en", "fr", "de", "it", "pt"];

    public static List<string> Problems(string root, IReadOnlyCollection<string> keys)
    {
        List<string> bad = [];
        foreach (string language in Languages)
        {
            var table = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(root, $"src/CalioPdf.Core/idiomas/{language}.json")))!;
            void Tell(string what, string key, string text = "") => bad.Add($"{language}  {what}  «{Short(key)}»{(text.Length > 0 ? " → " + Short(text) : "")}");
            foreach (string key in keys.Where(k => !table.ContainsKey(k))) Tell("FALTA", key);
            foreach (string key in table.Keys.Where(k => !keys.Contains(k))) Tell("SOBRA", key);
            // Cómo se llama cada cosa en la ventana, sin la raya de la letra del menú ni los puntos suspensivos.
            var names = table.Where(t => !t.Key.Contains('{')).GroupBy(t => Bare(t.Key)).ToDictionary(g => g.Key, g => g.Select(t => Bare(t.Value)).Distinct().ToList());
            foreach (var (key, text) in table)
            {
                if (text.Trim().Length == 0) { Tell("VACÍA", key); continue; }
                string spanish = Sense().Replace(key, "");
                if (!Hole().Matches(spanish).Select(m => m.Groups[1].Value).Order().SequenceEqual(Hole().Matches(text).Select(m => m.Groups[1].Value).Order())) Tell("HUECOS", key, text);
                else if (Hole().IsMatch(spanish))
                    try { CompositeFormat.Parse(text); } catch (FormatException) { Tell("LLAVES", key, text); }
                if (Edge(spanish) != Edge(text)) Tell("ESPACIOS", key, text);
                if (spanish.Count(c => c == '\n') != text.Count(c => c == '\n')) Tell("RENGLONES", key, text);
                if (language != "fr" && text.IndexOfAny(['«', '»']) >= 0 || language is not "de" && text.Contains('„')) Tell("COMILLAS", key, text);
                if (Menu().IsMatch(spanish) && text.Count(c => c == '_') != 1) Tell("LETRA", key, text);
                string plain = Bare(text);
                foreach (string cited in Quoted().Matches(spanish).Select(m => m.Groups[1].Value).Concat(spanish.Contains('›') ? Trail().Matches(spanish).SelectMany(m => m.Value.Split('›')) : []).Select(Bare).Distinct())
                    if (names.TryGetValue(cited, out var called) && !called.Any(c => plain.Contains(c, StringComparison.Ordinal))) Tell($"NOMBRA «{cited}» ({string.Join(" o ", called)})", key, text);
            }
        }
        return bad;
    }

    private static string Bare(string text) => text.Replace("_", "").Replace("\u00a0…", "").Replace("…", "").Trim(' ', '.', '*', '\u00a0');
    private static (bool, bool) Edge(string text) => (text[0] is ' ', text[^1] is ' ');
    private static string Short(string text) => (text.Length > 130 ? text[..130] + "…" : text).Replace("\n", "\\n");

    [GeneratedRegex(@"(?<!\{)\{(\d+)(?:,-?\d+)?(?::[^}]*)?\}")] private static partial Regex Hole();
    [GeneratedRegex(@"(?<=\p{L}\.?)\|\p{L}+$")] private static partial Regex Sense();
    [GeneratedRegex(@"«([^«»{}]+)»")] private static partial Regex Quoted();
    [GeneratedRegex(@"(?:[A-ZÁÉÍÓÚ][\p{L} ]*? › )+[A-ZÁÉÍÓÚ][\p{L} ]*")] private static partial Regex Trail();
    /// <summary>«_Archivo», «Guardar _como…»: la raya va delante de la letra que lo elige.</summary>
    [GeneratedRegex(@"^[\p{L} ]*_\p{L}")] private static partial Regex Menu();
}

using System.Globalization;
using System.Text;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Objects;

namespace CalioPdf.Core.Documents;

/// <summary>Las etiquetas de página: lo que el visor enseña en vez del número («E-03», «iii»). Se leen aquí y no con el motor, que rechaza entero un árbol con un solo
/// tramo mal escrito y, con un número enorme en romanos, llenaría la memoria.</summary>
public static class PageLabels
{
    public const int Longest = 60;

    private sealed record Spec(PdfPageLabelStyle Style, string Prefix, long Number)
    {
        public string Show() => Prefix + Style switch
        {
            PdfPageLabelStyle.None => "",
            PdfPageLabelStyle.UpperRoman when Number <= 3999 => Roman(Number),
            PdfPageLabelStyle.LowerRoman when Number <= 3999 => Roman(Number).ToLowerInvariant(),
            PdfPageLabelStyle.UpperLetters when Number <= 26 * 8 => Letters('A'),
            PdfPageLabelStyle.LowerLetters when Number <= 26 * 8 => Letters('a'),
            _ => Number.ToString(CultureInfo.InvariantCulture)
        };

        private string Letters(char first) => new((char)(first + (Number - 1) % 26), (int)((Number - 1) / 26) + 1);
    }

    /// <summary>La etiqueta de cada página, o null si el PDF no lleva o son los números de siempre. Una vacía se enseña como el número de la página.</summary>
    public static IReadOnlyList<string>? Read(PdfDocument document, int count)
    {
        if (ReadSpecs(document, count) is not { } specs) return null;
        string[] labels = [.. specs.Select((s, i) => Clean(s.Show()) is { Length: > 0 } text ? text : Plain(i))];
        return labels.Select((l, i) => l == Plain(i)).All(same => same) ? null : labels;
    }

    /// <summary>Cambia la etiqueta de esas páginas y deja las demás como estaban. Una en blanco vuelve a ser el número de la página.</summary>
    public static byte[] Set(byte[] source, IReadOnlyDictionary<int, string> changes)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        int count = PdfPageInformation.Read(document).Count;
        bool had = ReadSpecs(document, count) is not null;
        List<Spec> specs = ReadSpecs(document, count) ?? [.. Enumerable.Range(0, count).Select(Default)];
        foreach ((int page, string text) in changes)
            if (page >= 0 && page < count)
                specs[page] = Clean(text) is { Length: > 0 } clean && clean != Plain(page) ? new Spec(PdfPageLabelStyle.None, clean, 1) : Default(page);
        // El motor no admite un tramo sin estilo ni prefijo: esa página se queda con su número, que es lo que se enseñaba.
        for (int i = 0; i < count; i++) if (specs[i] is { Style: PdfPageLabelStyle.None, Prefix: "" }) specs[i] = Default(i);
        var editor = new PdfIncrementalPageEditor(document).ClearPageLabels();
        if (specs.Select((s, i) => s == Default(i)).All(same => same)) return had ? editor.Build() : source;
        for (int i = 0; i < count; i++)
            if (i == 0 || !Follows(specs[i - 1], specs[i]))
                editor.AddPageLabelRange(i, specs[i].Style, specs[i].Prefix is { Length: > 0 } prefix ? prefix : null, (int)specs[i].Number);
        return editor.Build();
    }

    /// <summary>La página que se pide: primero por su etiqueta y después por su número. Si hay varias iguales, la siguiente a <paramref name="from"/>. Vale sin guiones,
    /// espacios ni mayúsculas: «e03» encuentra «E-03». Null si no hay ninguna.</summary>
    public static int? Find(IReadOnlyList<string>? labels, int count, string? wanted, int from)
    {
        wanted = wanted?.Trim() ?? "";
        if (wanted.Length == 0 || count == 0) return null;
        if (labels is not null)
            foreach (Func<string, string> by in new Func<string, string>[] { s => s, s => s.ToUpperInvariant(), Bare })
            {
                string key = by(wanted);
                if (key.Length == 0) continue;
                for (int step = 1; step <= labels.Count; step++)
                {
                    int at = (from + step) % labels.Count;
                    if (at < count && by(labels[at]) == key) return at;
                }
            }
        return long.TryParse(wanted, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number) ? (int)Math.Clamp(number - 1, 0, count - 1) : null;
    }

    /// <summary>La misma etiqueta, aunque cambien las mayúsculas, los guiones o los espacios.</summary>
    public static bool Alike(string a, string b) => a == b || Bare(a) is { Length: > 0 } bare && bare == Bare(b);

    private static string Bare(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();
    private static string Plain(int page) => (page + 1).ToString(CultureInfo.InvariantCulture);
    private static Spec Default(int page) => new(PdfPageLabelStyle.Decimal, "", page + 1);
    private static bool Follows(Spec before, Spec now) => before.Style == now.Style && before.Prefix == now.Prefix && (now.Style == PdfPageLabelStyle.None || now.Number == before.Number + 1);

    /// <summary>En una línea, sin signos que no se ven (los hay que dan la vuelta al texto) y sin pasarse de largo.</summary>
    public static string Clean(string text)
    {
        var clean = new StringBuilder();
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (clean.Length >= Longest) break;
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse) clean.Append(' ');
            else clean.Append(rune);
        }
        return string.Join(' ', clean.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>La raíz del documento con las etiquetas bien escritas, si el motor no las entiende: con un tramo roto se negaba a mover, borrar o insertar páginas. Null si están bien.</summary>
    internal static (int Number, PdfObject Root)? Mended(PdfDocument document)
    {
        if (document.Trailer.TryGetValue(PdfAccess.N("Root"), out PdfObject? at) is false || at is not PdfIndirectReference reference || PdfAccess.Resolve(document, reference) is not PdfDictionary root || !root.ContainsKey(PdfAccess.N("PageLabels"))) return null;
        int count = PdfAccess.Pages(document).Count;
        SortedDictionary<int, Spec> ranges = ReadRanges(document, count) ?? [];
        // El lector del motor escribe los romanos letra a letra: con un número enorme no acabaría. Esos los mueve bien.
        if (ranges.Values.Any(r => r.Number > 100_000)) return null;
        try { PdfPageLabelReader.Read(document); return null; }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { }
        var numbers = new List<PdfObject>();
        foreach ((int page, Spec spec) in ranges)
        {
            var entry = new List<(string, PdfObject)>();
            if (spec.Style != PdfPageLabelStyle.None) entry.Add(("S", PdfAccess.N(spec.Style switch { PdfPageLabelStyle.Decimal => "D", PdfPageLabelStyle.UpperRoman => "R", PdfPageLabelStyle.LowerRoman => "r", PdfPageLabelStyle.UpperLetters => "A", _ => "a" })));
            if (spec.Prefix.Length > 0) entry.Add(("P", PdfAccess.Text(spec.Prefix)));
            if (spec.Number != 1) entry.Add(("St", new PdfInteger(spec.Number)));
            numbers.Add(new PdfInteger(page));
            numbers.Add(PdfAccess.Dict([.. entry]));
        }
        return (reference.ObjectNumber, PdfAccess.With(root, ("PageLabels", numbers.Count == 0 ? null : PdfAccess.Dict(("Nums", new PdfArray(numbers))))));
    }

    private static List<Spec>? ReadSpecs(PdfDocument document, int count)
    {
        if (ReadRanges(document, count) is not { Count: > 0 } ranges) return null;
        var specs = new List<Spec>(count);
        (int Start, Spec Spec)? now = null;
        for (int i = 0; i < count; i++)
        {
            if (ranges.TryGetValue(i, out Spec? begins)) now = (i, begins);
            specs.Add(now is { } n ? n.Spec with { Number = n.Spec.Number + i - n.Start } : Default(i));
        }
        return specs;
    }

    private static SortedDictionary<int, Spec>? ReadRanges(PdfDocument document, int count)
    {
        if (count == 0 || PdfAccess.Get(document, document.Trailer, "Root") is not PdfDictionary root || !root.TryGetValue(PdfAccess.N("PageLabels"), out PdfObject? tree)) return null;
        var ranges = new SortedDictionary<int, Spec>();
        var seen = new HashSet<int>();
        Walk(tree, 0);
        return ranges;

        void Walk(PdfObject node, int depth)
        {
            if (depth > 64 || node is PdfIndirectReference reference && !seen.Add(reference.ObjectNumber)) return;
            if (Safe(node) is not PdfDictionary dictionary) return;
            if (Child(dictionary, "Kids") is PdfArray kids) foreach (PdfObject kid in kids) Walk(kid, depth + 1);
            if (Child(dictionary, "Nums") is not PdfArray numbers) return;
            for (int i = 0; i + 1 < numbers.Count; i += 2)
                if (Safe(numbers[i]) is PdfInteger { Value: >= 0 } key && key.Value < count && Safe(numbers[i + 1]) is PdfDictionary range)
                    ranges.TryAdd((int)key.Value, Of(range));
        }

        Spec Of(PdfDictionary range)
        {
            PdfPageLabelStyle style = (Child(range, "S") as PdfName)?.ValueAsLatin1() switch
            {
                "D" => PdfPageLabelStyle.Decimal, "R" => PdfPageLabelStyle.UpperRoman, "r" => PdfPageLabelStyle.LowerRoman, "A" => PdfPageLabelStyle.UpperLetters, "a" => PdfPageLabelStyle.LowerLetters,
                _ => PdfPageLabelStyle.None
            };
            // Con margen para sumarle las páginas: el motor escribe el número en 32 bits.
            long start = Child(range, "St") is PdfInteger { Value: > 0 and < 1_000_000_000 } number ? number.Value : 1;
            return new Spec(style, PdfAccess.ReadText(Child(range, "P")) ?? "", start);
        }

        PdfObject? Child(PdfDictionary dictionary, string key) => dictionary.TryGetValue(PdfAccess.N(key), out PdfObject? value) ? Safe(value) : null;

        // Un trozo roto no deja sin las demás.
        PdfObject? Safe(PdfObject value)
        {
            try { return PdfAccess.Resolve(document, value); }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return null; }
        }
    }

    private static string Roman(long number)
    {
        var text = new StringBuilder();
        foreach ((int value, string letters) in new[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") })
            for (; number >= value; number -= value) text.Append(letters);
        return text.ToString();
    }
}

using System.Text;
using System.Text.RegularExpressions;

namespace CalioPdf.Core.Fonts;

/// <summary>Lo que dice el nombre de una fuente de PDF: familia, peso y cursiva.</summary>
public readonly record struct ParsedFontName(string Original, string WithoutSubset, string Family, string FamilyKey,
    string FullKey, bool Bold, bool Italic, bool Subset);

public static partial class FontNames
{
    /// <summary>El nombre de una familia, para dárselo a Avalonia. Lo puede haber puesto un PDF, y con <c>: / \ #</c> dejaría de ser un nombre: «file://servidor/x#y»
    /// haría que Windows se conectase a ese servidor a por la letra.</summary>
    public static string Plain(string family)
    {
        string plain = string.Concat(family.Where(c => !char.IsControl(c) && !":/\\#,?*".Contains(c))).Trim();
        return plain.Length == 0 ? "Arial" : plain.Length > 100 ? plain[..100] : plain;
    }

    [GeneratedRegex("^[A-Z]{6}\\+")]
    private static partial Regex SubsetPrefix();

    private static readonly string[] Decorations = ["psmt", "mt", "ps"];
    private static readonly string[] BoldWords = ["extrabold", "ultrabold", "semibold", "demibold", "bold", "black", "heavy", "demi", "bd"];
    private static readonly string[] ItalicWords = ["italic", "oblique", "it", "ital", "slanted"];
    // Solo sufijos que nunca son parte del nombre de la familia («Roman» y «Book» sí lo son: TimesNewRoman, BookAntiqua).
    private static readonly string[] OtherStyleWords = ["regular", "medium", "light", "thin", "condensed"];

    /// <summary>Minúsculas, sin prefijo de subconjunto ni nada que no sea letra o cifra, y sin «MT»/«PS» al final.</summary>
    public static string Normalize(string name)
    {
        name = SubsetPrefix().Replace(name, "");
        var sb = new StringBuilder(name.Length);
        foreach (char c in name.Normalize(NormalizationForm.FormD))
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        string key = sb.ToString();
        foreach (string decoration in Decorations)
            if (key.Length > decoration.Length + 2 && key.EndsWith(decoration, StringComparison.Ordinal))
            {
                key = key[..^decoration.Length];
                break;
            }
        return key;
    }

    public static ParsedFontName Parse(string pdfName)
    {
        // El nombre lo pone el PDF. Quitarle los estilos cuesta el cuadrado de lo que mide.
        if (pdfName.Length > 300) pdfName = pdfName[..300];
        bool subset = SubsetPrefix().IsMatch(pdfName);
        string bare = SubsetPrefix().Replace(pdfName, "");
        string family = bare, style = "";
        int cut = bare.IndexOfAny(['-', ',']);
        if (cut > 0)
        {
            family = bare[..cut];
            style = bare[(cut + 1)..];
        }
        string familyKey = Normalize(family);
        string styleKey = Normalize(style);
        // Sin separador: «CalibriBold», «ArialBoldItalic», «Arial Bold».
        if (styleKey.Length == 0)
        {
            bool trimmed = true;
            while (trimmed)
            {
                trimmed = false;
                foreach (string word in BoldWords.Concat(ItalicWords).Concat(OtherStyleWords))
                    if (familyKey.Length > word.Length + 2 && familyKey.EndsWith(word, StringComparison.Ordinal)
                        && word.Length >= 4)
                    {
                        styleKey = word + styleKey;
                        familyKey = familyKey[..^word.Length];
                        trimmed = true;
                        break;
                    }
            }
        }
        bool bold = BoldWords.Any(w => styleKey.Contains(w, StringComparison.Ordinal));
        bool italic = ItalicWords.Any(w => w.Length > 2 ? styleKey.Contains(w, StringComparison.Ordinal)
            : styleKey.EndsWith(w, StringComparison.Ordinal));
        if (familyKey.EndsWith("ps", StringComparison.Ordinal) && familyKey.Length > 4) familyKey = familyKey[..^2];
        return new ParsedFontName(pdfName, bare, family.Replace("PS", "").Trim(), familyKey, Normalize(bare), bold, italic, subset);
    }

    /// <summary>Fuentes libres con las mismas medidas (o casi), por familia. Primero las de Windows.</summary>
    public static readonly Dictionary<string, string[]> MetricCompatible = new(StringComparer.Ordinal)
    {
        ["helvetica"] = ["arial", "liberationsans", "arimo", "nimbussans", "texgyreheros"],
        ["arimo"] = ["arial", "liberationsans"],
        ["liberationsans"] = ["arial", "arimo"],
        ["nimbussans"] = ["arial", "liberationsans", "arimo"],
        ["nimbussansl"] = ["arial", "liberationsans", "arimo"],
        ["texgyreheros"] = ["arial", "liberationsans", "arimo"],
        ["tinos"] = ["timesnewroman", "liberationserif"],
        ["liberationserif"] = ["timesnewroman", "tinos"],
        ["nimbusroman"] = ["timesnewroman", "liberationserif", "tinos"],
        ["nimbusromno9l"] = ["timesnewroman", "liberationserif", "tinos"],
        ["texgyretermes"] = ["timesnewroman", "liberationserif", "tinos"],
        ["cousine"] = ["couriernew", "liberationmono"],
        ["liberationmono"] = ["couriernew", "cousine"],
        ["nimbusmono"] = ["couriernew", "liberationmono", "cousine"],
        ["nimbusmonops"] = ["couriernew", "liberationmono", "cousine"],
        ["texgyrecursor"] = ["couriernew", "liberationmono", "cousine"],
        ["carlito"] = ["calibri"],
        ["caladea"] = ["cambria"],
        ["helveticaneue"] = ["arial", "liberationsans", "arimo"],
        ["arial"] = ["liberationsans", "arimo", "nimbussans"],
        ["arialmt"] = ["arial", "liberationsans", "arimo"],
        ["arialnarrow"] = ["liberationsansnarrow"],
        ["times"] = ["timesnewroman", "liberationserif", "tinos", "nimbusroman"],
        ["timesroman"] = ["timesnewroman", "liberationserif", "tinos", "nimbusroman"],
        ["timesnewroman"] = ["liberationserif", "tinos", "nimbusroman"],
        ["courier"] = ["couriernew", "liberationmono", "cousine", "nimbusmono"],
        ["couriernew"] = ["liberationmono", "cousine", "nimbusmono"],
        ["calibri"] = ["carlito"],
        ["cambria"] = ["caladea"],
        ["georgia"] = ["gelasio"],
        ["symbol"] = [],
        ["zapfdingbats"] = []
    };

    /// <summary>Parecidas de estilo cuando no hay nada mejor.</summary>
    public static readonly string[] GenericSans = ["arial", "liberationsans", "segoeui", "dejavusans", "notosans"];
    public static readonly string[] GenericSerif = ["timesnewroman", "liberationserif", "dejavuserif", "notoserif"];
    public static readonly string[] GenericMono = ["couriernew", "consolas", "liberationmono", "dejavusansmono"];

    private static readonly string[] SerifHints = ["times", "serif", "roman", "garamond", "georgia", "cambria", "book",
        "palatino", "minion", "bodoni", "baskerville", "caslon", "century", "caladea", "tinos", "gelasio", "constantia", "didot"];
    private static readonly string[] MonoHints = ["courier", "mono", "consol", "code", "typewriter", "cousine"];

    public static bool LooksSerif(string familyKey) =>
        !familyKey.Contains("sans", StringComparison.Ordinal) && SerifHints.Any(h => familyKey.Contains(h, StringComparison.Ordinal));

    public static bool LooksMono(string familyKey) => MonoHints.Any(h => familyKey.Contains(h, StringComparison.Ordinal));
}

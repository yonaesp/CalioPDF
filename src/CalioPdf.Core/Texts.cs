using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace CalioPdf.Core;

/// <summary>Los textos que ve el usuario. Se escriben en castellano en el código y ese mismo texto es la clave de su traducción.
/// <c>T("Copiar")</c> y <c>T($"{n} páginas")</c>; de la segunda, la clave es «{0} páginas». Sin traducción, sale el castellano.</summary>
public static partial class Texts
{
    private static IReadOnlyDictionary<string, string>? _table;

    /// <summary>Los idiomas de la app, cada uno con su nombre en su idioma.</summary>
    public static IReadOnlyList<(string Code, string Name)> Languages { get; } = [("es", "Español"), ("en", "English"), ("fr", "Français"), ("de", "Deutsch"), ("it", "Italiano"), ("pt", "Português")];

    private static string _language = "es";
    private static CultureInfo _culture = CultureInfo.GetCultureInfo("es-ES");
    [ThreadStatic] private static bool _spanish;

    public static string Language => _spanish ? "es" : _language;

    /// <summary>Cómo se escriben las fechas y las cifras: como en el equipo, si está en el idioma de la app.</summary>
    public static CultureInfo Culture => _spanish ? CultureInfo.GetCultureInfo("es-ES") : _culture;

    /// <summary>En qué idioma se da por hecho que está un documento nuevo: «es-ES».</summary>
    public static string DocumentLanguage => Language == "es" ? "es-ES" : Culture.Name;

    /// <summary>Los decimales se escriben con punto: «1.625» es uno coma seis, y no mil seiscientos. Lo que se enseña y lo que se lee van siempre con <see cref="Culture"/>: con la app en español y
    /// el equipo en México, una fórmula se enseñaba «1.625» y al volver a leerla eran 1.625 (2-ene-2027).</summary>
    public static bool DecimalPoint => Culture.NumberFormat.NumberDecimalSeparator == ".";

    /// <summary>Hace algo en castellano sea cual sea el idioma de la app: un documento que solo vale así.</summary>
    public static TMade InSpanish<TMade>(Func<TMade> make)
    {
        bool before = _spanish;
        _spanish = true;
        try { return make(); }
        finally { _spanish = before; }
    }

    /// <summary>La región del equipo, con el signo menos y el calendario de siempre. En sueco, noruego o finés «-5» se escribe con otro signo, y en tailandés el año es 2570: dentro de un PDF o
    /// de un Word, nadie lo entiende. Va antes que <see cref="Use"/>.</summary>
    public static void UseRegion(CultureInfo? region = null)
    {
        region ??= CultureInfo.CurrentCulture;
        if (region.NumberFormat.NegativeSign != "-" || region.DateTimeFormat.Calendar is not GregorianCalendar)
        {
            var plain = (CultureInfo)region.Clone();
            plain.NumberFormat.NegativeSign = "-";
            if (plain.DateTimeFormat.Calendar is not GregorianCalendar)
                if (plain.OptionalCalendars.OfType<GregorianCalendar>().FirstOrDefault() is { } usual) plain.DateTimeFormat.Calendar = usual;
                else plain.DateTimeFormat = (DateTimeFormatInfo)CultureInfo.InvariantCulture.DateTimeFormat.Clone();
            region = plain;
        }
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = region;
    }

    /// <summary>Elige el idioma. Va antes que nada: muchos textos se leen una sola vez, al arrancar.</summary>
    public static void Use(string code)
    {
        _language = Languages.Any(l => l.Code == code) ? code : "es";
        _table = null;
        CultureInfo here = CultureInfo.CurrentCulture;
        _culture = CultureInfo.GetCultureInfo(_language switch { "en" => "en-US", "fr" => "fr-FR", "de" => "de-DE", "it" => "it-IT", "pt" => "pt-BR", _ => "es-ES" });
        if (here.TwoLetterISOLanguageName == _language && !here.IsNeutralCulture) _culture = here;
        if (_language == "es") return;
        using Stream file = typeof(Texts).Assembly.GetManifestResourceStream($"idiomas.{Language}.json") ?? throw new FileNotFoundException($"idiomas.{Language}.json");
        _table = System.Text.Json.JsonSerializer.Deserialize(file, CoreJson.Default.DictionaryStringString);
    }

    /// <summary>El idioma de la app para un equipo en otro («de-AT», «ca-ES»…). Si no es ninguno de los seis, inglés.</summary>
    public static string FromSystem(string name) => name.Split('-', '_')[0].ToLowerInvariant() switch
    {
        "es" or "ca" or "gl" or "eu" or "ast" => "es",
        var code when Languages.Any(l => l.Code == code) => code,
        _ => "en"
    };

    /// <summary>Para las pruebas: un texto que se enseña en castellano teniendo traducción. Una palabra que es igual en los dos idiomas no cuenta.</summary>
    public static bool LeftInSpanish(string shown) => _table is { } table && table.TryGetValue(shown, out string? other) && other != shown && !table.Values.Contains(shown);

    /// <summary>Para las pruebas: lo que una versión hecha a medida deja en castellano a propósito.</summary>
    public static bool SpanishOnPurpose(string shown)
    {
        string? word = null;
        KeepSpanish(ref word);
        return word is not null && shown.Contains(word, StringComparison.OrdinalIgnoreCase);
    }

    static partial void KeepSpanish(ref string? word);

    public static string T(string spanish) => !_spanish && _table is { } table && table.TryGetValue(spanish, out string? other) ? other : spanish;

    /// <summary>Una palabra que en castellano sirve para dos cosas: «Carta» es un tamaño de papel y un escrito. Su clave es «Carta|escrito».</summary>
    public static string T(string spanish, string sense) => T(spanish + "|" + sense) is var other && other.EndsWith("|" + sense, StringComparison.Ordinal) ? T(spanish) : other;

    /// <summary>Las marcas de una plantilla («{fecha}») se enseñan en el idioma de la app; por dentro van siempre en castellano.</summary>
    public static string Marks(string template)
    {
        foreach (string mark in MarkNames) if (T(mark) is var shown && shown != mark) template = template.Replace(shown, mark, StringComparison.OrdinalIgnoreCase);
        return template;
    }

    /// <summary>Lo contrario: una plantilla guardada, para enseñarla.</summary>
    public static string ShownMarks(string template)
    {
        foreach (string mark in MarkNames) template = template.Replace(mark, T(mark), StringComparison.OrdinalIgnoreCase);
        return template;
    }

    private static readonly string[] MarkNames = ["{título}", "{fecha}", "{hora}", "{número}", "{página}", "{total}", "{archivo}"];

    /// <summary>Cómo se pide una fecha: «dd/mm/aaaa». En inglés depende del país.</summary>
    public static string DayHint => Language != "en" ? T("dd/mm/aaaa")
        : string.Concat(Culture.DateTimeFormat.ShortDatePattern.Where((c, i) => i == 0 || c != Culture.DateTimeFormat.ShortDatePattern[i - 1]).Select(c => c switch { 'd' => "dd", 'M' => "mm", 'y' => "yyyy", _ => c.ToString() }));

    /// <summary>El inglés, el italiano y el portugués pegan el signo a la cifra.</summary>
    public static string Percent(double share) => $"{share * 100:0}{(Language is "en" or "it" or "pt" ? "" : " ")}%";

    /// <summary>El separador de un CSV que Excel abre bien aquí: donde la coma es de los decimales, punto y coma.</summary>
    public static char CsvSeparator => Culture.NumberFormat.NumberDecimalSeparator == "," ? ';' : ',';

    /// <summary>Un texto con el que se empieza una frase, puesto en medio de otra. En alemán los nombres llevan mayúscula siempre.</summary>
    public static string Inside(string text) => text.Length == 0 || Language == "de" ? text : char.ToLower(text[0], Culture) + text[1..];

    /// <summary>El nombre de un idioma en medio de una frase: en inglés y en alemán, con mayúscula.</summary>
    public static string InsideName(string language) => Language is "en" ? language : Inside(language);

    /// <summary>«31/12/2026».</summary>
    public static string Day(DateTime day) => Language == "es" ? day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : day.ToString("d", Culture);
    /// <summary>«31/12/2026 09:05».</summary>
    public static string DayAndTime(DateTime day) => Language == "es" ? day.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : day.ToString("g", Culture);
    public static string DayAndTime(DateTimeOffset day) => DayAndTime(day.DateTime);
    /// <summary>«31 de diciembre de 2026».</summary>
    public static string LongDay(DateTime day) => day.ToString(T("d 'de' MMMM 'de' yyyy"), Culture);
    /// <summary>«31 de diciembre de 2026, 9:05».</summary>
    public static string LongDayAndTime(DateTime day) => LongDay(day) + ", " + (Language == "es" ? day.ToString("H:mm", Culture) : day.ToString("t", Culture));

    public static string T(TextParts parts)
    {
        string key = parts.Key;
        return string.Format(Culture, T(key), parts.Values);
    }

    /// <summary>Recoge un texto con valores dentro sin juntarlo: así la clave no depende de ellos.</summary>
    [InterpolatedStringHandler]
    public readonly struct TextParts
    {
        private readonly StringBuilder _key;
        private readonly List<object?> _values;

        public TextParts(int literalLength, int formattedCount)
        {
            _key = new StringBuilder(literalLength + formattedCount * 3);
            _values = new List<object?>(formattedCount);
        }

        public string Key => _key.ToString();
        public object?[] Values => [.. _values];

        public void AppendLiteral(string text) => _key.Append(text.Replace("{", "{{").Replace("}", "}}"));

        public void AppendFormatted<TValue>(TValue value, string? format = null) => Add(value, 0, format);
        public void AppendFormatted<TValue>(TValue value, int alignment, string? format = null) => Add(value, alignment, format);

        private void Add(object? value, int alignment, string? format)
        {
            _key.Append('{').Append(_values.Count);
            if (alignment != 0) _key.Append(',').Append(alignment);
            if (format is not null) _key.Append(':').Append(format);
            _key.Append('}');
            _values.Add(value);
        }
    }
}

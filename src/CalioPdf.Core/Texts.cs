using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace CalioPdf.Core;

/// <summary>Los textos que ve el usuario. Se escriben en castellano en el código y ese mismo texto es la clave de su traducción.
/// <c>T("Copiar")</c> y <c>T($"{n} páginas")</c>; de la segunda, la clave es «{0} páginas». Sin traducción, sale el castellano.</summary>
public static class Texts
{
    private static IReadOnlyDictionary<string, string>? _table;

    /// <summary>Cambia de idioma: del texto en castellano al traducido. Null, castellano.</summary>
    public static void Use(IReadOnlyDictionary<string, string>? table) => _table = table;

    public static string T(string spanish) => _table is { } table && table.TryGetValue(spanish, out string? other) ? other : spanish;

    public static string T(TextParts parts)
    {
        string key = parts.Key;
        return string.Format(CultureInfo.CurrentCulture, T(key), parts.Values);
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

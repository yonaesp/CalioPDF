using CalioPdf.Core.Fonts;
using System.Security.Cryptography;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace CalioPdf.App.Views;

/// <summary>Las fuentes incrustadas en los PDF, registradas en Avalonia para que el cuadro de edición se vea con la letra
/// exacta del documento. Cada programa va en su propia colección (clave = huella de sus bytes): dos subconjuntos con el
/// mismo nombre de familia y letras distintas no se pisan.</summary>
internal static class PdfFontFamilies
{
    private sealed class Collection(Uri key) : FontCollectionBase
    {
        public override Uri Key { get; } = key;
    }

    private static readonly Dictionary<string, (FontFamily Family, GlyphTypeface Face)?> Known = [];

    /// <summary>La familia del programa, seguida de <paramref name="fallback"/> para las letras que le falten, o null si
    /// Avalonia no puede cargarlo (CFF suelto, Type 1, datos rotos).</summary>
    public static (FontFamily Family, GlyphTypeface Face)? Get(ReadOnlyMemory<byte> program, string fallback)
    {
        string hash = Convert.ToHexString(SHA256.HashData(program.Span))[..24].ToLowerInvariant();
        if (!Known.TryGetValue(hash, out var entry))
        {
            entry = null;
            try
            {
                var collection = new Collection(new Uri($"fonts:pdf-{hash}"));
                using var stream = new MemoryStream(program.ToArray(), writable: false);
                // Con un nombre raro no se podría pedir por él: se enseña con una parecida.
                if (collection.TryAddGlyphTypeface(stream, out GlyphTypeface? face) && face is not null && FontNames.Plain(face.FamilyName) == face.FamilyName.Trim())
                {
                    FontManager.Current.AddFontCollection(collection);
                    entry = (new FontFamily($"fonts:pdf-{hash}#{face.FamilyName}"), face);
                }
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException
                or InvalidDataException or IndexOutOfRangeException or UriFormatException) { }
            Known[hash] = entry;
        }
        if (entry is not { } found) return null;
        return (new FontFamily($"{found.Family}, {fallback}"), found.Face);
    }
}

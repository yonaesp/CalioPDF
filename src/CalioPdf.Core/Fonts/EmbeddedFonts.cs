using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Filters;
using KillerPdf.Engine.Fonts;
using KillerPdf.Engine.Objects;

namespace CalioPdf.Core.Fonts;

/// <summary>Una fuente descrita en el PDF: su nombre, sus banderas y, si va incrustada, su programa.</summary>
public sealed record EmbeddedFont(string Name, int Flags, string ProgramKind, PdfStream? Program)
{
    public bool Serif => (Flags & 2) != 0;
    public bool FixedPitch => (Flags & 1) != 0;
    public bool Italic => (Flags & 64) != 0;
    public bool ForceBold => (Flags & 0x40000) != 0;
}

/// <summary>Las fuentes de un documento, leídas de sus FontDescriptor. Sirve para volver a usar el programa
/// incrustado (la misma letra exacta) cuando hay que reajustar un párrafo.</summary>
public sealed class EmbeddedFonts
{
    private static readonly PdfName TypeKey = N("Type"), FontDescriptorName = N("FontDescriptor"), FontNameKey = N("FontName"),
        FlagsKey = N("Flags"), FontFile = N("FontFile"), FontFile2 = N("FontFile2"), FontFile3 = N("FontFile3"), SubtypeKey = N("Subtype"),
        DescendantFonts = N("DescendantFonts");

    private readonly PdfDocument _document;
    private readonly Dictionary<string, EmbeddedFont> _byName = new(StringComparer.Ordinal);
    // Por el programa y no por el nombre: cientos de nombres pueden apuntar al mismo, y cada uno guardaba su copia.
    private readonly Dictionary<PdfStream, TrueTypeFont?> _programs = new(ReferenceEqualityComparer.Instance);
    private const int LongestName = 300, MostFonts = 5000;
    private const long MostBytes = 400_000_000;
    private long _loaded;

    public IReadOnlyCollection<EmbeddedFont> All => _byName.Values;

    public EmbeddedFonts(PdfDocument document)
    {
        _document = document;
        foreach (int number in document.CrossReferences.Keys)
        {
            PdfObject value;
            try { value = document.Resolve(number); }
            catch (Exception e) when (e is FormatException or InvalidOperationException or NotSupportedException
                or ArgumentException or KeyNotFoundException or PdfFilterException) { continue; }
            if (value is not PdfDictionary dictionary) continue;
            // La descripción puede ir suelta, o metida dentro de la fuente que la usa (iLovePDF y otros).
            Learn(dictionary);
            if (Inner(dictionary, FontDescriptorName) is PdfDictionary own) Learn(own);
            if (Inner(dictionary, DescendantFonts) is PdfArray { Count: > 0 } descendants && Safe(descendants[0]) is PdfDictionary descendant
                && Inner(descendant, FontDescriptorName) is PdfDictionary inside) Learn(inside);
        }

        PdfObject? Inner(PdfDictionary from, PdfName key) => from.TryGetValue(key, out PdfObject? found) ? Safe(found) : null;
        PdfObject? Safe(PdfObject found)
        {
            try { return Deref(found); }
            catch (Exception e) when (e is FormatException or InvalidOperationException or NotSupportedException
                or ArgumentException or KeyNotFoundException or PdfFilterException) { return null; }
        }

        void Learn(PdfDictionary dictionary)
        {
            if (dictionary.TryGetValue(TypeKey, out PdfObject? type) ? type is not PdfName typeName || !typeName.Equals(FontDescriptorName) : !dictionary.ContainsKey(FlagsKey)) return;
            if (Inner(dictionary, FontNameKey) is not PdfName fontName) return;
            int flags = dictionary.TryGetValue(FlagsKey, out PdfObject f) && Deref(f) is PdfInteger i ? (int)i.Value : 0;
            string kind = "";
            PdfStream? program = null;
            foreach ((PdfName key, string label) in new[] { (FontFile2, "TrueType"), (FontFile3, "FontFile3"), (FontFile, "Type1") })
            {
                if (dictionary.TryGetValue(key, out PdfObject file) && Deref(file) is PdfStream stream)
                {
                    kind = label;
                    if (key == FontFile3 && stream.Dictionary.TryGetValue(SubtypeKey, out PdfObject sub) && Deref(sub) is PdfName subName)
                        kind = subName.ValueAsLatin1(); // OpenType, Type1C, CIDFontType0C
                    program = stream;
                    break;
                }
            }
            string name = fontName.ValueAsLatin1();
            if (name.Length > LongestName || _byName.Count >= MostFonts) return;
            if (!_byName.ContainsKey(name) || program is not null && _byName[name].Program is null)
                _byName[name] = new EmbeddedFont(name, flags, kind, program);
        }
    }

    public EmbeddedFont? Find(string pdfFontName) => _byName.GetValueOrDefault(pdfFontName)
        ?? _byName.Values.FirstOrDefault(f => FontNames.Normalize(f.Name) == FontNames.Normalize(pdfFontName));

    /// <summary>El programa incrustado como fuente del motor, si es TrueType u OpenType y se puede cargar.</summary>
    public TrueTypeFont? LoadProgram(string pdfFontName)
    {
        EmbeddedFont? font = Find(pdfFontName);
        if (font?.Program is null || font.ProgramKind is not ("TrueType" or "OpenType")) return null;
        if (_programs.TryGetValue(font.Program, out TrueTypeFont? cached)) return cached;
        TrueTypeFont? loaded = null;
        try
        {
            if (_loaded > MostBytes) return null;
            byte[] data = PdfStreamDecoder.Decode(font.Program);
            _loaded += data.Length;
            loaded = TrueTypeFont.Load(data);
        }
        catch (Exception e) when (e is FormatException or NotSupportedException or ArgumentException
            or InvalidDataException or IndexOutOfRangeException or PdfFilterException or InvalidOperationException) { }
        _programs[font.Program] = loaded;
        return loaded;
    }

    private PdfObject Deref(PdfObject value) => value is PdfIndirectReference reference ? _document.Resolve(reference) : value;

    private static PdfName N(string name) => new(System.Text.Encoding.ASCII.GetBytes(name));
}

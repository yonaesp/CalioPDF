using System.Globalization;
using System.Text;
using CalioPdf.Core.Fonts;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Fonts;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Archive;

/// <summary>Mete dentro del PDF las fuentes que le faltan, solo con las letras usadas y con los anchos que dice el PDF, para que nada se mueva.</summary>
internal sealed class FontEmbedder(PdfDocument document, FontResolver fonts)
{
    public static bool HasProgram(PdfDocument document, PdfDictionary font)
    {
        if (Get(document, font, "Subtype") is PdfName type && type.ValueAsLatin1() == "Type3") return true;
        PdfDictionary described = Child(document, font) ?? font;
        return Get(document, described, "FontDescriptor") is PdfDictionary d && new[] { "FontFile", "FontFile2", "FontFile3" }.Any(k => Get(document, d, k) is PdfStream);
    }

    public static PdfDictionary? Child(PdfDocument document, PdfDictionary font) =>
        Get(document, font, "DescendantFonts") is PdfArray { Count: > 0 } many ? Resolve(document, many[0]) as PdfDictionary : null;

    /// <summary>La fuente nueva, o null si no hay con qué escribir alguna de sus letras.</summary>
    public PdfDictionary? Embed(FontUsage.Entry entry, PdfIncrementalUpdateBuilder update)
    {
        if (Standard(entry.Font, update) is { } symbols) return symbols;
        if (entry.Reader is not { } reader || entry.Codes.Count == 0) return null;
        bool composite = Child(document, entry.Font) is not null;
        if (composite && (Get(document, entry.Font, "Encoding") as PdfName)?.ValueAsLatin1() is not ("Identity-H" or "Identity-V")) return null;
        string name = (Get(document, entry.Font, "BaseFont") as PdfName)?.ValueAsLatin1() ?? reader.FontName;
        string text = string.Concat(entry.Codes.Values.Distinct());
        if (text.Contains('\uFFFD') || entry.Codes.Values.Any(t => t.Length == 0)) return null;
        ParsedFontName parsed = FontNames.Parse(name);
        ResolvedFont? found = fonts.Resolve(new FontRequest(name, parsed.Bold, parsed.Italic, text), null, allowEmbedded: false);
        // Una OpenType con curvas de imprenta no se puede recortar aquí: vale la de repuesto.
        if (found?.Font.HasCffOutlines != false || !found.Font.EmbeddingAllowed || !found.Font.SubsettingAllowed)
        {
            string kind = FontNames.LooksMono(parsed.FamilyKey) ? "Mono" : FontNames.LooksSerif(parsed.FamilyKey) ? "Serif" : "Sans";
            if (SystemFontIndex.BundledLiberation(kind, parsed.Bold, parsed.Italic) is not { } spare) return null;
            found = new ResolvedFont(spare, FontMatch.Similar, spare.PostScriptName, spare.PostScriptName);
        }
        TrueTypeFont font = found.Font;
        double em = font.UnitsPerEm;
        var glyphs = new Dictionary<int, int>();
        var widths = new Dictionary<int, int>();
        foreach (var (code, letters) in entry.Codes)
        {
            int glyph = font.GetGlyphId(char.ConvertToUtf32(letters, 0));
            if (glyph == 0) glyph = letters[0] switch { '\u00A0' => font.GetGlyphId(' '), '\u00AD' or '\u2010' or '\u2011' => font.GetGlyphId('-'), _ => 0 };
            if (glyph == 0) return null;
            int width = (int)Math.Round(reader.GetWidth(code) * em / 1000);
            if (width < 0 || widths.TryGetValue(glyph, out int other) && Math.Abs(other - width) * 1000 / em > 1) return null;
            glyphs[(int)code] = glyph;
            widths[glyph] = width;
        }
        var file = new SfntFile(font.CreateSubset(glyphs.Values.Select(g => (ushort)g)));
        file.SetWidths(widths);
        file.SetSymbolMap(composite ? new Dictionary<int, int> { [32] = 0 } : glyphs);
        byte[] program = file.Build();
        string tag = string.Concat(System.Security.Cryptography.SHA256.HashData(program).Take(6).Select(b => (char)('A' + b % 26))) + "+" + new string([.. font.PostScriptName.Where(c => c is > ' ' and < '\x7F' && !"()<>[]{}/%#".Contains(c))]);
        double S(double v) => Math.Round(v * 1000 / em);
        PdfIndirectReference descriptor = update.AddObject(Dict(("Type", N("FontDescriptor")), ("FontName", N(tag)), ("Flags", new PdfInteger(4 | (font.ItalicAngle != 0 ? 64 : 0))),
            ("FontBBox", Numbers(S(font.Bounds.XMin), S(font.Bounds.YMin), S(font.Bounds.XMax), S(font.Bounds.YMax))), ("ItalicAngle", R(font.ItalicAngle)), ("Ascent", R(S(font.Ascender))), ("Descent", R(S(font.Descender))),
            ("CapHeight", R(S(font.Ascender))), ("StemV", new PdfInteger(parsed.Bold ? 140 : 80)), ("FontFile2", update.AddObject(Deflate(program, ("Length1", new PdfInteger(program.Length)))))));
        PdfObject unicode = entry.Font.TryGetValue(N("ToUnicode"), out PdfObject? own) && Resolve(document, own) is PdfStream ? own : update.AddObject(Deflate(UnicodeMap(entry.Codes, composite)));
        if (!composite)
        {
            int first = glyphs.Keys.Min(), last = glyphs.Keys.Max();
            return Dict(("Type", N("Font")), ("Subtype", N("TrueType")), ("BaseFont", N(tag)), ("FirstChar", new PdfInteger(first)), ("LastChar", new PdfInteger(last)),
                ("Widths", new PdfArray(Enumerable.Range(first, last - first + 1).Select(c => (PdfObject)R(glyphs.TryGetValue(c, out int g) ? Math.Round(widths[g] * 1000 / em, 3) : 0)))), ("FontDescriptor", descriptor), ("ToUnicode", unicode));
        }
        var map = new byte[(glyphs.Keys.Max() + 1) * 2];
        foreach (var (cid, glyph) in glyphs) (map[2 * cid], map[2 * cid + 1]) = ((byte)(glyph >> 8), (byte)glyph);
        PdfDictionary child = Dict(("Type", N("Font")), ("Subtype", N("CIDFontType2")), ("BaseFont", N(tag)), ("FontDescriptor", descriptor), ("DW", new PdfInteger(1000)),
            ("CIDSystemInfo", Dict(("Registry", new PdfString("Adobe"u8.ToArray(), PdfStringForm.Literal)), ("Ordering", new PdfString("Identity"u8.ToArray(), PdfStringForm.Literal)), ("Supplement", new PdfInteger(0)))),
            ("CIDToGIDMap", update.AddObject(Deflate(map))),
            ("W", new PdfArray(glyphs.OrderBy(g => g.Key).SelectMany(g => new PdfObject[] { new PdfInteger(g.Key), new PdfArray([R(Math.Round(widths[g.Value] * 1000 / em, 3))]) }))));
        return Dict(("Type", N("Font")), ("Subtype", N("Type0")), ("BaseFont", N(tag)), ("Encoding", Get(document, entry.Font, "Encoding")!), ("DescendantFonts", new PdfArray([update.AddObject(child)])), ("ToUnicode", unicode));
    }

    /// <summary>Symbol y ZapfDingbats, las dos de símbolos que cualquier lector tenía que traer: van con el programa libre que lleva el motor.</summary>
    [System.Diagnostics.CodeAnalysis.DynamicDependency(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicFields, "KillerPdf.Engine.Fonts.PdfStandardSymbolFonts", "KillerPdf.Engine")]
    private PdfDictionary? Standard(PdfDictionary font, PdfIncrementalUpdateBuilder update)
    {
        string name = (Get(document, font, "BaseFont") as PdfName)?.ValueAsLatin1() ?? "";
        if (name is not ("ZapfDingbats" or "Symbol")) return null;
        var data = typeof(TrueTypeFont).Assembly.GetType("KillerPdf.Engine.Fonts.PdfStandardSymbolFonts")?.GetField(name == "Symbol" ? "Symbol" : "Dingbats", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null) as Lazy<byte[]>;
        if (data is null || PdfFontResourceReader.Read(document, font) is not { } reader) return null;
        PdfIndirectReference descriptor = update.AddObject(Dict(("Type", N("FontDescriptor")), ("FontName", N(name)), ("Flags", new PdfInteger(4)), ("FontBBox", Numbers(-180, -293, 1090, 1010)), ("ItalicAngle", new PdfInteger(0)),
            ("Ascent", new PdfInteger(820)), ("Descent", new PdfInteger(-143)), ("CapHeight", new PdfInteger(700)), ("StemV", new PdfInteger(90)), ("FontFile3", update.AddObject(Deflate(data.Value, ("Subtype", N("Type1C")))))));
        return With(font, ("FirstChar", new PdfInteger(32)), ("LastChar", new PdfInteger(254)), ("Widths", new PdfArray(Enumerable.Range(32, 223).Select(c => (PdfObject)R(reader.GetWidth((uint)c))))), ("FontDescriptor", descriptor));
    }

    private static byte[] UnicodeMap(IReadOnlyDictionary<uint, string> codes, bool wide)
    {
        string size = wide ? "X4" : "X2";
        var text = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n");
        text.Append(wide ? "<0000> <FFFF>" : "<00> <FF>").Append("\nendcodespacerange\n");
        foreach (var part in codes.OrderBy(c => c.Key).Chunk(100))
        {
            text.Append(part.Length).Append(" beginbfchar\n");
            foreach (var (code, letters) in part) text.Append(CultureInfo.InvariantCulture, $"<{code.ToString(size, CultureInfo.InvariantCulture)}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(letters))}>\n");
            text.Append("endbfchar\n");
        }
        return Encoding.ASCII.GetBytes(text.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString());
    }
}

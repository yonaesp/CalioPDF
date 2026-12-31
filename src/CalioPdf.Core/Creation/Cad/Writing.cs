using System.Globalization;
using System.Text;
using CalioPdf.Core.Fonts;
using KillerPdf.Engine.Fonts;

namespace CalioPdf.Core.Creation.Cad;

/// <summary>Un trozo de texto con el mismo aspecto. La altura es la de las mayúsculas, como se mide en un plano.</summary>
internal sealed record Letters(string Text, string? Family, bool Bold, bool Italic, double Height, double Wide, short? Color, int? Rgb, bool Under);

/// <summary>Los textos de un plano: sus códigos de formato y sus letras.</summary>
internal sealed class Writing(FontResolver fonts)
{
    private readonly Dictionary<(string, bool, bool), (TrueTypeFont Font, double Cap)> _faces = [];
    private readonly Dictionary<int, TrueTypeFont?> _spare = [];
    private static readonly string[] Spare = ["Segoe UI Symbol", "Segoe UI", "Arial", "Microsoft YaHei", "DejaVu Sans", "Noto Sans"];

    /// <summary>De qué letra se trata, por el nombre del fichero que dice el estilo. Las .shx son de trazo, propias de AutoCAD: se cambian por una lisa.</summary>
    public static string Family(string? file) => Path.GetFileNameWithoutExtension((file ?? "").Replace('\\', '/')).ToLowerInvariant() switch
    {
        "" => "Arial",
        var n when n.StartsWith("arialn", StringComparison.Ordinal) || n is "isocp" or "isocp2" or "isocp3" or "isocpeur" or "romand" or "simplexn" => "Arial Narrow",
        var n when n.StartsWith("arial", StringComparison.Ordinal) => "Arial",
        var n when n.StartsWith("times", StringComparison.Ordinal) || n is "romant" or "romanc" or "complex" => "Times New Roman",
        var n when n.StartsWith("cour", StringComparison.Ordinal) || n is "monotxt" => "Courier New",
        var n when n.StartsWith("calibri", StringComparison.Ordinal) => "Calibri",
        var n when n.StartsWith("cambria", StringComparison.Ordinal) => "Cambria",
        var n when n.StartsWith("verdana", StringComparison.Ordinal) => "Verdana",
        var n when n.StartsWith("tahoma", StringComparison.Ordinal) => "Tahoma",
        var n when n.StartsWith("trebuc", StringComparison.Ordinal) => "Trebuchet MS",
        _ when (file ?? "").EndsWith(".shx", StringComparison.OrdinalIgnoreCase) => "Arial",
        _ => Path.GetFileNameWithoutExtension(file)!
    };

    public (TrueTypeFont Font, double Cap) Face(string family, bool bold, bool italic)
    {
        if (_faces.TryGetValue((family, bold, italic), out var known)) return known;
        TrueTypeFont font = (fonts.Find(family, bold, italic, "aeiou1") ?? fonts.Resolve(new FontRequest(family, bold, italic, "aeiou1"), null)
            ?? throw new NotSupportedException(T("no hay ninguna fuente que pueda escribir este texto."))).Font;
        return _faces[(family, bold, italic)] = (font, CapHeight(font));
    }

    /// <summary>La altura de las mayúsculas, que está en la tabla OS/2 de la letra.</summary>
    private static double CapHeight(TrueTypeFont font)
    {
        ReadOnlySpan<byte> d = font.FontData.Span;
        for (int i = 12; i + 16 <= Math.Min(d.Length, 12 + 16 * 64); i += 16)
            if (d.Slice(i, 4).SequenceEqual("OS/2"u8))
            {
                int at = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(d[(i + 8)..]);
                if (at < 0 || at + 90 > d.Length || System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(d[at..]) < 2) break;
                double cap = System.Buffers.Binary.BinaryPrimitives.ReadInt16BigEndian(d[(at + 88)..]) / (double)font.UnitsPerEm;
                if (cap is > 0.4 and < 1) return cap;
            }
        return 0.716;
    }

    /// <summary>El texto partido por la letra que puede escribir cada signo, con lo que ocupa cada parte por cada unidad de cuerpo.</summary>
    public List<(string Text, TrueTypeFont Font, double Width)> Split(string text, TrueTypeFont font)
    {
        var parts = new List<(StringBuilder Text, TrueTypeFont Font, double Width)>();
        foreach (Rune r in text.EnumerateRunes())
        {
            Rune sign = Rune.IsControl(r) ? new Rune(' ') : r;
            TrueTypeFont own = font;
            if (font.GetGlyphId(sign.Value) == 0)
            {
                if (!_spare.TryGetValue(sign.Value, out TrueTypeFont? other)) _spare[sign.Value] = other = Spare.Select(f => fonts.Find(f, false, false, sign.ToString())?.Font).FirstOrDefault(f => f is not null);
                if (other is null) sign = new Rune('?'); else own = other;
            }
            double wide = own.GetPdfAdvanceWidth(own.GetGlyphId(sign.Value)) / 1000.0;
            if (parts.Count > 0 && ReferenceEquals(parts[^1].Font, own)) { parts[^1].Text.Append(sign); parts[^1] = parts[^1] with { Width = parts[^1].Width + wide }; }
            else parts.Add((new StringBuilder(sign.ToString()), own, wide));
        }
        return [.. parts.Select(p => (p.Text.ToString(), p.Font, p.Width))];
    }

    /// <summary>Los signos especiales de siempre: %%c, %%d, %%p, \U+2205. Subrayado, si empieza con %%u.</summary>
    public static (string Text, bool Under) Signs(string text)
    {
        var b = new StringBuilder();
        bool under = false;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '%' && i + 2 < text.Length && text[i + 1] == '%')
            {
                char c = char.ToLowerInvariant(text[i + 2]);
                if (c is 'c' or 'd' or 'p' or '%') { b.Append(c switch { 'c' => 'Ø', 'd' => '°', 'p' => '±', _ => '%' }); i += 2; continue; }
                if (c is 'u' or 'o' or 'k') { under |= c == 'u'; i += 2; continue; }
                if (i + 4 < text.Length && int.TryParse(text.AsSpan(i + 2, 3), NumberStyles.None, CultureInfo.InvariantCulture, out int code) && code is > 31 and < 256) { b.Append((char)code); i += 4; continue; }
            }
            if (text[i] == '\\' && i + 6 < text.Length && text[i + 1] is 'U' or 'u' && text[i + 2] == '+' && int.TryParse(text.AsSpan(i + 3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int hex)) { b.Append((char)hex); i += 6; continue; }
            b.Append(text[i]);
        }
        return (b.ToString(), under);
    }

    private sealed record State(string? Family, bool Bold, bool Italic, double Height, double Wide, short? Color, int? Rgb, bool Under);

    /// <summary>Un texto de varias líneas: cada párrafo, con sus trozos y si va centrado o a la derecha (c, r) o como diga el texto entero (null).</summary>
    public static List<(List<Letters> Parts, char? Align)> Paragraphs(string text, double height)
    {
        var all = new List<(List<Letters>, char?)>();
        var line = new List<Letters>();
        var now = new State(null, false, false, height, 1, null, null, false);
        var outer = new Stack<State>();
        var b = new StringBuilder();
        char? align = null;
        void Flush()
        {
            if (b.Length == 0) return;
            (string plain, bool under) = Signs(b.ToString());
            line.Add(new Letters(plain, now.Family, now.Bold, now.Italic, now.Height, now.Wide, now.Color, now.Rgb, now.Under || under));
            b.Clear();
        }
        void End() { Flush(); all.Add((line, align)); line = []; }
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '{') { Flush(); outer.Push(now); continue; }
            if (c == '}') { Flush(); if (outer.Count > 0) now = outer.Pop(); continue; }
            if (c == '\n') { End(); continue; }
            if (c == '\r') continue;
            if (c == '^' && i + 1 < text.Length && text[i + 1] is 'I' or 'J' or 'M') { if (text[++i] == 'J') End(); else if (text[i] == 'I') b.Append("    "); continue; }
            if (c != '\\' || i + 1 >= text.Length) { b.Append(c); continue; }
            char code = text[++i];
            switch (code)
            {
                case '\\' or '{' or '}': b.Append(code); break;
                case 'P' or 'N' or 'X': End(); break;
                case '~': b.Append('\u00A0'); break;
                case 'L': Flush(); now = now with { Under = true }; break;
                case 'l': Flush(); now = now with { Under = false }; break;
                case 'O' or 'o' or 'K' or 'k': break;
                case 'U' when i + 5 < text.Length && text[i + 1] == '+': b.Append("\\U"); break;
                default:
                    int end = text.IndexOf(';', i + 1);
                    if (!"fFHWCcSQTAp".Contains(code) || end < 0 || end - i > 300) { b.Append(code); break; }
                    string value = text[(i + 1)..end];
                    i = end;
                    double Number(string v) => double.TryParse(v.TrimEnd('x', 'X').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) ? n : 0;
                    if (code == 'S')
                    {
                        // Una fracción o una tolerancia: en una línea.
                        int cut = value.IndexOfAny(['/', '#', '^']);
                        b.Append(cut < 0 ? value : value[cut] == '^' ? $"{value[..cut].Trim()} {value[(cut + 1)..].Trim()}".Trim() : $"{value[..cut].Trim()}/{value[(cut + 1)..].Trim()}");
                        break;
                    }
                    Flush();
                    switch (code)
                    {
                        case 'f' or 'F':
                            string[] f = value.Split('|');
                            now = now with { Family = f[0].EndsWith(".shx", StringComparison.OrdinalIgnoreCase) || f[0].EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) ? Family(f[0]) : f[0].Length > 0 ? f[0] : null, Bold = f.Contains("b1"), Italic = f.Contains("i1") };
                            break;
                        case 'H': if (Number(value) is > 0 and var h) now = now with { Height = value.TrimEnd().EndsWith('x') ? Math.Clamp(now.Height * h, height * 0.05, height * 50) : h }; break;
                        case 'W': if (Number(value) is > 0.05 and < 20 and var w) now = now with { Wide = w }; break;
                        case 'C': now = now with { Color = (short)Math.Clamp(Number(value), 0, 256), Rgb = null }; break;
                        case 'c': int bgr = (int)Number(value); now = now with { Rgb = (bgr & 255) << 16 | bgr & 0xFF00 | bgr >> 16 & 255 }; break;
                        case 'p': int q = value.IndexOf('q'); if (q >= 0 && q + 1 < value.Length) align = value[q + 1] is 'c' or 'r' ? value[q + 1] : value[q + 1] is 'l' or 'j' or 'd' ? 'l' : null; break;
                    }
                    break;
            }
        }
        End();
        return all;
    }
}

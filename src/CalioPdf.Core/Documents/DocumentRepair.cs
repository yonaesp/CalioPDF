using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Filters;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using KillerPdf.Engine.CrossReference;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Documents;

/// <summary>Arregla lo que impide leer el texto de una página: objetos mal escritos y tablas de letras (ToUnicode) con valores imposibles. Otros programas
/// lo dejan pasar, pero el motor se niega y la página entera quedaba sin poder editarse.</summary>
public static partial class DocumentRepair
{
    /// <summary>Los mismos bytes si no hay nada que arreglar. Lo arreglado se añade al final, sin tocar lo que había.</summary>
    public static byte[] Fix(byte[] source) => Fix(source, out _);

    /// <param name="guessed">Se ha tenido que leer algo con la lectura tolerante, que puede no coincidir con lo que pinta PDFium.</param>
    public static byte[] Fix(byte[] source, out bool guessed)
    {
        guessed = false;
        bool loosely = false;
        try
        {
            PdfDocument strict = PdfDocument.Open(source);
            var fixes = new Dictionary<int, PdfObject>();
            PdfDocument? loose = null;
            var seen = new HashSet<int>();
            PdfObject? Read(PdfObject? value)
            {
                for (int depth = 0; value is PdfIndirectReference r && depth < 32; depth++)
                {
                    try { value = strict.Resolve(r); }
                    catch (Exception e) when (IsBroken(e))
                    {
                        loose ??= PdfDocument.OpenWithCompatibilityRecovery(source);
                        value = loose.Resolve(r);
                        if (value is not PdfNull) { fixes[r.ObjectNumber] = value; loosely = true; }
                    }
                }
                return value;
            }
            PdfObject? Item(PdfDictionary d, string key) => d.TryGetValue(N(key), out PdfObject? v) ? Read(v) : null;

            var tables = new HashSet<int>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            void Resources(PdfDictionary resources, int depth)
            {
                foreach (string kind in new[] { "ExtGState", "ColorSpace", "Pattern", "Shading", "Properties" })
                    if (Item(resources, kind) is PdfDictionary others) foreach (var (_, value) in others) Read(value);
                if (Item(resources, "Font") is PdfDictionary fonts)
                    foreach (var (_, value) in fonts)
                    {
                        if (value is PdfIndirectReference r && !seen.Add(r.ObjectNumber) || Read(value) is not PdfDictionary font) continue;
                        if (Item(font, "DescendantFonts") is PdfArray inner) foreach (PdfObject one in inner) if (Read(one) is PdfDictionary child) { Item(child, "FontDescriptor"); Item(child, "W"); }
                        Item(font, "FontDescriptor");
                        if (!font.TryGetValue(N("ToUnicode"), out PdfObject? map) || map is not PdfIndirectReference reference || Read(map) is not PdfStream stream) continue;
                        // La misma tabla puede servir a mil letras, y una hecha a propósito tarda: cada una, una vez, y con un tiempo para todas.
                        if (!tables.Add(reference.ObjectNumber) || clock.ElapsedMilliseconds > 5000) continue;
                        byte[] text;
                        try { text = PdfStreamDecoder.Decode(stream); }
                        catch (Exception e) when (IsBroken(e)) { continue; }
                        if (text.Length < 2_000_000 && Mapped(text) is { } clean) fixes[reference.ObjectNumber] = new PdfStream(Dict(("Length", new PdfInteger(clean.Length))), clean);
                    }
                if (depth < 8 && Item(resources, "XObject") is PdfDictionary objects)
                    foreach (var (_, value) in objects)
                        if (value is PdfIndirectReference r && seen.Add(r.ObjectNumber) && Read(value) is PdfStream form && Item(form.Dictionary, "Resources") is PdfDictionary own) Resources(own, depth + 1);
            }

            foreach (PageNode page in Pages(strict))
            {
                if (Item(page.Dictionary, "Contents") is PdfArray parts) foreach (PdfObject part in parts) Read(part);
                Resources(page.Resources, 0);
            }
            // En uno firmado no: añadirle algo sin que nadie lo pida haría que su firma dijera «cambiado después».
            if (source.AsSpan().IndexOf("/ByteRange"u8) < 0 && PageLabels.Mended(strict) is { } labels) fixes.TryAdd(labels.Number, labels.Root);
            if (fixes.Count == 0) return source;
            var update = new PdfIncrementalUpdateBuilder(strict);
            foreach (var (number, value) in fixes) update.ReplaceObject(number, value);
            byte[] made = update.Build();
            guessed = loosely;
            return Pages(PdfDocument.Open(made)).Count == Pages(strict).Count ? made : source;
        }
        // Lo que ni así se puede abrir se queda como está: se verá, aunque no se edite.
        catch (Exception e) when (IsBroken(e)) { return source; }
    }

    /// <summary>Quita las referencias a objetos que no están en el fichero. La norma dice que valen «nada», pero el motor se niega a reescribir un PDF que las tenga
    /// (al protegerlo o limpiarlo), y PDFium las copia tal cual.</summary>
    public static byte[] DropDangling(byte[] source)
    {
        PdfDocument document = PdfDocument.Open(source);
        var update = new PdfIncrementalUpdateBuilder(document);
        bool any = false;
        foreach (int number in document.CrossReferences.Keys.Where(n => n > 0))
        {
            PdfObject value;
            try { value = document.Resolve(number); }
            catch (Exception e) when (IsBroken(e)) { continue; }
            bool changed = false;
            PdfObject clean = Clean(value, ref changed, 0);
            if (!changed) continue;
            update.ReplaceObject(number, clean);
            any = true;
        }
        return any ? update.Build() : source;

        PdfObject Clean(PdfObject value, ref bool changed, int depth)
        {
            if (depth > 60) return value;
            switch (value)
            {
                case PdfIndirectReference r when !document.CrossReferences.TryGetValue(r.ObjectNumber, out var entry) || entry.Type == PdfCrossReferenceEntryType.Free:
                    changed = true;
                    return PdfNull.Instance;
                case PdfArray list:
                {
                    bool mine = false;
                    var items = new List<PdfObject>();
                    foreach (PdfObject item in list) items.Add(Clean(item, ref mine, depth + 1));
                    changed |= mine;
                    return mine ? new PdfArray(items) : list;
                }
                case PdfStream stream:
                {
                    bool mine = false;
                    var dictionary = (PdfDictionary)Clean(stream.Dictionary, ref mine, depth + 1);
                    changed |= mine;
                    return mine ? new PdfStream(dictionary, stream.EncodedData.ToArray()) : stream;
                }
                case PdfDictionary dictionary:
                {
                    bool mine = false;
                    var entries = new List<KeyValuePair<PdfName, PdfObject>>();
                    foreach (var (key, item) in dictionary)
                    {
                        bool gone = false;
                        PdfObject now = Clean(item, ref gone, depth + 1);
                        mine |= gone;
                        // Una clave que vale «nada» es lo mismo que no tenerla.
                        if (now is not PdfNull) entries.Add(new(key, now));
                    }
                    changed |= mine;
                    return mine ? new PdfDictionary(entries) : dictionary;
                }
                default: return value;
            }
        }
    }

    private static bool IsBroken(Exception e) => Editing.TextEditService.IsEngineRefusal(e) || e.GetType().Name.Contains("Syntax");

    /// <summary>La tabla con cada destino imposible (medio carácter, o una mitad suelta de un par) cambiado por «�»; null si estaba bien.</summary>
    private static byte[]? Mapped(byte[] map)
    {
        string text = Encoding.Latin1.GetString(map);
        bool changed = false;
        string Target(string hex)
        {
            string digits = string.Concat(hex.Where(Uri.IsHexDigit));
            // Con un solo byte es un carácter Latin-1 mal escrito.
            if (digits.Length == 2) { changed = true; return "<00" + digits + ">"; }
            bool good = digits.Length % 4 == 0 && digits.Length > 0;
            for (int i = 0; good && i < digits.Length; i += 4)
            {
                char c = (char)ushort.Parse(digits.AsSpan(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (char.IsHighSurrogate(c) && i + 8 <= digits.Length && char.IsLowSurrogate((char)ushort.Parse(digits.AsSpan(i + 4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture))) i += 4;
                else if (char.IsSurrogate(c)) good = false;
            }
            if (good) return "<" + hex + ">";
            changed = true;
            return "<FFFD>";
        }
        text = CharBlock().Replace(text, block => CharLine().Replace(block.Value, m => m.Groups[1].Value + Target(m.Groups[2].Value)));
        // «<0000> <FFFF> <0000>» (cada código es su letra; lo escriben FPDF, mPDF y otros) pasa por D800-DFFF, que no son letras: se parte en dos.
        string Range(string from, string to, string target)
        {
            static int Value(string hex) => int.TryParse(string.Concat(hex.Where(Uri.IsHexDigit)), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v) ? v : -1;
            int low = Value(from), high = Value(to), first = Value(target), digits = from.Count(Uri.IsHexDigit);
            string whole = $"<{from}> <{to}> ";
            if (target.Count(Uri.IsHexDigit) != 4 || low < 0 || high < low || first + (high - low) < 0xD800 || first > 0xDFFF) return whole + Target(target);
            changed = true;
            string Part(int a, int b) => $"<{a.ToString("X" + digits)}> <{b.ToString("X" + digits)}> <{first + (a - low):X4}>";
            var parts = new List<string>();
            if (first < 0xD800) parts.Add(Part(low, low + 0xD7FF - first));
            if (first + (high - low) > 0xDFFF) parts.Add(Part(low + 0xE000 - first, Math.Min(high, low + 0xFFFF - first)));
            return string.Join('\n', parts);
        }
        text = RangeBlock().Replace(text, block =>
        {
            int lines = 0;
            string body = RangeLine().Replace(block.Groups[1].Value, m =>
            {
                string made = m.Groups[4].Success ? $"<{m.Groups[1].Value}> <{m.Groups[2].Value}> [" + Hex().Replace(m.Groups[4].Value, h => Target(h.Groups[1].Value)) + "]"
                    : Range(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
                lines += made.Length == 0 ? 0 : 1 + made.Count(c => c == '\n');
                return made;
            });
            return $"{lines} beginbfrange{body}endbfrange";
        });
        return changed ? Encoding.Latin1.GetBytes(text) : null;
    }

    [GeneratedRegex(@"beginbfchar.*?endbfchar", RegexOptions.Singleline)] private static partial Regex CharBlock();
    [GeneratedRegex(@"\d+\s+beginbfrange(.*?)endbfrange", RegexOptions.Singleline)] private static partial Regex RangeBlock();
    [GeneratedRegex(@"(<[0-9A-Fa-f\s]*>\s*)<([0-9A-Fa-f\s]*)>")] private static partial Regex CharLine();
    [GeneratedRegex(@"<([0-9A-Fa-f\s]*)>\s*<([0-9A-Fa-f\s]*)>\s*(?:<([0-9A-Fa-f\s]*)>|\[(.*?)\])", RegexOptions.Singleline)] private static partial Regex RangeLine();
    [GeneratedRegex(@"<([0-9A-Fa-f\s]*)>")] private static partial Regex Hex();
}

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CalioPdf.Core.Fonts;
using MimeKit.Tnef;

namespace CalioPdf.Core.Creation;

/// <summary>Un correo guardado por Outlook (.msg). Es un fichero compuesto de Microsoft: carpetas y ficheros dentro de un fichero, con un dato en cada uno (MS-CFB y MS-OXMSG).</summary>
internal static partial class OutlookMail
{
    public static Mail Read(byte[] data, FontResolver fonts, ImportOptions options, CancellationToken cancel)
    {
        try
        {
            var file = new Compound(data);
            return Read(file, file.Root, 32, fonts, options, cancel);
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidDataException) { throw new NotSupportedException(T("el correo está dañado o no es de Outlook.")); }
    }

    private static Mail Read(Compound file, Compound.Entry at, int header, FontResolver fonts, ImportOptions options, CancellationToken cancel)
    {
        Limits.Deep();
        cancel.ThrowIfCancellationRequested();
        var m = new Item(file, at, header, 0);
        if (m.Empty) throw new InvalidDataException();
        m.CodePage = m.Number(0x3FFD) is > 0 and var page ? page : m.Number(0x3FDE) is > 0 and var web and not 65001 ? web : 1252;
        var mail = new Mail
        {
            Subject = m.Text(0x0037) ?? "",
            From = Mail.Person(m.Text(0x0042) ?? m.Text(0x0C1A), Address(m.Text(0x5D02), m.Text(0x5D01), m.Text(0x0065), m.Text(0x0C1F))),
            Date = m.Time(0x0039) ?? m.Time(0x0E06),
        };
        var people = new List<(int Kind, string Who)>();
        foreach (Compound.Entry one in file.Inside(at).Where(e => e.Folder && e.Name.StartsWith("__recip_version1.0_", StringComparison.OrdinalIgnoreCase)))
        {
            var who = new Item(file, one, 8, m.CodePage);
            people.Add((who.Number(0x0C15), Mail.Person(who.Text(0x3001), Address(who.Text(0x39FE), who.Text(0x3003)))));
        }
        mail.To = people.Any(p => p.Kind == 1) ? string.Join("; ", people.Where(p => p.Kind == 1).Select(p => p.Who)) : m.Text(0x0E04) ?? "";
        mail.Cc = people.Any(p => p.Kind == 2) ? string.Join("; ", people.Where(p => p.Kind == 2).Select(p => p.Who)) : m.Text(0x0E03) ?? "";

        if (m.Bytes(0x1013) is { Length: > 0 } html) mail.Html = Decode(html, m.Number(0x3FDE));
        else if (m.Text(0x1013) is { Length: > 0 } written) mail.Html = written;
        else if (Rich(m.Bytes(0x1009)) is { Length: > 0 } rtf)
        {
            var (text, isHtml) = Unwrap(rtf);
            // Escrito con el formato propio de Outlook: se queda el texto.
            mail.Html = isHtml ? text : Mail.FromText(m.Text(0x1000) is { Length: > 0 } body ? body : text);
            mail.Rough = !isHtml && m.Number(0x1016) != 1 && !rtf.Contains(@"\fromtext", StringComparison.Ordinal);
        }
        else mail.Html = Mail.FromText(m.Text(0x1000) ?? "");

        foreach (Compound.Entry one in file.Inside(at).Where(e => e.Folder && e.Name.StartsWith("__attach_version1.0_", StringComparison.OrdinalIgnoreCase)))
        {
            cancel.ThrowIfCancellationRequested();
            var a = new Item(file, one, 8, m.CodePage);
            if (file.Inside(one).FirstOrDefault(e => e.Folder && e.Name.Equals("__substg1.0_3701000D", StringComparison.OrdinalIgnoreCase)) is { } inner)
            {
                // Otro correo dentro: no se puede sacar como .msg sin rehacerlo, así que va ya en PDF. Un objeto de Office pegado no es un correo, y se dice.
                if (new Item(file, inner, 24, m.CodePage).Empty) { mail.Html += Mail.FromText("\n\n" + T($"[Aquí había un objeto que no se puede sacar del correo: {a.Text(0x3001)}]")); continue; }
                // Cada uno se pasa a PDF por su cuenta, abriendo el navegador.
                if (++file.Mails > 60) { if (file.Mails == 61) mail.Html += Mail.FromText("\n\n" + T("[Lleva dentro demasiados correos: solo se han pasado los 60 primeros]")); continue; }
                Mail other = Read(file, inner, 24, fonts, options, cancel);
                mail.Files.Add((Mail.NameOf(other.Subject, T("Correo"), "") + ".pdf", other.Print(fonts, options, T("Correo"), cancel).Pdf, null));
                continue;
            }
            if (a.Bytes(0x3701) is not { Length: > 0 } data) continue;
            if (m.Text(0x001A)?.StartsWith("IPM.Note.SMIME", StringComparison.OrdinalIgnoreCase) == true)
            {
                // Un correo firmado: el mensaje entero, con sus adjuntos, es este fichero.
                mail.Html = "";
                mail.Rough = false;
                mail.TakeSigned(data, cancel);
                continue;
            }
            string? id = a.Text(0x3712) is { Length: > 0 } cid ? "cid:" + cid.Trim('<', '>') : a.Text(0x3713);
            if (id is not null && Mail.Kind(data) is not null) mail.Images[id] = data;
            mail.Files.Add((Mail.NameOf(a.Text(0x3707) ?? a.Text(0x3704) ?? a.Text(0x3001), T("adjunto"), a.Text(0x3703) ?? ""), data, id));
        }
        return mail;
    }

    /// <summary>La primera que sea una dirección de correo: las de dentro de una empresa («/O=…») no dicen nada.</summary>
    private static string? Address(params string?[] all) => all.FirstOrDefault(a => a?.Contains('@') == true);

    [GeneratedRegex(@"charset\s*=\s*[""']?([\w-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Charset();

    private static string Decode(byte[] html, int page)
    {
        if (page == 0)
            try { return Charset().Match(Encoding.Latin1.GetString(html, 0, Math.Min(html.Length, 4096))) is { Success: true } m ? Page(CodePagesEncodingProvider.Instance.GetEncoding(m.Groups[1].Value) ?? Encoding.GetEncoding(m.Groups[1].Value)) : TextReaders.Decode(html); }
            catch (ArgumentException) { return TextReaders.Decode(html); }
        return Page(For(page));
        string Page(Encoding e) => e.GetString(html);
    }

    private static Encoding For(int page)
    {
        try { return page == 65001 ? Encoding.UTF8 : CodePagesEncodingProvider.Instance.GetEncoding(page) ?? Encoding.GetEncoding(page); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { return CodePagesEncodingProvider.Instance.GetEncoding(1252)!; }
    }

    /// <summary>Un mensaje, un destinatario o un adjunto: sus datos, por número (MS-OXPROPS).</summary>
    private sealed class Item
    {
        private readonly Compound _file;
        private readonly Dictionary<string, Compound.Entry> _parts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, ulong> _fixed = [];
        public int CodePage;
        public bool Empty { get; }

        public Item(Compound file, Compound.Entry at, int header, int codePage)
        {
            (_file, CodePage) = (file, codePage);
            foreach (Compound.Entry e in file.Inside(at)) if (!e.Folder) _parts.TryAdd(e.Name, e);
            Empty = !_parts.TryGetValue("__properties_version1.0", out Compound.Entry? list);
            if (list is null) return;
            byte[] all = file.Read(list);
            for (int i = header; i + 16 <= all.Length; i += 16) _fixed[BinaryPrimitives.ReadUInt16LittleEndian(all.AsSpan(i + 2))] = BinaryPrimitives.ReadUInt64LittleEndian(all.AsSpan(i + 8));
        }

        public int Number(int id) => _fixed.TryGetValue(id, out ulong v) ? (int)(uint)v : 0;

        public DateTimeOffset? Time(int id) => _fixed.TryGetValue(id, out ulong v) && v is > 0 and < 2650467743990000000 ? DateTimeOffset.FromFileTime((long)v) : null;

        public string? Text(int id) =>
            _parts.TryGetValue($"__substg1.0_{id:X4}001F", out Compound.Entry? wide) ? Encoding.Unicode.GetString(_file.Read(wide)).TrimEnd('\0')
            : _parts.TryGetValue($"__substg1.0_{id:X4}001E", out Compound.Entry? narrow) ? For(CodePage).GetString(_file.Read(narrow)).TrimEnd('\0') : null;

        public byte[]? Bytes(int id) => _parts.TryGetValue($"__substg1.0_{id:X4}0102", out Compound.Entry? e) ? _file.Read(e) : null;
    }

    // ───────────────────────── El formato de Outlook ─────────────────────────

    private static string? Rich(byte[]? packed)
    {
        if (packed is not { Length: > 16 }) return null;
        byte[] made = new RtfCompressedToRtf().Flush(packed, 0, packed.Length, out int at, out int length);
        return Encoding.Latin1.GetString(made, at, length);
    }

    /// <summary>El HTML que Outlook guarda envuelto en RTF (MS-OXRTFEX) o, si no lo es, el texto suelto.</summary>
    internal static (string Text, bool Html) Unwrap(string rtf)
    {
        bool html = rtf.Contains(@"\fromhtml1", StringComparison.Ordinal);
        var made = new StringBuilder();
        var letters = new List<byte>();
        Encoding page = For(1252);
        // Lo que vale dentro de cada llave: si se salta, si es una etiqueta y cuántas letras sobran tras una «\u».
        var outer = new Stack<(bool Skip, bool Hidden, int After)>();
        (bool Skip, bool Hidden, int After) now = (false, false, 1);
        int drop = 0;
        void Flush() { if (letters.Count == 0) return; made.Append(page.GetString([.. letters])); letters.Clear(); }
        void Put(char c) { if (drop > 0) { drop--; return; } if (now.Skip || now.Hidden) return; Flush(); made.Append(c); }

        for (int i = 0; i < rtf.Length;)
        {
            char c = rtf[i++];
            if (c == '{')
            {
                outer.Push(now);
                drop = 0;
                if (i + 1 < rtf.Length && rtf[i] == '\\' && rtf[i + 1] == '*')
                {
                    i += 2;
                    while (i < rtf.Length && rtf[i] is ' ' or '\r' or '\n') i++;
                    if (string.CompareOrdinal(rtf, i, @"\htmltag", 0, 8) != 0) now.Skip = true;
                }
            }
            else if (c == '}') { if (outer.Count > 0) now = outer.Pop(); drop = 0; }
            else if (c is '\r' or '\n') { }
            else if (c != '\\' || i >= rtf.Length) Put(c);
            else if (rtf[i] == '\'')
            {
                i++;
                if (i + 2 <= rtf.Length && byte.TryParse(rtf.AsSpan(i, 2), NumberStyles.HexNumber, null, out byte b)) { i += 2; if (drop > 0) drop--; else if (!now.Skip && !now.Hidden) letters.Add(b); }
            }
            else if (!char.IsAsciiLetter(rtf[i])) { char s = rtf[i++]; if (s is '{' or '}' or '\\') Put(s); else if (s == '~') Put('\u00A0'); else if (s == '_') Put('-'); }
            else
            {
                int from = i;
                while (i < rtf.Length && char.IsAsciiLetter(rtf[i]) && i - from < 32) i++;
                string word = rtf[from..i];
                int number = i;
                if (i < rtf.Length && rtf[i] == '-') i++;
                while (i < rtf.Length && char.IsAsciiDigit(rtf[i])) i++;
                int? n = int.TryParse(rtf.AsSpan(number, i - number), out int value) ? value : null;
                if (i < rtf.Length && rtf[i] == ' ') i++;
                switch (word)
                {
                    case "htmlrtf": now.Hidden = n != 0; break;
                    case "fonttbl" or "colortbl" or "stylesheet" or "info" or "pict" or "object" or "pntext" or "listtable" or "header" or "footer": now.Skip = true; break;
                    case "ansicpg": if (n is > 0 and var code) page = For(code); break;
                    case "uc": now.After = Math.Clamp(n ?? 1, 0, 8); break;
                    case "u": drop = 0; Put((char)(ushort)(n ?? 63)); drop = now.After; break;
                    case "bin": i = Math.Min(rtf.Length, i + Math.Max(0, n ?? 0)); break;
                    case "par" or "line" or "row": Put('\n'); break;
                    case "tab" or "cell": Put('\t'); break;
                    case "lquote": Put('‘'); break;
                    case "rquote": Put('’'); break;
                    case "ldblquote": Put('“'); break;
                    case "rdblquote": Put('”'); break;
                    case "bullet": Put('•'); break;
                    case "endash": Put('–'); break;
                    case "emdash": Put('—'); break;
                }
            }
        }
        Flush();
        return (made.ToString().Trim(), html);
    }
}

/// <summary>El fichero compuesto de Microsoft (MS-CFB). Nada de lo que dice el fichero se da por bueno: las cadenas de trozos no pueden dar vueltas ni salirse, y entre todo no se lee más de lo que cabe esperar.</summary>
internal sealed class Compound
{
    public sealed record Entry(int Index, string Name, bool Folder, int Left, int Right, int Child, int Start, long Size);

    private readonly byte[] _data;
    private readonly int _sector, _mini, _small;
    private readonly int[] _next, _nextMini;
    private readonly byte[] _minis;
    private readonly Entry[] _entries;
    private long _left;
    /// <summary>Los correos que se han encontrado dentro de otro.</summary>
    public int Mails;

    public Entry Root => _entries[0];

    public Compound(byte[] data)
    {
        if (data.Length < 1536 || !data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1])) throw new InvalidDataException();
        _data = data;
        _left = data.Length * 4L + (1 << 20);
        (int big, int mini) = (Short(0x1E), Short(0x20));
        if (big is not (9 or 12) || mini != 6) throw new InvalidDataException();
        (_sector, _mini, _small) = (1 << big, 1 << mini, Int(0x38));
        int total = data.Length / _sector, each = _sector / 4;

        // Dónde está la tabla que dice qué trozo va detrás de cuál.
        var tables = new List<int>();
        for (int i = 0; i < 109; i++) if (Int(0x4C + 4 * i) is >= 0 and var t) tables.Add(t);
        int more = Int(0x44);
        for (int n = 0; more >= 0; n++)
        {
            if (n > total) throw new InvalidDataException();
            int at = At(more);
            for (int i = 0; i < each - 1; i++) if (Int(at + 4 * i) is >= 0 and var t) tables.Add(t);
            more = Int(at + 4 * (each - 1));
        }
        if (tables.Count > total) throw new InvalidDataException();
        _next = new int[tables.Count * each];
        for (int t = 0; t < tables.Count; t++) for (int i = 0, at = At(tables[t]); i < each; i++) _next[t * each + i] = Int(at + 4 * i);

        byte[] list = Chain(Int(0x30), long.MaxValue);
        _entries = new Entry[list.Length / 128];
        for (int i = 0; i < _entries.Length; i++)
        {
            ReadOnlySpan<byte> e = list.AsSpan(i * 128, 128);
            int length = Math.Clamp(BinaryPrimitives.ReadUInt16LittleEndian(e[0x40..]) - 2, 0, 62);
            long size = BinaryPrimitives.ReadInt64LittleEndian(e[0x78..]);
            _entries[i] = new Entry(i, Encoding.Unicode.GetString(e[..length]), e[0x42] is 1 or 5, One(e[0x44..]), One(e[0x48..]), One(e[0x4C..]), One(e[0x74..]), big == 9 ? size & 0xFFFFFFFF : size);
        }
        if (_entries.Length == 0) throw new InvalidDataException();
        byte[] map = Int(0x3C) >= 0 ? Chain(Int(0x3C), long.MaxValue) : [];
        _nextMini = new int[map.Length / 4];
        for (int i = 0; i < _nextMini.Length; i++) _nextMini[i] = One(map.AsSpan(4 * i));
        _minis = Root.Start >= 0 && Root.Size > 0 ? Chain(Root.Start, Root.Size) : [];
        static int One(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadInt32LittleEndian(s);
    }

    private int Int(int at) => BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(at, 4));
    private int Short(int at) => BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(at, 2));
    private int At(int sector) => checked((sector + 1) * _sector);

    private byte[] Chain(int start, long size)
    {
        using var made = new MemoryStream();
        for (int s = start, n = 0; s >= 0 && made.Length < size; s = _next[s], n++)
        {
            if (n > _next.Length || (_left -= _sector) < 0) throw new InvalidDataException();
            int at = At(s), have = Math.Min(_sector, _data.Length - at);
            if (have <= 0) throw new InvalidDataException();
            made.Write(_data, at, have);
        }
        if (made.Length > size) made.SetLength(size);
        return made.ToArray();
    }

    /// <summary>Lo que hay en una carpeta.</summary>
    public List<Entry> Inside(Entry folder)
    {
        var made = new List<Entry>();
        var seen = new HashSet<int>();
        var left = new Stack<int>([folder.Child]);
        while (left.TryPop(out int i))
        {
            if (i < 0 || !seen.Add(i)) continue;
            if (i >= _entries.Length) throw new InvalidDataException();
            Entry e = _entries[i];
            if ((_left -= 128) < 0) throw new InvalidDataException();
            made.Add(e);
            left.Push(e.Left);
            left.Push(e.Right);
        }
        // Por su nombre: los adjuntos y los destinatarios van numerados.
        made.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return made;
    }

    public byte[] Read(Entry e)
    {
        if (e.Size <= 0) return [];
        if (e.Size > _data.Length) throw new InvalidDataException();
        if (e.Size >= _small) return Chain(e.Start, e.Size);
        var made = new byte[e.Size];
        for (int s = e.Start, at = 0; at < made.Length; s = _nextMini[s], at += _mini)
        {
            if ((_left -= _mini) < 0) throw new InvalidDataException();
            int have = Math.Min(_mini, made.Length - at);
            _minis.AsSpan(s * _mini, have).CopyTo(made.AsSpan(at));
        }
        return made;
    }
}

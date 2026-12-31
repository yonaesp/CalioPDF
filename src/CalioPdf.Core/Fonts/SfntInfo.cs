using System.Buffers.Binary;
using System.Text;

namespace CalioPdf.Core.Fonts;

/// <summary>Lo que hace falta de una fuente TrueType/OpenType para elegirla: nombres, peso, cursiva y tipo.
/// Lee las tablas name, OS/2, head y post. Admite colecciones (.ttc) por índice.</summary>
public sealed record SfntInfo(
    string Family,
    string Subfamily,
    string FullName,
    string PostScriptName,
    int Weight,
    bool Italic,
    bool FixedPitch,
    bool Serif,
    bool Cff)
{
    public bool Bold => Weight >= 600;
    /// <summary>De 1 (muy estrecha) a 9 (muy ancha); 5 es la normal.</summary>
    public int Width { get; init; } = 5;
    /// <summary>Imita la escritura a mano.</summary>
    public bool Script { get; init; }
    /// <summary>De símbolos: no tiene letras.</summary>
    public bool Symbol { get; init; }
    /// <summary>Su licencia no deja meterla en un documento (<c>fsType</c>).</summary>
    public bool Locked { get; init; }

    /// <summary>Lee la cabecera de la fuente <paramref name="index"/> (0 salvo en una colección).</summary>
    public static SfntInfo? Read(ReadOnlySpan<byte> data, int index = 0)
    {
        try
        {
            int offset = FontOffset(data, index);
            if (offset < 0) return null;
            var tables = Tables(data, offset);
            string family = "", subfamily = "", full = "", ps = "", typoFamily = "", typoSub = "";
            if (tables.TryGetValue("name", out var name))
            {
                var names = ReadNames(data.Slice(name.Offset, name.Length));
                family = names.GetValueOrDefault(1) ?? "";
                subfamily = names.GetValueOrDefault(2) ?? "";
                full = names.GetValueOrDefault(4) ?? "";
                ps = names.GetValueOrDefault(6) ?? "";
                typoFamily = names.GetValueOrDefault(16) ?? "";
                typoSub = names.GetValueOrDefault(17) ?? "";
            }
            int weight = 400;
            bool italic = false, serif = false, script = false, symbol = false, locked = false;
            int width = 5;
            if (tables.TryGetValue("OS/2", out var os2) && os2.Length >= 64)
            {
                ReadOnlySpan<byte> t = data.Slice(os2.Offset, os2.Length);
                weight = BinaryPrimitives.ReadUInt16BigEndian(t[4..]);
                ushort selection = BinaryPrimitives.ReadUInt16BigEndian(t[62..]);
                italic = (selection & 0x01) != 0;
                if ((selection & 0x20) != 0 && weight < 600) weight = 700;
                // PANOSE: familia 2 (texto latino); estilo de remate 11-13 = palo seco.
                byte familyType = t[32], serifStyle = t[33];
                serif = familyType == 2 && serifStyle is >= 2 and <= 10;
                locked = (BinaryPrimitives.ReadUInt16BigEndian(t[8..]) & 0x0202) != 0;
                int kind = t[30]; // sFamilyClass: 10, caligráficas; 12, símbolos
                script = familyType == 3 || kind == 10;
                symbol = familyType == 5 || kind == 12;
                if (BinaryPrimitives.ReadUInt16BigEndian(t[6..]) is >= 1 and <= 9 and var declared) width = declared;
            }
            else if (tables.TryGetValue("head", out var head) && head.Length >= 46)
            {
                ushort macStyle = BinaryPrimitives.ReadUInt16BigEndian(data[(head.Offset + 44)..]);
                if ((macStyle & 1) != 0) weight = 700;
                italic = (macStyle & 2) != 0;
            }
            bool fixedPitch = tables.TryGetValue("post", out var post) && post.Length >= 16
                && BinaryPrimitives.ReadUInt32BigEndian(data[(post.Offset + 12)..]) != 0;
            string fam = typoFamily.Length > 0 ? typoFamily : family;
            string sub = typoSub.Length > 0 ? typoSub : subfamily;
            if (fam.Length == 0 && ps.Length == 0) return null;
            if (sub.Contains("Italic", StringComparison.OrdinalIgnoreCase) || sub.Contains("Oblique", StringComparison.OrdinalIgnoreCase))
                italic = true;
            return new SfntInfo(fam, sub, full, ps, weight, italic, fixedPitch, serif, tables.ContainsKey("CFF ") || tables.ContainsKey("CFF2")) { Width = width, Script = script, Symbol = symbol, Locked = locked };
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Lee solo las cabeceras de un fichero de fuente (sin cargarlo entero): todas sus caras.</summary>
    public static List<(int Index, SfntInfo Info)> ReadFile(string path)
    {
        var result = new List<(int, SfntInfo)>();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess);
        long length = stream.Length;
        byte[] Read(long offset, int count)
        {
            if (offset < 0 || count < 0 || offset + count > length) throw new ArgumentOutOfRangeException(nameof(offset));
            var buffer = new byte[count];
            stream.Position = offset;
            stream.ReadExactly(buffer);
            return buffer;
        }
        byte[] header = Read(0, 12);
        var offsets = new List<long>();
        if (Encoding.ASCII.GetString(header, 0, 4) == "ttcf")
        {
            int count = (int)Math.Min(64, BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8)));
            byte[] table = Read(12, count * 4);
            for (int i = 0; i < count; i++) offsets.Add(BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(i * 4)));
        }
        else offsets.Add(0);
        for (int face = 0; face < offsets.Count; face++)
        {
            try
            {
                long at = offsets[face];
                byte[] sfnt = Read(at, 12);
                int numTables = BinaryPrimitives.ReadUInt16BigEndian(sfnt.AsSpan(4));
                byte[] records = Read(at + 12, numTables * 16);
                // Una fuente en miniatura: la cabecera y solo las tablas que hacen falta, recolocadas.
                var wanted = new List<(string Tag, long Offset, int Length)>();
                for (int i = 0; i < numTables; i++)
                {
                    string tag = Encoding.ASCII.GetString(records, i * 16, 4);
                    if (tag is not ("name" or "OS/2" or "head" or "post" or "CFF " or "CFF2") || wanted.Any(w => w.Tag == tag)) continue;
                    long tableOffset = BinaryPrimitives.ReadUInt32BigEndian(records.AsSpan(i * 16 + 8));
                    int tableLength = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(records.AsSpan(i * 16 + 12)), 1u << 20);
                    // De las CFF solo importa que existan.
                    wanted.Add((tag, tableOffset, tag.StartsWith("CFF", StringComparison.Ordinal) ? 0 : tableLength));
                }
                int size = 12 + wanted.Count * 16 + wanted.Sum(w => w.Length);
                var mini = new byte[size];
                Array.Copy(sfnt, mini, 4);
                BinaryPrimitives.WriteUInt16BigEndian(mini.AsSpan(4), (ushort)wanted.Count);
                int position = 12 + wanted.Count * 16;
                for (int i = 0; i < wanted.Count; i++)
                {
                    var (tag, tableOffset, tableLength) = wanted[i];
                    Encoding.ASCII.GetBytes(tag).CopyTo(mini, 12 + i * 16);
                    BinaryPrimitives.WriteUInt32BigEndian(mini.AsSpan(12 + i * 16 + 8), (uint)position);
                    BinaryPrimitives.WriteUInt32BigEndian(mini.AsSpan(12 + i * 16 + 12), (uint)tableLength);
                    if (tableLength > 0) Read(tableOffset, tableLength).CopyTo(mini, position);
                    position += tableLength;
                }
                if (SfntInfo.Read(mini) is { } info) result.Add((face, info));
            }
            catch (Exception e) when (e is ArgumentOutOfRangeException or IOException or EndOfStreamException) { }
        }
        return result;
    }

    /// <summary>Cuántas fuentes trae el fichero (1 salvo en una colección .ttc).</summary>
    public static int Count(ReadOnlySpan<byte> data) =>
        data.Length >= 12 && Tag(data) == "ttcf" ? (int)Math.Min(64, BinaryPrimitives.ReadUInt32BigEndian(data[8..])) : 1;

    /// <summary>Saca una fuente de una colección como fichero suelto (el motor no lee .ttc).</summary>
    public static byte[] Extract(ReadOnlySpan<byte> data, int index)
    {
        if (Tag(data) != "ttcf") return data.ToArray();
        int offset = FontOffset(data, index);
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(index));
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 4)..]);
        var records = new List<(uint Tag, uint Sum, int Offset, int Length)>();
        for (int i = 0; i < numTables; i++)
        {
            ReadOnlySpan<byte> r = data[(offset + 12 + i * 16)..];
            records.Add((BinaryPrimitives.ReadUInt32BigEndian(r), BinaryPrimitives.ReadUInt32BigEndian(r[4..]),
                (int)BinaryPrimitives.ReadUInt32BigEndian(r[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(r[12..])));
        }
        int headerLength = 12 + numTables * 16;
        // Con lo que dice el fichero de sí mismo se podía pedir más memoria de la que admite .NET.
        long size = data.Length;
        if (records.Any(r => r.Offset < 0 || r.Length < 0 || (long)r.Offset + r.Length > size) || records.Sum(r => (long)r.Length + 3) > 4 * size + 1024) throw new ArgumentOutOfRangeException(nameof(data));
        int total = headerLength + records.Sum(r => (r.Length + 3) & ~3);
        byte[] output = new byte[total];
        data.Slice(offset, 12).CopyTo(output);
        int position = headerLength;
        for (int i = 0; i < records.Count; i++)
        {
            var (tag, sum, from, length) = records[i];
            Span<byte> r = output.AsSpan(12 + i * 16);
            BinaryPrimitives.WriteUInt32BigEndian(r, tag);
            BinaryPrimitives.WriteUInt32BigEndian(r[4..], sum);
            BinaryPrimitives.WriteUInt32BigEndian(r[8..], (uint)position);
            BinaryPrimitives.WriteUInt32BigEndian(r[12..], (uint)length);
            data.Slice(from, length).CopyTo(output.AsSpan(position));
            position += (length + 3) & ~3;
        }
        return output;
    }

    private static string Tag(ReadOnlySpan<byte> data) => Encoding.ASCII.GetString(data[..4]);

    private static int FontOffset(ReadOnlySpan<byte> data, int index)
    {
        if (data.Length < 12) return -1;
        if (Tag(data) == "ttcf")
        {
            int count = (int)BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
            if (index < 0 || index >= count) return -1;
            return (int)BinaryPrimitives.ReadUInt32BigEndian(data[(12 + index * 4)..]);
        }
        uint version = BinaryPrimitives.ReadUInt32BigEndian(data);
        bool known = version is 0x00010000 or 0x74727565 /* true */ or 0x4F54544F /* OTTO */;
        return known && index == 0 ? 0 : -1;
    }

    private static Dictionary<string, (int Offset, int Length)> Tables(ReadOnlySpan<byte> data, int offset)
    {
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 4)..]);
        var tables = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        for (int i = 0; i < numTables; i++)
        {
            ReadOnlySpan<byte> r = data[(offset + 12 + i * 16)..];
            string tag = Encoding.ASCII.GetString(r[..4]);
            int at = (int)BinaryPrimitives.ReadUInt32BigEndian(r[8..]);
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(r[12..]);
            if (at >= 0 && length >= 0 && at + (long)length <= data.Length) tables[tag] = (at, length);
        }
        return tables;
    }

    private static Dictionary<int, string> ReadNames(ReadOnlySpan<byte> table)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(table[2..]);
        int storage = BinaryPrimitives.ReadUInt16BigEndian(table[4..]);
        // Prioridad: Windows inglés (EE. UU.), otro Windows, Mac Roman.
        var best = new Dictionary<int, (int Rank, string Value)>();
        for (int i = 0; i < Math.Min(count, 4000); i++)
        {
            ReadOnlySpan<byte> r = table[(6 + i * 12)..];
            int platform = BinaryPrimitives.ReadUInt16BigEndian(r);
            int encoding = BinaryPrimitives.ReadUInt16BigEndian(r[2..]);
            int language = BinaryPrimitives.ReadUInt16BigEndian(r[4..]);
            int nameId = BinaryPrimitives.ReadUInt16BigEndian(r[6..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(r[8..]);
            int at = storage + BinaryPrimitives.ReadUInt16BigEndian(r[10..]);
            if (nameId is not (1 or 2 or 4 or 6 or 16 or 17) || at + length > table.Length) continue;
            // Se mira antes de leerlo: miles de nombres pueden apuntar al mismo trozo de 64 KB.
            int rank = platform == 3 && encoding is 1 or 0 or 10 ? language == 0x409 ? 0 : 1 : platform == 0 ? 2 : 3;
            if (length > 2048 || best.TryGetValue(nameId, out var better) && rank >= better.Rank) continue;
            string value;
            if (platform == 3 && encoding is 1 or 0 or 10)
            {
                value = Encoding.BigEndianUnicode.GetString(table.Slice(at, length));
            }
            else if (platform == 0)
            {
                value = Encoding.BigEndianUnicode.GetString(table.Slice(at, length));
            }
            else if (platform == 1 && encoding == 0)
            {
                value = Encoding.Latin1.GetString(table.Slice(at, length));
            }
            else continue;
            value = value.Trim('\0', ' ');
            if (value.Length == 0) continue;
            if (!best.TryGetValue(nameId, out var current) || rank < current.Rank) best[nameId] = (rank, value);
        }
        return best.ToDictionary(pair => pair.Key, pair => pair.Value.Value);
    }
}

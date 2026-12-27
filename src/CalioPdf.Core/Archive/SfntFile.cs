using System.Buffers.Binary;
using System.Text;

namespace CalioPdf.Core.Archive;

/// <summary>Un fichero TrueType por tablas, para cambiarle el mapa de letras y los anchos.</summary>
internal sealed class SfntFile
{
    private readonly SortedDictionary<string, byte[]> _tables = new(StringComparer.Ordinal);

    public SfntFile(ReadOnlySpan<byte> data)
    {
        for (int i = 0, n = BinaryPrimitives.ReadUInt16BigEndian(data[4..]); i < n; i++)
        {
            ReadOnlySpan<byte> entry = data[(12 + 16 * i)..];
            _tables[Encoding.ASCII.GetString(entry[..4])] = data.Slice(BinaryPrimitives.ReadInt32BigEndian(entry[8..]), BinaryPrimitives.ReadInt32BigEndian(entry[12..])).ToArray();
        }
    }

    /// <summary>El ancho de cada glifo pedido, en unidades de la fuente.</summary>
    public void SetWidths(IReadOnlyDictionary<int, int> widths)
    {
        int glyphs = BinaryPrimitives.ReadUInt16BigEndian(_tables["maxp"].AsSpan(4)), full = BinaryPrimitives.ReadUInt16BigEndian(_tables["hhea"].AsSpan(34));
        byte[] old = _tables["hmtx"], changed = new byte[glyphs * 4];
        for (int g = 0; g < glyphs; g++)
        {
            int width = g < full ? BinaryPrimitives.ReadUInt16BigEndian(old.AsSpan(4 * g)) : BinaryPrimitives.ReadUInt16BigEndian(old.AsSpan(4 * (full - 1)));
            int at = g < full ? 4 * g + 2 : 4 * full + 2 * (g - full);
            BinaryPrimitives.WriteUInt16BigEndian(changed.AsSpan(4 * g), (ushort)widths.GetValueOrDefault(g, width));
            if (at + 1 < old.Length) old.AsSpan(at, 2).CopyTo(changed.AsSpan(4 * g + 2));
        }
        _tables["hmtx"] = changed;
        BinaryPrimitives.WriteUInt16BigEndian(_tables["hhea"].AsSpan(34), (ushort)glyphs);
    }

    /// <summary>Mapa de una fuente simbólica: el código de la letra en el PDF, más F000.</summary>
    public void SetSymbolMap(IReadOnlyDictionary<int, int> glyphs)
    {
        int[] codes = [.. glyphs.Keys.Order()];
        int n = codes.Length + 1, length = 16 + 8 * n;
        var map = new byte[12 + length];
        void Word(int at, int value) => BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(at), (ushort)value);
        Word(2, 1); Word(4, 3); Word(6, 0); Word(10, 12);
        int log = (int)Math.Log2(n), range = 2 << log;
        Word(12, 4); Word(14, length); Word(18, 2 * n); Word(20, range); Word(22, log); Word(24, 2 * n - range);
        for (int i = 0; i < n; i++)
        {
            int code = i < codes.Length ? 0xF000 + codes[i] : 0xFFFF;
            Word(26 + 2 * i, code); Word(28 + 2 * n + 2 * i, code);
            Word(28 + 4 * n + 2 * i, i < codes.Length ? glyphs[codes[i]] - code : 1);
        }
        _tables["cmap"] = map;
    }

    public byte[] Build()
    {
        foreach (string useless in new[] { "DSIG", "GSUB", "GPOS", "GDEF", "kern", "hdmx", "VDMX", "LTSH", "meta", "gasp" }) _tables.Remove(useless);
        BinaryPrimitives.WriteUInt32BigEndian(_tables["head"].AsSpan(8), 0);
        int count = _tables.Count, log = (int)Math.Log2(count), at = 12 + 16 * count;
        var file = new byte[at + _tables.Values.Sum(t => (t.Length + 3) / 4 * 4)];
        void Word(int to, int value) => BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(to), (ushort)value);
        BinaryPrimitives.WriteUInt32BigEndian(file, 0x00010000);
        Word(4, count); Word(6, 16 << log); Word(8, log); Word(10, 16 * count - (16 << log));
        int entry = 12, head = 0;
        foreach (var (name, data) in _tables)
        {
            if (name == "head") head = at;
            Encoding.ASCII.GetBytes(name, file.AsSpan(entry));
            data.CopyTo(file, at);
            int padded = (data.Length + 3) / 4 * 4;
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(entry + 4), Sum(file.AsSpan(at, padded)));
            BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(entry + 8), at);
            BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(entry + 12), data.Length);
            (at, entry) = (at + padded, entry + 16);
        }
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(head + 8), 0xB1B0AFBA - Sum(file));
        return file;
    }

    private static uint Sum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (int i = 0; i + 3 < data.Length; i += 4) sum += BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
        return sum;
    }
}

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using KillerPdf.Engine.Fonts;

namespace CalioPdf.Core.Fonts;

/// <summary>Dice si un glifo tiene dibujo. Un subconjunto incrustado suele conservar la tabla de caracteres entera
/// pero vaciar los glifos que el documento no usa: «tiene la letra» no basta, hay que mirar que no esté vacía.</summary>
public static class GlyphOutlines
{
    private sealed class Loca(int[] offsets) { public int[] Offsets { get; } = offsets; }

    private static readonly ConditionalWeakTable<TrueTypeFont, Loca?> Cache = new();

    /// <summary>True si el glifo tiene contornos; para fuentes CFF (sin tabla glyf) no se sabe y devuelve null.</summary>
    public static bool? HasOutline(TrueTypeFont font, ushort glyphId)
    {
        Loca? loca = Cache.GetValue(font, f => Read(f.FontData.Span));
        if (loca is null) return null;
        int[] o = loca.Offsets;
        if (glyphId + 1 >= o.Length) return false;
        return o[glyphId + 1] > o[glyphId];
    }

    private static Loca? Read(ReadOnlySpan<byte> data)
    {
        try
        {
            if (data.Length < 12) return null;
            int numTables = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
            int head = -1, loca = -1, locaLength = 0, maxp = -1;
            for (int i = 0; i < numTables; i++)
            {
                ReadOnlySpan<byte> r = data[(12 + i * 16)..];
                string tag = Encoding.ASCII.GetString(r[..4]);
                int at = (int)BinaryPrimitives.ReadUInt32BigEndian(r[8..]);
                int length = (int)BinaryPrimitives.ReadUInt32BigEndian(r[12..]);
                switch (tag)
                {
                    case "head": head = at; break;
                    case "loca": loca = at; locaLength = length; break;
                    case "maxp": maxp = at; break;
                }
            }
            if (head < 0 || loca < 0 || maxp < 0) return null;
            bool longOffsets = BinaryPrimitives.ReadInt16BigEndian(data[(head + 50)..]) == 1;
            int glyphs = BinaryPrimitives.ReadUInt16BigEndian(data[(maxp + 4)..]);
            int entries = Math.Min(glyphs + 1, locaLength / (longOffsets ? 4 : 2));
            var offsets = new int[entries];
            for (int g = 0; g < entries; g++)
                offsets[g] = longOffsets
                    ? (int)BinaryPrimitives.ReadUInt32BigEndian(data[(loca + g * 4)..])
                    : BinaryPrimitives.ReadUInt16BigEndian(data[(loca + g * 2)..]) * 2;
            return new Loca(offsets);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException) { return null; }
    }
}

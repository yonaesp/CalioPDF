namespace CalioPdf.Core.Documents;

/// <summary>Guarda las versiones de un documento sin repetir lo que tienen en común. Cada cambio da un fichero entero nuevo, casi igual al de antes: con un escaneo de
/// 100 MB, cuarenta cambios eran 4 GB de memoria. Aquí se parte en trozos por su contenido (no por posición, que se corre) y los iguales se guardan una vez.</summary>
internal sealed class SharedBytes
{
    private const int Least = 8 * 1024, Most = 64 * 1024;
    /// <summary>15 bits altos a cero: un corte cada 32 KB de media.</summary>
    private const ulong Cut = 0xFFFE_0000_0000_0000UL;
    private static readonly ulong[] Gear = MakeGear();
    private readonly Dictionary<(int Hash, int Length), WeakReference<byte[]>> _known = [];
    private int _pruneAt = 4096;

    private static ulong[] MakeGear()
    {
        var random = new Random(20261225);
        var table = new ulong[256];
        for (int i = 0; i < table.Length; i++) table[i] = (ulong)random.NextInt64(long.MinValue, long.MaxValue);
        return table;
    }

    public byte[][] Split(byte[] whole)
    {
        List<byte[]> pieces = [];
        for (int at = 0; at < whole.Length;)
        {
            int length = NextPiece(whole.AsSpan(at));
            pieces.Add(Shared(whole.AsSpan(at, length)));
            at += length;
        }
        return [.. pieces];
    }

    public static byte[] Join(byte[][] pieces)
    {
        var whole = GC.AllocateUninitializedArray<byte>(pieces.Sum(p => p.Length));
        int at = 0;
        foreach (byte[] piece in pieces) { piece.CopyTo(whole, at); at += piece.Length; }
        return whole;
    }

    /// <summary>Se corta donde los últimos bytes dan un valor concreto: al meter o quitar algo delante, los cortes de detrás caen en el mismo contenido.</summary>
    private static int NextPiece(ReadOnlySpan<byte> rest)
    {
        if (rest.Length <= Least) return rest.Length;
        int end = Math.Min(rest.Length, Most);
        ulong hash = 0;
        for (int i = Least - 64; i < end; i++)
        {
            hash = (hash << 1) + Gear[rest[i]];
            if (i >= Least && (hash & Cut) == 0) return i + 1;
        }
        return end;
    }

    private byte[] Shared(ReadOnlySpan<byte> piece)
    {
        var code = new HashCode();
        code.AddBytes(piece);
        var key = (code.ToHashCode(), piece.Length);
        lock (_known)
        {
            // La clave solo orienta: se comparan los bytes.
            if (_known.TryGetValue(key, out var weak) && weak.TryGetTarget(out byte[]? same) && piece.SequenceEqual(same)) return same;
            byte[] copy = piece.ToArray();
            _known[key] = new WeakReference<byte[]>(copy);
            if (_known.Count > _pruneAt)
            {
                foreach (var dead in _known.Where(k => !k.Value.TryGetTarget(out _)).Select(k => k.Key).ToList()) _known.Remove(dead);
                _pruneAt = _known.Count * 2 + 4096;
            }
            return copy;
        }
    }
}

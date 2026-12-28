namespace CalioPdf.Core.Tools;

/// <summary>Una foto de móvil lleva dentro dónde y cuándo se hizo y con qué aparato. En un PDF entra tal cual, sin volver a comprimirla, y sin esto se enviaría con él.</summary>
public static class JpegInfo
{
    /// <summary>El mismo JPG sin esos datos. Quedan los que hacen falta para verlo igual: JFIF, el perfil de color y la marca de Adobe.</summary>
    public static byte[] WithoutPrivate(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return jpeg;
        using var clean = new MemoryStream(jpeg.Length);
        clean.Write(jpeg, 0, 2);
        int at = 2;
        while (at + 4 <= jpeg.Length && jpeg[at] == 0xFF)
        {
            byte kind = jpeg[at + 1];
            if (kind == 0xFF) { at++; continue; } // relleno
            int length = 2 + (jpeg[at + 2] << 8 | jpeg[at + 3]);
            // La imagen empieza aquí, y acaba en su marca de fin: detrás, algunos móviles guardan un vídeo con sonido u otra foto entera.
            if (kind == 0xDA) { clean.Write(jpeg, at, End(jpeg, at) - at); return clean.ToArray(); }
            if (length < 4 || at + length > jpeg.Length) return jpeg;
            // FFE1 a FFEF, los datos de cada fabricante; FFFE, un comentario.
            bool needed = kind is not (>= 0xE1 and <= 0xEF or 0xFE) || kind == 0xEE
                || kind == 0xE2 && jpeg.AsSpan(at + 4, Math.Min(11, length - 4)).SequenceEqual("ICC_PROFILE"u8);
            if (needed) clean.Write(jpeg, at, length);
            at += length;
        }
        return jpeg;
    }

    private static int End(byte[] jpeg, int at)
    {
        while (at + 1 < jpeg.Length)
        {
            if (jpeg[at] != 0xFF || jpeg[at + 1] is 0 or 0xFF or >= 0xD0 and <= 0xD8 or 1) { at++; continue; }
            if (jpeg[at + 1] == 0xD9) return at + 2;
            // Entre pasada y pasada hay tablas: se saltan enteras, que dentro puede ir cualquier cosa.
            if (at + 3 >= jpeg.Length) break;
            at += 2 + (jpeg[at + 2] << 8 | jpeg[at + 3]);
        }
        return jpeg.Length;
    }
}

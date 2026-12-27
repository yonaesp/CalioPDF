using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Archive;

/// <summary>Los dos perfiles de color que hacen falta para archivar, calculados aquí: así no se incluye ningún fichero de terceros.</summary>
internal static class ColorProfiles
{
    private const int Grid = 9;
    private static byte[]? _cmyk;

    /// <summary>sRGB (IEC 61966-2-1) como perfil ICC 2.1 de matriz y curva.</summary>
    public static byte[] Srgb()
    {
        var curve = new byte[12 + 1024 * 2];
        Encoding.ASCII.GetBytes("curv", curve);
        BinaryPrimitives.WriteUInt32BigEndian(curve.AsSpan(8), 1024);
        for (int i = 0; i < 1024; i++) BinaryPrimitives.WriteUInt16BigEndian(curve.AsSpan(12 + 2 * i), (ushort)Math.Round(Linear(i / 1023.0) * 65535));
        return Build("mntr", "RGB ", "XYZ ", [("desc", Description("sRGB IEC61966-2.1")), ("cprt", Copyright), ("wtpt", Xyz(0.9505, 1, 1.0891)),
            ("rXYZ", Xyz(0.43607, 0.22249, 0.01392)), ("gXYZ", Xyz(0.38515, 0.71687, 0.09708)), ("bXYZ", Xyz(0.14307, 0.06061, 0.7141)), ("rTRC", curve), ("gTRC", curve), ("bTRC", curve)]);
    }

    /// <summary>Un perfil CMYK que da los mismos colores que ya se ven en pantalla: se le pregunta a PDFium por una rejilla de mezclas.</summary>
    public static byte[] Cmyk()
    {
        if (_cmyk is not null) return _cmyk;
        const int side = Grid * Grid, dot = 3;
        var content = new StringBuilder();
        for (int n = 0; n < side * side; n++)
        {
            (int c, int m, int y, int k) = (n / (Grid * Grid * Grid), n / (Grid * Grid) % Grid, n / Grid % Grid, n % Grid);
            content.Append(CultureInfo.InvariantCulture, $"{c / 8.0} {m / 8.0} {y / 8.0} {k / 8.0} k {n % side} {side - 1 - n / side} 1 1 re f\n");
        }
        byte[] chart = SetPageContent(KillerPdf.Engine.Documents.PdfDocument.Open(new PdfDocumentBuilder().AddBlankPage(side, side).Build()), 0, Encoding.ASCII.GetBytes(content.ToString()));
        PageBitmap seen;
        using (PdfiumDocument render = PdfiumDocument.Open(chart)) seen = render.Render(0, dot);

        var table = new byte[52 + 4 * 4 + side * side * 3 * 2 + 3 * 4];
        Encoding.ASCII.GetBytes("mft2", table);
        (table[8], table[9], table[10]) = (4, 3, Grid);
        for (int i = 0; i < 3; i++) BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(12 + 16 * i), 65536);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(48), 2);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(50), 2);
        int at = 52;
        void Put(int value) { BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(at), (ushort)Math.Clamp(value, 0, 65535)); at += 2; }
        for (int i = 0; i < 4; i++) { Put(0); Put(65535); }
        for (int n = 0; n < side * side; n++)
        {
            int px = ((n / side * dot + dot / 2) * seen.Width + n % side * dot + dot / 2) * 4;
            var (l, a, b) = Lab(seen.Bgra[px + 2], seen.Bgra[px + 1], seen.Bgra[px]);
            Put((int)Math.Round(l * 652.8)); Put((int)Math.Round((a + 128) * 256)); Put((int)Math.Round((b + 128) * 256));
        }
        for (int i = 0; i < 3; i++) { Put(0); Put(65535); }
        return _cmyk = Build("scnr", "CMYK", "Lab ", [("desc", Description("CMYK " + Brand.Id)), ("cprt", Copyright), ("wtpt", Xyz(0.9642, 1, 0.8249)), ("A2B0", table)]);
    }

    private static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    private static (double L, double A, double B) Lab(int red, int green, int blue)
    {
        double r = Linear(red / 255.0), g = Linear(green / 255.0), b = Linear(blue / 255.0);
        double x = F((0.43607 * r + 0.38515 * g + 0.14307 * b) / 0.9642), y = F(0.22249 * r + 0.71687 * g + 0.06061 * b), z = F((0.01392 * r + 0.09708 * g + 0.7141 * b) / 0.8249);
        return (116 * y - 16, 500 * (x - y), 200 * (y - z));
        static double F(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : (24389.0 / 27 * t + 16) / 116;
    }

    private static readonly byte[] Copyright = [.. "text\0\0\0\0Sin derechos reservados\0"u8];

    private static byte[] Xyz(params double[] v)
    {
        var tag = new byte[20];
        Encoding.ASCII.GetBytes("XYZ ", tag);
        for (int i = 0; i < 3; i++) BinaryPrimitives.WriteInt32BigEndian(tag.AsSpan(8 + 4 * i), (int)Math.Round(v[i] * 65536));
        return tag;
    }

    private static byte[] Description(string text)
    {
        var tag = new byte[12 + text.Length + 1 + 4 + 4 + 2 + 1 + 67];
        Encoding.ASCII.GetBytes("desc", tag);
        BinaryPrimitives.WriteInt32BigEndian(tag.AsSpan(8), text.Length + 1);
        Encoding.ASCII.GetBytes(text, tag.AsSpan(12));
        return tag;
    }

    private static byte[] Build(string kind, string space, string connection, (string Name, byte[] Data)[] tags)
    {
        int head = 128 + 4 + 12 * tags.Length, size = head;
        var places = new List<int>();
        for (int i = 0; i < tags.Length; i++)
        {
            // Las tres curvas son la misma: se guarda una vez.
            int same = Array.FindIndex(tags, t => ReferenceEquals(t.Data, tags[i].Data));
            places.Add(same < i ? places[same] : size);
            if (same == i) size += (tags[i].Data.Length + 3) / 4 * 4;
        }
        var file = new byte[size];
        void Int(int at, int value) => BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(at), value);
        void Word(int at, int value) => BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(at), (ushort)value);
        void Ascii(int at, string text) => Encoding.ASCII.GetBytes(text, file.AsSpan(at));
        Int(0, size); Int(8, 0x02100000); Ascii(12, kind); Ascii(16, space); Ascii(20, connection);
        Word(24, 2026); Word(26, 12); Word(28, 23); Ascii(36, "acsp");
        Int(68, 0xF6D6); Int(72, 0x10000); Int(76, 0xD32D);
        Int(128, tags.Length);
        for (int i = 0; i < tags.Length; i++)
        {
            Ascii(132 + 12 * i, tags[i].Name); Int(136 + 12 * i, places[i]); Int(140 + 12 * i, tags[i].Data.Length);
            tags[i].Data.CopyTo(file, places[i]);
        }
        return file;
    }
}

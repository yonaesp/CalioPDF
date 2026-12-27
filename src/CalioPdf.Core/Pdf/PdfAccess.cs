using System.IO.Compression;
using System.Text;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Core.Pdf;

/// <summary>Una página tal como está en el fichero, con lo que hereda del árbol de páginas.</summary>
public sealed record PageNode(PdfIndirectReference Reference, PdfDictionary Dictionary, PdfDictionary Resources);

/// <summary>Matriz afín de PDF [a b c d e f], con vectores fila: x' = a·x + c·y + e.</summary>
public readonly record struct Affine(double A, double B, double C, double D, double E, double F)
{
    public static readonly Affine Identity = new(1, 0, 0, 1, 0, 0);
    public static Affine Translate(double x, double y) => new(1, 0, 0, 1, x, y);

    /// <summary>Primero esta y después <paramref name="m"/> (this × m).</summary>
    public Affine Then(Affine m) => new(A * m.A + B * m.C, A * m.B + B * m.D, C * m.A + D * m.C, C * m.B + D * m.D,
        E * m.A + F * m.C + m.E, E * m.B + F * m.D + m.F);

    public (double X, double Y) Map(double x, double y) => (A * x + C * y + E, B * x + D * y + F);

    public Affine Inverse()
    {
        double det = A * D - B * C;
        if (!double.IsFinite(det) || Math.Abs(det) < 1e-12) throw new NotSupportedException("El objeto está dibujado con una escala nula.");
        return new(D / det, -B / det, -C / det, A / det, (C * F - D * E) / det, (B * E - A * F) / det);
    }

    /// <summary>La transformación que lleva el rectángulo <paramref name="from"/> a <paramref name="to"/>.</summary>
    public static Affine Fit(PdfContentBounds from, PdfContentBounds to)
    {
        double sx = from.Width > 0.01 ? to.Width / from.Width : 1, sy = from.Height > 0.01 ? to.Height / from.Height : 1;
        return new(sx, 0, 0, sy, to.Left - from.Left * sx, to.Bottom - from.Bottom * sy);
    }
}

/// <summary>Acceso directo a los objetos del PDF, para lo que el motor no trae hecho.</summary>
public static class PdfAccess
{
    public static PdfName N(string name) => new(Encoding.ASCII.GetBytes(name));
    public static PdfReal R(double value) => new(Math.Round(value, 5));
    public static PdfArray Numbers(params double[] values) => new(values.Select(v => (PdfObject)R(v)));

    public static PdfObject Resolve(PdfDocument document, PdfObject value)
    {
        for (int depth = 0; value is PdfIndirectReference reference; depth++)
        {
            if (depth >= 32) throw new FormatException("Demasiadas referencias encadenadas.");
            value = document.Resolve(reference);
        }
        return value;
    }

    public static PdfObject? Get(PdfDocument document, PdfDictionary dictionary, string key) =>
        dictionary.TryGetValue(N(key), out PdfObject? value) && Resolve(document, value) is { } found and not PdfNull ? found : null;

    public static double Number(PdfObject? value, double fallback = 0) => value switch
    {
        PdfInteger i => i.Value,
        PdfReal r => r.Value,
        _ => fallback
    };

    public static double[]? NumberArray(PdfDocument document, PdfObject? value) =>
        value is PdfArray array ? array.Select(v => Number(Resolve(document, v))).ToArray() : null;

    public static PdfString Text(string value) =>
        new([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(value)], PdfStringForm.Hexadecimal);

    public static string? ReadText(PdfObject? value)
    {
        if (value is not PdfString s) return null;
        ReadOnlySpan<byte> b = s.Bytes.Span;
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b[2..]);
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b[3..]);
        return Encoding.Latin1.GetString(b);
    }

    public static PdfDictionary With(PdfDictionary source, params (string Key, PdfObject? Value)[] changes)
    {
        var entries = source.ToDictionary(p => p.Key, p => p.Value);
        foreach (var (key, value) in changes)
            if (value is null) entries.Remove(N(key));
            else entries[N(key)] = value;
        return new PdfDictionary(entries);
    }

    public static PdfDictionary Dict(params (string Key, PdfObject Value)[] entries) =>
        new(entries.Select(e => new KeyValuePair<PdfName, PdfObject>(N(e.Key), e.Value)));

    public static IReadOnlyList<PageNode> Pages(PdfDocument document)
    {
        var pages = new List<PageNode>();
        var seen = new HashSet<int>();
        var empty = new PdfDictionary([]);
        if (Get(document, document.Trailer, "Root") is not PdfDictionary root || !root.TryGetValue(N("Pages"), out PdfObject? tree))
            throw new FormatException("El documento no tiene árbol de páginas.");
        Walk(tree, empty, 0);
        return pages;

        void Walk(PdfObject node, PdfDictionary resources, int depth)
        {
            if (depth > 64 || node is not PdfIndirectReference reference || !seen.Add(reference.ObjectNumber)) return;
            if (Resolve(document, reference) is not PdfDictionary dictionary) return;
            if (Get(document, dictionary, "Resources") is PdfDictionary own) resources = own;
            if (Get(document, dictionary, "Kids") is PdfArray kids)
                foreach (PdfObject kid in kids) Walk(kid, resources, depth + 1);
            else pages.Add(new PageNode(reference, dictionary, resources));
        }
    }

    public static PdfStream Deflate(ReadOnlySpan<byte> data, params (string Key, PdfObject Value)[] entries)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(data);
        return new PdfStream(Dict([.. entries, ("Filter", N("FlateDecode"))]), output.ToArray());
    }

    /// <summary>El documento con otro contenido en una página, añadido al final del fichero.</summary>
    public static byte[] SetPageContent(PdfDocument document, int pageIndex, byte[] content)
    {
        PageNode page = Pages(document)[pageIndex];
        var update = new PdfIncrementalUpdateBuilder(document);
        PdfIndirectReference stream = update.AddObject(Deflate(content));
        update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Contents", stream)));
        return update.Build();
    }
}

using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Rendering;

/// <summary>Las rayas dibujadas en una página y las celdas que cierran.</summary>
internal static class PageRules
{
    /// <summary>Las rayas de la página, vengan como líneas, como rectángulos muy finos o como recuadros.</summary>
    public static (List<(double, double, double)>, List<(double, double, double)>, List<PdfContentBounds>) Drawn(PdfiumDocument render, int page)
    {
        var across = new List<(double X0, double X1, double Y)>();
        var down = new List<(double X, double Y0, double Y1)>();
        var boxes = new List<PdfContentBounds>();
        foreach (PdfiumObject o in render.GetObjects(page).Where(o => o.Type == 2).Take(4000))
        {
            double w = o.Right - o.Left, h = o.Top - o.Bottom;
            if (h <= 2.6 && w > 5) across.Add((o.Left, o.Right, (o.Top + o.Bottom) / 2));
            else if (w <= 2.6 && h > 5) down.Add(((o.Left + o.Right) / 2, o.Bottom, o.Top));
            else if (w > 5 && h > 5)
            {
                boxes.Add(new(o.Left, o.Bottom, o.Right, o.Top));
                across.Add((o.Left, o.Right, o.Bottom)); across.Add((o.Left, o.Right, o.Top));
                down.Add((o.Left, o.Bottom, o.Top)); down.Add((o.Right, o.Bottom, o.Top));
            }
        }
        return (Across(across), Down(down), boxes);
    }

    /// <summary>Las rayas que se ven: cuenta el color (un recuadro blanco sin borde no es una raya), lo que va dentro de un grupo y cada trazo suelto. Y el
    /// color que más se repite en ellas.</summary>
    public static (List<(double X0, double X1, double Y)> Across, List<(double X, double Y0, double Y1)> Down, string Color, List<(PdfContentBounds Box, string? Fill, bool Framed)> Boxes, bool Dyed) Visible(PdfiumDocument render, int page)
    {
        // Si detrás del texto puede haber algo que no sea el papel: una foto, un fondo, una raya gorda.
        bool dyed = false;
        int strips = 0;
        PageGeometry g = render.GetGeometry(page);
        var across = new List<(double X0, double X1, double Y)>();
        var down = new List<(double X, double Y0, double Y1)>();
        var colors = new Dictionary<string, int>();
        var boxes = new List<(PdfContentBounds Box, string? Fill, bool Framed)>();
        IReadOnlyList<VectorShape> shapes = render.GetShapes(page, images: false, other: () => dyed = true);
        dyed |= shapes.Count >= 60_000;
        foreach (VectorShape shape in shapes)
        {
            dyed |= shape.Stroke is not (null or "#FFFFFF") && shape.Thick;
            foreach (PdfContentBounds b in shape.Parts)
            {
                double w = b.Width, h = b.Height;
                bool thin = h <= 2.6 && w > 5 || w <= 2.6 && h > 5;
                // Muchas tiras finas juntas hacen un fondo.
                if (shape.Fill is not (null or "#FFFFFF")) { if (!thin && w > 2.6 && h > 2.6) dyed = true; else if (++strips > 40) dyed = true; }
                bool seen = shape.Stroke is not null || shape.Fill is { } f && (thin || f is not ("#FFFFFF" or "#FEFEFE") && shape.FillOpacity > 0.02);
                if (!seen || w * h > 0.8 * g.Width * g.Height) continue;
                if (thin) { string c = (shape.Stroke ?? shape.Fill!)[1..]; colors[c] = colors.GetValueOrDefault(c) + 1; }
                if (h <= 2.6 && w > 5) across.Add((b.Left, b.Right, (b.Top + b.Bottom) / 2));
                else if (w <= 2.6 && h > 5) down.Add(((b.Left + b.Right) / 2, b.Bottom, b.Top));
                else if (w > 5 && h > 5)
                {
                    across.Add((b.Left, b.Right, b.Bottom)); across.Add((b.Left, b.Right, b.Top));
                    down.Add((b.Left, b.Bottom, b.Top)); down.Add((b.Right, b.Bottom, b.Top));
                    if (w > 50 && h > 12) boxes.Add((b, shape.Fill is null or "#FFFFFF" ? null : shape.Fill[1..], shape.Stroke is not null));
                }
            }
        }
        return (Join(across.Take(8000).Select(l => (l.Y, l.X0, l.X1))).ConvertAll(l => (l.From, l.To, l.At)), Join(down.Take(8000).Select(l => (l.X, l.Y0, l.Y1))), colors.Count == 0 ? "A6A6A6" : colors.MaxBy(c => c.Value).Key, boxes, dyed);
    }

    public static List<(double X0, double X1, double Y)> Across(List<(double X0, double X1, double Y)> lines) => Join(lines.Select(l => (l.Y, l.X0, l.X1))).ConvertAll(l => (l.From, l.To, l.At));
    public static List<(double X, double Y0, double Y1)> Down(List<(double X, double Y0, double Y1)> lines) => Join(lines.Select(l => (l.X, l.Y0, l.Y1)));

    /// <summary>Une los trozos de una misma raya: Word dibuja el borde de una tabla celda a celda.</summary>
    private static List<(double At, double From, double To)> Join(IEnumerable<(double At, double From, double To)> lines)
    {
        var joined = new List<(double At, double From, double To)>();
        foreach (var line in lines.OrderBy(l => Math.Round(l.At)).ThenBy(l => l.From))
        {
            int i = joined.FindLastIndex(j => Math.Abs(j.At - line.At) < 1.6 && line.From <= j.To + 2.5 && line.To >= j.From - 2.5);
            if (i < 0) joined.Add(line);
            else joined[i] = (joined[i].At, Math.Min(joined[i].From, line.From), Math.Max(joined[i].To, line.To));
        }
        return joined;
    }

    public static IEnumerable<PdfContentBounds> Cells(List<(double X0, double X1, double Y)> across, List<(double X, double Y0, double Y1)> down)
    {
        if (across.Count > 600 || down.Count > 600) yield break;
        foreach (var (x0, x1, y) in across)
        {
            double[] sides = [.. down.Where(v => v.X > x0 - 2.5 && v.X < x1 + 2.5 && v.Y0 < y + 2.5 && v.Y1 > y + 7).Select(v => v.X).Order()];
            for (int i = 0; i + 1 < sides.Length; i++)
            {
                double l = sides[i], r = sides[i + 1];
                if (r - l < 5) continue;
                double top = across.Where(a => a.Y > y + 5 && a.X0 < l + 2.5 && a.X1 > r - 2.5).Select(a => a.Y).DefaultIfEmpty(double.NaN).Min();
                bool Closed(double x) => down.Any(v => Math.Abs(v.X - x) < 1.6 && v.Y0 < y + 2.5 && v.Y1 > top - 2.5);
                if (!double.IsNaN(top) && Closed(l) && Closed(r)) yield return new(l, y, r, top);
            }
        }
    }
}

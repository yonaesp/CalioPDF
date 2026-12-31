using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Documents;
using SkiaSharp;

namespace CalioPdf.Core.Conversion;

public static partial class PageLayout
{
    /// <summary>Una franja de color. <paramref name="Edges"/>: sus lados y, si la forman varias celdas, dónde se tocan.</summary>
    private sealed record Stripe(double Top, double Bottom, List<double> Edges)
    {
        public double Height => Top - Bottom;
        public double Left => Edges[0];
        public double Right => Edges[^1];
    }

    /// <summary>Las tablas sin rayas que alternan filas de color y filas en blanco. Cada celda de color suelta parecía un recuadro, y las filas blancas, texto.</summary>
    private static List<FlowTable> Zebra(IEnumerable<PdfContentBounds> fills, List<FlowText> texts, List<FlowTable> known, PageGeometry g, Func<PageBitmap> picture, string color, Func<PdfContentBounds, IEnumerable<FlowItem>> photos)
    {
        var made = new List<FlowTable>();
        if (g.Rotation != 0) return made;
        var stripes = new List<Stripe>();
        var rowsOf = new List<List<PdfContentBounds>>();
        foreach (PdfContentBounds f in fills.Where(f => f.Width > 8 && f.Height is > 6 and < 160 && !known.Any(t => Covered(f, t.Box) > 0.01)).Distinct().OrderByDescending(f => f.Top))
            if (rowsOf.FirstOrDefault(r => Math.Abs(r[0].Top - f.Top) < 1.5 && Math.Abs(r[0].Bottom - f.Bottom) < 1.5) is { } same) same.Add(f); else rowsOf.Add([f]);
        foreach (List<PdfContentBounds> row in rowsOf)
        {
            var edges = new List<double>();
            bool joined = true;
            foreach (PdfContentBounds f in row.OrderBy(f => f.Left))
            {
                if (edges.Count == 0) edges.AddRange([f.Left, f.Right]);
                else if (Math.Abs(f.Left - edges[^1]) < 3) edges.Add(f.Right);
                else if (f.Right > edges[^1] + 1) joined = false;
            }
            if (joined && edges[^1] - edges[0] > 100) stripes.Add(new(row.Max(f => f.Top), row.Min(f => f.Bottom), edges));
        }
        stripes = [.. stripes.OrderByDescending(s => s.Top)];
        while (stripes.Count > 0)
        {
            // Las que siguen a la primera con los mismos lados, con una fila en blanco en medio o ninguna.
            var run = new List<Stripe> { stripes[0] };
            stripes.RemoveAt(0);
            for (int i = 0; i < stripes.Count;)
            {
                Stripe next = stripes[i], last = run[^1];
                double gap = last.Bottom - next.Top;
                if (Math.Abs(next.Left - last.Left) > 3 || Math.Abs(next.Right - last.Right) > 3) { i++; continue; }
                // Un aviso con fondo que viene detrás de la tabla no es otra fila: no está partido por los mismos sitios.
                if (next.Edges.Count != last.Edges.Count || next.Edges.Zip(last.Edges).Any(e => Math.Abs(e.First - e.Second) > 3)) break;
                if (gap < -1 || gap > 2.2 * Math.Max(last.Height, next.Height) + 4 || gap > 3 && !texts.Any(t => Within(t, last.Bottom, next.Top))) break;
                run.Add(next);
                stripes.RemoveAt(i);
            }
            double left = run[0].Left, right = run[0].Right;
            bool Within(FlowText t, double top, double bottom) => (t.Box.Top + t.Box.Bottom) / 2 is var y && y < top && y > bottom && t.Box.Right > run[0].Left && t.Box.Left < run[0].Right;
            FlowText[] Between(double top, double bottom) => [.. texts.Where(t => Within(t, top, bottom))];

            List<double> xs = run[0].Edges;
            bool split = xs.Count > 2;
            var rows = new List<double> { run[0].Top };
            for (int i = 0; i < run.Count; i++)
            {
                if (i > 0) { if (run[i - 1].Bottom - run[i].Top > 3) rows.Add(run[i].Top); }
                rows.Add(run[i].Bottom);
            }
            FlowText[] inside = Between(rows[0], rows[^1]);
            if (inside.Length < 3) continue;
            if (!split)
            {
                // Franjas de lado a lado: las columnas salen de los textos.
                if (run.Count < 2) continue;
                var columns = Columns([.. inside.Select(t => t.Box)]);
                if (columns.Count is < 2 or > 40) continue;
                xs = [left, .. Enumerable.Range(1, columns.Count - 1).Select(c => (columns[c - 1].Right + columns[c].Left) / 2), right];
            }
            int Of(FlowText t) => Enumerable.Range(0, xs.Count - 1).MaxBy(c => Math.Min(xs[c + 1], t.Box.Right) - Math.Max(xs[c], t.Box.Left));
            bool Crosses(FlowText t) => xs.Skip(1).SkipLast(1).Any(x => t.Box.Left < x - 2 && t.Box.Right > x + 2) || t.Box.Left < left - 4 || t.Box.Right > right + 4;
            if (inside.Count(Crosses) > inside.Length * 0.1) continue;

            // La fila en blanco de encima (una cabecera sin color) y la de debajo.
            double reach = 1.6 * run.Max(s => s.Height) + 4;
            FlowText[] White(double top, double bottom)
            {
                FlowText[] row = Between(top, bottom);
                if (row.Length == 0) return [];
                FlowText near = top == rows[^1] ? row.MaxBy(t => t.Box.Top)! : row.MinBy(t => t.Box.Bottom)!;
                row = [.. row.Where(t => t.Box.Bottom < near.Box.Top && t.Box.Top > near.Box.Bottom)];
                return row.Any(Crosses) || row.Select(Of).Distinct().Count() < 2 || known.Any(k => row.Any(t => Covered(t.Box, k.Box) > 0.3)) ? [] : row;
            }
            if (White(rows[^1], rows[^1] - reach) is { Length: > 0 } under) rows.Add(Math.Min(under.Min(t => t.Box.Bottom) - Math.Clamp(rows[^1] - under.Max(t => t.Box.Top), 1, 12), rows[^1] - 6));
            if (White(rows[0] + reach, rows[0]) is { Length: > 0 } over) rows.Insert(0, Math.Max(over.Max(t => t.Box.Top) + Math.Clamp(over.Min(t => t.Box.Bottom) - rows[0], 1, 12), rows[0] + 6));
            inside = Between(rows[0], rows[^1]);
            if (rows.Count < 3) continue;

            var cells = new List<FlowCell>();
            int full = 0;
            for (int r = 0; r + 1 < rows.Count; r++)
            {
                FlowText[] row = [.. inside.Where(t => Within(t, rows[r], rows[r + 1]))];
                if (row.Select(Of).Distinct().Count() > 1) full++;
                for (int c = 0; c + 1 < xs.Count; c++)
                {
                    var bounds = new PdfContentBounds(xs[c], rows[r + 1], xs[c + 1], rows[r]);
                    string? paper = Paper(picture(), bounds, g);
                    cells.Add(new FlowCell(r, c, 1, 1, Order([.. row.Where(t => Of(t) == c).Select(t => Plain(t, paper)), .. photos(bounds)], 1), paper));
                }
            }
            if (full < 2 || full * 2 < rows.Count - 1) continue;
            made.Add(new FlowTable(new(left, rows[^1], right, rows[0]), xs, rows, cells, TableLines.Across, color));
        }
        return made;
    }
}

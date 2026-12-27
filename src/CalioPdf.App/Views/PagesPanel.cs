using Avalonia;
using Avalonia.Controls;

namespace CalioPdf.App.Views;

/// <summary>Las páginas, una debajo de otra o de dos en dos, centradas.</summary>
public sealed class PagesPanel : Panel
{
    private const double Gap = 14;
    private int _columns = 1;

    public int Columns
    {
        get => _columns;
        set { if (_columns == value) return; _columns = value; InvalidateMeasure(); }
    }

    private IEnumerable<Control[]> Rows() => Children.Chunk(_columns);

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        foreach (Control[] row in Rows())
        {
            foreach (Control page in row) page.Measure(Size.Infinity);
            width = Math.Max(width, row.Sum(p => p.DesiredSize.Width) + Gap * (row.Length - 1));
            height += row.Max(p => p.DesiredSize.Height) + (height > 0 ? Gap : 0);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        foreach (Control[] row in Rows())
        {
            // La última, si va sola, se queda en la columna de la izquierda, como en un libro abierto.
            double wide = row.Sum(p => p.DesiredSize.Width) + Gap * (row.Length - 1);
            if (row.Length < _columns) wide += row[0].DesiredSize.Width + Gap;
            double x = Math.Max(0, Math.Round((finalSize.Width - wide) / 2));
            foreach (Control page in row)
            {
                page.Arrange(new Rect(new Point(x, y), page.DesiredSize));
                x += page.DesiredSize.Width + Gap;
            }
            y += row.Max(p => p.DesiredSize.Height) + Gap;
        }
        return finalSize;
    }
}

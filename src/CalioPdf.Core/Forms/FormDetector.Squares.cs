using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Forms;

/// <param name="All">Los que se pueden marcar, estén donde estén.</param>
/// <param name="IsForm">Si la página es un impreso de marcar: tres o más con su rótulo detrás. En un plano hay cientos de símbolos cuadrados, pero sin él.</param>
/// <param name="IsPlan">Tiene tantos trazos que es un plano o un mapa.</param>
public sealed record TickBoxes(IReadOnlyList<PdfContentBounds> All, bool IsForm, bool IsPlan = false)
{
    public static readonly TickBoxes None = new([], false);
}

internal static partial class FormDetector
{
    /// <summary>Un cuadrito escrito como letra. Los últimos son los de Wingdings, que Word deja en la zona privada.</summary>
    private const string Ticks = "☐□❏❑❒◻▢\uF06F\uF071\uF072\uF0A8\uF0A3";

    /// <summary>Los cuadritos vacíos de una página, para marcarlos con un clic. Aquí no hace falta que lleven un rótulo: solo se enseña el que está bajo el ratón.</summary>
    public static TickBoxes Squares(PdfiumDocument render, int page)
    {
        List<PageLetter> letters = [.. render.GetText(page).Letters.Where(l => l.HasBox && !string.IsNullOrWhiteSpace(l.Text))];
        var found = new List<PdfContentBounds>();
        static bool Square(PdfContentBounds b) => b.Width is >= 5 and <= 26 && b.Height is >= 5 and <= 26 && Math.Abs(b.Width - b.Height) < 0.25 * Math.Max(b.Width, b.Height);
        static bool Holds(PdfContentBounds b, double x, double y) => x > b.Left && x < b.Right && y > b.Bottom && y < b.Top;
        void Put(PdfContentBounds b)
        {
            double x = (b.Left + b.Right) / 2, y = (b.Top + b.Bottom) / 2;
            if (found.Count < 2000 && Square(b) && !found.Any(f => Holds(f, x, y))) found.Add(b);
        }
        foreach (PageLetter l in letters.Where(l => l.Text.Length == 1 && Ticks.Contains(l.Text[0]))) Put(new(l.Left, l.Bottom, l.Right, l.Top));
        // En un plano o un mapa no hay impreso que marcar, y mirarlo entero costaría.
        IReadOnlyList<VectorShape> shapes = render.GetShapes(page, images: false);
        if (shapes.Count > 20_000) return new(found, false, IsPlan: true);
        bool Empty(PdfContentBounds b) => !letters.Any(l => Holds(b, (l.Left + l.Right) / 2, (l.Top + l.Bottom) / 2));
        var across = new List<(double X0, double X1, double Y)>();
        var down = new List<(double X, double Y0, double Y1)>();
        foreach (VectorShape shape in shapes)
        {
            bool dark = shape.Fill is not (null or "#FFFFFF" or "#FEFEFE") && shape.FillOpacity > 0.02;
            if (shape.Stroke is null && !dark) continue;
            foreach (PdfContentBounds b in shape.Parts)
            {
                if (b.Height <= 2.6 && b.Width > 4) across.Add((b.Left, b.Right, (b.Top + b.Bottom) / 2));
                else if (b.Width <= 2.6 && b.Height > 4) down.Add(((b.Left + b.Right) / 2, b.Bottom, b.Top));
                // Uno relleno es una viñeta, salvo que sea un marco: dos cuadros, uno dentro del otro.
                else if (Square(b) && (!dark || shape.Parts.Any(o => o != b && o.Left > b.Left && o.Right < b.Right && o.Bottom > b.Bottom && o.Top < b.Top && o.Width > 0.6 * b.Width)) && Empty(b)) Put(b);
            }
        }
        // Y los hechos con cuatro rayas.
        foreach (PdfContentBounds cell in PageRules.Cells(PageRules.Across(across), PageRules.Down(down)).Where(c => Square(c) && Empty(c))) Put(cell);
        List<Word> words = found.Count is > 2 and <= 120 && shapes.Count <= 3000 ? Words(render.GetText(page)) : [];
        return new(found, words.Count > 0 && found.Where(b => After(words, b.Right, (b.Top + b.Bottom) / 2, b.Height).Length > 0).Take(3).Count() == 3);
    }
}

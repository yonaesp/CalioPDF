using System.Text.RegularExpressions;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Forms;

/// <summary>Encuentra en un impreso dónde se escribe: líneas de rayas o puntos, rayas dibujadas, recuadros y celdas vacías, y cuadraditos para marcar.
/// El nombre de cada casilla sale del rótulo que tiene delante o encima.</summary>
internal static partial class FormDetector
{
    private sealed record Word(string Text, double Left, double Bottom, double Right, double Top)
    {
        public double Height => Top - Bottom;
        public double Middle => (Top + Bottom) / 2;
    }

    public static List<FormField> Find(PdfiumDocument render, int page)
    {
        List<Word> words = Words(render.GetText(page));
        var found = new List<FormField>();
        bool Free(PdfContentBounds b) => !found.Any(f => Math.Min(f.Bounds.Right, b.Right) - Math.Max(f.Bounds.Left, b.Left) > 2 && Math.Min(f.Bounds.Top, b.Top) - Math.Max(f.Bounds.Bottom, b.Bottom) > 2);
        void Put(FormKind kind, PdfContentBounds b, string label, bool lines = false)
        {
            if (found.Count >= 2000 || b.Width < 5 || b.Height < 5 || !Free(b)) return;
            found.Add(new FormField { Page = page, Kind = kind, Bounds = b, Tooltip = label, Multiline = lines, OnValue = "Si" });
        }

        // Cuadraditos escritos como letra (☐) y dibujados.
        foreach (Word w in words.Where(w => w.Text.Length == 1 && "☐□❏❑❒◻▢".Contains(w.Text[0])))
            Put(FormKind.Check, new(w.Left, w.Bottom, w.Right, w.Top), After(words, w.Right, w.Middle, w.Height));
        (List<(double X0, double X1, double Y)> across, List<(double X, double Y0, double Y1)> down, List<PdfContentBounds> boxes) = PageRules.Drawn(render, page);
        foreach (PdfContentBounds b in boxes.Where(b => b.Width is >= 6 and <= 20 && b.Height is >= 6 and <= 20 && Math.Abs(b.Width - b.Height) < 3 && !words.Any(w => Inside(w, b))))
        {
            string label = After(words, b.Right, (b.Top + b.Bottom) / 2, b.Height);
            if (label.Length > 0) Put(FormKind.Check, b, label);
        }

        // «Nombre: ________» y «Nombre: .........»
        foreach (Word w in words.Where(w => Filler().IsMatch(w.Text)))
        {
            Match m = Filler().Match(w.Text);
            double letter = (w.Right - w.Left) / w.Text.Length, left = w.Left + m.Index * letter, right = left + m.Length * letter;
            double height = Math.Clamp(words.Where(o => o != w && Math.Abs(o.Bottom - w.Bottom) < 4 && !Filler().IsMatch(o.Text)).Select(o => o.Height).DefaultIfEmpty(12).Max(), 10, 18);
            string own = w.Text[..m.Index].Trim();
            Put(FormKind.Text, new(left, w.Bottom, right, w.Bottom + height + 2), own.Length > 1 ? own : Before(words, left, w.Bottom + height / 2, height, w.Bottom + height));
        }

        // Celdas: un hueco cerrado por rayas a los cuatro lados.
        PdfContentBounds[] cells = [.. PageRules.Cells(across, down).Where(c => c.Width >= 18 && c.Height is >= 9 and <= 260).OrderByDescending(c => c.Top).Take(3000)];
        Dictionary<PdfContentBounds, Word[]> contents = cells.Distinct().ToDictionary(c => c, c => words.Where(w => Inside(w, c)).ToArray());
        PdfContentBounds? Under(PdfContentBounds c) => cells.Where(u => Math.Abs(u.Top - c.Bottom) < 2.5 && Math.Abs(u.Left - c.Left) < 2.5 && Math.Abs(u.Right - c.Right) < 2.5).Select(u => (PdfContentBounds?)u).FirstOrDefault();
        // La cabecera de una tabla (toda la fila con texto y toda la de abajo vacía) no se rellena: da nombre a su columna.
        var column = new Dictionary<PdfContentBounds, string>();
        var heads = new HashSet<PdfContentBounds>();
        foreach (var row in contents.Keys.GroupBy(c => (Math.Round(c.Bottom / 3), Math.Round(c.Top / 3))).Where(g => g.Count() > 1))
            if (row.All(c => contents[c].Length > 0 && Under(c) is { } u && contents[u].Length == 0))
                foreach (PdfContentBounds head in row)
                {
                    heads.Add(head);
                    string name = string.Join(' ', contents[head].Select(w => w.Text));
                    for (PdfContentBounds? c = Under(head); c is { } below && contents[below].Length == 0; c = Under(below)) column[below] = name;
                }
        foreach (PdfContentBounds cell in contents.Keys)
        {
            if (heads.Contains(cell)) continue;
            Word[] inside = contents[cell];
            if (inside.Length == 0)
            {
                string label = column.TryGetValue(cell, out string? head) ? head : Before(words, cell.Left, (cell.Top + cell.Bottom) / 2, Math.Min(cell.Height, 16), cell.Top);
                Put(Signs(label) && cell.Height > 24 ? FormKind.Signature : FormKind.Text, new(cell.Left + 1.5, cell.Bottom + 1.5, cell.Right - 1.5, cell.Top - 1.5), label, cell.Height > 34);
                continue;
            }
            // El rótulo va dentro: se escribe a su derecha («Nombre:   |») o debajo, si la celda es alta.
            string text = string.Join(' ', inside.OrderByDescending(w => Math.Round(w.Bottom / 4)).ThenBy(w => w.Left).Select(w => w.Text));
            if (text.Length > 60 || inside.Any(w => Filler().IsMatch(w.Text))) continue;
            double low = inside.Min(w => w.Bottom), end = inside.Max(w => w.Right), start = inside.Min(w => w.Left);
            bool alone = inside.Max(w => w.Bottom) - low < 4, title = start - cell.Left < 12;
            if (alone && title && low - cell.Bottom > 11) Put(Signs(text) ? FormKind.Signature : FormKind.Text, new(cell.Left + 1.5, cell.Bottom + 1.5, cell.Right - 1.5, low - 1), Clean(text), low - cell.Bottom > 34);
            else if (alone && title && text.EndsWith(':') && cell.Right - end > 30) Put(FormKind.Text, new(end + 3, cell.Bottom + 1.5, cell.Right - 1.5, cell.Top - 1.5), Clean(text));
        }

        // Rayas sueltas para escribir encima, con su rótulo delante o debajo («Firma»).
        foreach (var (x0, x1, y) in across.Where(l => l.X1 - l.X0 is >= 35 and <= 420))
        {
            if (down.Any(v => (Math.Abs(v.X - x0) < 2 || Math.Abs(v.X - x1) < 2) && v.Y0 < y + 3 && v.Y1 > y - 3)) continue;
            var zone = new PdfContentBounds(x0, y, x1, y + 14);
            if (words.Any(w => Inside(w, zone)) || across.Any(o => o.Y > y + 0.5 && o.Y < y + 9 && o.X0 < x1 && o.X1 > x0)) continue;
            string label = Before(words, x0, y + 6, 14, double.NaN);
            if (label.Length == 0) label = string.Join(' ', words.Where(w => w.Top < y && w.Top > y - 16 && w.Left < x1 && w.Right > x0).OrderBy(w => w.Left).Select(w => w.Text));
            if (label.Length is 0 or > 60) continue;
            Put(Signs(label) ? FormKind.Signature : FormKind.Text, Signs(label) ? new(x0, y + 1, x1, y + 34) : new(x0, y + 0.5, x1, y + 15), Clean(label));
        }
        return [.. found.OrderByDescending(f => Math.Round(f.Bounds.Top / 8)).ThenBy(f => f.Bounds.Left)];
    }

    private static bool Signs(string label) => label.StartsWith("Firma", StringComparison.OrdinalIgnoreCase) || label.StartsWith("Fdo", StringComparison.OrdinalIgnoreCase);
    private static bool Inside(Word w, PdfContentBounds b) => (w.Left + w.Right) / 2 > b.Left && (w.Left + w.Right) / 2 < b.Right && w.Middle > b.Bottom && w.Middle < b.Top;
    private static string Clean(string label) => Trailing().Replace(label.Trim(), "").Trim();

    private static List<Word> Words(PageText text)
    {
        var words = new List<Word>();
        string now = ""; double l = 0, b = 0, r = 0, t = 0;
        void Close() { if (now.Length > 0) words.Add(new(now, l, b, r, t)); now = ""; }
        foreach (PageLetter letter in text.Letters)
        {
            if (!letter.HasBox || string.IsNullOrWhiteSpace(letter.Text)) { Close(); continue; }
            if (now.Length > 0 && (Math.Abs(letter.Bottom - b) > 5 || letter.Left > r + 4 || letter.Left < l - 1)) Close();
            if (now.Length == 0) (l, b, r, t) = (letter.Left, letter.Bottom, letter.Right, letter.Top);
            else (l, b, r, t) = (Math.Min(l, letter.Left), Math.Min(b, letter.Bottom), Math.Max(r, letter.Right), Math.Max(t, letter.Top));
            now += letter.Text;
        }
        Close();
        return words;
    }

    /// <summary>El rótulo de delante en su misma línea, hasta el hueco anterior; si no lo hay, el de justo encima.</summary>
    private static string Before(List<Word> words, double left, double middle, double height, double top)
    {
        var label = new List<string>();
        double at = left;
        foreach (Word w in words.Where(w => Math.Abs(w.Middle - middle) < Math.Max(4, height * 0.5) && w.Right <= left + 2).OrderByDescending(w => w.Right))
        {
            if (at - w.Right > (label.Count == 0 ? 40 : 9) || Filler().IsMatch(w.Text) || label.Count > 7 || label.Count > 0 && w.Text.EndsWith(':')) break;
            label.Insert(0, w.Text);
            at = w.Left;
        }
        if (label.Count == 0 && !double.IsNaN(top))
        {
            Word[] over = [.. words.Where(w => w.Bottom >= top - 2 && w.Bottom < top + 9 && w.Left >= left - 6 && w.Left < left + 200).OrderBy(w => w.Left)];
            for (int i = 0; i < over.Length && i < 8; i++) { if (i > 0 && over[i].Left - over[i - 1].Right > 9) break; label.Add(over[i].Text); }
        }
        return Clean(string.Join(' ', label));
    }

    private static string After(List<Word> words, double right, double middle, double height)
    {
        var label = new List<string>();
        double at = right;
        foreach (Word w in words.Where(w => w.Left >= right - 1 && Math.Abs(w.Middle - middle) < Math.Max(4, height * 0.6)).OrderBy(w => w.Left))
        {
            if (w.Left - at > (label.Count == 0 ? 20 : 9) || label.Count > 7 || w.Text.Length == 1 && "☐□❏❑❒◻▢".Contains(w.Text[0])) break;
            label.Add(w.Text);
            at = w.Right;
        }
        return Clean(string.Join(' ', label));
    }

    [GeneratedRegex(@"_{4,}|\.{8,}|…{3,}")] private static partial Regex Filler();
    [GeneratedRegex(@"[\s:.…_]+$")] private static partial Regex Trailing();
}

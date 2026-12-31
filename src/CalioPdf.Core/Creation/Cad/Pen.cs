using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Fonts;

namespace CalioPdf.Core.Creation.Cad;

/// <summary>Color, grosor en milímetros de papel y rayas (en puntos) de un trazo.</summary>
internal readonly record struct Ink(int Rgb, double Mm, IReadOnlyList<double>? Dash = null);

/// <summary>Lo que se dibuja en una hoja. En la primera pasada solo mide lo que ocupa; en la segunda, escribe el PDF.</summary>
internal sealed class Pen(PdfContentStreamBuilder? content)
{
    private readonly Stack<(int?, int?, double?, string?)> _saved = new();
    private int? _stroke, _fill;
    private double? _width;
    private string? _dash;
    private PdfOptionalContentGroup? _layer;

    public bool Measuring => content is null;
    public double L { get; set; } = double.MaxValue;
    public double B { get; set; } = double.MaxValue;
    public double R { get; set; } = double.MinValue;
    public double T { get; set; } = double.MinValue;
    public bool Any => R >= L && T >= B;
    public long Drawn { get; private set; }

    public void Reset() => (L, B, R, T) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);

    private void Mark(P3 p) { if (double.IsFinite(p.X) && double.IsFinite(p.Y)) (L, B, R, T) = (Math.Min(L, p.X), Math.Min(B, p.Y), Math.Max(R, p.X), Math.Max(T, p.Y)); }

    public void Layer(PdfOptionalContentGroup? layer)
    {
        if (content is null || ReferenceEquals(layer, _layer)) return;
        if (_layer is not null) content.EndMarkedContent();
        if (layer is not null) content.BeginOptionalContent(layer);
        _layer = layer;
    }

    public void Save() { content?.SaveState(); _saved.Push((_stroke, _fill, _width, _dash)); }
    public void Restore() { content?.RestoreState(); (_stroke, _fill, _width, _dash) = _saved.Pop(); }

    private long _steps;

    private bool Path(Trace trace, Place place)
    {
        if (trace.Steps.Any(s => s.Op != 'h' && (!s.A.Finite || !s.B.Finite || !s.C.Finite))) return false;
        foreach (var s in trace.Steps)
        {
            if (s.Op == 'h') { content?.ClosePath(); continue; }
            P3 a = place.At(s.A);
            if (s.Op == 'c')
            {
                P3 b = place.At(s.B), c = place.At(s.C);
                if (content is null) { Mark(a); Mark(b); Mark(c); } else content.CurveTo(a.X, a.Y, b.X, b.Y, c.X, c.Y);
            }
            else if (content is null) Mark(a);
            else if (s.Op == 'm') content.MoveTo(a.X, a.Y);
            else content.LineTo(a.X, a.Y);
        }
        Drawn++;
        // Todo va en memoria hasta acabar la hoja.
        if (content is not null && (_steps += trace.Steps.Count) > 15_000_000) throw new NotSupportedException(T("el plano tiene demasiadas líneas para un solo PDF. Purga el dibujo o guarda cada presentación en un fichero."));
        return !trace.Empty;
    }

    public void Stroke(Trace trace, Place place, Ink ink)
    {
        if (content is not null)
        {
            if (_stroke != ink.Rgb) { content.SetStrokeRgb((ink.Rgb >> 16 & 255) / 255.0, (ink.Rgb >> 8 & 255) / 255.0, (ink.Rgb & 255) / 255.0); _stroke = ink.Rgb; }
            double width = Math.Round(Math.Max(0.09, ink.Mm) * 72 / 25.4, 3);
            if (_width != width) { content.SetLineWidth(width); _width = width; }
            string dash = ink.Dash is null ? "" : string.Join(' ', ink.Dash);
            if (_dash != dash) { content.SetDashPattern(ink.Dash ?? []); _dash = dash; }
        }
        if (Path(trace, place)) content?.Stroke();
    }

    public void Fill(Trace trace, Place place, int rgb)
    {
        Color(rgb);
        if (Path(trace, place)) content?.FillEvenOdd();
    }

    /// <summary>Lo que venga después solo se ve dentro de ese contorno, hasta <see cref="Restore"/>.</summary>
    public void Clip(Trace trace, Place place)
    {
        if (content is null) return;
        if (Path(trace, place)) { content.ClipEvenOdd(); content.EndPath(); }
    }

    private void Color(int rgb)
    {
        if (content is null || _fill == rgb) return;
        content.SetFillRgb((rgb >> 16 & 255) / 255.0, (rgb >> 8 & 255) / 255.0, (rgb & 255) / 255.0);
        _fill = rgb;
    }

    /// <summary>Una imagen, en el cuadrado de lado uno que coloca <paramref name="place"/>.</summary>
    public void Picture(PdfImage image, Place place)
    {
        if (content is null) { foreach (P3 p in (P3[])[new(0, 0), new(1, 0), new(0, 1), new(1, 1)]) Mark(place.At(p)); return; }
        if (!place.O.Finite || !place.Ax.Finite || !place.Ay.Finite) return;
        content.SaveState().Transform(place.Ax.X, place.Ax.Y, place.Ay.X, place.Ay.Y, place.O.X, place.O.Y).DrawImage(image, 0, 0, 1, 1).RestoreState();
        Drawn++;
    }

    /// <summary>Un texto en una línea. <paramref name="size"/> es el cuerpo de la letra en unidades del dibujo; <paramref name="place"/> lleva el origen a la hoja.</summary>
    public void Text(string text, TrueTypeFont font, double size, double wide, double width, Place place, int rgb)
    {
        if (content is null)
        {
            foreach (P3 p in (P3[])[new(0, 0), new(width, 0), new(0, size * 0.75), new(width, size * 0.75)]) Mark(place.At(p));
            return;
        }
        P3 x = place.Ax * wide, y = place.Ay;
        double body = Math.Sqrt(y.X * y.X + y.Y * y.Y) * size;
        if (!double.IsFinite(body) || body < 0.05 || !place.O.Finite) return;
        double k = size / body;
        Color(rgb);
        content.BeginText().SetFont(font, Math.Round(body, 3)).SetTextMatrix(x.X * k, x.Y * k, y.X * k, y.Y * k, place.O.X, place.O.Y).ShowUnicodeText(text).EndText();
        Drawn++;
    }
}

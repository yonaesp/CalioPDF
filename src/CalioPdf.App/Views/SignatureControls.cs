using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CalioPdf.Core.Overlay;

namespace CalioPdf.App.Views;

/// <summary>El recuadro donde se firma con el ratón, el lápiz o el dedo.</summary>
public sealed class SignaturePad : Control
{
    private readonly List<List<Point>> _strokes = [];
    private IBrush _ink = Brushes.Black;
    private double _thickness = 2.5;
    public event Action? Changed;

    public SignaturePad()
    {
        Cursor = new Cursor(StandardCursorType.Cross);
        ClipToBounds = true;
    }

    public bool IsEmpty => _strokes.Sum(s => s.Count) < 3;
    public void SetInk(string color, double thickness) { _ink = new SolidColorBrush(Color.Parse(color)); _thickness = thickness; InvalidateVisual(); }
    public void Clear() { _strokes.Clear(); InvalidateVisual(); Changed?.Invoke(); }
    /// <summary>Añade un trazo por código (pruebas con guion).</summary>
    public void Add(IEnumerable<Point> stroke) { _strokes.Add([.. stroke]); InvalidateVisual(); Changed?.Invoke(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _strokes.Add([e.GetPosition(this)]);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_strokes.Count == 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !ReferenceEquals(e.Pointer.Captured, this)) return;
        // Los puntos intermedios: un trazo rápido no sale a tramos rectos.
        foreach (PointerPoint p in e.GetIntermediatePoints(this))
            if (Point.Distance(_strokes[^1][^1], p.Position) > 1) _strokes[^1].Add(p.Position);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        Changed?.Invoke();
    }

    /// <summary>Los trazos recortados a lo dibujado, de 0 a 1.</summary>
    public (double[][] Strokes, double Aspect)? Result()
    {
        if (IsEmpty) return null;
        var all = _strokes.SelectMany(s => s).ToList();
        var box = new Rect(new Point(all.Min(p => p.X), all.Min(p => p.Y)), new Point(all.Max(p => p.X), all.Max(p => p.Y))).Inflate(_thickness * 1.5);
        return ([.. _strokes.Select(s => s.SelectMany(p => new[] { Math.Round((p.X - box.X) / box.Width, 4), Math.Round((p.Y - box.Y) / box.Height, 4) }).ToArray())], box.Width / box.Height);
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Brushes.White, new Pen(Paleta.Divider, 1), new Rect(Bounds.Size).Deflate(0.5));
        double y = Bounds.Height * 0.74;
        context.DrawLine(new Pen(Paleta.Divider, 1, new DashStyle([4, 4], 0)), new Point(24, y), new Point(Bounds.Width - 24, y));
        var pen = new Pen(_ink, _thickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (List<Point> s in _strokes)
        {
            if (s.Count == 1) context.DrawEllipse(_ink, null, s[0], _thickness / 2, _thickness / 2);
            for (int i = 1; i < s.Count; i++) context.DrawLine(pen, s[i - 1], s[i]);
        }
    }
}

/// <summary>Dibuja una firma guardada (trazos o contornos) encajada en su sitio.</summary>
public sealed class SignaturePreview(OverlaySpec spec, double aspect) : Control
{
    public override void Render(DrawingContext context) => Draw(context, new Rect(Bounds.Size));

    public void Draw(DrawingContext context, Rect box)
    {
        double w = Math.Min(box.Width, box.Height * aspect), h = w / aspect;
        double x0 = box.X + (box.Width - w) / 2, y0 = box.Y + (box.Height - h) / 2;
        IBrush ink = new SolidColorBrush(Color.Parse(spec.Color));
        Point P(double x, double y) => new(x0 + x * w, y0 + y * h);
        if (spec.Path is { } path)
        {
            var geometry = new StreamGeometry();
            using (StreamGeometryContext g = geometry.Open())
            {
                g.SetFillRule(FillRule.NonZero);
                string[] t = path.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int i = 0;
                bool open = false;
                Point Next() => P(double.Parse(t[i++], CultureInfo.InvariantCulture), double.Parse(t[i++], CultureInfo.InvariantCulture));
                while (i < t.Length)
                    switch (t[i++])
                    {
                        case "M": if (open) g.EndFigure(true); g.BeginFigure(Next(), true); open = true; break;
                        case "L": g.LineTo(Next()); break;
                        case "C": g.CubicBezierTo(Next(), Next(), Next()); break;
                        case "Z": if (open) g.EndFigure(true); open = false; break;
                    }
                if (open) g.EndFigure(true);
            }
            context.DrawGeometry(ink, null, geometry);
        }
        var pen = new Pen(ink, Math.Max(1, spec.Stroke * w / 150), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (double[] s in spec.Strokes ?? [])
            for (int i = 2; i + 1 < s.Length; i += 2) context.DrawLine(pen, P(s[i - 2], s[i - 1]), P(s[i], s[i + 1]));
    }
}

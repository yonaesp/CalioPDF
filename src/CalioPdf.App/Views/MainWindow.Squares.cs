using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Overlay;
using KillerPdf.Engine.Documents;

namespace CalioPdf.App.Views;

/// <summary>Los cuadritos de un impreso («□ Bien □ Medio □ Malo»): con Sí, No o Punto en la mano, un clic marca el que hay debajo, centrado y a su medida.
/// La marca es una anotación como las demás: no convierte nada en formulario.</summary>
public partial class MainWindow
{
    private (DocumentSession Session, int PageId, int Version, Task<TickBoxes> Found)? _squares;
    private IReadOnlyList<PdfContentBounds> _squaresSeen = [];

    private static bool Ticks(OverlayKind kind) => kind is OverlayKind.Check or OverlayKind.Cross or OverlayKind.Dot;

    /// <summary>Los de una página. Se leen en segundo plano y se guardan por versión del documento.</summary>
    private Task<TickBoxes> SquaresOf(PageView page)
    {
        if (_session is not { } session || page.PageIndex >= session.PageIds.Count) return Task.FromResult(TickBoxes.None);
        int id = session.PageIds[page.PageIndex], index = page.PageIndex;
        // Un plano no pasa a ser un impreso porque se le ponga una marca, y leer otra vez sus miles de trazos haría esperar en cada clic.
        if (_squares is { } known && known.Session == session && known.PageId == id && (known.Version == session.Version || known.Found is { IsCompletedSuccessfully: true, Result.IsPlan: true })) return known.Found;
        // Al marcar uno cambia la versión, pero los cuadritos son los mismos: mientras se vuelven a leer valen los de antes, o el siguiente clic no encontraría el suyo.
        if (_squares is { } old && old.Session == session && old.PageId == id) { if (old.Found.IsCompletedSuccessfully) _squaresSeen = old.Found.Result.All; }
        else _squaresSeen = [];
        Task<TickBoxes> found = Task.Run(() =>
        {
            try { return FormService.Squares(session.View, index); }
            catch (Exception e) when (e is not OutOfMemoryException) { return TickBoxes.None; }
        });
        _squares = (session, id, session.Version, found);
        return found;
    }

    private static PdfContentBounds? Under(IEnumerable<PdfContentBounds> squares, PageView page, Point point)
    {
        foreach (PdfContentBounds s in squares) if (page.FromUser(s).Inflate(2).Contains(point)) return s;
        return null;
    }

    /// <summary>El que hay bajo el ratón, si ya se sabe.</summary>
    private PdfContentBounds? SquareAt(PageView page, Point point) => SquaresOf(page) is var found && found.IsCompletedSuccessfully ? Under(found.Result.All, page, point) : Under(_squaresSeen, page, point);

    /// <summary>El que hay bajo un clic. Aquí sí se espera: si no, el primer clic caería descentrado.</summary>
    private async Task<PdfContentBounds?> SquareAtAsync(PageView page, Point point)
    {
        Task<TickBoxes> found = SquaresOf(page);
        if (!found.IsCompleted && Under(_squaresSeen, page, point) is { } seen) return seen;
        return await Task.WhenAny(found, Task.Delay(3000)) == found ? Under((await found).All, page, point) : null;
    }

    private DispatcherTimer? _formTimer;
    /// <summary>La página que se ve es un impreso de marcar: el panel lo ofrece.</summary>
    private bool _tickForm;
    private (DocumentSession? Session, int Page) _formSeen;

    /// <summary>Al quedarse en una página, mira si es un impreso. Pasando hojas deprisa no se mira ninguna.</summary>
    private void WatchForm()
    {
        (DocumentSession?, int) now = (_session, _session is null ? -1 : CurrentPage());
        if (now == _formSeen) return;
        _formSeen = now;
        if (_formTimer is null)
        {
            _formTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _formTimer.Tick += async (_, _) =>
            {
                _formTimer.Stop();
                var (session, page) = _formSeen;
                // Hasta que no se sabe si tiene casillas de verdad no se puede decir que no las tiene.
                if (session is not null && _itemsVersion != session.Version) { _formTimer.Start(); return; }
                bool form = session is { CanModify: true } && page < _pages.Count && !_fields.Any(f => f.Page == page) && (await SquaresOf(_pages[page])).IsForm;
                if (form == _tickForm || _formSeen != (session, page)) return;
                _tickForm = form;
                if (_tool == Tool.Select && _placing is null && _zone is null && _picked is null && _groupPage is null && _textEditor is null && !HasTextSelection) UpdatePanel();
            };
        }
        _formTimer.Stop();
        _formTimer.Start();
    }

    private static double SideOf(PdfContentBounds square) => 0.8 * Math.Min(square.Width, square.Height);

    private OverlayItem? TickIn(int page, PdfContentBounds square) => _items.LastOrDefault(i => i.PageIndex == page && i.Spec is { } s && Ticks(s.Kind)
        && (i.Bounds.Left + i.Bounds.Right) / 2 is var x && (i.Bounds.Top + i.Bounds.Bottom) / 2 is var y && x > square.Left && x < square.Right && y > square.Bottom && y < square.Top);

    private readonly SemaphoreSlim _tickGate = new(1, 1);

    /// <summary>Marca un cuadrito, le quita su marca o se la cambia. De uno en uno: dos clics seguidos no pueden dejar dos marcas en el mismo.</summary>
    private async Task TickAsync(PageView page, PdfContentBounds square, OverlayKind kind, OverlaySpec spec)
    {
        DocumentSession? session = _session;
        await _tickGate.WaitAsync();
        try
        {
            if (session is null || session != _session || !_pages.Contains(page)) return;
            int index = page.PageIndex, rotation = page.Geometry.Rotation;
            OverlayItem? there = TickIn(index, square);
            string author = AuthorName;
            page.Preview = null;
            if (there?.Spec?.Kind == kind) await RunEditAsync(b => OverlayService.Delete(b, [there]), T("Quitada. Sigue con los demás; Esc para terminar."));
            else
            {
                double x = (square.Left + square.Right) / 2, y = (square.Top + square.Bottom) / 2, half = SideOf(square) / 2;
                var box = new PdfContentBounds(x - half, y - half, x + half, y + half);
                await RunEditAsync(b => Overlays.Add(b, index, rotation, box, spec, null, author, there), T("Marcado. Sigue con los demás; otro clic en el mismo lo quita. Esc para terminar."));
            }
        }
        finally { _tickGate.Release(); }
    }

    /// <summary>El cuadrito bajo el ratón, iluminado y con la marca en gris, como quedaría.</summary>
    private void PreviewTick(PageView page, PdfContentBounds square, OverlayKind kind, OverlaySpec spec)
    {
        Rect around = page.FromUser(square), at = around.CenterRect(new Rect(0, 0, 0.8 * Math.Min(around.Width, around.Height), 0.8 * Math.Min(around.Width, around.Height)));
        bool same = TickIn(page.PageIndex, square)?.Spec?.Kind == kind;
        page.Preview = c =>
        {
            c.DrawRectangle(new SolidColorBrush(Color.Parse("#1473E6"), 0.15), new Pen(Paleta.AccentBrush, 1.5), around.Inflate(1.5));
            if (same) return;
            Point P(double x, double y) => new(at.X + at.Width * x, at.Y + at.Height * (1 - y));
            var pen = new Pen(new SolidColorBrush(Color.Parse("#808080"), 0.8), Math.Max(1, at.Width * 0.14), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            if (kind == OverlayKind.Check) { c.DrawLine(pen, P(0.14, 0.48), P(0.40, 0.18)); c.DrawLine(pen, P(0.40, 0.18), P(0.86, 0.84)); }
            else if (kind == OverlayKind.Cross) { c.DrawLine(pen, P(0.16, 0.16), P(0.84, 0.84)); c.DrawLine(pen, P(0.16, 0.84), P(0.84, 0.16)); }
            else c.DrawEllipse(pen.Brush, null, at.Center, at.Width * 0.36, at.Height * 0.36);
        };
        page.Redraw();
    }
}

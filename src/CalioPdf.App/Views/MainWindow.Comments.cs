using CalioPdf.Core.Documents;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CalioPdf.Core.Conversion;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using KillerPdf.Engine.Documents;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Comentar y medir: formas de varios puntos, llamada, cotas con escala, goma, fichero adjunto, respuestas, y pasar los comentarios a otra copia.</summary>
public sealed partial class MainWindow
{
    // ───────────────────────── Formas de varios puntos ─────────────────────────

    /// <summary>Lo que se está marcando, a la escala con la que se ve la página.</summary>
    private (PageView Page, List<Point> Points, Point Now, double Scale)? _vertices;

    private void StartDrawing(PageView page, List<Point> points, Point now)
    {
        _vertices = (page, points, now, page.Scale);
        page.Drawing = true;
    }

    /// <summary>Al cambiar el zoom con una forma a medias, sus puntos siguen donde estaban en el plano.</summary>
    private void RescaleVertices()
    {
        if (_vertices is not { } drawn || Math.Abs(drawn.Page.Scale - drawn.Scale) < 1e-9) return;
        double times = drawn.Page.Scale / drawn.Scale;
        StartDrawing(drawn.Page, [.. drawn.Points.Select(p => p * times)], drawn.Now * times);
        ShowVertices();
    }

    /// <summary>Un clic, un punto; doble clic (o Intro) acaba, Retroceso quita el último.</summary>
    private void AddVertex(PageView page, Point point, int clicks)
    {
        if (_counting) { AddCounted(page, point, clicks); return; }
        if (_vertices is { Points.Count: > 1 } other && other.Page != page)
        {
            SetStatus(T($"Lo que estás dibujando sigue en la página {other.Page.PageIndex + 1}: acábalo con doble clic o Intro, o quítalo con Esc."), Paleta.Warn);
            return;
        }
        if (_vertices?.Page != page) { CancelVertices(); StartDrawing(page, [], point); }
        var drawn = _vertices!.Value;
        if (_placing == OverlayKind.Distance)
        {
            if (drawn.Points.Count == 0) drawn.Points.Add(point);
            Point from = drawn.Points[0], to = Straight(from, point);
            // El segundo clic de un doble clic cae en el mismo sitio: falta el otro extremo.
            if (Point.Distance(from, to) <= 6) { ShowVertices(); return; }
            CancelVertices();
            var drag = new Drag { Page = page, Mode = DragMode.Create, Start = from, Moved = true };
            drag.Points.AddRange([from, to]);
            _ = CreateAsync(drag);
            return;
        }
        // El segundo clic de un doble clic cae en el mismo sitio: no es otro punto.
        if (clicks < 2 || drawn.Points.Count == 0) drawn.Points.Add(point);
        int least = _placingSpec?.LeastPoints ?? 3;
        bool closes = least == 3 && drawn.Points.Count > 3 && Point.Distance(drawn.Points[0], point) < 9;
        if (closes) drawn.Points.RemoveAt(drawn.Points.Count - 1);
        if ((clicks >= 2 || closes || _placing == OverlayKind.Angle) && drawn.Points.Count >= least) { _ = FinishVerticesAsync(); return; }
        ShowVertices();
    }

    private void MoveVertex(PageView page, Point point)
    {
        if (_vertices is not { } drawn || drawn.Page != page) return;
        _vertices = drawn with { Now = _placing == OverlayKind.Distance && drawn.Points.Count > 0 ? Straight(drawn.Points[0], point) : point };
        ShowVertices();
    }

    private bool _shiftHeld;

    /// <summary>Con Mayúsculas, derecha o a 45 grados, como al arrastrarla.</summary>
    private Point Straight(Point from, Point to)
    {
        if (!_shiftHeld) return to;
        Vector by = to - from;
        double angle = Math.Round(Math.Atan2(by.Y, by.X) / (Math.PI / 4)) * (Math.PI / 4), length = by.X * Math.Cos(angle) + by.Y * Math.Sin(angle);
        return from + new Vector(Math.Cos(angle) * length, Math.Sin(angle) * length);
    }

    private bool VertexKey(Key key, bool ctrl)
    {
        // Escribiendo en un cuadro del panel, las teclas son suyas.
        if (_vertices is not { } drawn || FocusManager?.GetFocusedElement() is TextBox) return false;
        if (key is Key.Enter or Key.Escape && _counting) { _ = EndCountAsync(); return true; }
        if (key == Key.Enter) { _ = FinishVerticesAsync(); return true; }
        // Deshacer, a medio dibujar, es quitar el último punto: lo demás del documento no se toca.
        if (key != Key.Back && !(ctrl && key == Key.Z)) return false;
        RemoveLastVertex();
        return true;
    }

    private void RemoveLastVertex()
    {
        if (_vertices is not { Points.Count: > 0 } drawn) return;
        drawn.Points.RemoveAt(drawn.Points.Count - 1);
        if (_counting) { CountChanged(); if (_counts[drawn.Page.PageIndex].Item is not null) _ = SaveCount(); }
        else if (drawn.Points.Count == 0) CancelVertices();
        else ShowVertices();
    }

    private void CancelVertices()
    {
        if (_vertices is not { } drawn) return;
        _vertices = null;
        drawn.Page.Drawing = false;
        drawn.Page.Preview = null;
        drawn.Page.Redraw();
    }

    private void ShowVertices()
    {
        if (_vertices is not { } drawn || _placingSpec is not { } spec) return;
        Point[] points = [.. drawn.Points, drawn.Now];
        IPen pen = PenOf(drawn.Page, spec);
        if (_counting)
        {
            Point[] marks = [.. drawn.Points];
            drawn.Page.Preview = c => { foreach (Point p in marks) DrawMark(c, drawn.Page, spec, p); };
            drawn.Page.Redraw();
            SetStatus(new Quantity(marks.Length, T("ud"), 0) + T(" · un clic en cada uno; encima de uno puesto, lo quita. Esc para acabar."));
            return;
        }
        bool closed = spec.IsClosed;
        drawn.Page.Preview = c =>
        {
            for (int i = 1; i < points.Length; i++) c.DrawLine(pen, points[i - 1], points[i]);
            if (closed && points.Length > 2) c.DrawLine(new Pen(pen.Brush, 1, new DashStyle([4, 3], 0)), points[^1], points[0]);
            foreach (Point p in drawn.Points) c.DrawEllipse(Brushes.White, pen, p, 3, 3);
        };
        drawn.Page.Redraw();
        if (spec.Kind == OverlayKind.Distance && Point.Distance(points[0], points[^1]) < 6) SetStatus(T("Ahora, un clic en el otro extremo. Esc para dejarlo."));
        else if (spec.Kind == OverlayKind.Angle) SetStatus(drawn.Points.Count < 2 ? T("Ahora, un clic en el vértice.") : T($"{LabelOf(drawn.Page, spec, points)} · un clic en el otro lado para acabar."));
        else if (spec.IsMeasure)
        {
            MeasureScale scale = spec.Scale ?? ScaleAt(drawn.Page, points[0]).Scale;
            SetStatus(LabelOf(drawn.Page, spec, points) + " · " + Reach(points[^2], points[^1], v => new Quantity(v / drawn.Page.Scale * scale.PerPoint, scale.Unit, scale.Decimals).ToString()) + T(" · doble clic para acabar, Retroceso quita el último punto."));
        }
    }

    private async Task FinishVerticesAsync()
    {
        if (_vertices is null) return;
        await ReadScalesAsync();
        if (_vertices is not { } drawn || _placingSpec is not { } spec) return;
        int least = spec.LeastPoints;
        if (drawn.Points.Count < least) { SetStatus(T($"Hacen falta al menos {least} puntos.")); return; }
        // La señal de lo dibujado se queda hasta que la página lo enseña.
        _vertices = null;
        drawn.Page.Drawing = false;
        if (_holeOf is { } area) { StopPlacing(); await AddHoleAsync(drawn.Page, area, drawn.Points); return; }
        (Rect box, OverlaySpec made) = ShapeBox(drawn.Page, spec, drawn.Points);
        StopPlacing();
        await PutOverlayAsync(drawn.Page, box, made, null, null, made.IsMeasure ? $"{spec.Kind switch { OverlayKind.Area => T("Área"), OverlayKind.Angle => T("Ángulo"), _ => T("Perímetro") }}: {made.Text}{(made.Kind == OverlayKind.Angle ? "" : ScaleNote(drawn.Page, drawn.Points))}" : T("Añadido. Arrástralo para moverlo; Supr lo borra."));
    }

    /// <summary>La caja y los puntos de una forma. El margen deja sitio al trazo, a las ondas y al rótulo de la medida.</summary>
    /// <param name="holes">Los huecos de un área y, en <paramref name="labelAt"/>, el centro del rótulo si se ha movido a mano: en la página, como los puntos.</param>
    private (Rect Box, OverlaySpec Spec) ShapeBox(PageView page, OverlaySpec spec, IReadOnlyList<Point> points, IReadOnlyList<IReadOnlyList<Point>>? holes = null, Point? labelAt = null)
    {
        double s = page.Scale;
        if (spec.HasScale && spec.Scale is null) spec = spec.Rescaled(ScaleAt(page, points[0]).Scale, _placingUnit);
        if (spec.IsMeasure) spec = spec with { Text = LabelOf(page, spec, points, holes) };
        double edge = spec.Kind switch
        {
            OverlayKind.Cloud => OverlayService.CloudStep(spec) * 0.55 + spec.Stroke, OverlayKind.Distance => Math.Max(3, spec.Stroke * 2.5) + spec.Stroke, OverlayKind.Count => spec.Size / 2 + spec.Stroke,
            OverlayKind.PolyLine when spec.Ends != default => OverlayService.EndSize(spec.Stroke) * 0.5 + spec.Stroke, _ => spec.Stroke
        };
        Rect box = spec.Kind == OverlayKind.Circle && points.Count > 1 && Point.Distance(points[0], points[1]) is var radius ? new Rect(points[0].X - radius, points[0].Y - radius, 2 * radius, 2 * radius) : Around(points);
        if (holes is { Count: > 0 }) foreach (var hole in holes) box = box.Union(Around(hole));
        box = box.Inflate(edge * s + 1);
        if (spec.IsMeasure)
        {
            var (w, h) = Overlays.Measure(spec with { Kind = OverlayKind.Text });
            (double X, double Y)[] InPoints(IReadOnlyList<Point> of) => [.. of.Select(p => (p.X / s, p.Y / s))];
            Point at = labelAt ?? (OverlayService.LabelSpot(spec, InPoints(points), holes is null ? null : [.. holes.Select(InPoints)], w, h) is var (x, y) ? new Point(x * s, y * s) : default);
            box = box.Union(new Rect(at.X - (w / 2 + 3) * s, at.Y - (h / 2 + 2) * s, (w + 6) * s, (h + 4) * s));
        }
        double[] Unit(IEnumerable<Point> of) => [.. of.SelectMany(p => new[] { Math.Round((p.X - box.X) / box.Width, 7), Math.Round((p.Y - box.Y) / box.Height, 7) })];
        return (box, spec with { Strokes = [Unit(points)], Holes = holes is { Count: > 0 } ? [.. holes.Select(Unit)] : null, LabelAt = labelAt is { } put ? Unit([put]) : null });
    }

    /// <summary>Los puntos de una ficha, en la página: los suyos, los de sus huecos y dónde se ha puesto su rótulo.</summary>
    private static (List<Point> Points, List<List<Point>> Holes, Point? LabelAt) ShapeOf(OverlaySpec spec, Rect r)
    {
        List<Point> On(double[] of) => [.. Enumerable.Range(0, of.Length / 2).Select(i => new Point(r.X + of[2 * i] * r.Width, r.Y + of[2 * i + 1] * r.Height))];
        return (On(spec.Strokes?.FirstOrDefault() ?? []), [.. (spec.Holes ?? []).Select(On)], spec.LabelAt is { } at ? On(at)[0] : null);
    }

    private static Rect Around(IReadOnlyList<Point> points) =>
        new(new Point(points.Min(p => p.X), points.Min(p => p.Y)), new Point(points.Max(p => p.X), points.Max(p => p.Y)));

    /// <summary>Quién firma los comentarios: el nombre de Preferencias o, si no hay, el usuario del equipo («admin», «PC-03»…).</summary>
    private string AuthorName => _prefs.Author.Trim() is { Length: > 0 } name ? name : Environment.UserName;

    // ───────────────────────── Medir ─────────────────────────

    private Takeoff? TakeoffOf(PageView page, OverlaySpec spec, IReadOnlyList<Point> points, IReadOnlyList<IReadOnlyList<Point>>? holes = null)
    {
        double s = page.Scale;
        (double, double)[] InPoints(IReadOnlyList<Point> of) => [.. of.Select(p => (p.X / s, p.Y / s))];
        return Takeoff.Of(spec.HasScale && spec.Scale is null ? spec.Rescaled(ScaleAt(page, points[0]).Scale, _placingUnit) : spec, InPoints(points), holes is null ? null : [.. holes.Select(InPoints)]);
    }

    /// <summary>Lo que mide, ya escrito. Si no se puede calcular (traída de otro programa sin su escala), lo que ya decía.</summary>
    private string LabelOf(PageView page, OverlaySpec spec, IReadOnlyList<Point> points, IReadOnlyList<IReadOnlyList<Point>>? holes = null) => TakeoffOf(page, spec, points, holes)?.Label ?? spec.Text;

    // ───────────────────────── Llamada ─────────────────────────

    private (Rect Box, OverlaySpec Spec) CalloutAt(PageView page, OverlaySpec spec, Point tip, Point topLeft, double? width = null)
    {
        double s = page.Scale;
        var (w, h) = Overlays.Measure(spec with { Kind = OverlayKind.Text, Text = spec.Text.Length > 0 ? spec.Text : " " }, width);
        w = Math.Max(w, 40);
        var (l, t, r, b, made) = OverlayService.CalloutBox(spec, (tip.X, tip.Y), (topLeft.X, topLeft.Y, topLeft.X + w * s, topLeft.Y + h * s), (Math.Max(6, spec.Stroke * 4.5) * 0.5 + spec.Stroke) * s);
        return (new Rect(l, t, r - l, b - t), made);
    }

    /// <summary>La misma llamada con otro texto, letra o grosor: la punta y la esquina del texto no se mueven.</summary>
    private (Rect Box, OverlaySpec Spec) CalloutAgain(PageView page, Rect rect, OverlaySpec spec)
    {
        double[] f = spec.Frame!, s = spec.Strokes![0];
        double width = (f[2] - f[0]) * rect.Width / page.Scale;
        return CalloutAt(page, spec, new Point(rect.X + s[0] * rect.Width, rect.Y + s[1] * rect.Height), new Point(rect.X + f[0] * rect.Width, rect.Y + f[1] * rect.Height), Math.Max(width, 140));
    }

    // ───────────────────────── Goma ─────────────────────────

    private bool _erasing;
    private readonly List<Point> _rubbed = [];
    private const double RubberSize = 8;

    private async Task StartErasingAsync()
    {
        if (_session is not { CanModify: true }) { SetStatus(_session is null ? T("Abre antes un PDF.") : LockedMessage); return; }
        if (!await CommitAllAsync()) return;
        StopPlacing();
        StopZone();
        if (_tool != Tool.Select) SetTool(Tool.Select);
        Pick(null);
        Straighten();
        _erasing = true;
        SetStatus(T("Pasa la goma por encima de un dibujo hecho a mano. Esc para terminar."));
        UpdatePanel();
    }

    private void StopErasing()
    {
        if (!_erasing) return;
        _erasing = false;
        _rubbed.Clear();
        foreach (PageView page in _pages) SetCursor(page, StandardCursorType.Arrow);
        UpdatePanel();
    }

    private void Rub(PageView page, Point point)
    {
        _rubbed.Add(point);
        Point[] trail = [.. _rubbed];
        page.Preview = c => { var pen = new Pen(BrushOf("#FFFFFF", 0.8), RubberSize * 2, lineCap: PenLineCap.Round); for (int i = 1; i < trail.Length; i++) c.DrawLine(pen, trail[i - 1], trail[i]); c.DrawEllipse(null, new Pen(Paleta.TextMuted, 1), trail[^1], RubberSize, RubberSize); };
        page.Redraw();
    }

    private async Task FinishRubAsync(PageView page)
    {
        Point[] trail = [.. _rubbed];
        _rubbed.Clear();
        var changes = new List<(OverlayItem Item, OverlaySpec? Left)>();
        foreach (OverlayItem item in _items.Where(i => i.PageIndex == page.PageIndex && i.Spec is { Kind: OverlayKind.Ink, Strokes: not null }))
        {
            Rect r = page.FromUser(item.Bounds);
            var left = new List<double[]>();
            bool cut = false;
            foreach (double[] stroke in item.Spec!.Strokes!)
            {
                var piece = new List<double>();
                void Close() { if (piece.Count >= 4) left.Add([.. piece]); piece.Clear(); }
                for (int i = 0; i + 1 < stroke.Length; i += 2)
                {
                    var at = new Point(r.X + stroke[i] * r.Width, r.Y + stroke[i + 1] * r.Height);
                    if (Touched(trail, at)) { cut = true; Close(); } else piece.AddRange([stroke[i], stroke[i + 1]]);
                }
                Close();
            }
            if (cut) changes.Add((item, left.Count == 0 ? null : item.Spec with { Strokes = [.. left] }));
        }
        page.Preview = null;
        page.Redraw();
        if (changes.Count == 0) return;
        int rotation = page.Geometry.Rotation, index = page.PageIndex;
        await RunEditAsync(bytes =>
        {
            foreach (var (item, left) in changes)
                bytes = left is null ? OverlayService.Delete(bytes, [item]) : Overlays.Add(bytes, index, rotation, item.Bounds, left, null, item.Author, item);
            return bytes;
        }, T("Borrado. Esc para dejar la goma."));
    }

    private static bool Touched(Point[] trail, Point p)
    {
        if (trail.Length == 1) return Point.Distance(trail[0], p) <= RubberSize;
        for (int i = 1; i < trail.Length; i++)
        {
            Vector ab = trail[i] - trail[i - 1];
            double t = ab.SquaredLength < 1e-9 ? 0 : Math.Clamp(Vector.Dot(p - trail[i - 1], ab) / ab.SquaredLength, 0, 1);
            if (Point.Distance(p, trail[i - 1] + ab * t) <= RubberSize) return true;
        }
        return false;
    }

    // ───────────────────────── Fichero adjunto en la página ─────────────────────────

    private (string Name, byte[] Content)? _attaching;

    private async Task AttachHereAsync(string? path = null)
    {
        if (_session is null) { SetStatus(T("Abre antes un PDF.")); return; }
        if (path is null)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Fichero para adjuntar") });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } local) return;
            path = local;
        }
        byte[] content;
        try { content = await File.ReadAllBytesAsync(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se pudo leer: {Reason.Of(e)}"), Paleta.Bad); return; }
        await PlaceAsync(OverlayKind.Attachment, new OverlaySpec { Kind = OverlayKind.Attachment, Text = Path.GetFileName(path) });
        if (_placing == OverlayKind.Attachment) _attaching = (Path.GetFileName(path), content);
    }

    private async Task PutAttachmentAsync(PageView page, Point at)
    {
        if (_attaching is not { } file) return;
        double s = page.Scale;
        PdfContentBounds box = page.ToUser(Inside(page, new Rect(at.X - 9 * s, at.Y - 11 * s, 18 * s, 22 * s)));
        int index = page.PageIndex;
        StopPlacing();
        await RunEditAsync(b => OverlayService.Attach(b, index, box, file.Name, file.Content, Core.Tools.InfoTools.MimeOf(file.Name), AuthorName), T($"«{file.Name}» adjuntado. Doble clic para guardarlo fuera."));
    }

    private async Task SaveAttachedAsync(OverlayItem item)
    {
        if (_session is not { } session) return;
        var file = await Task.Run(() => OverlayService.AttachedFile(TextEditService.OpenDocument(session.Bytes), item));
        if (file is not { } found) { SetStatus(T("No se pudo leer el fichero adjunto."), Paleta.Bad); return; }
        await SaveForeignAsync(found.Name, found.Content);
    }

    // ───────────────────────── Respuestas y estado ─────────────────────────

    private static string StateName(ReviewState state) => state switch
    {
        ReviewState.Accepted => T("Aceptado"), ReviewState.Rejected => T("Rechazado"), ReviewState.Cancelled => T("Cancelado"), ReviewState.Completed => T("Hecho"), _ => T("Sin estado")
    };

    private void AddReplies(StackPanel panel, Picked picked, OverlayItem item)
    {
        foreach (CommentReply reply in item.Replies.Where(r => r.State is null || r.Text.Length > 0 && r.State != ReviewState.None).Take(200))
            panel.Children.Add(new Border
            {
                Background = Paleta.ChromeAlt, CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 6), Margin = new Thickness(12, 0, 0, 0),
                Child = new StackPanel
                {
                    Children =
                    {
                        new Label { Text = string.Join(" · ", new[] { reply.Author, reply.Modified is { } at ? DayAndTime(at) : "" }.Where(x => x.Length > 0)), FontSize = 11, Foreground = Paleta.TextMuted },
                        new Label { Text = reply.Text.Length > 20_000 ? reply.Text[..20_000] + "…" : reply.Text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 }
                    }
                }
            });
        var answer = new TextBox { PlaceholderText = T("Responder"), AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, MinHeight = 30, FontSize = 13 };
        Avalonia.Automation.AutomationProperties.SetName(answer, T("Responder"));
        bool sent = false;
        void Send()
        {
            if (sent || string.IsNullOrWhiteSpace(answer.Text)) return;
            sent = true;
            _ = ReplyAsync(picked.Page, item, answer.Text.Trim(), null);
        }
        // Como los demás cuadros del panel: entra también al salir de él, al guardar o al cerrar.
        PanelBox.On(answer, T("Responder"), () => !sent && !string.IsNullOrWhiteSpace(answer.Text), Send);
        answer.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(answer.Text)) return;
            e.Handled = true;
            Send();
        };
        panel.Children.Add(answer);
        var states = new ComboBox { ItemsSource = Enum.GetValues<ReviewState>().Select(StateName).ToList(), SelectedIndex = (int)item.State, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 30, FontSize = 13 };
        states.SelectionChanged += (_, _) => { if (states.SelectedIndex >= 0 && states.SelectedIndex != (int)item.State) _ = ReplyAsync(picked.Page, item, "", (ReviewState)states.SelectedIndex); };
        panel.Children.Add(FormatControls.Row(T("Estado"), states));
    }

    private async Task ReplyAsync(PageView page, OverlayItem item, string text, ReviewState? state)
    {
        await RunEditAsync(b => OverlayService.Reply(b, item, state is { } s && text.Length == 0 ? $"{StateName(s)} por {AuthorName}" : text, AuthorName, state), state is null ? T("Respuesta añadida.") : T($"Estado: {StateName(state.Value)}."));
        RepickLike(page, item);
    }

    // ───────────────────────── Pasar los comentarios ─────────────────────────

    private async Task ExportCommentsAsync(string? to = null)
    {
        if (_session is not { } session || !await CommitAllAsync()) return;
        var items = _items.Where(i => i.Spec?.Kind is not (OverlayKind.Seal or OverlayKind.Signature)).ToList();
        if (items.Count == 0) { SetStatus(T("Este PDF no tiene comentarios.")); return; }
        var (xml, written, left) = CommentExchange.Export(items, session.DisplayName);
        if (written == 0) { SetStatus(T("Los objetos de este PDF (imágenes, sellos) no se pueden exportar como comentarios.")); return; }
        string name = Path.GetFileNameWithoutExtension(session.DisplayName) + T(" (comentarios).xfdf");
        if (to is not null) await SafeFile.WriteAsync(to, xml);
        else if (!await SaveFilesAsync([(name, xml)], "")) return;
        SetStatus(T($"{written} comentarios exportados.") + (left > 0 ? T($" {left} no se pueden exportar (imágenes o sellos).") : ""), Paleta.Good);
    }

    private Task<IReadOnlyList<Measured>> ReadMeasuresAsync()
    {
        IReadOnlyList<OverlayItem> items = _items;
        int[] turns = [.. _pages.Select(p => p.Geometry.Rotation)];
        return Task.Run(() => TakeoffList.Read(items, p => p < turns.Length ? turns[p] : 0));
    }

    /// <summary>Las medidas del documento en Excel o en CSV: por partidas si las tienen y, si no, con los totales de cada clase.</summary>
    private async Task ExportMeasuresAsync(string? to = null)
    {
        if (_session is not { } session || !await CommitAllAsync()) return;
        IReadOnlyList<Measured> all = await ReadMeasuresAsync();
        if (session != _session) return;
        if (all.Count == 0) { SetStatus(T("Este PDF no tiene medidas. Se ponen en Comentar › Medir.")); return; }
        string name = Path.GetFileNameWithoutExtension(session.DisplayName) + T(" (medidas)");
        if (to is null)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = T("Exportar las medidas"), SuggestedFileName = name + ".xlsx", DefaultExtension = "xlsx", ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("Excel") { Patterns = ["*.xlsx"] }, new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
            });
            if (file?.TryGetLocalPath() is not { } path) return;
            to = path;
        }
        byte[] made = Path.GetExtension(to).Equals(".csv", StringComparison.OrdinalIgnoreCase) ? SheetWriter.Csv(TakeoffList.Detail(all, all.Any(m => m.Part.Length > 0 || m.Price is not null)), ';') : SheetWriter.Excel(TakeoffList.Sheets(all));
        try { await SafeFile.WriteAsync(to, made); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se pudo guardar: {Reason.Of(e)}"), Paleta.Bad); return; }
        SetStatus(T($"{Plural(all.Count, T("medida exportada"), T("medidas exportadas"))} en {Path.GetFileName(to)}."), Paleta.Good);
    }

    /// <summary>Un PDF nuevo con la lista de comentarios: página, quién, qué dice y sus respuestas.</summary>
    private async Task SummarizeCommentsAsync()
    {
        if (_session is not { } session || !await CommitAllAsync()) return;
        var items = _items.Where(IsComment).OrderBy(i => i.PageIndex).ThenByDescending(i => i.Bounds.Top).ToList();
        if (items.Count == 0) { SetStatus(T("Este PDF no tiene comentarios.")); return; }
        foreach (int page in items.Select(i => i.PageIndex).Distinct()) await Task.Run(() => session.Render.GetText(page));
        var rows = new List<GridRow> { new([new(T("Pág."), bold: true), new(T("Qué es"), bold: true), new(T("Comentario"), bold: true)]) };
        foreach (OverlayItem item in items)
        {
            var said = new List<Block>();
            string text = item.Contents.Trim(), marked = MarkedText(item);
            if (marked.StartsWith('«')) said.Add(new Words([new Run(marked) { Italic = true }]) { After = 2 });
            if (text.Length > 0) said.Add(new Words(text) { After = 2 });
            foreach (CommentReply reply in item.Replies)
                said.Add(new Words([new Run($"{(reply.Author.Length > 0 ? reply.Author : T("Respuesta"))}: ") { Bold = true }, new Run(reply.State is { } state ? StateName(state) : reply.Text)]) { Indent = 12, After = 2 });
            if (said.Count == 0) said.Add(new Words(T("(sin texto)")));
            var what = new List<Block> { new Words(item.Label) { After = 2 } };
            if (item.Author.Length > 0) what.Add(new Words(item.Author) { After = 2 });
            if (item.State != ReviewState.None) what.Add(new Words(StateName(item.State)));
            rows.Add(new([new((item.PageIndex + 1).ToString()), new(what), new(said)]));
        }
        var fonts = (await _editorReady).Fonts;
        string name = Path.GetFileNameWithoutExtension(session.DisplayName);
        byte[] made = await Task.Run(() => new Composer(fonts, new Sheet { Title = T($"Comentarios de {name}") }).Build(
        [
            new Words(T("Comentarios")) { Bold = true, Size = 18, Heading = 1, After = 4 },
            new Words($"{session.DisplayName} · {Plural(items.Count, T("comentario"), T("comentarios"))} · {DateTime.Now:dd/MM/yyyy}") { After = 12 },
            new CalioPdf.Core.Creation.Grid(rows) { Widths = [0.6, 1.6, 5], Header = 1 }
        ]));
        await ShowNewAsync(CalioPdf.Core.Documents.DocumentSession.Unsaved(made, T($"Comentarios de {name}.pdf")));
        SetStatus(T($"Resumen con {Plural(items.Count, T("comentario"), T("comentarios"))}. Guárdalo o imprímelo."), Paleta.Good);
    }

    private async Task ImportCommentsAsync(string? path = null)
    {
        if (_session is not { } session) { SetStatus(T("Abre antes el PDF al que van los comentarios.")); return; }
        if (!session.CanModify) { SetStatus(LockedMessage, Paleta.Bad); return; }
        if (path is null)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Comentarios para añadir"), FileTypeFilter = [new(T("Comentarios (XFDF) o PDF comentado")) { Patterns = ["*.xfdf", "*.pdf"] }] });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } local) return;
            path = local;
        }
        IReadOnlyList<CommentExchange.Comment> comments;
        int left = 0;
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(path);
            // También desde otro PDF: la copia que alguien ha comentado.
            comments = await Task.Run(() =>
            {
                if (!bytes.AsSpan().StartsWith("%PDF"u8)) return CommentExchange.Import(bytes);
                (byte[] xml, _, left) = CommentExchange.Export(OverlayService.Read(TextEditService.OpenDocument(bytes)), "");
                return CommentExchange.Import(xml);
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidDataException) { SetStatus(T($"No se pudo leer: {Reason.Of(e)}"), Paleta.Bad); return; }
        string aside = left == 0 ? "" : left == 1 ? T(" Lleva además una imagen o un sello, que no se puede traer.") : T($" Lleva además {left} imágenes o sellos, que no se pueden traer.");
        if (comments.Count == 0) { SetStatus(left == 0 ? T("Ese fichero no trae comentarios.") : T("Ese fichero no trae notas ni dibujos.") + aside, left == 0 ? null : Paleta.Warn); return; }
        int added = 0, skipped = 0;
        if (!await RunEditAsync(b => { (byte[] made, added, skipped) = CommentExchange.Apply(Overlays, b, comments); return made; }, T("Comentarios añadidos."))) return;
        SetStatus(T($"{added} comentarios añadidos.") + (skipped > 0 ? T($" {skipped} son de páginas que este PDF no tiene.") : "") + aside, left == 0 ? Paleta.Good : Paleta.Warn);
    }
}

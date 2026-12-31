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

    private (PageView Page, List<Point> Points, Point Now)? _vertices;

    /// <summary>Un clic, un punto; doble clic (o Intro) acaba, Retroceso quita el último.</summary>
    private void AddVertex(PageView page, Point point, int clicks)
    {
        if (_vertices is not { } drawn || drawn.Page != page) { CancelVertices(); _vertices = drawn = (page, [], point); }
        // El segundo clic de un doble clic cae en el mismo sitio: no es otro punto.
        if (clicks < 2 || drawn.Points.Count == 0) drawn.Points.Add(point);
        int least = _placing is OverlayKind.PolyLine or OverlayKind.Perimeter ? 2 : 3;
        bool closes = least == 3 && drawn.Points.Count > 3 && Point.Distance(drawn.Points[0], point) < 9;
        if (closes) drawn.Points.RemoveAt(drawn.Points.Count - 1);
        if ((clicks >= 2 || closes || _placing == OverlayKind.Angle) && drawn.Points.Count >= least) { _ = FinishVerticesAsync(); return; }
        ShowVertices();
    }

    private void MoveVertex(PageView page, Point point)
    {
        if (_vertices is not { } drawn || drawn.Page != page) return;
        _vertices = drawn with { Now = point };
        ShowVertices();
    }

    private bool VertexKey(Key key)
    {
        if (_vertices is not { } drawn) return false;
        if (key == Key.Enter) { _ = FinishVerticesAsync(); return true; }
        if (key != Key.Back) return false;
        drawn.Points.RemoveAt(drawn.Points.Count - 1);
        if (drawn.Points.Count == 0) CancelVertices(); else ShowVertices();
        return true;
    }

    private void CancelVertices()
    {
        if (_vertices is not { } drawn) return;
        _vertices = null;
        drawn.Page.Preview = null;
        drawn.Page.Redraw();
    }

    private void ShowVertices()
    {
        if (_vertices is not { } drawn || _placingSpec is not { } spec) return;
        Point[] points = [.. drawn.Points, drawn.Now];
        IPen pen = PenOf(drawn.Page, spec);
        bool closed = spec.Kind is OverlayKind.Polygon or OverlayKind.Area;
        drawn.Page.Preview = c =>
        {
            for (int i = 1; i < points.Length; i++) c.DrawLine(pen, points[i - 1], points[i]);
            if (closed && points.Length > 2) c.DrawLine(new Pen(pen.Brush, 1, new DashStyle([4, 3], 0)), points[^1], points[0]);
            foreach (Point p in drawn.Points) c.DrawEllipse(Brushes.White, pen, p, 3, 3);
        };
        drawn.Page.Redraw();
        if (spec.Kind == OverlayKind.Angle) SetStatus(drawn.Points.Count < 2 ? T("Ahora, un clic en el vértice.") : T($"{LabelOf(drawn.Page, spec, points)} · un clic en el otro lado para acabar."));
        else if (spec.IsMeasure) SetStatus(LabelOf(drawn.Page, spec, points) + T(" · doble clic para acabar, Retroceso quita el último punto."));
    }

    private async Task FinishVerticesAsync()
    {
        if (_vertices is not { } drawn || _placingSpec is not { } spec) return;
        int least = spec.Kind is OverlayKind.PolyLine or OverlayKind.Perimeter ? 2 : 3;
        if (drawn.Points.Count < least) { SetStatus(T($"Hacen falta al menos {least} puntos.")); return; }
        _vertices = null;
        (Rect box, OverlaySpec made) = ShapeBox(drawn.Page, spec, drawn.Points);
        StopPlacing();
        await PutOverlayAsync(drawn.Page, box, made, null, null, made.IsMeasure ? $"{spec.Kind switch { OverlayKind.Area => T("Área"), OverlayKind.Angle => T("Ángulo"), _ => T("Perímetro") }}: {made.Text}" : T("Añadido. Arrástralo para moverlo; Supr lo borra."));
    }

    /// <summary>La caja y los puntos de una forma. El margen deja sitio al trazo, a las ondas y al rótulo de la medida.</summary>
    private (Rect Box, OverlaySpec Spec) ShapeBox(PageView page, OverlaySpec spec, IReadOnlyList<Point> points)
    {
        double s = page.Scale;
        if (spec.IsMeasure) spec = spec with { Text = LabelOf(page, spec, points), Scale = spec.Scale ?? ScaleNow };
        double pad = (spec.Kind == OverlayKind.Cloud ? OverlayService.CloudStep(spec) * 0.55 + spec.Stroke : spec.Kind == OverlayKind.Distance ? Math.Max(3, spec.Stroke * 2.5) + spec.Stroke : spec.Stroke) * s + 1;
        var box = Around(points).Inflate(pad);
        if (spec.IsMeasure)
        {
            var (w, h) = Overlays.Measure(spec with { Kind = OverlayKind.Text });
            Point at = spec.Kind switch
            {
                OverlayKind.Distance => new((points[0].X + points[1].X) / 2, (points[0].Y + points[1].Y) / 2),
                OverlayKind.Area => new(points.Average(p => p.X), points.Average(p => p.Y)),
                OverlayKind.Angle when OverlayService.AngleLabel([.. points.Select(p => (p.X / s, p.Y / s))], w, h) is var (_, x, y) => new(x * s, y * s),
                _ => points[^1]
            };
            box = box.Union(new Rect(at.X - (w / 2 + 3) * s, at.Y - (h / 2 + 2) * s, (w + 6) * s, (h + 4) * s));
        }
        return (box, spec with { Strokes = [[.. points.SelectMany(p => new[] { Math.Round((p.X - box.X) / box.Width, 5), Math.Round((p.Y - box.Y) / box.Height, 5) })]] });
    }

    private static Rect Around(IReadOnlyList<Point> points) =>
        new(new Point(points.Min(p => p.X), points.Min(p => p.Y)), new Point(points.Max(p => p.X), points.Max(p => p.Y)));

    /// <summary>Quién firma los comentarios: el nombre de Preferencias o, si no hay, el usuario del equipo («admin», «PC-03»…).</summary>
    private string AuthorName => _prefs.Author.Trim() is { Length: > 0 } name ? name : Environment.UserName;

    // ───────────────────────── Medir ─────────────────────────

    private string LabelOf(PageView page, OverlaySpec spec, IReadOnlyList<Point> points) =>
        OverlayService.MeasureLabel(spec.Kind, [.. points.Select(p => (p.X / page.Scale, p.Y / page.Scale))], spec.Scale ?? ScaleNow);

    /// <summary>La escala del plano: a mano («1 cm son 1 m») o a partir de una distancia ya medida.</summary>
    private async Task AskScaleAsync(OverlayItem? known = null, PageView? page = null)
    {
        MeasureScale now = ScaleNow;
        double paperMm = 0;
        if (known?.Spec is { Kind: OverlayKind.Distance, Strokes: [{ Length: >= 4 } s, ..] })
        {
            Rect r = page!.FromUser(known.Bounds);
            paperMm = Math.Sqrt(Math.Pow((s[2] - s[0]) * r.Width, 2) + Math.Pow((s[3] - s[1]) * r.Height, 2)) / page.Scale * 25.4 / 72;
        }
        string[] units = ["mm", "cm", "m", "km", "in", "ft"];
        string unit = Array.IndexOf(units, now.Unit) >= 0 ? now.Unit : "m";
        var paper = new NumericUpDown { Value = 1, Minimum = 0.001m, Maximum = 100000, Increment = 1, FormatString = "0.###", Width = 120, MinHeight = 30 };
        var real = new NumericUpDown { Value = (decimal)Math.Round(paperMm > 0 ? paperMm * now.PerPoint * 72 / 25.4 : now.PerPoint * 72 / 2.54, 4), Minimum = 0.0001m, Maximum = 10000000, Increment = 1, FormatString = "0.####", Width = 140, MinHeight = 30 };
        var choice = new ComboBox { ItemsSource = units, SelectedItem = unit, MinHeight = 30 };
        var decimals = new NumericUpDown { Value = now.Decimals, Minimum = 0, Maximum = 4, Increment = 1, FormatString = "0", Width = 120, MinHeight = 30 };
        Label Say(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (paperMm > 0) line.Children.AddRange([Say(T("Esta distancia es, en realidad,")), real, choice]);
        else line.Children.AddRange([paper, Say(T("cm en el papel son")), real, choice]);
        // Las de siempre, de un clic. Al cambiar los números a mano, «Otra».
        int[] usual = [1, 5, 10, 20, 25, 50, 75, 100, 200, 250, 500, 1000, 2000, 2500, 5000, 10000, 25000, 50000];
        var named = new ComboBox { ItemsSource = (string[])[T("Otra"), .. usual.Select(n => $"1:{n}")], MinHeight = 30, MinWidth = 120 };
        double Ratio() => (double)(real.Value ?? 0) * ((string?)choice.SelectedItem switch { "mm" => 1, "cm" => 10, "m" => 1000, "km" => 1e6, "in" => 25.4, _ => 304.8 }) / ((double)(paper.Value ?? 1) * 10);
        bool setting = false;
        void Name() { if (setting) return; setting = true; named.SelectedIndex = Array.FindIndex(usual, n => Math.Abs(Ratio() / n - 1) < 1e-4) + 1; setting = false; }
        named.SelectionChanged += (_, _) =>
        {
            if (setting || named.SelectedIndex < 1) return;
            setting = true;
            int n = usual[named.SelectedIndex - 1];
            string measure = n < 20 ? "cm" : "m";
            (paper.Value, choice.SelectedItem, real.Value) = (1, measure, n < 20 ? n : n / 100m);
            setting = false;
        };
        paper.ValueChanged += (_, _) => Name();
        real.ValueChanged += (_, _) => Name();
        choice.SelectionChanged += (_, _) => Name();
        Name();
        var body = new StackPanel { Spacing = 12, Children = { line, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Say(T("Decimales")), decimals } } } };
        if (paperMm == 0) body.Children.Insert(0, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Say(T("Escala del plano")), named } });
        if (paperMm == 0) body.Children.Add(Muted(T("En un plano a 1:100, 1 cm son 1 m. Si no sabes la escala, mide algo que conozcas y pulsa «Ajustar la escala» en su panel.")));
        if (!await Dialogs.FormAsync(this, T("Escala para medir"), 560, body, T("Aceptar"))) return;
        double onPaper = paperMm > 0 ? paperMm : (double)(paper.Value ?? 1) * 10;
        var chosen = new MeasureScale((double)(real.Value ?? 1) / (onPaper * 72 / 25.4), (string)choice.SelectedItem!, (int)(decimals.Value ?? 2));
        // Es de este documento, y la que se propone en el siguiente.
        _prefs.Scale = chosen;
        if (_tab is { } tab) { tab.Scale = chosen; RememberPlace(tab, save: false); }
        _prefs.Save();
        if (known is not null) await RestyleAsync(page!, known, known.Spec! with { Scale = chosen });
        SetStatus(T($"Escala: 1 cm son {(chosen.PerPoint * 72 / 2.54).ToString("0.####", Culture)} {chosen.Unit}."), Paleta.Good);
    }

    /// <summary>Al coger una herramienta de medir: la escala que trae el propio plano, si la trae; y si no se sabe, se dice con cuál se va a medir.</summary>
    private async Task KnowScaleAsync()
    {
        if (_tab is not { Scale: null } tab) return;
        DocumentSession session = tab.Session;
        MeasureScale? own = null;
        try { own = await Task.Run(() => PlanScale.Read(session.Engine)); }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); }
        if (tab != _tab || tab.Scale is not null) return;
        string Said(MeasureScale s) => $"1 cm = {(s.PerPoint * 72 / 2.54).ToString("0.####", Culture)} {s.Unit}";
        if (own is not null) { tab.Scale = own; SetStatus(T($"El plano trae su escala: {Said(own)}. Se mide con ella.") + " " + _status.Text, Paleta.Good); }
        else if (_prefs.Scale != MeasureScale.Paper) SetStatus(T($"Se mide con la escala del último plano: {Said(_prefs.Scale)}. Si la de este es otra, cámbiala en «Escala»."), Paleta.Warn);
    }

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
        answer.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(answer.Text)) return;
            e.Handled = true;
            _ = ReplyAsync(picked.Page, item, answer.Text.Trim(), null);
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
        if (to is not null) await File.WriteAllBytesAsync(to, xml);
        else if (!await SaveFilesAsync([(name, xml)], "")) return;
        SetStatus(T($"{written} comentarios exportados.") + (left > 0 ? T($" {left} no se pueden exportar (imágenes o sellos).") : ""), Paleta.Good);
    }

    /// <summary>Las medidas del documento, en una hoja de Excel o en CSV, con los totales de cada clase.</summary>
    private async Task ExportMeasuresAsync(string? to = null)
    {
        if (_session is not { } session || !await CommitAllAsync()) return;
        var rows = new List<IReadOnlyList<SheetCell?>> { new SheetCell?[] { new(T("Pág."), Bold: true), new(T("Qué es"), Bold: true), new(T("Medida"), Bold: true), new(T("Unidad"), Bold: true), new(T("Nota"), Bold: true), new(T("Quién"), Bold: true) } };
        var totals = new List<(string What, string Unit, double Value)>();
        foreach (OverlayItem item in _items.OrderBy(i => i.PageIndex).ThenByDescending(i => i.Bounds.Top))
        {
            // Las nuestras lo llevan en la ficha; las de otros programas, en el texto de la anotación.
            if (item.Spec is not { IsMeasure: true } spec || Regex.Match((spec.Text.Length > 0 ? spec.Text : item.Contents).Trim(), @"^(?<n>-?[\d.,\u00A0\u202F ]*\d)\s*(?<u>\S*)") is not { Success: true } said || SheetWriter.Number(said.Groups["n"].Value.Trim()) is not { } number) continue;
            string unit = said.Groups["u"].Value, note = item.Contents.Trim() == spec.Text.Trim() ? "" : item.Contents.Trim();
            rows.Add([new($"{item.PageIndex + 1}"), new(item.Label), new(said.Groups["n"].Value.Trim(), Right: true), new(unit), new(note), new(item.Author)]);
            if (spec.Kind != OverlayKind.Angle) totals.Add((item.Label, unit, number.Value));
        }
        if (rows.Count == 1) { SetStatus(T("Este PDF no tiene medidas. Se ponen en Comentar › Medir.")); return; }
        int count = rows.Count - 1;
        foreach (var kind in totals.GroupBy(t => (t.What, t.Unit)))
            rows.Add([new(""), new(T($"Total: {kind.Key.What}"), Bold: true), new(kind.Sum(k => k.Value).ToString("#,##0.00", Texts.Culture), Bold: true, Right: true), new(kind.Key.Unit, Bold: true), new(""), new("")]);
        var block = new SheetBlock(rows, [6, 16, 14, 8, 30, 18], Ruled: false, Table: true);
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
        byte[] made = Path.GetExtension(to).Equals(".csv", StringComparison.OrdinalIgnoreCase) ? SheetWriter.Csv(block, ';') : SheetWriter.Excel([(T("Medidas"), [block])]);
        try { await File.WriteAllBytesAsync(to, made); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se pudo guardar: {Reason.Of(e)}"), Paleta.Bad); return; }
        SetStatus(T($"{Plural(count, T("medida exportada"), T("medidas exportadas"))} en {Path.GetFileName(to)}."), Paleta.Good);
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
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(path);
            // También desde otro PDF: la copia que alguien ha comentado.
            comments = await Task.Run(() => CommentExchange.Import(bytes.AsSpan().StartsWith("%PDF"u8) ? CommentExchange.Export(OverlayService.Read(TextEditService.OpenDocument(bytes)), "").Xml : bytes));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidDataException) { SetStatus(T($"No se pudo leer: {Reason.Of(e)}"), Paleta.Bad); return; }
        if (comments.Count == 0) { SetStatus(T("Ese fichero no trae comentarios.")); return; }
        int added = 0, skipped = 0;
        if (!await RunEditAsync(b => { (byte[] made, added, skipped) = CommentExchange.Apply(Overlays, b, comments); return made; }, T("Comentarios añadidos."))) return;
        SetStatus(T($"{added} comentarios añadidos.") + (skipped > 0 ? T($" {skipped} son de páginas que este PDF no tiene.") : ""), Paleta.Good);
    }
}

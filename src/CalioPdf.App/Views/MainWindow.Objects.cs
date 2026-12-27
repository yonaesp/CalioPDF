using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Objetos: los que se añaden (texto, imagen, formas, firma, comentarios) y los que ya trae la página. Elegir, mover,
/// cambiar de tamaño, borrar y sus propiedades. El PDF solo cambia al soltar el ratón: un arrastre, un paso de Deshacer.</summary>
public sealed partial class MainWindow
{
    private readonly SemaphoreSlim _editGate = new(1, 1);
    private readonly Preferences _prefs = Preferences.Load();
    private OverlayService? _overlayService;
    private OverlayService Overlays => _overlayService ??= new OverlayService(_editorReady.Result.Fonts);

    /// <summary>Todo cambio del documento que no sea escribir en un cuadro pasa por aquí: de uno en uno y fuera del hilo de
    /// la ventana. Si no se puede, el documento se queda como estaba y se dice por qué.</summary>
    /// <param name="text">Si el cambio es de un texto de la página: con él se puede restaurar después.</param>
    private async Task<bool> RunEditAsync(Func<byte[], byte[]> change, string done, TextChange? text = null, bool fill = false)
    {
        await _editGate.WaitAsync();
        try
        {
            if (_session is not { } session) return false;
            if (!(fill ? session.CanFill : session.CanModify)) { SetStatus(LockedMessage, Paleta.Bad); return false; }
            byte[] source = session.Bytes;
            byte[] result = await Task.Run(() => change(source));
            if (session != _session) return false;
            session.Push(result, text ?? (DocumentChange)new OtherChange(change));
            await LoadOverlaysAsync();
            SetStatus(done, Paleta.Good);
            return true;
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e))
        {
            foreach (PageView page in _pages) if (page.Ghost is not null || page.Preview is not null) { page.Ghost = null; page.Preview = null; page.Redraw(); }
            ShowPicked();
            SetStatus($"No se pudo: {Reason.Of(e)}", Paleta.Bad);
            return false;
        }
        finally { _editGate.Release(); }
    }

    // ───────────────────────── Qué hay en el documento ─────────────────────────

    private IReadOnlyList<OverlayItem> _items = [];
    private int _itemsVersion = -1;

    private async Task LoadOverlaysAsync()
    {
        if (_session is not { } session) { _items = []; return; }
        int version = session.Version;
        if (_itemsVersion == version) return;
        IReadOnlyList<OverlayItem> items;
        IReadOnlyList<FormField> fields;
        try { (items, fields) = await Task.Run(() => (session.Overlays, session.Fields)); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (session == _session && version == session.Version) CrashLog.Write(e);
            return;
        }
        if (session != _session || version != session.Version) return;
        _items = items;
        _itemsVersion = version;
        ShowFields(fields);
        // Lo elegido puede haber cambiado (Deshacer) o ya no estar.
        if (_picked is { Field: { } field })
        {
            FormField? now = Same(field);
            _picked = now is null || !_preparing ? null : _picked with { Field = now, Page = _pages[now.Page] };
            ShowPicked();
        }
        else if (_picked is { Overlay: { } old } picked)
        {
            OverlayItem? now = items.FirstOrDefault(i => i.ObjectNumber == old.ObjectNumber && i.PageIndex == old.PageIndex);
            _picked = now is null ? null : picked with { Overlay = now };
            ShowPicked();
        }
        if (_textEditor is null && _editorBox is null) UpdatePanel();
    }

    private sealed record Picked(PageView Page, OverlayItem? Overlay, PageObject? Image, FormField? Field = null);
    private Picked? _picked;

    private void Pick(PageView? page, OverlayItem? overlay = null, PageObject? image = null)
    {
        _picked = page is null || overlay is null && image is null ? null : new Picked(page, overlay, image);
        if (_picked is not null) ClearTextSelection();
        ShowPicked();
        UpdatePanel();
    }

    private void ShowPicked()
    {
        foreach (PageView page in _pages)
        {
            if (_picked?.Page != page) { if (page.Selection is not null) page.Select(null); continue; }
            Rect rect = PickedRect(_picked);
            page.Select(rect, HandlesFor(_picked, rect));
        }
    }

    private static Rect PickedRect(Picked p) => p.Field is { } f ? p.Page.FromUser(f.Bounds) : p.Overlay is { } o ? p.Page.FromUser(o.Bounds) : p.Page.ToRect(p.Image!.Bounds);

    private static IReadOnlyList<Point> HandlesFor(Picked p, Rect r)
    {
        if (p.Overlay is { } o)
        {
            if (o.Spec is { IsLine: true, Strokes: [{ Length: >= 4 } s, ..] })
                return [new(r.X + s[0] * r.Width, r.Y + s[1] * r.Height), new(r.X + s[2] * r.Width, r.Y + s[3] * r.Height)];
            if (o.Spec is { Kind: OverlayKind.Text }) return [new(r.Left, r.Center.Y), new(r.Right, r.Center.Y)];
            if (o.Spec is { IsMarkup: true } or { Kind: OverlayKind.Note or OverlayKind.Callout or OverlayKind.Perimeter or OverlayKind.Area } || o.Spec is null && o.Subtype is not ("Stamp" or "Ink" or "Square" or "Circle")) return [];
        }
        return [r.TopLeft, new(r.Center.X, r.Top), r.TopRight, new(r.Right, r.Center.Y), r.BottomRight, new(r.Center.X, r.Bottom), r.BottomLeft, new(r.Left, r.Center.Y)];
    }

    private OverlayItem? OverlayAt(PageView page, Point point)
    {
        // El de encima es el último. Una línea o un dibujo se eligen cerca de su trazo, no en toda su caja.
        foreach (OverlayItem item in _items.Where(i => i.PageIndex == page.PageIndex).Reverse())
        {
            Rect r = page.FromUser(item.Bounds);
            if (!r.Inflate(4).Contains(point)) continue;
            if (item.Spec is { Quads: { } quads })
            {
                if (quads.Any(q => page.FromUser(new(q[0], q[1], q[2], q[3])).Contains(point))) return item;
                continue;
            }
            if (item.Spec is { Kind: OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Ink or OverlayKind.PolyLine or OverlayKind.Perimeter or OverlayKind.Distance, Strokes: { } strokes }
                && !strokes.Any(s => NearStroke(s, r, point, 7 + item.Spec.Stroke * page.Scale / 2))) continue;
            if (item.Spec is { Kind: OverlayKind.Rectangle or OverlayKind.Ellipse, Fill: null } && r.Width > 30 && r.Height > 30
                && r.Deflate(8 + item.Spec.Stroke * page.Scale).Contains(point) && !ReferenceEquals(item, _picked?.Overlay)) continue;
            return item;
        }
        return null;
    }

    private static bool NearStroke(double[] s, Rect r, Point p, double reach)
    {
        for (int i = 0; i + 1 < s.Length; i += 2)
        {
            int j = Math.Min(i + 2, s.Length - 2);
            var a = new Point(r.X + s[i] * r.Width, r.Y + s[i + 1] * r.Height);
            var b = new Point(r.X + s[j] * r.Width, r.Y + s[j + 1] * r.Height);
            Vector ab = b - a, ap = p - a;
            double t = ab.SquaredLength < 1e-6 ? 0 : Math.Clamp((ap.X * ab.X + ap.Y * ab.Y) / ab.SquaredLength, 0, 1);
            if (Point.Distance(p, a + ab * t) <= reach) return true;
        }
        return false;
    }

    // ───────────────────────── Ratón ─────────────────────────

    private enum DragMode { Move, Resize, Block, Create, Text }

    private sealed class Drag
    {
        public required PageView Page;
        public required DragMode Mode;
        public Point Start;
        public Rect From, To;
        public int Handle = -1;
        public int HandleCount;
        public bool Moved;
        public EditableBlock? Block;
        public PdfLinkInfo? Link;
        public bool Free;
        public readonly List<Point> Points = [];
    }

    private Drag? _drag;

    private void OnPagePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not PageView page || _session is null || _tool == Tool.Organize) return;
        bool hand = _tool == Tool.Hand;
        if (hand && e.GetCurrentPoint(page).Properties.IsLeftButtonPressed && !(e.Source is Visual inside && _filling is { } writing && IsInside(inside, writing.Box)) && FillPressed(page, e.GetPosition(page))) { e.Handled = true; return; }
        if (hand && e.GetCurrentPoint(page).Properties.IsLeftButtonPressed && LinkAt(page, e.GetPosition(page)) is { } touched) { e.Handled = true; _ = FollowAsync(touched); return; }
        if (hand && !e.GetCurrentPoint(page).Properties.IsRightButtonPressed) return;
        if (e.Source is Visual source && (_editorBox is not null && IsInside(source, _editorBox) || _textEditor is { } t && IsInside(source, t.Box) || _filling is { } f && IsInside(source, f.Box))) return;
        Point point = e.GetPosition(page);
        var buttons = e.GetCurrentPoint(page).Properties;
        if (_tool == Tool.EditText && _placing is null) LoadBlocksNow(page);
        if (buttons.IsRightButtonPressed) { e.Handled = true; ShowPageMenu(page, point, onlyPage: hand); return; }
        if (!buttons.IsLeftButtonPressed) return;
        e.Handled = true;
        _scroll.Focus();

        if (_zone is not null)
        {
            _drag = new Drag { Page = page, Mode = DragMode.Create, Start = point };
            _drag.Points.Add(point);
            return;
        }
        if (_erasing) { _drag = new Drag { Page = page, Mode = DragMode.Create, Start = point }; Rub(page, point); return; }
        if (_placing is { } kind)
        {
            var made = new OverlaySpec { Kind = kind };
            if (made.IsMarkup) { BeginTextSelection(page, point, 1); return; }
            if (made.IsVertices) { AddVertex(page, point, e.ClickCount); return; }
            _drag = new Drag { Page = page, Mode = DragMode.Create, Start = point };
            _drag.Points.Add(point);
            Pick(null);
            return;
        }
        if (!_preparing && FillPressed(page, point)) return;
        if (_picked is { } picked && picked.Page == page && page.HandleAt(point) is >= 0 and int handle)
        {
            Rect r = PickedRect(picked);
            _drag = new Drag { Page = page, Mode = DragMode.Resize, Start = point, From = r, To = r, Handle = handle, HandleCount = page.Handles.Count };
            return;
        }
        if (_preparing)
        {
            if (FieldAt(page, point) is not { } own) { PickField(null); return; }
            PickField(own);
            if (e.ClickCount == 2) { _ = FieldPropertiesAsync(own); return; }
            Rect box = PickedRect(_picked!);
            _drag = new Drag { Page = page, Mode = DragMode.Move, Start = point, From = box, To = box };
            return;
        }
        if (OverlayAt(page, point) is { } overlay)
        {
            Pick(page, overlay);
            if (e.ClickCount == 2 && overlay.Spec is { Kind: OverlayKind.Text }) { EditOverlayText(page, overlay); return; }
            if (e.ClickCount == 2 && overlay.Subtype == "FileAttachment") { _ = SaveAttachedAsync(overlay); return; }
            // Una marca sobre el texto va con su texto: no se arrastra.
            if (overlay.Spec is { IsMarkup: true } || overlay.Spec is null && overlay.Subtype is "Highlight" or "Underline" or "StrikeOut" or "Squiggly") return;
            Rect r = PickedRect(_picked!);
            _drag = new Drag { Page = page, Mode = DragMode.Move, Start = point, From = r, To = r };
            return;
        }
        if (_tool == Tool.EditText)
        {
            if (page.HitTest(point) is { } block)
            {
                Pick(null);
                Rect r = page.ToRect(block.Bounds).Inflate(1);
                // Un clic lo edita; arrastrar lo mueve.
                _drag = new Drag { Page = page, Mode = DragMode.Block, Start = point, From = r, To = r, Block = block };
                return;
            }
            if (ImageAt(page, point) is { } image)
            {
                Pick(page, null, image);
                Rect r = PickedRect(_picked!);
                _drag = new Drag { Page = page, Mode = DragMode.Move, Start = point, From = r, To = r };
                return;
            }
            Pick(null);
            return;
        }
        Pick(null);
        BeginTextSelection(page, point, e.ClickCount);
        // Un clic en un enlace lo sigue; arrastrar por encima selecciona su texto.
        if (_drag is { } drag && e.ClickCount == 1) drag.Link = LinkAt(page, point);
    }

    private static PageObject? ImageAt(PageView page, Point point) =>
        page.Images.Where(i => page.ToRect(i.Bounds).Contains(point)).MinBy(i => i.Bounds.Width * i.Bounds.Height);

    private void OnPagePointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not PageView page || _session is null) return;
        Point point = e.GetPosition(page);
        if (_drag is { } drag && drag.Page == page)
        {
            if (!e.GetCurrentPoint(page).Properties.IsLeftButtonPressed) return;
            if (drag.Mode == DragMode.Text) { ExtendTextSelection(e.GetPosition(_pagesPanel)); return; }
            drag.Free = (e.KeyModifiers & KeyModifiers.Shift) != 0;
            ContinueDrag(drag, point);
            return;
        }
        if (_vertices is not null) { MoveVertex(page, point); return; }
        UpdateHover(page, point);
    }

    private void UpdateHover(PageView page, Point point)
    {
        bool changed = false;
        StandardCursorType cursor = _tool == Tool.Hand ? StandardCursorType.Hand : StandardCursorType.Arrow;
        EditableBlock? block = null;
        PageObject? image = null;
        PdfLinkInfo? link = null;
        if (_zone is not null) cursor = StandardCursorType.Cross;
        else if (_placing is { } kind) cursor = new OverlaySpec { Kind = kind }.IsMarkup ? StandardCursorType.Ibeam : StandardCursorType.Cross;
        else if (_tool is Tool.Select or Tool.EditText)
        {
            int handle = _picked?.Page == page ? page.HandleAt(point) : -1;
            if (handle >= 0) cursor = page.Handles.Count switch
            {
                8 => (StandardCursorType[])[StandardCursorType.TopLeftCorner, StandardCursorType.SizeNorthSouth, StandardCursorType.TopRightCorner, StandardCursorType.SizeWestEast,
                    StandardCursorType.BottomRightCorner, StandardCursorType.SizeNorthSouth, StandardCursorType.BottomLeftCorner, StandardCursorType.SizeWestEast] is var all ? all[handle] : cursor,
                2 when _picked!.Overlay?.Spec is { Kind: OverlayKind.Text } => StandardCursorType.SizeWestEast,
                _ => StandardCursorType.Cross
            };
            else if (_preparing) cursor = FieldAt(page, point) is null ? StandardCursorType.Arrow : StandardCursorType.SizeAll;
            else if (FieldCursor(page, point) is { } over) cursor = over;
            else if (OverlayAt(page, point) is not null) cursor = StandardCursorType.SizeAll;
            else if (_tool == Tool.EditText)
            {
                block = page.HitTest(point);
                if (block is not null) cursor = StandardCursorType.Ibeam;
                else if ((image = ImageAt(page, point)) is not null) cursor = StandardCursorType.SizeAll;
            }
            else if ((link = LinkAt(page, point)) is not null) cursor = StandardCursorType.Hand;
            else if (_session!.TextIfLoaded(page.PageIndex) is { } text)
            {
                var (x, y) = page.Geometry.ToUser(point.X, point.Y, page.Scale);
                if (text.Hit(x, y, 3) >= 0) cursor = StandardCursorType.Ibeam;
            }
        }
        if (!ReferenceEquals(block, page.Hover)) { page.Hover = block; changed = true; }
        if (!ReferenceEquals(image, page.HoverImage)) { page.HoverImage = image; changed = true; }
        string? tip = link is null ? null : LinkText(link);
        if (!Equals(ToolTip.GetTip(page), tip)) ToolTip.SetTip(page, tip);
        SetCursor(page, cursor);
        if (changed) page.Redraw();
    }

    private readonly Dictionary<StandardCursorType, Cursor> _cursors = [];

    private void SetCursor(PageView page, StandardCursorType type)
    {
        if (!_cursors.TryGetValue(type, out Cursor? cursor)) _cursors[type] = cursor = new Cursor(type);
        if (!ReferenceEquals(page.Cursor, cursor)) page.Cursor = cursor;
    }

    private void ContinueDrag(Drag drag, Point point)
    {
        PageView page = drag.Page;
        Vector by = point - drag.Start;
        if (!drag.Moved && Math.Abs(by.X) < 3 && Math.Abs(by.Y) < 3) return;
        drag.Moved = true;
        var area = new Rect(0, 0, page.Width, page.Height);
        switch (drag.Mode)
        {
            case DragMode.Move or DragMode.Block:
                // Siempre queda algo dentro de la página para poder volver a cogerlo.
                double x = Math.Clamp(drag.From.X + by.X, 8 - drag.From.Width, area.Width - 8), y = Math.Clamp(drag.From.Y + by.Y, 8 - drag.From.Height, area.Height - 8);
                drag.To = new Rect(x, y, drag.From.Width, drag.From.Height);
                page.Ghost = (drag.From, drag.To);
                page.Select(drag.To);
                break;
            case DragMode.Resize when drag.HandleCount == 2 && _picked?.Overlay?.Spec is { IsLine: true } spec:
                page.Preview = LinePreview(page, spec, drag.Handle == 0 ? point : page.Handles[0], drag.Handle == 0 ? page.Handles[1] : point);
                drag.Points.Clear();
                drag.Points.Add(drag.Handle == 0 ? point : page.Handles[0]);
                drag.Points.Add(drag.Handle == 0 ? page.Handles[1] : point);
                page.Redraw();
                break;
            case DragMode.Resize:
                drag.To = ResizedBox(drag, point);
                if (_picked?.Overlay?.Spec is not { Kind: OverlayKind.Text }) page.Ghost = (drag.From, drag.To);
                page.Select(drag.To, page.Handles.Count == 0 ? null : HandlesFor(_picked!, drag.To));
                break;
            case DragMode.Create when _erasing: Rub(page, point); break;
            case DragMode.Create:
                point = new Point(Math.Clamp(point.X, 0, area.Width), Math.Clamp(point.Y, 0, area.Height));
                if (_placing == OverlayKind.Ink) drag.Points.Add(point);
                else { drag.Points.RemoveRange(1, drag.Points.Count - 1); drag.Points.Add(Snapped(drag, point)); }
                page.Preview = CreationPreview(page, drag);
                page.Redraw();
                break;
        }
    }

    /// <summary>Con Mayúsculas, una línea va recta y una caja sale cuadrada.</summary>
    private Point Snapped(Drag drag, Point p)
    {
        if (!drag.Free) return p;
        Vector v = p - drag.Start;
        if (_placing is OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Distance)
        {
            double angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4), length = v.Length;
            return drag.Start + new Vector(Math.Cos(angle) * length, Math.Sin(angle) * length);
        }
        double side = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
        return drag.Start + new Vector(v.X < 0 ? -side : side, v.Y < 0 ? -side : side);
    }

    private Rect ResizedBox(Drag drag, Point p)
    {
        Rect r = drag.From;
        double l = r.Left, t = r.Top, right = r.Right, b = r.Bottom;
        const double min = 8;
        if (drag.HandleCount == 2)
            return drag.Handle == 0 ? new Rect(new Point(Math.Min(p.X, right - min), t), new Point(right, b)) : new Rect(new Point(l, t), new Point(Math.Max(p.X, l + min), b));
        bool west = drag.Handle is 0 or 6 or 7, east = drag.Handle is 2 or 3 or 4, north = drag.Handle is 0 or 1 or 2, south = drag.Handle is 4 or 5 or 6;
        if (west) l = Math.Min(p.X, right - min);
        if (east) right = Math.Max(p.X, l + min);
        if (north) t = Math.Min(p.Y, b - min);
        if (south) b = Math.Max(p.Y, t + min);
        // Una foto o una firma no se deforman por la esquina; con Mayúsculas, sí. Con las formas, al revés.
        bool keep = _picked?.Field is null && (_picked?.Image is not null || _picked?.Overlay?.Spec is null or { Stretches: true } or { Kind: OverlayKind.Stamp }) != drag.Free;
        if (keep && (west || east) && (north || south))
        {
            double k = Math.Max((right - l) / r.Width, (b - t) / r.Height);
            double w = r.Width * k, h = r.Height * k;
            if (west) l = right - w; else right = l + w;
            if (north) t = b - h; else b = t + h;
        }
        return new Rect(new Point(l, t), new Point(right, b));
    }

    private void OnPagePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_drag is not { } drag) return;
        _drag = null;
        _ = FinishDragAsync(drag);
    }

    private async Task FinishDragAsync(Drag drag)
    {
        PageView page = drag.Page;
        switch (drag.Mode)
        {
            case DragMode.Text when drag.Link is { } link && !HasTextSelection: await FollowAsync(link); return;
            case DragMode.Text: await FinishTextSelectionAsync(); return;
            case DragMode.Create when _zone is not null: await FinishZoneAsync(drag); return;
            case DragMode.Create when _erasing: await FinishRubAsync(page); return;
            case DragMode.Create: await CreateAsync(drag); return;
            case DragMode.Block when !drag.Moved: await OpenEditorAfterCommitAsync(page, drag.Block!); return;
            case DragMode.Block:
            {
                PdfContentBounds from = page.ToUser(drag.From), to = page.ToUser(drag.To);
                page.Select(null);
                EditableBlock block = drag.Block!;
                double dx = to.Left - from.Left, dy = to.Bottom - from.Bottom;
                await RunEditAsync(b => PageSurgeon.MoveText(b, block, dx, dy), "Texto movido.", new TextMove(block, dx, dy));
                return;
            }
        }
        if (!drag.Moved || _picked is not { } picked) return;
        await ReshapeAsync(picked, drag);
    }

    private async Task ReshapeAsync(Picked picked, Drag drag)
    {
        PageView page = picked.Page;
        string done = drag.Mode == DragMode.Move ? "Movido." : "Tamaño cambiado.";
        if (picked.Field is { } field) { await MoveFieldAsync(field, page.ToUser(drag.To), done); return; }
        if (picked.Image is { } image)
        {
            PdfContentBounds from = page.ToUser(drag.From), to = page.ToUser(drag.To), b = image.Bounds;
            // El mismo cambio, sobre la caja exacta de la imagen.
            Affine fit = Affine.Fit(from, to);
            var (x0, y0) = fit.Map(b.Left + page.Geometry.CropLeft, b.Bottom + page.Geometry.CropBottom);
            var (x1, y1) = fit.Map(b.Right + page.Geometry.CropLeft, b.Top + page.Geometry.CropBottom);
            var target = new PdfContentBounds(x0 - page.Geometry.CropLeft, y0 - page.Geometry.CropBottom, x1 - page.Geometry.CropLeft, y1 - page.Geometry.CropBottom);
            if (await RunEditAsync(bytes => PageSurgeon.Transform(bytes, image, target), "Imagen: " + done.ToLowerInvariant())) await RepickImageAsync(page, image);
            return;
        }
        OverlayItem item = picked.Overlay!;
        if (item.Spec is { IsLine: true } line && drag.Mode == DragMode.Resize)
        {
            (Rect box, OverlaySpec spec) = LineBox(page, line, drag.Points[0], drag.Points[1]);
            await PutOverlayAsync(page, box, spec, null, item, "Línea cambiada.");
            return;
        }
        Rect to2 = drag.To;
        if (item.Spec is { Kind: OverlayKind.Text } text && drag.Mode == DragMode.Resize)
        {
            var (_, h) = Overlays.Measure(text, to2.Width / page.Scale);
            to2 = new Rect(to2.X, to2.Y, to2.Width, h * page.Scale);
        }
        PdfContentBounds bounds = page.ToUser(to2);
        int rotation = page.Geometry.Rotation;
        await RunEditAsync(b => Overlays.Move(b, item, rotation, bounds), done);
        RepickLike(page, item);
    }

    private async Task RepickImageAsync(PageView page, PageObject image)
    {
        if (_session is not { } session) return;
        try { page.Images = await Task.Run(() => session.GetImages(page.PageIndex)); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidDataException) { return; }
        if (session != _session) return;
        Pick(page, null, page.Images.FirstOrDefault(i => i.Order == image.Order));
    }

    /// <summary>Vuelve a elegir un objeto tras rehacerlo: tiene otro número, pero el mismo puesto en la página.</summary>
    private void RepickLike(PageView page, OverlayItem old) =>
        Pick(page, _items.FirstOrDefault(i => i.PageIndex == old.PageIndex && i.Index == old.Index));

    // ───────────────────────── Crear ─────────────────────────

    private OverlayKind? _placing;
    private OverlaySpec? _placingSpec;
    private PdfImage? _placingImage;
    private double _placingAspect = 1;

    /// <summary>Prepara un objeto nuevo: el siguiente clic (o arrastre) en la página lo coloca.</summary>
    private async Task PlaceAsync(OverlayKind kind, OverlaySpec? spec = null, PdfImage? image = null, double aspect = 1)
    {
        if (_session is null) { SetStatus("Abre antes un PDF."); return; }
        if (!_session.CanModify) { SetStatus(LockedMessage, Paleta.Bad); return; }
        if (!await CommitAllAsync()) return;
        StopZone();
        spec ??= _prefs.Default(kind);
        if (spec.IsMarkup && HasTextSelection) { await MarkSelectionAsync(spec); return; }
        if (_tool != Tool.Select) SetTool(Tool.Select);
        Pick(null);
        ClearTextSelection();
        _placing = kind;
        _placingSpec = spec;
        _placingImage = image;
        _placingAspect = aspect;
        SetStatus(kind switch
        {
            OverlayKind.Text => "Haz clic donde quieras escribir.",
            OverlayKind.Highlight or OverlayKind.Underline or OverlayKind.StrikeOut or OverlayKind.Squiggly => "Arrastra sobre el texto que quieras marcar. Esc para terminar.",
            OverlayKind.Ink => "Dibuja con el ratón. Esc para terminar.",
            OverlayKind.Polygon or OverlayKind.PolyLine or OverlayKind.Perimeter or OverlayKind.Area => "Un clic en cada punto; doble clic para acabar. Retroceso quita el último.",
            OverlayKind.Cloud => "Arrastra alrededor de lo que quieras rodear.",
            OverlayKind.Callout => "Arrastra desde lo que quieras señalar hasta donde vaya el texto.",
            OverlayKind.Distance => "Arrastra de un punto al otro. Con Mayúsculas sale recta.",
            OverlayKind.Rectangle or OverlayKind.Ellipse or OverlayKind.Line or OverlayKind.Arrow => "Arrastra en la página para dibujarlo. Con Mayúsculas sale recto o cuadrado.",
            _ => "Haz clic donde quieras ponerlo."
        });
        UpdatePanel();
    }

    private void StopPlacing()
    {
        CancelVertices();
        StopErasing();
        if (_placing is null) return;
        _placing = null;
        _attaching = null;
        _placingSpec = null;
        _placingImage = null;
        _seal = null;
        foreach (PageView page in _pages) SetCursor(page, StandardCursorType.Arrow);
        UpdatePanel();
    }

    private static ISolidColorBrush BrushOf(string hex, double opacity = 1) => new SolidColorBrush(Color.Parse(hex), opacity);

    private static IPen PenOf(PageView page, OverlaySpec spec) =>
        new Pen(BrushOf(spec.Color, spec.Opacity), Math.Max(1, spec.Stroke * page.Scale), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    private static Action<DrawingContext> LinePreview(PageView page, OverlaySpec spec, Point a, Point b) => context => context.DrawLine(PenOf(page, spec), a, b);

    private Action<DrawingContext> CreationPreview(PageView page, Drag drag)
    {
        Point a = drag.Points[0], b = drag.Points[^1];
        var rect = new Rect(new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
        if (_placingSpec is not { } spec) return c => c.DrawRectangle(null, new Pen(Paleta.AccentBrush, 1, new DashStyle([4, 3], 0)), rect);
        IPen pen = PenOf(page, spec);
        IBrush? fill = spec.Fill is { } f ? BrushOf(f, spec.Opacity) : null;
        Point[] points = [.. drag.Points];
        return _placing switch
        {
            OverlayKind.Rectangle => c => c.DrawRectangle(fill, pen, rect),
            OverlayKind.Ellipse => c => c.DrawEllipse(fill, pen, rect),
            OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Distance or OverlayKind.Callout => LinePreview(page, spec, a, b),
            OverlayKind.Ink => c => { for (int i = 1; i < points.Length; i++) c.DrawLine(pen, points[i - 1], points[i]); },
            _ => c => c.DrawRectangle(null, new Pen(Paleta.AccentBrush, 1, new DashStyle([4, 3], 0)), rect)
        };
    }

    private (Rect Box, OverlaySpec Spec) LineBox(PageView page, OverlaySpec spec, Point a, Point b)
    {
        if (spec.IsMeasure) return ShapeBox(page, spec, [a, b]);
        double pad = Math.Max(spec.Kind == OverlayKind.Arrow ? Math.Max(6, spec.Stroke * 4.5) * 0.5 : 0, spec.Stroke) * page.Scale + 1;
        var box = new Rect(new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y))).Inflate(pad);
        double[] Unit(Point p) => [(p.X - box.X) / box.Width, (p.Y - box.Y) / box.Height];
        return (box, spec with { Strokes = [[.. Unit(a), .. Unit(b)]] });
    }

    private static (Rect Box, OverlaySpec Spec) InkBox(PageView page, OverlaySpec spec, IReadOnlyList<Point> points)
    {
        double pad = spec.Stroke * page.Scale + 1;
        var box = new Rect(new Point(points.Min(p => p.X), points.Min(p => p.Y)), new Point(points.Max(p => p.X), points.Max(p => p.Y))).Inflate(pad);
        // Los puntos casi iguales no aportan nada al trazo y engordan el fichero.
        var kept = new List<Point>();
        foreach (Point p in points) if (kept.Count == 0 || Point.Distance(kept[^1], p) > 1.2) kept.Add(p);
        return (box, spec with { Strokes = [[.. kept.SelectMany(p => new[] { Math.Round((p.X - box.X) / box.Width, 4), Math.Round((p.Y - box.Y) / box.Height, 4) })]] });
    }

    private async Task CreateAsync(Drag drag)
    {
        if (_placing is not { } kind || _placingSpec is not { } spec) return;
        PageView page = drag.Page;
        Point a = drag.Points[0], b = drag.Points[^1];
        bool dragged = drag.Moved && Point.Distance(a, b) > 6;
        double s = page.Scale;
        var rect = new Rect(new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
        PdfImage? image = _placingImage;
        switch (kind)
        {
            case OverlayKind.Text when spec.Text.Length > 0:
            {
                var (tw, th) = Overlays.Measure(spec);
                rect = new Rect(a.X, a.Y - th * s / 2, tw * s, th * s);
                break;
            }
            case OverlayKind.Text:
                StopPlacing();
                page.Preview = null;
                page.Redraw();
                StartOverlayText(page, dragged ? rect.TopLeft : new Point(a.X, a.Y - spec.Size * s * 0.7), dragged && rect.Width > 20 ? rect.Width / s : null, spec, null);
                return;
            case OverlayKind.Ink:
                if (drag.Points.Count < 2) return;
                (Rect inkBox, OverlaySpec ink) = InkBox(page, spec, drag.Points);
                await PutOverlayAsync(page, inkBox, ink, null, null, "Dibujo añadido. Puedes seguir dibujando; Esc para terminar.", keepPlacing: true);
                return;
            case OverlayKind.Attachment:
                await PutAttachmentAsync(page, a);
                return;
            case OverlayKind.Cloud:
                if (!dragged) rect = new Rect(a.X, a.Y, 110 * s, 70 * s);
                (rect, spec) = ShapeBox(page, spec, [rect.TopLeft, rect.TopRight, rect.BottomRight, rect.BottomLeft]);
                break;
            case OverlayKind.Callout:
                (rect, spec) = CalloutAt(page, spec, a, dragged ? b : a + new Vector(50 * s, 30 * s), 140);
                break;
            case OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Distance:
                (rect, spec) = LineBox(page, spec, a, dragged ? b : a + new Vector(90 * s, 0));
                break;
            case OverlayKind.Rectangle or OverlayKind.Ellipse:
                if (!dragged) rect = new Rect(a.X, a.Y, 110 * s, 70 * s);
                break;
            case OverlayKind.Check or OverlayKind.Cross or OverlayKind.Dot:
                double side = dragged ? Math.Max(rect.Width, rect.Height) : 14 * s;
                rect = dragged ? new Rect(rect.X, rect.Y, side, side) : new Rect(a.X - side / 2, a.Y - side / 2, side, side);
                break;
            case OverlayKind.Note:
                rect = new Rect(a.X - 2 * s, a.Y - 18 * s, 20 * s, 20 * s);
                break;
            case OverlayKind.Stamp:
                double stampHeight = 34 * spec.Text.Split('\n').Length * 0.8 * s;
                double width = Math.Max(70, Overlays.Measure(spec with { Size = 20 }).Width + 24) * s;
                rect = dragged ? rect : new Rect(a.X - width / 2, a.Y - stampHeight / 2, width, stampHeight);
                break;
            case OverlayKind.Image or OverlayKind.Signature:
                // Del tamaño que quepa en media página (una firma, unos 5 cm), sin deformarse.
                double w = kind == OverlayKind.Signature ? 150 * s : Math.Min(page.Width * 0.5, page.Height * 0.5 * _placingAspect);
                if (dragged) w = Math.Max(12, Math.Min(rect.Width, rect.Height * _placingAspect));
                double h = w / _placingAspect;
                rect = dragged ? new Rect(rect.X, rect.Y, w, h) : new Rect(a.X - w / 2, a.Y - h / 2, w, h);
                break;
        }
        if (kind == OverlayKind.Seal && _seal is { } request)
        {
            rect = Inside(page, dragged && rect.Width > 40 * s && rect.Height > 18 * s ? rect : new Rect(a.X - 110 * s, a.Y - 35 * s, 220 * s, 70 * s));
            StopPlacing();
            page.Preview = null;
            page.Redraw();
            await SignToFileAsync(request, (page, rect), _signTo);
            return;
        }
        if (!spec.IsMeasure && kind != OverlayKind.Callout) rect = Inside(page, rect);
        StopPlacing();
        await PutOverlayAsync(page, rect, spec, image, null, kind switch
        {
            OverlayKind.Signature => "Firma puesta. Muévela o cámbiala de tamaño: al guardar queda fija en la página.",
            OverlayKind.Note or OverlayKind.Callout => "Escribe el texto en el panel de la derecha.",
            OverlayKind.Distance => $"Distancia: {spec.Text}",
            _ => "Añadido. Arrástralo para moverlo; Supr lo borra."
        });
        if (kind is OverlayKind.Note or OverlayKind.Callout) FocusNote();
    }

    private static Rect Inside(PageView page, Rect r)
    {
        double w = Math.Min(r.Width, page.Width), h = Math.Min(r.Height, page.Height);
        return new Rect(Math.Clamp(r.X, 0, page.Width - w), Math.Clamp(r.Y, 0, page.Height - h), w, h);
    }

    private async Task<bool> PutOverlayAsync(PageView page, Rect rect, OverlaySpec spec, PdfImage? image, OverlayItem? replaces, string done, bool keepPlacing = false)
    {
        PdfContentBounds box = page.ToUser(rect);
        int index = page.PageIndex, rotation = page.Geometry.Rotation;
        if (!await RunEditAsync(b => Overlays.Add(b, index, rotation, box, spec, image, Environment.UserName, replaces), done)) return false;
        _prefs.Remember(spec);
        if (keepPlacing) return true;
        if (replaces is not null) RepickLike(page, replaces);
        else Pick(page, _items.Where(i => i.PageIndex == page.PageIndex).MaxBy(i => i.Index));
        return true;
    }

    // ───────────────────────── Escribir texto nuevo ─────────────────────────

    private sealed record TextEditorState(PageView Page, TextBox Box, Point At, double? Width, OverlayItem? Item)
    {
        public OverlaySpec Spec { get; set; } = new();
    }
    private TextEditorState? _textEditor;

    private void EditOverlayText(PageView page, OverlayItem item)
    {
        Rect r = page.FromUser(item.Bounds);
        OverlaySpec spec = item.Spec!;
        double auto = Overlays.Measure(spec).Width, width = r.Width / page.Scale;
        page.Select(null);
        StartOverlayText(page, r.TopLeft, Math.Abs(auto - width) < 1.5 ? null : width, spec, item);
    }

    private void StartOverlayText(PageView page, Point at, double? width, OverlaySpec spec, OverlayItem? item)
    {
        var box = new TextBox
        {
            Text = item is null ? "" : spec.Text, AcceptsReturn = true, MinHeight = 0, CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(1), BorderBrush = Paleta.AccentBrush, VerticalContentAlignment = VerticalAlignment.Top,
            TextWrapping = width is null ? TextWrapping.NoWrap : TextWrapping.Wrap
        };
        box.Resources["TextControlBorderBrushFocused"] = Paleta.AccentBrush;
        if (width is { } w) box.Width = w * page.Scale + 2;
        _textEditor = new TextEditorState(page, box, at, width, item);
        SetOverlayTextStyle(spec);
        Canvas.SetLeft(box, at.X - 1);
        Canvas.SetTop(box, at.Y - 1);
        page.Children.Add(box);
        Dispatcher.UIThread.Post(() => { box.Focus(); box.CaretIndex = box.Text?.Length ?? 0; }, DispatcherPriority.Input);
        SetStatus("Escribe el texto. Ctrl+Intro o un clic fuera lo aplica; Esc cancela.");
        UpdateChrome();
        UpdatePanel();
    }

    private void SetOverlayTextStyle(OverlaySpec spec)
    {
        if (_textEditor is not { } t) return;
        t.Spec = spec;
        TextBox box = t.Box;
        double s = t.Page.Scale;
        (box.FontFamily, box.FontWeight, box.FontStyle) = Shelf.Look(spec.Family, spec.Bold, spec.Italic)
            ?? (new FontFamily($"{spec.Family}, Arial, Liberation Sans, Inter"), spec.Bold ? FontWeight.Bold : FontWeight.Normal, spec.Italic ? FontStyle.Italic : FontStyle.Normal);
        box.FontSize = spec.Size * s;
        box.LineHeight = spec.Size * OverlayService.LineHeight * s;
        box.Padding = new Thickness(OverlayService.Padding * s);
        box.MinWidth = Math.Max(60, spec.Size * s * 3);
        box.TextAlignment = spec.Align switch { TextAlign.Center => TextAlignment.Center, TextAlign.Right => TextAlignment.Right, _ => TextAlignment.Left };
        IBrush ink = BrushOf(spec.Color), paper = spec.Fill is { } f ? BrushOf(f) : new SolidColorBrush(PaperFor(Color.Parse(spec.Color), Color.Parse("#F2FFFFFF")));
        box.Foreground = box.CaretBrush = ink;
        box.Background = paper;
        foreach (string state in new[] { "", "Focused", "PointerOver" })
        {
            box.Resources["TextControlForeground" + state] = ink;
            box.Resources["TextControlBackground" + state] = paper;
        }
    }

    private void CloseOverlayText()
    {
        if (_textEditor is not { } t) return;
        _textEditor = null;
        t.Page.Children.Remove(t.Box);
        UpdateChrome();
        UpdatePanel();
    }

    private async Task<bool> CommitOverlayTextAsync()
    {
        if (_textEditor is not { } t) return true;
        string text = (t.Box.Text ?? "").Replace("\r\n", "\n").TrimEnd();
        OverlaySpec spec = t.Spec with { Kind = OverlayKind.Text, Text = text };
        CloseOverlayText();
        if (text.Trim().Length == 0)
        {
            if (t.Item is { } empty) await DeleteOverlayAsync(empty);
            else SetStatus("Texto vacío: no se ha añadido nada.");
            return true;
        }
        if (t.Item?.Spec == spec) { ShowPicked(); return true; }
        try
        {
            var (w, h) = Overlays.Measure(spec, t.Width);
            double s = t.Page.Scale;
            return await PutOverlayAsync(t.Page, Inside(t.Page, new Rect(t.At.X, t.At.Y, w * s, h * s)), spec, null, t.Item, t.Item is null ? "Texto añadido." : "Texto cambiado.");
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { SetStatus($"No se pudo: {Reason.Of(e)}", Paleta.Bad); return false; }
    }

    /// <summary>Aplica lo que esté a medio escribir, sea del PDF o nuevo.</summary>
    private async Task<bool> CommitAllAsync() => await CommitFieldAsync() && await CommitOverlayTextAsync() && await CommitEditAsync();

    // ───────────────────────── Acciones ─────────────────────────

    private async Task DeleteOverlayAsync(OverlayItem item)
    {
        Pick(null);
        await RunEditAsync(b => OverlayService.Delete(b, [item]), $"{item.Label}: borrado.");
    }

    private async Task DeletePickedAsync()
    {
        if (_picked is not { } picked) return;
        if (picked.Field is { } field) { await RemoveFieldAsync(field); return; }
        if (picked.Overlay is { } overlay) { await DeleteOverlayAsync(overlay); return; }
        Pick(null);
        await RunEditAsync(b => PageSurgeon.Delete(b, picked.Image!), "Imagen borrada.");
    }

    private async Task FixPickedAsync()
    {
        if (_picked?.Overlay is not { } item) return;
        Pick(null);
        await RunEditAsync(b => OverlayService.Flatten(b, [item]), $"{item.Label}: fijado a la página. Ya no se puede mover (Deshacer lo recupera).");
    }

    private OverlayItem? _copied;

    private void CopyPicked()
    {
        if (_picked?.Overlay is not { } item) return;
        _copied = item;
        SetStatus($"{item.Label}: copiado. Ctrl+V lo pega.");
    }

    private async Task PasteAsync()
    {
        if (_copied is not { } copied || _session is null) return;
        // El original pudo rehacerse o borrarse desde que se copió.
        OverlayItem? source = _items.FirstOrDefault(i => i.ObjectNumber == copied.ObjectNumber && i.PageIndex == copied.PageIndex);
        if (source is null) { SetStatus("El objeto copiado ya no está en el documento."); return; }
        int page = CurrentPage();
        double shift = page == source.PageIndex ? 12 : 0;
        if (await RunEditAsync(b => OverlayService.Duplicate(b, source, page, shift, -shift), $"{source.Label}: pegado."))
            Pick(_pages[page], _items.Where(i => i.PageIndex == page).MaxBy(i => i.Index));
    }

    /// <summary>Las flechas mueven lo elegido 1 punto; con Mayúsculas, 10. Se agrupan en un solo paso de Deshacer.</summary>
    private Vector _nudge;
    private DispatcherTimer? _nudgeTimer;

    private void Nudge(double x, double y)
    {
        if (_picked is not { } picked || picked.Overlay?.Spec is { IsMarkup: true }) return;
        _nudge += new Vector(x, y) * picked.Page.Scale;
        Rect from = PickedRect(picked), to = from.Translate(_nudge);
        picked.Page.Ghost = (from, to);
        picked.Page.Select(to);
        if (_nudgeTimer is null)
        {
            _nudgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _nudgeTimer.Tick += (_, _) =>
            {
                _nudgeTimer.Stop();
                Vector by = _nudge;
                _nudge = default;
                if (_picked is not { } now) return;
                Rect r = PickedRect(now);
                _ = ReshapeAsync(now, new Drag { Page = now.Page, Mode = DragMode.Move, From = r, To = r.Translate(by), Moved = true });
            };
        }
        _nudgeTimer.Stop();
        _nudgeTimer.Start();
    }

    private bool ObjectKey(Key key, bool ctrl, bool shift)
    {
        if (_placing is null && _zone is null && FieldKey(key, ctrl, shift)) return true;
        if (key == Key.Escape)
        {
            if (_zone is not null) { StopZone(); SetStatus(""); return true; }
            if (_placing is not null) { StopPlacing(); SetStatus(""); return true; }
            if (_preparing && _picked is null) { StopPreparing(); return true; }
            if (_picked is not null || HasTextSelection) { Pick(null); ClearTextSelection(); return true; }
            return false;
        }
        if (ctrl && key == Key.V && _copied is not null) { _ = PasteAsync(); return true; }
        if (_picked is null) return false;
        double step = shift ? 10 : 1;
        switch (key)
        {
            case Key.Delete or Key.Back: _ = DeletePickedAsync(); return true;
            case Key.C when ctrl: CopyPicked(); return true;
            case Key.Left: Nudge(-step, 0); return true;
            case Key.Right: Nudge(step, 0); return true;
            case Key.Up: Nudge(0, -step); return true;
            case Key.Down: Nudge(0, step); return true;
        }
        return false;
    }

    private static string Short(string text) => text.Replace('\n', ' ') is var line && line.Length > 32 ? line[..30] + "…" : line;

    private void ShowPageMenu(PageView page, Point point, bool onlyPage = false)
    {
        if (_preparing && FieldAt(page, point) is { } field) { ShowFieldMenu(page, field); return; }
        OverlayItem? overlay = onlyPage ? null : OverlayAt(page, point);
        PageObject? image = !onlyPage && overlay is null && _tool == Tool.EditText && page.HitTest(point) is null ? ImageAt(page, point) : null;
        var menu = new ContextMenu();
        if (overlay is not null)
        {
            Pick(page, overlay);
            if (overlay.Spec is { Kind: OverlayKind.Text }) menu.Items.Add(Item("Editar el texto", "", () => EditOverlayText(page, overlay)));
            menu.Items.Add(Item("Copiar", "Ctrl+C", CopyPicked));
            menu.Items.Add(Item("Fijar a la página", "", () => _ = FixPickedAsync()));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Eliminar", "Delete", () => _ = DeletePickedAsync()));
        }
        else if (!onlyPage && _tool == Tool.Select && LinkAt(page, point) is { } link)
        {
            menu.Items.Add(Item(link.Uri is null ? LinkText(link) : "Abrir el enlace", "", () => _ = FollowAsync(link)));
            if (link.Uri is { } address) menu.Items.Add(Item("Copiar la dirección", "", () => _ = CopyToClipboardAsync(address)));
            if (_session is { CanModify: true }) menu.Items.Add(Item("Quitar el enlace", "", () => _ = RemoveLinkAsync(link)));
        }
        else if (image is not null)
        {
            Pick(page, null, image);
            foreach (Control item in ImageItems(page, image)) menu.Items.Add(item);
        }
        else if (_tool == Tool.EditText && page.HitTest(point) is { } block)
        {
            menu.Items.Add(Item("Editar este texto", "", () => _ = OpenEditorAfterCommitAsync(page, block)));
            menu.Items.Add(Item("Copiar el texto", "", () => _ = CopyToClipboardAsync(block.Text)));
            if (_session!.HistoryOf(block) is { } history)
                menu.Items.Add(IconItem(Icons.Restore, "Restaurar como estaba", async () => { if (await CommitAllAsync()) await RestoreAsync(history); }));
            foreach (EditableBlock under in page.Under(point, block))
                menu.Items.Add(Item($"Elegir el de debajo: «{Short(under.Text)}»", "", () => { page.Preferred = page.Hover = under; page.Redraw(); SetStatus($"Elegido «{Short(under.Text)}»: arrástralo para moverlo o haz clic para editarlo."); }));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Eliminar", "", () => _ = DeleteBlockAsync(page, block)));
        }
        else
        {
            if (HasTextSelection)
            {
                menu.Items.Add(Item("Copiar", "Ctrl+C", () => _ = CopySelectionAsync()));
                menu.Items.Add(new Separator());
                menu.Items.Add(IconItem(Icons.Highlight, "Resaltar", () => _ = PlaceAsync(OverlayKind.Highlight)));
                menu.Items.Add(IconItem(Icons.Underline, "Subrayar", () => _ = PlaceAsync(OverlayKind.Underline)));
                menu.Items.Add(IconItem(Icons.Strike, "Tachar", () => _ = PlaceAsync(OverlayKind.StrikeOut)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Seleccionar todo el texto de la página", "Ctrl+A", () => _ = SelectPageTextAsync(page)));
                Open(menu, page);
                return;
            }
            var here = new List<Control>();
            if (_session?.CanModify == true)
            {
                if (_copied is not null) here.Add(Item("Pegar", "Ctrl+V", () => _ = PasteAsync()));
                here.Add(IconItem(Icons.Text, "Añadir texto aquí", async () =>
                {
                    if (!await CommitAllAsync()) return;
                    OverlaySpec spec = _prefs.Default(OverlayKind.Text);
                    StartOverlayText(page, point, null, spec, null);
                }));
                here.Add(IconItem(Icons.Note, "Añadir comentario aquí", async () =>
                {
                    await PlaceAsync(OverlayKind.Note);
                    var drag = new Drag { Page = page, Mode = DragMode.Create, Start = point };
                    drag.Points.Add(point);
                    await CreateAsync(drag);
                }));
                here.Add(new Separator());
            }
            OpenMenu(page, null, () => page.PageIndex, here, () => VisiblePart(page));
            return;
        }
        // Encima de un texto, una imagen o un objeto, lo de la página entera va en un submenú.
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuGroup("Página", [.. PageItems(() => page.PageIndex, _session, null, () => VisiblePart(page))]));
        Open(menu, page);
    }

    // ───────────────────────── Propiedades ─────────────────────────

    /// <summary>Los controles que tienen sentido para cada tipo de objeto.</summary>
    private void OverlayControls(StackPanel panel, OverlaySpec spec, Action<OverlaySpec> changed)
    {
        void Set(OverlaySpec next) { spec = next; changed(next); }
        bool text = spec.Kind is OverlayKind.Text or OverlayKind.Stamp or OverlayKind.Callout;
        if (text)
        {
            panel.Children.Add(PickFont(spec.Family, null, spec.Text, f => Set(spec with { Family = f })));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            row.Children.Add(FormatControls.Toggle(FormatControls.Letter("N", bold: true), "Negrita", spec.Bold, v => Set(spec with { Bold = v })));
            row.Children.Add(FormatControls.Toggle(FormatControls.Letter("K", italic: true), "Cursiva", spec.Italic, v => Set(spec with { Italic = v })));
            if (spec.Kind is OverlayKind.Text or OverlayKind.Callout)
            {
                row.Children.Add(FormatControls.Toggle(FormatControls.Letter("S", decoration: TextDecorations.Underline), "Subrayado", spec.Underlined, v => Set(spec with { Underlined = v })));
                panel.Children.Add(FormatControls.Row("Tamaño", FormatControls.Number(spec.Size, 4, 300, 1, "0.#", "En puntos", v => Set(spec with { Size = v }))));
                var align = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                var buttons = new List<Avalonia.Controls.Primitives.ToggleButton>();
                foreach (var (value, icon, tip) in new[] { (TextAlign.Left, Icons.AlignLeft, "A la izquierda"), (TextAlign.Center, Icons.AlignCenter, "Centrado"), (TextAlign.Right, Icons.AlignRight, "A la derecha") })
                {
                    var button = FormatControls.Toggle(Icons.Make(icon, 16), tip, spec.Align == value, _ => { });
                    button.Click += (_, _) => { foreach (var b in buttons) b.IsChecked = ReferenceEquals(b, button); Set(spec with { Align = value }); };
                    buttons.Add(button);
                    align.Children.Add(button);
                }
                panel.Children.Add(row);
                panel.Children.Add(align);
            }
            else panel.Children.Add(row);
        }
        if (spec.Kind is not (OverlayKind.Image or OverlayKind.Seal))
            panel.Children.Add(FormatControls.Row("Color", FormatControls.ColorButton(spec.Color, false, "Color", c => Set(spec with { Color = c ?? spec.Color }))));
        if (spec.Kind is OverlayKind.Text or OverlayKind.Rectangle or OverlayKind.Ellipse or OverlayKind.Polygon or OverlayKind.Cloud or OverlayKind.Callout or OverlayKind.Area)
            panel.Children.Add(FormatControls.Row("Fondo", FormatControls.ColorButton(spec.Fill, true, "Color de fondo", c => Set(spec with { Fill = c }))));
        if (spec.Kind is OverlayKind.Rectangle or OverlayKind.Ellipse or OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Ink or OverlayKind.Polygon or OverlayKind.PolyLine or OverlayKind.Cloud or OverlayKind.Callout || spec.IsMeasure)
            panel.Children.Add(FormatControls.Row("Grosor", FormatControls.Number(spec.Stroke, 0.25, 40, 0.5, "0.##", "En puntos", v => Set(spec with { Stroke = v }))));
        if (spec.Kind is not (OverlayKind.Note or OverlayKind.Image or OverlayKind.Signature))
            panel.Children.Add(FormatControls.Row("Opacidad (%)", FormatControls.Number(Math.Round(spec.Opacity * 100), 5, 100, 5, "0", "100 % tapa lo de debajo", v => Set(spec with { Opacity = v / 100 }))));
    }

    private TextBox? _noteBox;
    private void FocusNote() => Dispatcher.UIThread.Post(() => _noteBox?.Focus(), DispatcherPriority.Background);

    private void BuildObjectPanel(StackPanel panel, Picked picked)
    {
        _noteBox = null;
        if (picked.Field is not null) { BuildFieldPanel(panel, picked.Field); return; }
        if (picked.Image is not null)
        {
            panel.Children.Add(Heading("Imagen de la página"));
            panel.Children.Add(Muted("Arrástrala para moverla o usa los tiradores para cambiar su tamaño. Con Mayúsculas se deforma."));
        }
        else if (picked.Overlay is { } item)
        {
            panel.Children.Add(Heading(item.Label));
            if (item.Spec is { } spec)
            {
                if (spec.Kind == OverlayKind.Text)
                {
                    var edit = WideButton(Icons.EditText, "Editar el texto", () => EditOverlayText(picked.Page, item));
                    panel.Children.Add(edit);
                }
                if (spec.Kind is OverlayKind.Note or OverlayKind.Callout || spec.IsMarkup) AddNoteBox(panel, picked, item, spec);
                if (spec.IsMeasure) panel.Children.Add(new Label { Text = spec.Text, FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = Paleta.TextMain });
                if (spec.Kind == OverlayKind.Distance) panel.Children.Add(WideButton(Icons.Ruler, "Ajustar la escala con esta distancia…", () => _ = AskScaleAsync(item, picked.Page)));
                if (item.Foreign) panel.Children.Add(Muted("Lo añadió otro programa: si cambias algo, se vuelve a dibujar con el estilo de este."));
                if (!spec.Stretches) OverlayControls(panel, spec, next => _ = RestyleAsync(picked.Page, item, next));
                if (spec.Kind == OverlayKind.Signature)
                    panel.Children.Add(Muted("Al guardar, la firma queda fija en la página: nadie podrá moverla ni quitarla con un clic. Para que además acredite quién firma, usa «Firmar con certificado»."));
            }
            else
            {
                if (item.Contents.Length > 0) panel.Children.Add(new Label { Text = item.Contents, TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMain });
                panel.Children.Add(Muted("Lo añadió otro programa: se puede mover, fijar o borrar, pero no cambiar su aspecto."));
            }
            if (item.Subtype == "FileAttachment") panel.Children.Add(WideButton(Icons.Download, "Guardar el fichero…", () => _ = SaveAttachedAsync(item)));
            if (item.Author.Length > 0 || item.Modified is not null)
                panel.Children.Add(Muted(string.Join(" · ", new[] { item.Author, item.Modified?.ToString("dd/MM/yyyy HH:mm") ?? "" }.Where(x => x.Length > 0))));
            if (IsComment(item)) AddReplies(panel, picked, item);
            panel.Children.Add(WideButton(Icons.Pin, "Fijar a la página", () => _ = FixPickedAsync()));
        }
        panel.Children.Add(WideButton(Icons.Trash, "Eliminar", () => _ = DeletePickedAsync()));
    }

    private void AddNoteBox(StackPanel panel, Picked picked, OverlayItem item, OverlaySpec spec)
    {
        var box = new TextBox { Text = spec.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxHeight = 260, PlaceholderText = "Escribe un comentario" };
        _noteBox = box;
        // Se guarda al salir del cuadro.
        box.LostFocus += (_, _) => { if ((box.Text ?? "") != spec.Text) _ = RestyleAsync(picked.Page, item, spec with { Text = box.Text ?? "" }); };
        panel.Children.Add(box);
    }

    private async Task RestyleAsync(PageView page, OverlayItem item, OverlaySpec next)
    {
        // Varios cambios seguidos (color y luego grosor) van sobre la última versión del objeto.
        OverlayItem? now = _items.FirstOrDefault(i => i.PageIndex == item.PageIndex && i.Index == item.Index && i.Spec?.Kind == next.Kind);
        if (now is null) return;
        Rect rect = page.FromUser(now.Bounds);
        if (next.Kind == OverlayKind.Text)
        {
            double width = rect.Width / page.Scale;
            bool auto = Math.Abs(Overlays.Measure(now.Spec!).Width - width) < 1.5;
            var (w, h) = Overlays.Measure(next, auto ? null : width);
            rect = new Rect(rect.X, rect.Y, w * page.Scale, h * page.Scale);
        }
        else if (next is { Kind: OverlayKind.Callout, Frame: not null, Strokes: not null }) (rect, next) = CalloutAgain(page, rect, next);
        else if ((next.IsVertices || next.Kind == OverlayKind.Cloud) && next.Strokes is [{ Length: >= 4 } v, ..])
            (rect, next) = ShapeBox(page, next, [.. Enumerable.Range(0, v.Length / 2).Select(i => new Point(rect.X + v[2 * i] * rect.Width, rect.Y + v[2 * i + 1] * rect.Height))]);
        else if (next.IsLine && next.Strokes is [{ Length: >= 4 } s, ..])
            (rect, next) = LineBox(page, next, new Point(rect.X + s[0] * rect.Width, rect.Y + s[1] * rect.Height), new Point(rect.X + s[2] * rect.Width, rect.Y + s[3] * rect.Height));
        await PutOverlayAsync(page, rect, next, null, now, "Cambiado.");
    }

    private static Button WideButton(string icon, string text, Action action)
    {
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Icons.Make(icon, 16), new Label { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 } } },
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Background = Paleta.ChromeAlt, Padding = new Thickness(10, 7)
        };
        button.Click += (_, _) => action();
        return button;
    }
}

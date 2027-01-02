using CalioPdf.Core.Fonts;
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
    private Task<bool> RunEditAsync(Func<byte[], byte[]> change, string done, DocumentChange? known = null, bool fill = false)
    {
        Task<bool> run = RunEditNowAsync(change, done, known, fill);
        if (!run.IsCompleted) _edits = _edits.IsCompleted ? run : Task.WhenAll(_edits, run);
        return run;
    }

    private async Task<bool> RunEditNowAsync(Func<byte[], byte[]> change, string done, DocumentChange? known, bool fill)
    {
        // Un cambio es del documento y de las páginas que había al pedirlo: en la cola pueden pasar otras cosas delante.
        if (_session is not { } session) return false;
        IReadOnlyList<int> pages = session.PageIds;
        await _editGate.WaitAsync();
        try
        {
            if (session != _session) return false;
            if (!ReferenceEquals(pages, session.PageIds) && !pages.SequenceEqual(session.PageIds)) { _refused++; SetStatus(T("Las páginas han cambiado entretanto: repítelo."), Paleta.Bad); return false; }
            if (!(fill ? session.CanFill : session.CanModify)) { _refused++; SetStatus(LockedMessage, Paleta.Bad); return false; }
            byte[] source = session.Bytes;
            byte[] result = await Task.Run(() => change(source));
            if (_testSlow > 0) await Task.Delay(_testSlow);
            if (session != _session) return false;
            session.Push(result, known ?? new OtherChange(change));
            await LoadOverlaysAsync();
            SetStatus(done, Paleta.Good);
            return true;
        }
        catch (Exception e)
        {
            _refused++;
            foreach (PageView page in _pages) if (page.Ghost is not null || page.Preview is not null) { page.Ghost = null; page.Preview = null; page.Redraw(); }
            ShowPicked();
            if (TextEditService.IsEngineRefusal(e)) SetStatus(T($"No se pudo: {Reason.Of(e)}"), Paleta.Bad);
            // Lo que nadie esperaba se dice igual: si no, parece hecho.
            else { CrashLog.Write(e); SayFailure(e); }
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
        bool listed = _items.Any(IsComment), measured = _items.Any(IsMeasured);
        _items = items;
        if (_side is Side.Comments or Side.Measures || listed != items.Any(IsComment) || measured != items.Any(IsMeasured)) RefreshSide();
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
            // Al cambiarlo se vuelve a escribir con otro número, en el mismo puesto. Si por un instante no hubiera nada elegido, el panel se vaciaría con alguien escribiendo en él.
            OverlayItem? now = items.FirstOrDefault(i => i.ObjectNumber == old.ObjectNumber && i.PageIndex == old.PageIndex) ?? items.FirstOrDefault(i => i.PageIndex == old.PageIndex && i.Index == old.Index && SameShape(i.Spec?.Kind, old.Spec?.Kind ?? i.Spec?.Kind ?? default) && i.Subtype == old.Subtype);
            _picked = now is null ? null : picked with { Overlay = now };
            ShowPicked();
        }
        if (_textEditor is { Item: { } own } writing && items.FirstOrDefault(i => i.ObjectNumber == own.ObjectNumber && i.PageIndex == own.PageIndex) is { } same) _textEditor = writing with { Item = same };
        if (_textEditor is null && _editorBox is null) UpdatePanel();
    }

    private sealed record Picked(PageView Page, OverlayItem? Overlay, PageObject? Image, FormField? Field = null);
    private Picked? _picked;

    private void Pick(PageView? page, OverlayItem? overlay = null, PageObject? image = null)
    {
        _line = null;
        if (overlay is not null || image is not null) Straighten();
        ClearGroup();
        Picked? next = page is null || overlay is null && image is null ? null : new Picked(page, overlay, image);
        // Las flechas que aún no se han aplicado son de lo que estaba elegido, no de lo que se elige ahora.
        if (_nudge != default && !(next is not null && (_picked ?? _nudging?.What) is { } old && SameThing(old, next))) _ = FlushNudgeAsync();
        _picked = next;
        _markedPoint = null;
        if (_picked is not null) ClearTextSelection();
        ShowPicked();
        UpdatePanel();
    }

    private void ShowPicked()
    {
        foreach (PageView page in _pages)
        {
            if (_groupPage == page) page.Picks = [.. _group.Select(p => PieceRect(page, p))];
            if (_picked?.Page != page) { if (page.Selection is not null) page.Select(null); continue; }
            Rect rect = PickedRect(_picked);
            List<Grip> grips = GripsOf(_picked.Overlay?.Spec, rect);
            page.Select(rect, grips.Count > 0 ? [.. grips.Select(g => g.At)] : HandlesFor(_picked, rect), grips.Count > 0 ? grips.Count(g => !g.Middle) : -1);
            if (_markedPoint is { } mark) page.Marked = grips.FindIndex(g => !g.Middle && (g.Ring, g.Index) == mark);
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
            if (o.Spec is { IsMarkup: true } or { Kind: OverlayKind.Note or OverlayKind.Callout or OverlayKind.Perimeter or OverlayKind.Area or OverlayKind.Angle or OverlayKind.Count or OverlayKind.Circle } || o.Spec is null && o.Subtype is not ("Stamp" or "Ink" or "Square" or "Circle")) return [];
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
            if (item.Spec is { Kind: OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Ink or OverlayKind.PolyLine or OverlayKind.Perimeter or OverlayKind.Distance or OverlayKind.Angle, Strokes: { } strokes }
                && !strokes.Any(s => NearStroke(s, r, point, 7 + item.Spec.Stroke * page.Scale / 2)) && !OnLabel(page, item, point)) continue;
            // Un área grande deja elegir lo que tiene alrededor y en sus huecos; un recuento, lo que hay entre sus símbolos.
            if (item.Spec is { Kind: OverlayKind.Area or OverlayKind.Polygon or OverlayKind.Circle or OverlayKind.Count, Strokes: not null } && !OnShape(page, item, r, point) && !OnLabel(page, item, point)) continue;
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

    private enum DragMode { Move, Resize, Block, Create, Text, Frame, Group, Vertex, Label, Guide }

    private sealed class Drag
    {
        public required PageView Page;
        public required DragMode Mode;
        public Point Start;
        public Rect From, To;
        public int Handle = -1;
        public int HandleCount;
        public bool Moved;
        /// <summary>Lo que ya habían pedido las flechas al cogerlo: se ve puesto, aunque el documento aún no lo tenga. Y lo que falta por aplicar de eso, por si al final no se arrastra.</summary>
        public Vector Ahead, Owed;
        public EditableBlock? Block;
        public PdfLinkInfo? Link;
        /// <summary>Con el marco: lo que ya estaba elegido, lo que coge y el recuadro que había debajo al pulsar.</summary>
        public List<Piece> Before = [], Framed = [];
        public Piece? Under;
        /// <summary>El marco, con Ctrl: coge también recuadros, líneas e imágenes. Y por dónde va el ratón.</summary>
        public bool All;
        public Point Last;
        /// <summary>Se pulsó con Mayúsculas o con Ctrl.</summary>
        public bool More;
        /// <summary>Se soltó el botón con Mayúsculas pulsada.</summary>
        public bool Shift;
        public bool Free;
        public readonly List<Point> Points = [];
        /// <summary>Al mover un punto de una forma, cómo va quedando: su contorno y sus huecos.</summary>
        public List<List<Point>>? Rings;
        /// <summary>A qué se puede enganchar: se mira una vez, al empezar a arrastrar.</summary>
        public List<Stop>? Stops;
        /// <summary>Con Alt pulsada el imán se suelta.</summary>
        public bool Loose;
        /// <summary>Lo que había entre el puntero y la esquina al coger el tirador: sin restarlo, daría un salto.</summary>
        public Vector Grip;
        /// <summary>Qué clic de una serie es: el segundo de un doble clic no es otra orden.</summary>
        public int Clicks = 1;
        /// <summary>La guía que había al cogerla, si va de arriba abajo y si se ha sacado de la página.</summary>
        public Guide? Guide;
        public bool GuideDown, GuideOut;
    }

    private Drag? _drag;

    private void OnPagePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not PageView page || _session is null || _tool == Tool.Organize) return;
        // Con el ratón se ha ido a otra cosa: Intro ya no abre el último texto al que se llegó con Tab.
        _keyBlock = null;
        bool hand = _tool == Tool.Hand || _spaceHand;
        if (hand && !e.IsSecondary(page) && e.GetCurrentPoint(page).Properties.IsLeftButtonPressed && !(e.Source is Visual inside && _filling is { } writing && IsInside(inside, writing.Box)) && FillPressed(page, e.GetPosition(page))) { e.Handled = true; return; }
        if (hand && !e.IsSecondary(page) && e.GetCurrentPoint(page).Properties.IsLeftButtonPressed && LinkAt(page, e.GetPosition(page)) is { } touched) { e.Handled = true; _ = FollowAsync(touched); return; }
        if (hand && !e.IsSecondary(page)) return;
        if (e.Source is Visual source && (_editorBox is not null && IsInside(source, _editorBox) || _textEditor is { } t && IsInside(source, t.Box) || _filling is { } f && IsInside(source, f.Box))) return;
        Point point = e.GetPosition(page);
        var buttons = e.GetCurrentPoint(page).Properties;
        if (_tool == Tool.EditText && _placing is null) LoadBlocksNow(page);
        if (e.IsSecondary(page)) { e.Handled = true; ShowPageMenu(page, point, onlyPage: hand); return; }
        if (!buttons.IsLeftButtonPressed) return;
        e.Handled = true;
        _shiftHeld = (e.Held() & KeyModifiers.Shift) != 0;
        _scroll.Focus();

        if (_zone?.Click is { } click) { _ = click(page, Magnet(page, point, e.Held())); return; }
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
            if (made.IsMarkup)
            {
                // Doble clic en lo ya marcado, para comentarlo.
                if (e.ClickCount == 2 && OverlayAt(page, point) is { } done && IsMark(done)) { StopPlacing(); Pick(page, done); FocusNote(); return; }
                BeginTextSelection(page, point, 1);
                return;
            }
            if (made.Snaps) point = Magnet(page, point, e.Held());
            if (made.IsVertices || kind == OverlayKind.Distance && _vertices is not null) { AddVertex(page, point, e.ClickCount); return; }
            if (Aligns(made) && page.Caught is null) point = Aligned(page, null, point, (e.Held() & KeyModifiers.Alt) != 0);
            _drag = new Drag { Page = page, Mode = DragMode.Create, Start = point, Clicks = e.ClickCount };
            _drag.Points.Add(point);
            Pick(null);
            return;
        }
        // Lo que se puede cambiar, con la vista derecha: el segundo clic ya cae en su sitio.
        if (ViewTurn != 0 && (OverlayAt(page, point) is not null || _session.CanFill && FieldAt(page, point) is { Kind: FormKind.Signature or FormKind.Button } or { Fillable: true })) { Straighten(); return; }
        if (!_preparing && FillPressed(page, point)) return;
        if (_picked is { } picked && picked.Page == page && page.HandleAt(point) is >= 0 and int handle)
        {
            Rect r = PickedRect(picked);
            _drag = new Drag { Page = page, Mode = page.FirstSmall >= 0 ? DragMode.Vertex : DragMode.Resize, Start = point, From = r, To = r, Handle = handle, HandleCount = page.Handles.Count, Grip = point - page.Handles[handle] };
            page.Heat(handle);
            return;
        }
        // El rótulo de la medida elegida se lleva a otro sitio. Si no está elegida, el arrastre la mueve entera.
        if (_picked is { Overlay: { } measured } && _picked.Page == page && LabelRect(page, measured) is { } label && label.Contains(point))
        {
            _drag = new Drag { Page = page, Mode = DragMode.Label, Start = point, From = label, To = label };
            return;
        }
        if (PressGuide(page, point)) return;
        if (_preparing)
        {
            if (FieldAt(page, point) is not { } own) { PickField(null); return; }
            PickField(own);
            if (e.ClickCount == 2) { _ = FieldPropertiesAsync(own); return; }
            _drag = Grab(page, point);
            return;
        }
        bool more = (e.Held() & (KeyModifiers.Shift | KeyModifiers.Control)) != 0;
        if (more && _tool == Tool.EditText)
        {
            // Un clic pone o quita lo que hay debajo; arrastrar hace el marco, empiece donde empiece.
            _drag = new Drag { Page = page, Mode = DragMode.Frame, Start = point, Last = point, Before = (e.Held() & KeyModifiers.Shift) != 0 ? PiecesOf(page) : [], Under = PieceAt(page, point), All = (e.Held() & KeyModifiers.Control) != 0, More = true };
            return;
        }
        if (more && PieceAt(page, point) is { } piece) { TogglePiece(page, piece); return; }
        if (!more && InGroup(page, point) && !(e.ClickCount == 2 && OverlayAt(page, point) is { } inner && Members(page, inner).Count > 1)) { _drag = new Drag { Page = page, Mode = DragMode.Group, Start = point, Owed = page.PicksShift }; return; }
        if (OverlayAt(page, point) is { } overlay)
        {
            if (e.ClickCount < 2 && TakeGroup(page, overlay)) { _drag = new Drag { Page = page, Mode = DragMode.Group, Start = point }; return; }
            Pick(page, overlay);
            if (e.ClickCount == 2 && overlay.Spec is { Kind: OverlayKind.Text }) { EditOverlayText(page, overlay); return; }
            if (e.ClickCount == 2 && overlay.Subtype == "FileAttachment") { _ = SaveAttachedAsync(overlay); return; }
            if (e.ClickCount == 2 && (IsMark(overlay) || overlay.Spec is { Kind: OverlayKind.Note })) { FocusNote(); return; }
            // Una marca sobre el texto va con su texto: no se arrastra.
            if (IsMark(overlay)) return;
            _drag = Grab(page, point);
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
            PageObject? image = page.ObjectAt(point);
            bool chosen = image is not null && _picked?.Image is { } now && now.Kind == image.Kind && now.Order == image.Order;
            // Arrastrar sobre un recuadro de fondo sin elegir hace el marco: así no se mueve sin querer.
            if (image is null || image.Kind == PageObjectKind.Path && !chosen)
            {
                _drag = new Drag { Page = page, Mode = DragMode.Frame, Start = point, Last = point, Under = image is null ? null : new Piece(Object: image) };
                Pick(null);
                return;
            }
            Pick(page, null, image);
            _drag = Grab(page, point);
            return;
        }
        Pick(null);
        BeginTextSelection(page, point, e.ClickCount);
        // Un clic en un enlace lo sigue; arrastrar por encima selecciona su texto.
        if (_drag is { } drag && e.ClickCount == 1) drag.Link = LinkAt(page, point);
    }

    private static bool IsMark(OverlayItem item) => item.Spec is { IsMarkup: true } || item.Spec is null && item.Subtype is "Highlight" or "Underline" or "StrikeOut" or "Squiggly";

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
            drag.Free = (e.Held() & KeyModifiers.Shift) != 0;
            drag.All = (e.Held() & KeyModifiers.Control) != 0;
            drag.Loose = (e.Held() & KeyModifiers.Alt) != 0;
            if (drag.Mode == DragMode.Create && _placingSpec is { Snaps: true } || Reshaping(drag)) point = Magnet(page, point, e.Held());
            ContinueDrag(drag, point);
            return;
        }
        if (_drag is null && (_placingSpec is { Snaps: true } || _zone?.Click is not null)) point = Magnet(page, point, e.Held());
        _shiftHeld = (e.Held() & KeyModifiers.Shift) != 0;
        if (_vertices is not null) { MoveVertex(page, point); return; }
        PreviewPlacing(page, point);
        UpdateHover(page, point);
    }

    private void UpdateHover(PageView page, Point point)
    {
        bool changed = false;
        if (_spaceHand) { SetCursor(page, StandardCursorType.Hand); return; }
        StandardCursorType cursor = _tool == Tool.Hand ? StandardCursorType.Hand : StandardCursorType.Arrow;
        EditableBlock? block = null;
        PageObject? image = null;
        PdfLinkInfo? link = null;
        if (_zone is not null) cursor = StandardCursorType.Cross;
        else if (_placing is { } kind) cursor = new OverlaySpec { Kind = kind }.IsMarkup ? StandardCursorType.Ibeam : StandardCursorType.Cross;
        else if (_tool is Tool.Select or Tool.EditText && (GuideAt(page, point) is { } guide ? Seen(page, guide).Vertical : RulerAt(point)) is { } upright)
            cursor = upright ? StandardCursorType.SizeWestEast : StandardCursorType.SizeNorthSouth;
        else if (_tool is Tool.Select or Tool.EditText)
        {
            int handle = _picked?.Page == page ? page.HandleAt(point) : -1;
            page.Heat(handle);
            if (handle >= 0) cursor = page.Handles.Count switch
            {
                _ when page.FirstSmall >= 0 => StandardCursorType.Cross,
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
                else if ((image = page.ObjectAt(point)) is not null) cursor = image.Kind == PageObjectKind.Path && _picked?.Image?.Order != image.Order ? StandardCursorType.Arrow : StandardCursorType.SizeAll;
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
        string? tip = link is not null ? LinkText(link) : cursor is StandardCursorType.SizeWestEast or StandardCursorType.SizeNorthSouth && RulerAt(point) is not null ? T("Arrastra para sacar una guía") : null;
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
                Point goal = drag.From.Position + drag.Ahead + by;
                double x = Math.Clamp(goal.X, 8 - drag.From.Width, area.Width - 8), y = Math.Clamp(goal.Y, 8 - drag.From.Height, area.Height - 8);
                drag.To = new Rect(x, y, drag.From.Width, drag.From.Height);
                drag.To = drag.To.Translate(Settled(drag, drag.Mode == DragMode.Block ? drag.To.Deflate(1) : drag.To, drag.Loose));
                page.Ghost = (drag.From, drag.To);
                page.Select(drag.To);
                break;
            case DragMode.Vertex: DragPoint(drag, point); break;
            case DragMode.Guide: DragGuide(drag, point, drag.Loose); break;
            case DragMode.Label:
                drag.To = Inside(page, drag.From.Translate(by));
                IPen dashed = new Pen(Paleta.AccentBrush, 1, new DashStyle([4, 3], 0));
                page.Preview = c => c.DrawRectangle(null, dashed, drag.To);
                page.Redraw();
                break;
            case DragMode.Resize when drag.HandleCount == 2 && _picked?.Overlay?.Spec is { IsLine: true } spec:
                if (!spec.IsMeasure && page.Caught is null) point = Aligned(page, drag, point, drag.Loose);
                page.Preview = LinePreview(page, spec, drag.Handle == 0 ? point : page.Handles[0], drag.Handle == 0 ? page.Handles[1] : point);
                drag.Points.Clear();
                drag.Points.Add(drag.Handle == 0 ? point : page.Handles[0]);
                drag.Points.Add(drag.Handle == 0 ? page.Handles[1] : point);
                page.Redraw();
                break;
            case DragMode.Resize:
                drag.To = ResizedBox(drag, Stretched(drag, drag.HandleCount == 8 ? point - drag.Grip : point, drag.Loose));
                if (_picked?.Overlay?.Spec is not { Kind: OverlayKind.Text }) page.Ghost = (drag.From, drag.To);
                page.Select(drag.To, page.Handles.Count == 0 ? null : HandlesFor(_picked!, drag.To));
                break;
            case DragMode.Frame: ContinueFrame(drag, point); break;
            case DragMode.Group:
                Rect all = _group.Select(p => PieceRect(page, p)).Aggregate((a, b) => a.Union(b)).Translate(drag.Owed + by);
                page.PicksShift = drag.Owed + by + Settled(drag, all, drag.Loose);
                page.Redraw();
                break;
            case DragMode.Create when _erasing: Rub(page, point); break;
            case DragMode.Create:
                point = new Point(Math.Clamp(point.X, 0, area.Width), Math.Clamp(point.Y, 0, area.Height));
                if (!drag.Free && page.Caught is null && (_placingSpec is { } making ? Aligns(making) : _zone?.DefaultSize is not null)) point = Aligned(page, drag, point, drag.Loose);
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
        if (!drag.Free || _placing == OverlayKind.Circle) return p;
        Vector v = p - drag.Start;
        if (_placing is OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Distance)
        {
            double angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4), length = v.Length;
            return drag.Start + new Vector(Math.Cos(angle) * length, Math.Sin(angle) * length);
        }
        double side = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
        return drag.Start + new Vector(v.X < 0 ? -side : side, v.Y < 0 ? -side : side);
    }

    private bool KeepsShape(Drag drag) => _picked?.Field is null && (_picked?.Image is not null || _picked?.Overlay?.Spec is null or { Stretches: true } or { Kind: OverlayKind.Stamp }) != drag.Free;

    /// <summary>Al ponerlo, sus bordes van al imán. Un trazo a mano y lo que marca un texto van por donde va el ratón; lo que mide tiene el suyo.</summary>
    private static bool Aligns(OverlaySpec spec) => spec is { IsMarkup: false, IsMeasure: false, IsVertices: false } && spec.Kind != OverlayKind.Ink;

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
        if (KeepsShape(drag) && (west || east) && (north || south))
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
        drag.Shift = (e.Held() & KeyModifiers.Shift) != 0;
        _ = FinishDragAsync(drag);
    }

    private async Task FinishDragAsync(Drag drag)
    {
        PageView page = drag.Page;
        if (page.Aligned.Count > 0) { page.Aligned = []; page.Redraw(); }
        switch (drag.Mode)
        {
            case DragMode.Guide:
                if (!drag.Moved) SetStatus(drag.Guide is null ? T("Arrastra desde la regla para sacar una guía.") : T("Guía elegida: Supr la quita."));
                else if (drag.GuideOut && drag.Guide is not null) SetStatus(T("Guía quitada."));
                return;
            case DragMode.Text when drag.Link is { } link && !HasTextSelection: await FollowAsync(link); return;
            case DragMode.Text: await FinishTextSelectionAsync(); return;
            case DragMode.Frame: FinishFrame(drag); return;
            case DragMode.Group when drag.Moved:
                // Si lo de las flechas aún se está aplicando, lo que quede por mover se sabe cuando acabe.
                if (!_groupWork.IsCompleted) await _groupWork;
                if (_groupPage == page && page.PicksShift != default) await MoveGroupAsync(page, page.PicksShift);
                return;
            case DragMode.Group:
                if (page.PicksShift != default || !_groupWork.IsCompleted) await FlushGroupAsync();
                await PressPieceAsync(page, PieceAt(page, drag.Start));
                return;
            case DragMode.Create when _zone is not null: await FinishZoneAsync(drag); return;
            case DragMode.Create when _erasing: await FinishRubAsync(page); return;
            case DragMode.Create: await CreateAsync(drag); return;
            case DragMode.Vertex: await DropPointAsync(drag); return;
            case DragMode.Label:
                page.Preview = null;
                if (drag.Moved && _picked?.Overlay is { } measured) await MoveLabelAsync(page, measured, drag.To.Center);
                return;
            case DragMode.Block when !drag.Moved: await OpenEditorAfterCommitAsync(page, drag.Block!); return;
            case DragMode.Block:
            {
                PdfContentBounds from = page.ToUser(drag.From), to = page.ToUser(drag.To);
                page.Select(null);
                EditableBlock block = drag.Block!;
                double dx = to.Left - from.Left, dy = to.Bottom - from.Bottom;
                if (!_edits.IsCompleted)
                {
                    // Vuelto a mover antes de que entrara el cambio de antes: ya no está donde se cogió. Se busca, y se lleva a donde se ha soltado.
                    (double x, double y) = ReferenceEquals(_lastMove?.Block, block) ? (_lastMove!.Value.X, _lastMove.Value.Y) : (0, 0);
                    await _edits;
                    LoadBlocksNow(page);
                    if (page.Blocks?.Where(b => b.Text == block.Text && Math.Abs(b.Bounds.Left - block.Bounds.Left - x) < 3 && Math.Abs(b.Bounds.Bottom - block.Bounds.Bottom - y) < 3).FirstOrDefault() is not { } now)
                    {
                        SetStatus(T("Ese texto ha cambiado entretanto: muévelo otra vez."), Paleta.Warn);
                        return;
                    }
                    (block, dx, dy) = (now, dx - x, dy - y);
                }
                _lastMove = (block, dx, dy);
                await RunEditAsync(b => PageSurgeon.MoveText(b, block, dx, dy), T("Texto movido."), new TextMove(block, dx, dy));
                return;
            }
        }
        if (!drag.Moved) { NudgeAgain(drag); return; }
        if (_picked is not { } picked) return;
        // Puede que las flechas de antes ya estén puestas: se va a donde se ha soltado, no a tanto de donde estaba.
        if (drag.Mode == DragMode.Move && picked.Page == drag.Page) drag.From = PickedRect(picked);
        await ReshapeAsync(picked, drag);
    }

    private async Task ReshapeAsync(Picked picked, Drag drag)
    {
        PageView page = picked.Page;
        string done = drag.Mode == DragMode.Move ? T("Movido.") : T("Tamaño cambiado.");
        if (picked.Field is { } field) { await MoveFieldAsync(field, page.ToUser(drag.To), done); return; }
        if (picked.Image is { } image)
        {
            PdfContentBounds from = page.ToUser(drag.From), to = page.ToUser(drag.To), b = image.Bounds;
            // El mismo cambio, sobre la caja exacta de la imagen.
            Affine fit = Affine.Fit(from, to);
            var (x0, y0) = fit.Map(b.Left + page.Geometry.CropLeft, b.Bottom + page.Geometry.CropBottom);
            var (x1, y1) = fit.Map(b.Right + page.Geometry.CropLeft, b.Top + page.Geometry.CropBottom);
            var target = new PdfContentBounds(x0 - page.Geometry.CropLeft, y0 - page.Geometry.CropBottom, x1 - page.Geometry.CropLeft, y1 - page.Geometry.CropBottom);
            if (await RunEditAsync(bytes => PageSurgeon.Transform(bytes, image, target), (image.Kind == PageObjectKind.Path ? T("Recuadro: ") : T("Imagen: ")) + done.ToLowerInvariant())) await RepickImageAsync(page, image);
            return;
        }
        OverlayItem item = picked.Overlay!;
        if (item.Spec is { IsLine: true } line && drag.Mode == DragMode.Resize)
        {
            DropMagnet();
            (Rect box, OverlaySpec spec) = line.IsMeasure ? ShapeBox(page, line with { Text = "" }, drag.Points, null, ShapeOf(line, page.FromUser(item.Bounds)).LabelAt) : LineBox(page, line, drag.Points[0], drag.Points[1]);
            await PutOverlayAsync(page, box, spec, null, item, line.IsMeasure ? $"{item.Label}: {spec.Text}" : T("Línea cambiada."));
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
        if (await RunEditAsync(b => Overlays.Move(b, item, rotation, bounds), done) && drag.Mode == DragMode.Resize && item.Spec is { } sized) RememberSize(page, sized, to2);
        RepickLike(page, item);
    }

    private async Task RepickImageAsync(PageView page, PageObject image)
    {
        if (_session is not { } session) return;
        try { (page.Images, page.Paths) = await Task.Run(() => (session.GetImages(page.PageIndex), session.GetPaths(page.PageIndex))); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidDataException) { return; }
        if (session != _session || !StillPicked(page, new Picked(page, null, image))) return;
        Pick(page, null, (image.Kind == PageObjectKind.Path ? page.Paths : page.Images).FirstOrDefault(i => i.Order == image.Order));
    }

    /// <summary>Vuelve a elegir un objeto tras rehacerlo: tiene otro número, pero el mismo puesto en la página.</summary>
    private void RepickLike(PageView page, OverlayItem old)
    {
        if (StillPicked(page, new Picked(page, old, null))) Pick(page, _items.FirstOrDefault(i => i.PageIndex == old.PageIndex && i.Index == old.Index));
    }

    /// <summary>Mientras se aplicaba el cambio no se ha elegido otra cosa ni se ha pasado a otro documento.</summary>
    private bool StillPicked(PageView page, Picked what) => _pages.Contains(page) && _groupPage is null && (_picked is null || SameThing(_picked, what));

    // ───────────────────────── Crear ─────────────────────────

    private OverlayKind? _placing;
    private OverlaySpec? _placingSpec;
    private PdfImage? _placingImage;
    private double _placingAspect = 1;

    /// <summary>Prepara un objeto nuevo: el siguiente clic (o arrastre) en la página lo coloca.</summary>
    private async Task PlaceAsync(OverlayKind kind, OverlaySpec? spec = null, PdfImage? image = null, double aspect = 1)
    {
        if (_session is null) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!_session.CanModify) { SetStatus(LockedMessage, Paleta.Bad); return; }
        if (!await CommitAllAsync()) return;
        StopZone();
        // Lo que estuviera a medias era de otra forma.
        CancelVertices();
        _counts.Clear();
        _holeOf = null;
        if (Marks.Contains(kind)) _lastMark = kind;
        if (Shapes.Contains(kind)) _lastShape = kind;
        spec ??= Carry(_prefs.Default(kind));
        if (spec.IsMarkup && HasTextSelection) { await MarkSelectionAsync(spec); return; }
        if (_tool != Tool.Select) SetTool(Tool.Select);
        Pick(null);
        ClearTextSelection();
        Straighten();
        _placing = kind;
        _placingSpec = spec;
        _placingImage = image;
        _placingAspect = aspect;
        _ghost = null;
        (_keptMark, _numberNext) = (null, null);
        SetStatus(HintOf(kind) + (_magnetOn && spec.Snaps ? T(" Con Alt, sin pegarse a las líneas.") : ""));
        UpdatePanel();
        // Las líneas se van leyendo ya: al llegar el ratón, el imán está listo.
        if (spec.Snaps && _magnetOn && CurrentPage() is var now && now < _pages.Count) LinesOf(_pages[now]);
        if (Ticks(kind) && CurrentPage() is var seen && seen < _pages.Count) _ = SquaresOf(_pages[seen]);
        if (spec.HasScale) await KnowScaleAsync();
    }

    private void StopPlacing()
    {
        // Lo contado no se pierde por elegir otra herramienta: son muchos clics.
        if (_counting) _ = SaveCount();
        _counts.Clear();
        _holeOf = null;
        CancelVertices();
        StopErasing();
        DropMagnet();
        (_placingMany, _placedMany) = (false, 0);
        if (_placing is null) return;
        _placing = null;
        _attaching = null;
        _placingSpec = null;
        _placingImage = null;
        _ghost = null;
        (_keptMark, _numberNext) = (null, null);
        _seal = null;
        foreach (PageView page in _pages)
        {
            SetCursor(page, StandardCursorType.Arrow);
            if (page.Preview is not null) { page.Preview = null; page.Redraw(); }
        }
        UpdatePanel();
    }

    /// <summary>Con el ratón en la página se ve lo que ocupará.</summary>
    /// <summary>La firma o la imagen que se está colocando, para verla bajo el puntero.</summary>
    private Control? _ghost;

    private void PreviewPlacing(PageView page, Point point)
    {
        if (_keptMark is { } kept)
        {
            Rect at = Inside(page, Around(point, kept.Size * page.Scale));
            page.Preview = c =>
            {
                // El dibujo guardado lleva cuatro puntos de aire alrededor.
                if (kept.Picture is { } picture) using (c.PushOpacity(0.6)) c.DrawImage(picture, at.Inflate(4 * page.Scale));
                c.DrawRectangle(null, new Pen(Paleta.AccentBrush, 1, new DashStyle([4, 3], 0)), at);
            };
            page.Redraw();
            return;
        }
        if (_placing is { } tick && Ticks(tick) && _placingSpec is { } ink && SquareAt(page, point) is { } square) { PreviewTick(page, square, tick, ink); return; }
        if (_placing is not (OverlayKind.Number or OverlayKind.Check or OverlayKind.Cross or OverlayKind.Dot or OverlayKind.Stamp or OverlayKind.Image or OverlayKind.Signature) || _placingSpec is not { } spec) return;
        Rect box = Inside(page, Around(point, SizeFor(page, spec.Kind, spec)));
        IPen dash = new Pen(Paleta.AccentBrush, 1, new DashStyle([4, 3], 0));
        Control? ghost = _ghost;
        page.Preview = c =>
        {
            // Lo que se va a poner, a medio ver: una firma se apoya en su raya mirándola, no a ojo.
            if (ghost is not null)
                using (c.PushOpacity(0.6))
                {
                    if (ghost is Image { Source: { } picture }) c.DrawImage(picture, box);
                    else if (ghost is SignaturePreview drawn) drawn.Draw(c, box);
                }
            c.DrawRectangle(null, dash, box);
        };
        page.Redraw();
    }

    private static ISolidColorBrush BrushOf(string hex, double opacity = 1) => new SolidColorBrush(Color.Parse(hex), opacity);

    private static IPen PenOf(PageView page, OverlaySpec spec) =>
        new Pen(BrushOf(spec.Color, spec.Opacity), Math.Max(1, spec.Stroke * page.Scale), DashFor(page, spec), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    /// <summary>Las rayas, en veces el grosor con que se pinta.</summary>
    private static DashStyle? DashFor(PageView page, OverlaySpec spec) => spec is { Dash: { } dash, HasDash: true }
        ? new DashStyle(OverlayService.DashOf(dash, spec.Stroke).Select(v => v * page.Scale / Math.Max(1, spec.Stroke * page.Scale)), 0) : null;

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
            OverlayKind.Circle => c => { double radius = Point.Distance(a, b); c.DrawEllipse(fill, pen, a, radius, radius); c.DrawLine(pen, a, b); },
            OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Distance or OverlayKind.Callout => LinePreview(page, spec, a, b),
            OverlayKind.Ink => c => { for (int i = 1; i < points.Length; i++) c.DrawLine(pen, points[i - 1], points[i]); },
            _ => c => c.DrawRectangle(null, new Pen(Paleta.AccentBrush, 1, new DashStyle([4, 3], 0)), rect)
        };
    }

    private (Rect Box, OverlaySpec Spec) LineBox(PageView page, OverlaySpec spec, Point a, Point b)
    {
        if (spec.IsMeasure) return ShapeBox(page, spec, [a, b]);
        double pad = Math.Max(spec.Ends == default ? 0 : OverlayService.EndSize(spec.Stroke) * 0.5, spec.Stroke) * page.Scale + 1;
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
        if (_placing is OverlayKind.Distance or OverlayKind.Circle) await ReadScalesAsync();
        if (_placing is not { } kind || _placingSpec is not { } spec || !_pages.Contains(drag.Page)) return;
        if (_keptMark is not null) { await PutKeptAsync(drag.Page, drag.Points[0], drag.Shift); return; }
        if (kind == OverlayKind.Number) { await PutNumberAsync(drag.Page, drag.Points[0], spec); return; }
        PageView page = drag.Page;
        Point a = drag.Points[0], b = drag.Points[^1];
        bool dragged = drag.Moved && Point.Distance(a, b) > 6;
        double s = page.Scale;
        var rect = new Rect(new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
        PdfImage? image = _placingImage;
        PdfContentBounds? under = !dragged && Ticks(kind) ? await SquareAtAsync(page, a) : null;
        // Mientras se buscaba se ha podido pasar a otro documento o dejar la herramienta.
        if (_placing != kind || !_pages.Contains(page)) return;
        if (under is { } square)
        {
            if (drag.Clicks % 2 == 1) await TickAsync(page, square, kind, spec);
            return;
        }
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
                await PutOverlayAsync(page, inkBox, ink, null, null, T("Dibujo añadido. Puedes seguir dibujando; Esc para terminar."), keepPlacing: true);
                return;
            case OverlayKind.Attachment:
                await PutAttachmentAsync(page, a);
                return;
            case OverlayKind.Cloud:
                if (!dragged) rect = new Rect(a, SizeFor(page, kind, spec));
                (rect, spec) = ShapeBox(page, spec, [rect.TopLeft, rect.TopRight, rect.BottomRight, rect.BottomLeft]);
                break;
            case OverlayKind.Callout:
                (rect, spec) = CalloutAt(page, spec, a, dragged ? b : a + new Vector(50 * s, 30 * s), 140);
                break;
            // Un clic no es una medida: es su primer extremo, y el siguiente pone el otro.
            case OverlayKind.Distance when !dragged:
                StartDrawing(page, [a], a);
                ShowVertices();
                return;
            case OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Distance:
                (rect, spec) = LineBox(page, spec, a, dragged ? b : a + new Vector(90 * s, 0));
                break;
            case OverlayKind.Circle:
                (rect, spec) = ShapeBox(page, spec, [a, dragged ? b : a + new Vector(40 * s, 0)]);
                break;
            case OverlayKind.Rectangle or OverlayKind.Ellipse:
                if (!dragged) rect = new Rect(a, SizeFor(page, kind, spec));
                break;
            case OverlayKind.Check or OverlayKind.Cross or OverlayKind.Dot:
                double side = Math.Max(rect.Width, rect.Height);
                rect = dragged ? new Rect(rect.X, rect.Y, side, side) : Around(a, SizeFor(page, kind, spec));
                break;
            case OverlayKind.Note:
                rect = new Rect(a.X - 2 * s, a.Y - 18 * s, 20 * s, 20 * s);
                break;
            case OverlayKind.Stamp:
                if (!dragged) rect = Around(a, SizeFor(page, kind, spec));
                break;
            case OverlayKind.Image or OverlayKind.Signature:
                double w = Math.Max(12, Math.Min(rect.Width, rect.Height * _placingAspect));
                rect = dragged ? new Rect(rect.X, rect.Y, w, w / _placingAspect) : Around(a, SizeFor(page, kind, spec));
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
        // Con Mayúsculas se van poniendo más. Al arrastrar una forma, Mayúsculas ya significa «recta o cuadrada».
        if (drag.Shift && kind is not (OverlayKind.Note or OverlayKind.Callout or OverlayKind.Attachment)
            && (!dragged || kind is OverlayKind.Check or OverlayKind.Cross or OverlayKind.Dot or OverlayKind.Stamp or OverlayKind.Image or OverlayKind.Signature))
        {
            _placingMany = true;
            page.Preview = null;
            await PutOverlayAsync(page, rect, spec, image, null, T($"{++_placedMany} puestos. Sigue con Mayúsculas pulsada para poner más; al soltarla, se acaba."), keepPlacing: true);
            if (!_placingMany && _placing is null) SetStatus(T("Puestos."), Paleta.Good);
            return;
        }
        StopPlacing();
        await PutOverlayAsync(page, rect, spec, image, null, kind switch
        {
            OverlayKind.Signature => T("Firma puesta. Muévela o cámbiala de tamaño: al guardar queda fija en la página."),
            OverlayKind.Note or OverlayKind.Callout => T("Escribe el texto en el panel de la derecha."),
            OverlayKind.Distance => T($"Distancia: {spec.Text}") + ScaleNote(page, [a, b]),
            OverlayKind.Circle => T($"Círculo: {spec.Text}") + ScaleNote(page, [a, b]),
            _ => T("Añadido. Arrástralo para moverlo; Supr lo borra.")
        });
        if (kind is OverlayKind.Note or OverlayKind.Callout) FocusNote();
    }

    private bool _placingMany;
    private int _placedMany;

    private static Rect Around(Point at, Size size) => new(at.X - size.Width / 2, at.Y - size.Height / 2, size.Width, size.Height);

    /// <summary>Lo que pide un sello por su texto, en puntos.</summary>
    private Size StampSize(OverlaySpec spec) => spec.Text.Contains('\n') && Overlays.StampSize(spec) is var (w, h) ? new(w, h) : new(Math.Max(70, Overlays.Measure(spec with { Size = 20 }).Width + 24), 27.2);

    /// <summary>El tamaño con el que sale de un clic: el del último de su clase.</summary>
    private Size SizeFor(PageView page, OverlayKind kind, OverlaySpec spec)
    {
        double[]? last = _prefs.Sizes.TryGetValue(kind, out double[]? known) && known is [> 0 and < 5000, > 0 and < 5000] ? known : null;
        Size points = kind switch
        {
            OverlayKind.Number => Overlays.NumberSize(spec with { Text = NextNumber(spec) }) is var (nw, nh) ? new Size(nw, nh) : default,
            OverlayKind.Check or OverlayKind.Cross or OverlayKind.Dot => last is null ? new Size(14, 14) : new Size(last[0], last[1]),
            OverlayKind.Stamp => StampSize(spec) is var own && last is null ? own : new Size(own.Width * last![0], own.Height * last[1]),
            // Una firma, unos 5 cm; una imagen, lo que quepa en media página. Sin deformarse.
            OverlayKind.Signature => (last?[0] ?? 150) is var w ? new Size(w, w / _placingAspect) : default,
            // Otra imagen con la misma forma casi siempre es la misma: sale igual de grande que la última.
            OverlayKind.Image => (last is not null && Math.Abs(last[0] / last[1] / _placingAspect - 1) < 0.02 ? last[0] : Math.Min(page.Width * 0.5, page.Height * 0.5 * _placingAspect) / page.Scale) is var w
                ? new Size(w, w / _placingAspect) : default,
            _ => last is null ? new Size(110, 70) : new Size(last[0], last[1])
        };
        // Lo último pudo ser en una página mucho más grande.
        double fit = Math.Min(1, Math.Min(page.Width / page.Scale / points.Width, page.Height / page.Scale / points.Height));
        return points * (fit * page.Scale);
    }

    private void RememberSize(PageView page, OverlaySpec spec, Rect rect)
    {
        double w = rect.Width / page.Scale, h = rect.Height / page.Scale;
        if (spec.Kind == OverlayKind.Stamp) { Size own = StampSize(spec); (w, h) = (w / own.Width, h / own.Height); }
        else if (spec.Kind is not (OverlayKind.Check or OverlayKind.Cross or OverlayKind.Dot or OverlayKind.Signature or OverlayKind.Image or OverlayKind.Rectangle or OverlayKind.Ellipse or OverlayKind.Cloud)) return;
        _prefs.RememberSize(spec.Kind, w, h);
    }

    /// <summary>Al soltar Mayúsculas se acaba de poner cosas.</summary>
    private void EndPlacingMany()
    {
        if (!_placingMany) return;
        int count = _placedMany;
        StopPlacing();
        SetStatus(count == 1 ? T("Puesto.") : T($"{count} puestos."), Paleta.Good);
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
        if (!await RunEditAsync(b => Overlays.Add(b, index, rotation, box, spec, image, AuthorName, replaces), done)) return false;
        RememberLook(spec);
        RememberSize(page, spec, rect);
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
            TextWrapping = width is null ? TextWrapping.NoWrap : TextWrapping.Wrap,
            ClearSelectionOnLostFocus = false // los botones del panel actúan sobre lo seleccionado
        };
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Return && e.KeyModifiers == KeyModifiers.None && TextMarks.Enter(new(box.Text ?? "", box.SelectionStart, box.SelectionEnd)) is { } next) { WriteIn(box, next); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        box.Resources["TextControlBorderBrushFocused"] = Paleta.AccentBrush;
        if (width is { } w) box.Width = w * page.Scale + 2;
        _textEditor = new TextEditorState(page, box, at, width, item);
        SetOverlayTextStyle(spec);
        Canvas.SetLeft(box, at.X - 1);
        Canvas.SetTop(box, at.Y - 1);
        page.Children.Add(box);
        FocusBox(box, all: false);
        SetStatus(T("Escribe el texto. Ctrl+Intro o un clic fuera lo aplica; Esc cancela."));
        UpdateChrome();
        UpdatePanel();
    }

    private static void WriteIn(TextBox box, Written to)
    {
        if (box.Text != to.Text) box.Text = to.Text;
        (box.CaretIndex, box.SelectionStart, box.SelectionEnd) = (to.To, to.From, to.To);
    }

    private void SetOverlayTextStyle(OverlaySpec spec)
    {
        if (_textEditor is not { } t) return;
        t.Spec = spec;
        TextBox box = t.Box;
        double s = t.Page.Scale;
        (box.FontFamily, box.FontWeight, box.FontStyle) = Shelf.Look(spec.Family, spec.Bold, spec.Italic)
            ?? (new FontFamily($"{FontNames.Plain(spec.Family)}, Arial, Liberation Sans, Inter"), spec.Bold ? FontWeight.Bold : FontWeight.Normal, spec.Italic ? FontStyle.Italic : FontStyle.Normal);
        box.FontSize = spec.Size * s;
        box.LineHeight = OverlayService.LineOf(spec) * s;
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
        BackToWriting();
    }

    private void CloseOverlayText()
    {
        if (_textEditor is not { } t) return;
        _textEditor = null;
        t.Page.Children.Remove(t.Box);
        UpdateChrome();
        UpdatePanel();
    }

    private (EditableBlock Block, double X, double Y)? _lastMove;

    private Task<bool> _putting = Task.FromResult(true);
    /// <summary>El último texto puesto, y desde qué cuadro.</summary>
    private (TextBox Box, OverlayItem? Item)? _lastPut;

    /// <param name="stay">El cuadro sigue abierto, y pasa a ser el del texto ya puesto.</param>
    private async Task<bool> CommitOverlayTextAsync(bool stay = false)
    {
        if (_textEditor is not { } t) return true;
        string text = (t.Box.Text ?? "").Replace("\r\n", "\n").TrimEnd();
        OverlaySpec spec = t.Spec with { Kind = OverlayKind.Text, Text = text };
        if (stay && text.Trim().Length == 0) return true;
        if (!stay) CloseOverlayText();
        if (!_putting.IsCompleted)
        {
            // Guardado y aplicado seguidos: el segundo cambia el que puso el primero, que ya es otro.
            await _putting;
            if (_lastPut is { } last && last.Box == t.Box) t = t with { Item = last.Item };
        }
        if (text.Trim().Length == 0)
        {
            if (t.Item is { } empty) await DeleteOverlayAsync(empty);
            else SetStatus(T("Texto vacío: no se ha añadido nada."));
            return true;
        }
        if (t.Item?.Spec == spec) { if (!stay) ShowPicked(); return true; }
        bool put = false;
        try
        {
            var (w, h) = Overlays.Measure(spec, t.Width);
            double s = t.Page.Scale;
            Task<bool> putting = PutOverlayAsync(t.Page, Inside(t.Page, new Rect(t.At.X, t.At.Y, w * s, h * s)), spec, null, t.Item, t.Item is null ? T("Texto añadido.") : T("Texto cambiado."), keepPlacing: stay);
            _putting = Placed();
            put = await _putting;

            async Task<bool> Placed()
            {
                if (!await putting) return false;
                _lastPut = (t.Box, _items.Where(i => i.PageIndex == t.Page.PageIndex && i.Spec?.Kind == OverlayKind.Text && (t.Item is null || i.Index == t.Item.Index)).MaxBy(i => i.Index));
                return true;
            }
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { SetStatus(T($"No se pudo: {Reason.Of(e)}"), Paleta.Bad); }
        if (put && stay && _textEditor is { } still && still.Box == t.Box) _textEditor = still with { Item = _lastPut?.Item };
        if (put || stay) return put;
        // No ha entrado: lo escrito vuelve a su sitio, salvo que ya se esté en otra cosa.
        if (_pages.Contains(t.Page) && !WritingOnPage && _filling is null)
        {
            string why = _status.Text ?? "";
            StartOverlayText(t.Page, t.At, t.Width, t.Spec, t.Item);
            if (_textEditor is { } again) { again.Box.Text = text; again.Box.CaretIndex = text.Length; }
            SetStatus(why, Paleta.Bad);
        }
        else TellLost(T("Hay un texto sin aplicar"), text);
        return false;
    }

    // ───────────────────────── Acciones ─────────────────────────

    private async Task DeleteOverlayAsync(OverlayItem item)
    {
        Pick(null);
        await RunEditAsync(b => OverlayService.Delete(b, [item]), T($"{item.Label}: borrado."));
    }

    private async Task DeletePickedAsync()
    {
        if (_picked is not { } picked) return;
        if (picked.Field is { } field) { await RemoveFieldAsync(field); return; }
        if (picked.Overlay is { } overlay) { await DeleteOverlayAsync(overlay); return; }
        Pick(null);
        await RunEditAsync(b => PageSurgeon.Delete(b, picked.Image!), picked.Image!.Kind == PageObjectKind.Path ? T("Recuadro borrado.") : T("Imagen borrada."));
    }

    private async Task FixPickedAsync()
    {
        if (_picked?.Overlay is not { } item) return;
        Pick(null);
        await RunEditAsync(b => OverlayService.Flatten(b, [item]), T($"{item.Label}: fijado a la página. Ya no se puede mover (Deshacer lo recupera)."));
    }

    /// <summary>Las flechas mueven lo elegido 1 punto; con Mayúsculas, 10. Se agrupan en un solo paso de Deshacer.</summary>
    /// <summary>Lo que piden las flechas y todavía no se ha aplicado. Siempre es de lo que está elegido.</summary>
    private Vector _nudge;
    private DispatcherTimer? _nudgeTimer;
    private (Picked What, Vector By)? _nudging;

    private static bool SameThing(Picked a, Picked b) => a.Page == b.Page && a.Overlay?.Index == b.Overlay?.Index && a.Image?.Kind == b.Image?.Kind && a.Image?.Order == b.Image?.Order && a.Field?.Name == b.Field?.Name;

    private async Task FlushNudgeAsync()
    {
        _nudgeTimer?.Stop();
        Vector by = _nudge;
        _nudge = default;
        if (by == default || _picked is not { } what || !_pages.Contains(what.Page)) return;
        // Si aún se está aplicando el paso anterior, esto parte de donde estaba antes de él.
        if (_nudging is { } running && ReferenceEquals(running.What, what)) by += running.By;
        _nudging = (what, by);
        Rect r = PickedRect(what);
        try { await ReshapeAsync(what, new Drag { Page = what.Page, Mode = DragMode.Move, From = r, To = r.Translate(by), Moved = true }); }
        finally { if (_nudging is { } mine && ReferenceEquals(mine.What, what) && mine.By == by) _nudging = null; }
    }

    /// <summary>Aplica ya lo que hayan pedido las flechas: antes de guardar, de cambiar de documento o de zoom.</summary>
    private async Task FlushNudgesAsync()
    {
        await FlushNudgeAsync();
        await FlushGroupAsync();
    }

    /// <summary>Coge lo elegido para moverlo, desde donde se ve: lo que hayan pedido las flechas cuenta, y entra con el arrastre.</summary>
    private Drag Grab(PageView page, Point point)
    {
        Rect at = PickedRect(_picked!);
        Vector owed = _nudge, ahead = owed + (_nudging is { } going && SameThing(going.What, _picked!) ? going.By : default);
        _nudgeTimer?.Stop();
        _nudge = default;
        return new Drag { Page = page, Mode = DragMode.Move, Start = point, From = at, To = at.Translate(ahead), Ahead = ahead, Owed = owed };
    }

    /// <summary>No se ha arrastrado: lo de las flechas sigue pendiente.</summary>
    private void NudgeAgain(Drag drag)
    {
        if (drag.Owed == default || _picked is not { } picked || picked.Page != drag.Page) return;
        Nudge(drag.Owed.X / drag.Page.Scale, drag.Owed.Y / drag.Page.Scale);
    }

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
                // Con un cambio en marcha se espera: lo elegido está a punto de ser otro.
                if (_editGate.CurrentCount > 0 && _nudging is null) _ = FlushNudgeAsync();
            };
        }
        _nudgeTimer.Stop();
        _nudgeTimer.Start();
    }

    /// <summary>Deja el arrastre a medias y todo como estaba.</summary>
    private void CancelDrag()
    {
        if (_drag is not { } drag) return;
        _drag = null;
        drag.Page.Ghost = null;
        drag.Page.Preview = null;
        drag.Page.Aligned = [];
        if (drag.Mode == DragMode.Guide) UndoGuideDrag(drag);
        drag.Page.PicksShift = drag.Mode == DragMode.Group ? drag.Owed : default;
        if (drag.Mode == DragMode.Group && drag.Owed != default) _groupTimer?.Start();
        drag.Page.Frame = null;
        // Los marcos que iba poniendo el arrastre se quitan: quedan los de lo elegido.
        drag.Page.Picks = _groupPage == drag.Page ? [.. _group.Select(p => PieceRect(drag.Page, p))] : [];
        drag.Page.Redraw();
        ShowPicked();
        NudgeAgain(drag);
    }

    /// <summary>Hay un cuadro de texto abierto sobre la página: las teclas son suyas aunque se haya pulsado un botón del panel.</summary>
    private bool WritingOnPage => _editorBox is not null || _textEditor is not null;

    /// <summary>Tras pulsar un botón del panel se sigue escribiendo donde se estaba.</summary>
    private void BackToWriting() => Dispatcher.UIThread.Post(() =>
    {
        if (FocusManager?.GetFocusedElement() is null or Button) (_textEditor?.Box ?? _editorBox)?.Focus();
    }, DispatcherPriority.Input);

    private bool ObjectKey(Key key, bool ctrl, bool shift)
    {
        if (WritingOnPage) return false;
        if (_drag is { Mode: not DragMode.Text })
        {
            if (key == Key.Escape) CancelDrag();
            if (key is Key.Escape or Key.Delete or Key.Back or Key.Left or Key.Right or Key.Up or Key.Down) return true;
        }
        if (_placing is null && _zone is null && (FieldKey(key, ctrl, shift) || EditKey(key, ctrl, shift))) return true;
        if (key == Key.Escape)
        {
            if (_zone is not null) { StopZone(); SetStatus(""); return true; }
            if (_placing is not null) { StopPlacing(); SetStatus(""); return true; }
            if (_preparing && _picked is null) { StopPreparing(); return true; }
            if (_line is not null) { DropGuide(); SetStatus(""); return true; }
            if (_markedPoint is not null) { _markedPoint = null; ShowPicked(); SetStatus(""); return true; }
            if (_picked is not null || _groupPage is not null || HasTextSelection) { Pick(null); ClearTextSelection(); return true; }
            return false;
        }
        if (ctrl && !shift && key == Key.V) { _ = PasteAsync(); return true; }
        if (ctrl && !shift && key == Key.X && _picked?.Overlay is not null) { _ = CutPickedAsync(); return true; }
        if (ctrl && shift && key == Key.C && (_picked?.Overlay?.Spec is not null || _groupPage is not null)) { CopyFormat(); return true; }
        if (ctrl && shift && key == Key.V && _dress is not null) { _ = PasteFormatAsync(); return true; }
        if (_line is not null && key is (Key.Delete or Key.Back)) { RemoveGuide(); return true; }
        double step = shift ? 10 : 1;
        if (GroupKey(key, ctrl, step)) return true;
        if (_picked is null) return false;
        switch (key)
        {
            case Key.Delete or Key.Back when _markedPoint is { } mark && _picked.Overlay is { } shape: _ = RemovePointAsync(_picked.Page, shape, mark.Ring, mark.Index); return true;
            case Key.Delete or Key.Back: _ = DeletePickedAsync(); return true;
            case Key.C when ctrl: _ = CopyPickedAsync(); return true;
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
        // En un hueco del área elegida no hay área, pero de ahí se quita el hueco.
        if (overlay is null && !onlyPage && _picked is { Overlay: { } area } && _picked.Page == page && HoleAt(page, area, point) >= 0) overlay = area;
        PageObject? image = !onlyPage && overlay is null && _tool == Tool.EditText && page.HitTest(point) is null ? page.ObjectAt(point) : null;
        var menu = new ContextMenu();
        if (!onlyPage && PageId(page) is { } id && GuideAt(page, point) is { } guide)
        {
            _line = (id, guide);
            page.Redraw();
            menu.Items.Add(Item(T("Quitar la guía"), "Delete", RemoveGuide));
            menu.Items.Add(Item(T("Quitar todas las guías"), "", RemoveGuides));
            Open(menu, page);
            return;
        }
        if (overlay is not null && !InGroup(page, point)) TakeGroup(page, overlay);
        if (!onlyPage && InGroup(page, point))
        {
            if (GroupText().Length > 0) menu.Items.Add(Item(T("Copiar el texto"), "Ctrl+C", () => _ = CopyToClipboardAsync(GroupText())));
            if (_group.All(p => p.Overlay is not null))
            {
                menu.Items.Add(OrderMenu());
            }
            if (_dress is not null && _group.Any(p => p.Overlay?.Spec is not null)) menu.Items.Add(Item(T("Pegar el formato"), "Ctrl+Shift+V", () => _ = PasteFormatAsync()));
            RepeatItems(menu);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(_group.Count == 1 ? T("Eliminar") : T($"Eliminar los {_group.Count}"), "Delete", () => _ = DeleteGroupAsync()));
        }
        else if (overlay is not null)
        {
            Pick(page, overlay);
            if (overlay.Spec is { Kind: OverlayKind.Text }) menu.Items.Add(Item(T("Editar el texto"), "", () => EditOverlayText(page, overlay)));
            ShapeItems(menu, page, overlay, point);
            menu.Items.Add(Item(T("Copiar"), "Ctrl+C", () => _ = CopyPickedAsync()));
            if (overlay.Spec is { Kind: OverlayKind.Image or OverlayKind.Signature }) menu.Items.Add(MenuGroup(T("Girar y recortar"), [.. TurnItems()]));
            else if (overlay.Spec is not null)
            {
                menu.Items.Add(Item(T("Copiar el formato"), "Ctrl+Shift+C", CopyFormat));
                if (_dress is not null) menu.Items.Add(Item(T("Pegar el formato"), "Ctrl+Shift+V", () => _ = PasteFormatAsync()));
            }
            if (_items.Count(i => i.PageIndex == page.PageIndex) > 1)
            {
                menu.Items.Add(OrderMenu());
            }
            RepeatItems(menu);
            menu.Items.Add(Item(T("Fijar a la página"), "", () => _ = FixPickedAsync()));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(T("Eliminar"), "Delete", () => _ = DeletePickedAsync()));
        }
        else if (!onlyPage && _tool == Tool.Select && LinkAt(page, point) is { } link)
        {
            menu.Items.Add(Item(link.Uri is null ? LinkText(link) : CalioPdf.Core.Tools.Links.FileOf(link.Uri) is null ? T("Abrir el enlace") : T("Abrir el fichero"), "", () => _ = FollowAsync(link)));
            if (link.Uri is { } address && CalioPdf.Core.Tools.Links.FileOf(address) is null) menu.Items.Add(Item(T("Copiar la dirección"), "", () => _ = CopyToClipboardAsync(address)));
            if (_session is { CanModify: true }) menu.Items.Add(Item(T("Cambiar el enlace…"), "", () => _ = ChangeLinkAsync(link)));
            if (_session is { CanModify: true }) menu.Items.Add(Item(T("Quitar el enlace"), "", () => _ = RemoveLinkAsync(link)));
        }
        else if (image is not null)
        {
            Pick(page, null, image);
            foreach (Control item in ImageItems(page, image)) menu.Items.Add(item);
        }
        else if (_tool == Tool.EditText && page.HitTest(point) is { } block)
        {
            menu.Items.Add(Item(T("Editar este texto"), "", () => _ = OpenEditorAfterCommitAsync(page, block)));
            menu.Items.Add(Item(T("Copiar el texto"), "", () => _ = CopyToClipboardAsync(block.Text)));
            if (_session!.HistoryOf(block) is { } history)
                menu.Items.Add(IconItem(Icons.Restore, T("Restaurar como estaba"), async () => { if (await CommitAllAsync()) await RestoreAsync(history); }));
            foreach (EditableBlock under in page.Under(point, block))
                menu.Items.Add(Item(T($"Elegir el de debajo: «{Short(under.Text)}»"), "", () => { page.Preferred = page.Hover = under; page.Redraw(); SetStatus(T($"Elegido «{Short(under.Text)}»: arrástralo para moverlo o haz clic para editarlo.")); }));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(T("Eliminar"), "", () => _ = DeleteBlockAsync(page, block)));
        }
        else
        {
            if (HasTextSelection)
            {
                menu.Items.Add(Item(T("Copiar"), "Ctrl+C", () => _ = CopySelectionAsync()));
                if (page.SelectedText.Count > 1) menu.Items.Add(Item(T("Copiar como tabla, para Excel"), "", () => _ = CopySelectionAsTableAsync()));
                menu.Items.Add(new Separator());
                menu.Items.Add(IconItem(Icons.Highlight, T("Resaltar"), () => _ = PlaceAsync(OverlayKind.Highlight)));
                menu.Items.Add(IconItem(Icons.Underline, T("Subrayar"), () => _ = PlaceAsync(OverlayKind.Underline)));
                menu.Items.Add(IconItem(Icons.Strike, T("Tachar", "texto"), () => _ = PlaceAsync(OverlayKind.StrikeOut)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(T("Seleccionar todo el texto de la página"), "Ctrl+A", () => _ = SelectPageTextAsync(page)));
                Open(menu, page);
                return;
            }
            var here = new List<Control>();
            if (_session?.CanModify == true)
            {
                here.Add(Item(T("Pegar"), "Ctrl+V", () => _ = PasteAsync(page, point)));
                if (_copied is { } copied) here.Add(Item(T("Pegar en el mismo sitio"), "", async () => { Straighten(); await PasteObjectsAsync(page, copied, null, same: true); }));
                here.Add(IconItem(Icons.Text, T("Añadir texto aquí"), async () =>
                {
                    if (!await CommitAllAsync()) return;
                    OverlaySpec spec = _prefs.Default(OverlayKind.Text);
                    StartOverlayText(page, point, null, spec, null);
                }));
                here.Add(IconItem(Icons.Note, T("Añadir comentario aquí"), async () =>
                {
                    await PlaceAsync(OverlayKind.Note);
                    var drag = new Drag { Page = page, Mode = DragMode.Create, Start = point };
                    drag.Points.Add(point);
                    await CreateAsync(drag);
                }));
                if (IsOverlaid(page.PageIndex)) here.Add(IconItem(Icons.Layers, T("Encajar con dos puntos"), () => _ = FitByPointsAsync(page.PageIndex)));
                here.Add(new Separator());
                if (_tool == Tool.EditText && page.Paths.LastOrDefault(page.IsBackdrop) is { } backdrop)
                    here.Add(Item(T("Elegir el fondo de la página"), "", () => Pick(page, null, backdrop)));
            }
            OpenMenu(page, null, () => page.PageIndex, here, () => VisiblePart(page));
            return;
        }
        // Encima de un texto, una imagen o un objeto, lo de la página entera va en un submenú.
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuGroup(T("Página"), [.. PageItems(() => page.PageIndex, _session, null, () => VisiblePart(page))]));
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
            row.Children.Add(FormatControls.Toggle(FormatControls.Letter("N", bold: true), T("Negrita"), spec.Bold, v => Set(spec with { Bold = v })));
            row.Children.Add(FormatControls.Toggle(FormatControls.Letter("K", italic: true), T("Cursiva"), spec.Italic, v => Set(spec with { Italic = v })));
            if (spec.Kind is OverlayKind.Text or OverlayKind.Callout)
            {
                row.Children.Add(FormatControls.Toggle(FormatControls.Letter("S", decoration: TextDecorations.Underline), T("Subrayado"), spec.Underlined, v => Set(spec with { Underlined = v })));
                panel.Children.Add(FormatControls.Row(T("Tamaño"), FormatControls.Number(spec.Size, 4, 300, 1, "0.#", T("En puntos"), v => Set(spec with { Size = v }))));
                var align = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                var buttons = new List<Avalonia.Controls.Primitives.ToggleButton>();
                foreach (var (value, icon, tip) in new[] { (TextAlign.Left, Icons.AlignLeft, T("A la izquierda")), (TextAlign.Center, Icons.AlignCenter, T("Centrado")), (TextAlign.Right, Icons.AlignRight, T("A la derecha")) })
                {
                    var button = FormatControls.Toggle(Icons.Make(icon, 16), tip, spec.Align == value, _ => { });
                    button.Click += (_, _) => { foreach (var b in buttons) b.IsChecked = ReferenceEquals(b, button); Set(spec with { Align = value }); };
                    buttons.Add(button);
                    align.Children.Add(button);
                }
                if (spec.Kind == OverlayKind.Text)
                {
                    Button Act(Control look, string tip, Func<Written, Written> change)
                    {
                        Button button = FormatControls.Press(look, tip);
                        button.Click += (_, _) =>
                        {
                            if (_textEditor?.Box is { } box) { WriteIn(box, change(new(box.Text ?? "", box.SelectionStart, box.SelectionEnd))); BackToWriting(); }
                            else Set(spec with { Text = change(new(spec.Text, 0, spec.Text.Length)).Text });
                        };
                        return button;
                    }
                    if (_textEditor is not null || spec.Text.Length > 0)
                    {
                        align.Children.Add(Act(Icons.Make(Icons.Bullets, 16), T("Viñetas"), w => TextMarks.Listed(w, false)));
                        align.Children.Add(Act(Icons.Make(Icons.Numbers, 16), T("Numeración"), w => TextMarks.Listed(w, true)));
                    }
                    if (_textEditor is not null)
                    {
                        row.Children.Add(Act(FormatControls.Letter("x²"), T("Superíndice: lo seleccionado, más pequeño y arriba"), w => TextMarks.Raised(w, true)));
                        row.Children.Add(Act(FormatControls.Letter("x₂"), T("Subíndice: lo seleccionado, más pequeño y abajo"), w => TextMarks.Raised(w, false)));
                    }
                }
                panel.Children.Add(row);
                panel.Children.Add(align);
                if (spec.Kind == OverlayKind.Text)
                    panel.Children.Add(FormatControls.Row(T("Interlineado"), FormatControls.Number(spec.Leading ?? 1, 0.5, 4, 0.1, "0.##", T("1 es el normal"), v => Set(spec with { Leading = Math.Abs(v - 1) < 0.005 ? null : v }))));
            }
            else panel.Children.Add(row);
        }
        if (spec.Kind == OverlayKind.Number) NumberFields(panel, spec, change => Set(change(spec)));
        if (spec.IsMeasure) MeasureFields(panel, spec, change => Set(change(spec)));
        if (spec.Kind == OverlayKind.Count) panel.Children.Add(FormatControls.Row(T("Marca"), SymbolPicker(spec, kind => Set(spec with { Symbol = kind }))));
        if (spec.IsMeasure)
            panel.Children.Add(FormatControls.Row(spec.Kind == OverlayKind.Count ? T("Tamaño") : T("Letra del rótulo"), FormatControls.Number(spec.Size, 4, 300, 1, "0.#", T("En puntos"), v => Set(spec with { Size = v }))));
        if (spec.Kind is not (OverlayKind.Image or OverlayKind.Seal))
            panel.Children.Add(FormatControls.Row(T("Color"), FormatControls.ColorButton(spec.Color, false, T("Color"), c => Set(spec with { Color = c ?? spec.Color }))));
        if (spec.Kind is OverlayKind.Text or OverlayKind.Rectangle or OverlayKind.Ellipse or OverlayKind.Polygon or OverlayKind.Cloud or OverlayKind.Callout or OverlayKind.Area or OverlayKind.Circle or OverlayKind.Number)
            panel.Children.Add(FormatControls.Row(T("Fondo"), FormatControls.ColorButton(spec.Fill, true, T("Color de fondo"), c => Set(spec with { Fill = c }))));
        if (spec.Kind is OverlayKind.Rectangle or OverlayKind.Ellipse or OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Ink or OverlayKind.Polygon or OverlayKind.PolyLine or OverlayKind.Cloud or OverlayKind.Callout or OverlayKind.Number || spec.IsMeasure)
            panel.Children.Add(FormatControls.Row(T("Grosor"), FormatControls.Number(spec.Stroke, 0.25, 40, 0.5, "0.##", T("En puntos"), v => Set(spec with { Stroke = v }))));
        StrokeControls(panel, spec, _placing is null, change => Set(change(spec)));
        if (spec.Kind is not (OverlayKind.Note or OverlayKind.Image or OverlayKind.Signature))
            panel.Children.Add(FormatControls.Row(T("Opacidad (%)"), FormatControls.Number(Math.Round(spec.Opacity * 100), 5, 100, 5, "0", T("100 % tapa lo de debajo"), v => Set(spec with { Opacity = v / 100 }))));
    }

    private TextBox? _noteBox;
    private void FocusNote() => Dispatcher.UIThread.Post(() => _noteBox?.Focus(), DispatcherPriority.Background);

    private void BuildObjectPanel(StackPanel panel, Picked picked)
    {
        _noteBox = null;
        if (picked.Field is not null) { BuildFieldPanel(panel, picked.Field); return; }
        if (picked.Image is { Kind: PageObjectKind.Path } path) BuildPathPanel(panel, path);
        else if (picked.Image is not null)
        {
            panel.Children.Add(Heading(T("Imagen de la página")));
            panel.Children.Add(Muted(T("Arrástrala para moverla o usa los tiradores para cambiar su tamaño. Con Mayúsculas se deforma.")));
            panel.Children.Add(TurnRow());
        }
        else if (picked.Overlay is { } item)
        {
            panel.Children.Add(Heading(item.Label));
            if (item.Spec is { } spec)
            {
                if (spec.Kind == OverlayKind.Text)
                {
                    var edit = WideButton(Icons.EditText, T("Editar el texto"), () => EditOverlayText(picked.Page, item));
                    panel.Children.Add(edit);
                }
                if (spec.Kind is OverlayKind.Note or OverlayKind.Callout || spec.IsMarkup) AddNoteBox(panel, picked, item, spec);
                if (spec.IsMeasure) MeasureHeading(panel, picked.Page, item);
                if (spec.Kind == OverlayKind.Count) panel.Children.Add(WideButton(Icons.Count, T("Seguir contando"), () => _ = CountMoreAsync(picked.Page, item)));
                if (spec.Kind == OverlayKind.Area) panel.Children.Add(WideButton(Icons.Polygon, T("Restar un hueco"), () => _ = StartHoleAsync(item)));
                if (spec.IsMeasure) AddOtherScale(panel, item);
                if (spec.HasScale) AddScale(panel, picked.Page, item);
                if (item.Foreign) panel.Children.Add(Muted(T("Lo añadió otro programa: si cambias algo, se vuelve a dibujar con el estilo de este.")));
                if (!spec.Stretches) OverlayControls(panel, spec, next => _ = spec.IsMeasure ? RemeasureAsync(picked.Page, item, next) : RestyleAsync(picked.Page, item, next));
                ExactSize(panel, picked.Page, item);
                if (spec.Kind is OverlayKind.Image or OverlayKind.Signature) panel.Children.Add(TurnRow());
                if (spec.Kind == OverlayKind.Number)
                {
                    panel.Children.Add(WideButton(Icons.Number, T("Seguir numerando"), () => _ = ContinueNumbersAsync(spec)));
                    panel.Children.Add(WideButton(Icons.Numbers, T("Renumerar sin huecos"), () => _ = RenumberAsync(item)));
                }
                // Lo que más se repite de página en página; lo demás lo tiene en su menú.
                if (spec.Kind is OverlayKind.Stamp or OverlayKind.Image or OverlayKind.Signature && _session?.PageCount > 1) panel.Children.Add(WideButton(Icons.Pages, T("Repetir en otras páginas…"), () => _ = RepeatPickedAsync()));
                if (spec.Kind == OverlayKind.Signature)
                    panel.Children.Add(Muted(T("Al guardar, la firma queda fija en la página: nadie podrá moverla ni quitarla con un clic. Para que además acredite quién firma, usa «Firmar con certificado».")));
            }
            else
            {
                if (item.Contents.Length > 0) panel.Children.Add(new Label { Text = item.Contents, TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMain });
                panel.Children.Add(Muted(T("Lo añadió otro programa: se puede mover, fijar o borrar, pero no cambiar su aspecto.")));
            }
            if (item.Subtype == "FileAttachment") panel.Children.Add(WideButton(Icons.Download, T("Guardar el fichero…"), () => _ = SaveAttachedAsync(item)));
            if (item.Author.Length > 0 || item.Modified is not null)
                panel.Children.Add(Muted(string.Join(" · ", new[] { item.Author, item.Modified is { } at ? DayAndTime(at) : "" }.Where(x => x.Length > 0))));
            if (IsComment(item)) AddReplies(panel, picked, item);
            Button pin = WideButton(Icons.Pin, T("Fijar a la página"), () => _ = FixPickedAsync());
            ToolTip.SetTip(pin, HintBox(T("Fijar a la página"), T("Pasa a ser parte de la página, como si viniera impreso: ya no se puede mover ni quitar de un clic.")));
            ToolTip.SetPlacement(pin, PlacementMode.Left);
            panel.Children.Add(pin);
        }
        panel.Children.Add(WideButton(Icons.Trash, T("Eliminar"), () => _ = DeletePickedAsync()));
    }

    private void AddNoteBox(StackPanel panel, Picked picked, OverlayItem item, OverlaySpec spec)
    {
        var box = new TextBox { Text = spec.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxHeight = 260, PlaceholderText = T("Escribe un comentario") };
        _noteBox = box;
        string said = spec.Text;
        PanelBox.On(box, "comentario", () => (box.Text ?? "") != said, async () =>
        {
            string before = said;
            said = box.Text ?? "";
            if (!await RestyleAsync(picked.Page, item, spec with { Text = said })) said = before;
        });
        panel.Children.Add(box);
    }

    private Task<bool> _restyling = Task.FromResult(true);

    /// <summary>Un cambio de aspecto o de texto de algo añadido. De uno en uno: el segundo lleva también lo que cambió el primero.</summary>
    private Task<bool> RestyleAsync(PageView page, OverlayItem item, OverlaySpec next)
    {
        return _restyling = RunAsync(_restyling);

        async Task<bool> RunAsync(Task before)
        {
            await before;
            // Lo que se pide se pidió mirando la ficha de antes: de ella solo cuenta lo que cambia.
            if (item.Spec is { } was && _items.FirstOrDefault(i => i.PageIndex == item.PageIndex && i.Index == item.Index)?.Spec is { } latest && latest != was && SameShape(latest.Kind, next.Kind)) next = next.Onto(was, latest);
            return Restyled(page, item, next) is not { } r || await PutOverlayAsync(page, r.Box, r.Spec, null, r.Item, T("Cambiado."));
        }
    }

    /// <summary>Cómo queda un añadido con otro aspecto: su recuadro puede crecer o menguar.</summary>
    private (OverlayItem Item, Rect Box, OverlaySpec Spec)? Restyled(PageView page, OverlayItem item, OverlaySpec next)
    {
        // Varios cambios seguidos (color y luego grosor) van sobre la última versión del objeto.
        OverlayItem? now = _items.FirstOrDefault(i => i.PageIndex == item.PageIndex && i.Index == item.Index && SameShape(i.Spec?.Kind, next.Kind));
        if (now is null) return null;
        Rect rect = page.FromUser(now.Bounds);
        if (next.Kind == OverlayKind.Text)
        {
            double width = rect.Width / page.Scale;
            bool auto = Math.Abs(Overlays.Measure(now.Spec!).Width - width) < 1.5;
            var (w, h) = Overlays.Measure(next, auto ? null : width);
            rect = new Rect(rect.X, rect.Y, w * page.Scale, h * page.Scale);
        }
        else if (next.Kind == OverlayKind.Number && (next.Text, next.Size, next.Stroke, next.Family, next.Bold) != (now.Spec!.Text, now.Spec.Size, now.Spec.Stroke, now.Spec.Family, now.Spec.Bold))
        {
            var (w, h) = Overlays.NumberSize(next);
            rect = Around(rect.Center, new Size(w * page.Scale, h * page.Scale));
        }
        else if (next is { Kind: OverlayKind.Callout, Frame: not null, Strokes: not null }) (rect, next) = CalloutAgain(page, rect, next);
        else if ((next.IsVertices || next.IsMeasure || next.Kind == OverlayKind.Cloud) && now.Spec!.Strokes is [{ Length: >= 2 }, ..] && ShapeOf(now.Spec, rect) is var (points, holes, labelAt)) (rect, next) = ShapeBox(page, next, points, holes, labelAt);
        else if (next.IsLine && next.Strokes is [{ Length: >= 4 } s, ..])
            (rect, next) = LineBox(page, next, new Point(rect.X + s[0] * rect.Width, rect.Y + s[1] * rect.Height), new Point(rect.X + s[2] * rect.Width, rect.Y + s[3] * rect.Height));
        return (now, rect, next);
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

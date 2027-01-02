using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using KillerPdf.Engine.Documents;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Medir obra: la partida, el precio, la altura y la pendiente de una medida; mover sus puntos; restarle huecos y contar. Las cuentas las hace <see cref="Takeoff"/>.</summary>
public sealed partial class MainWindow
{
    // ───────────────────────── Lo que hereda la siguiente ─────────────────────────

    /// <summary>En qué unidad se está escribiendo la altura de lo que se va a medir: al acabar, la zona puede ir en otra.</summary>
    private string? _placingUnit;

    private OverlaySpec Carry(OverlaySpec spec)
    {
        if (!spec.IsMeasure || _tab is not { } tab) return spec;
        MeasureScale now = ScaleNow;
        _placingUnit = now.Unit;
        if (!tab.Carried.TryGetValue(spec.Kind, out OverlaySpec? last)) return spec;
        last = spec.HasScale ? last.Rescaled(now) : last;
        return spec with { Item = last.Item, Price = last.Price, Height = last.Height, Slope = last.Slope };
    }

    private void RememberLook(OverlaySpec spec)
    {
        _prefs.Remember(spec);
        if (spec.IsMeasure && _tab is { } tab) tab.Carried[spec.Kind] = new OverlaySpec { Kind = spec.Kind, Scale = spec.Scale ?? ScaleNow with { Unit = _placingUnit ?? ScaleNow.Unit }, Item = spec.Item, Price = spec.Price, Height = spec.Height, Slope = spec.Slope };
    }

    // ───────────────────────── Panel ─────────────────────────

    private Measured? MeasuredOf(OverlayItem item) => item.PageIndex < _pages.Count ? TakeoffList.Of(item, _pages[item.PageIndex].Geometry.Rotation) : null;

    /// <summary>Lo que mide, en grande; de dónde sale, y lo que cuesta.</summary>
    private void MeasureHeading(StackPanel panel, PageView page, OverlayItem item)
    {
        OverlaySpec spec = item.Spec!;
        Measured? measured = MeasuredOf(item);
        panel.Children.Add(new Label { Text = measured?.Main.ToString() ?? spec.Text, FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = Paleta.TextMain });
        foreach (string step in measured?.Takeoff?.Steps() ?? []) panel.Children.Add(Muted(step));
        if (spec.HasScale && Sides(page, spec, ShapeOf(spec, page.FromUser(item.Bounds)).Points) is { Length: > 0 } sides) panel.Children.Add(Muted(sides));
        if (measured is not null && Takeoff.Amount(measured.Main, spec.Price) is { } amount) panel.Children.Add(new Label { Text = T($"Importe: {amount.ToString("N2", Texts.Culture)}"), FontSize = 14, Foreground = Paleta.TextMain });
    }

    /// <summary>De una distancia, lo que avanza en cada sentido; de un perímetro o un área, lo que mide cada lado.</summary>
    private string Sides(PageView page, OverlaySpec spec, IReadOnlyList<Point> points)
    {
        MeasureScale scale = spec.Scale ?? ScaleAt(page, points[0]).Scale;
        string Say(double dips) => new Quantity(dips / page.Scale * scale.PerPoint, scale.Unit, scale.Decimals).ToString();
        if (spec.Kind == OverlayKind.Distance && points.Count > 1) return Reach(points[0], points[1], Say);
        if (spec.Kind is not (OverlayKind.Perimeter or OverlayKind.Area) || points.Count is < 3 or > 30) return "";
        int sides = spec.IsClosed ? points.Count : points.Count - 1;
        string each = string.Join(" · ", Enumerable.Range(0, sides).Select(i => Say(Point.Distance(points[i], points[(i + 1) % points.Count]))));
        return spec.Slope > 0 ? T($"Lados, en planta: {each}") : T($"Lados: {each}");
    }

    private static string Reach(Point a, Point b, Func<double, string> say)
    {
        // Hacia arriba, positivo: en la pantalla la Y va al revés.
        double angle = Math.Atan2(a.Y - b.Y, b.X - a.X) * 180 / Math.PI;
        return $"ΔX {say(Math.Abs(b.X - a.X))} · ΔY {say(Math.Abs(b.Y - a.Y))} · {new Quantity(angle < -0.05 ? angle + 360 : Math.Abs(angle), "°", 1)}";
    }

    private List<string> UsedParts() => [.. _items.Select(i => i.Spec?.Item?.Trim() ?? "").Where(p => p.Length > 0).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>La caja de la partida, con las ya usadas a mano. Avisa al salir de ella, con Intro o al elegir una.</summary>
    private Control PartBox(string now, Action<string> changed)
    {
        var box = new TextBox { Text = now, PlaceholderText = T("Sin partida"), MaxLength = 200, MinHeight = 30, FontSize = 13 };
        Avalonia.Automation.AutomationProperties.SetName(box, T("Partida"));
        void Say() { string next = (box.Text ?? "").Trim(); if (next == now) return; now = next; changed(next); }
        PanelBox.On(box, "partida", () => (box.Text ?? "").Trim() != now, Say);
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Say(); } };
        List<string> used = UsedParts();
        if (used.Count == 0) return box;
        Button more = ToolButton(Icons.Down, T("Las que ya hay en este documento"), () => { });
        more.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            // El guion bajo marca la tecla en un menú: doblado, se ve.
            foreach (string part in used.Take(60)) menu.Items.Add(Item(part.Replace("_", "__"), "", () => { box.Text = part; Say(); }));
            menu.Open(more);
        };
        return new DockPanel { Children = { Docked(more, Dock.Right), box } };
    }

    /// <summary>Los campos de una medida. Cada cambio se dice como una función: los demás controles del panel tienen su propia copia de la ficha, y así no se pisan.</summary>
    private void MeasureFields(StackPanel panel, OverlaySpec spec, Action<Func<OverlaySpec, OverlaySpec>> change)
    {
        if (spec.Kind == OverlayKind.Angle) return;
        string unit = spec.Scale?.Unit ?? (spec.HasScale ? _placingUnit ?? ScaleNow.Unit : "");
        panel.Children.Add(new Label { Text = T("Partida"), FontSize = 12.5, Foreground = Paleta.TextMain });
        panel.Children.Add(Muted(T("El grupo en el que se suma, como «Tabiques» o «Ventanas».")));
        panel.Children.Add(PartBox(spec.Item ?? "", part => change(s => s with { Item = part.Length > 0 ? part : null })));
        string per = spec.Kind == OverlayKind.Count ? T("ud") : unit + (spec.Kind is OverlayKind.Area or OverlayKind.Circle ? spec.Height > 0 ? "³" : "²" : spec.Height > 0 ? "²" : "");
        panel.Children.Add(FormatControls.Row(T($"Precio por {per}"), FormatControls.Optional(spec.Price, 1e9, 1, "0.######", T("El de la partida: cambia en todas sus medidas"), v => change(s => s with { Price = v }))));
        if (!spec.HasScale) return;
        bool flat = spec.Kind is OverlayKind.Area or OverlayKind.Circle;
        var slope = FormatControls.Optional(spec.Slope is > 0 and var p ? p : null, 1e4, 1, "0.##", T("En %, lo que sube por cada 100: un 30 % son 16,7°. Corrige lo que se ve en planta."), v => change(s => s with { Slope = v > 0 ? v : null }));
        panel.Children.Add(new Expander
        {
            Header = T("Más datos"), HorizontalAlignment = HorizontalAlignment.Stretch, IsExpanded = spec.Height > 0 || spec.Slope > 0,
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    FormatControls.Row(flat ? T($"Espesor o altura ({unit})") : T($"Altura ({unit})"), FormatControls.Optional(spec.Height is > 0 and var h ? h : null, 1e6, 0.1, "0.####", flat ? T("Con él, el área da un volumen") : T("Con ella, la longitud da la superficie de la pared"), v => change(s => s with { Height = v > 0 ? v : null }))),
                    FormatControls.Row(T("Pendiente (%)"), slope)
                }
            }
        });
    }

    private Task _remeasuring = Task.CompletedTask;

    /// <summary>Un cambio en el panel de una medida: la partida y el precio se apuntan en la ficha; lo demás la vuelve a dibujar. De uno en uno: el segundo
    /// trae también lo que cambió el primero, y se compara con lo que ya está puesto.</summary>
    private Task RemeasureAsync(PageView page, OverlayItem item, OverlaySpec next)
    {
        return _remeasuring = RunAsync(_remeasuring);

        async Task RunAsync(Task before)
        {
            await before;
            OverlayItem? Now() => _pages.Contains(page) ? _items.FirstOrDefault(i => i.PageIndex == item.PageIndex && i.Index == item.Index && i.Spec?.Kind == next.Kind) : null;
            if (Now() is not { Spec: { } was } now) return;
            string part = next.Item?.Trim() ?? "";
            bool priced = next.Price != was.Price;
            if (part != (was.Item?.Trim() ?? "") || priced)
            {
                // Al cambiar de partida el precio viene de ella: el que trae el panel es el de antes.
                bool entered = part != (was.Item?.Trim() ?? "");
                await BudgetAsync([now], part, next.Price, priced && !entered);
                if (Now() is not { Spec: { } after } again) return;
                (now, was) = (again, after);
            }
            OverlaySpec look = next with { Item = was.Item, Price = was.Price, Text = was.Text, Strokes = was.Strokes, Holes = was.Holes, LabelAt = was.LabelAt, Scale = was.Scale };
            if (look == was) return;
            await RestyleAsync(page, now, look.Height != was.Height || look.Slope != was.Slope ? look with { Text = "" } : look);
        }
    }

    /// <summary>Pone la partida y el precio. El precio es de la partida: se cambia en todas sus medidas de la misma unidad, y una medida que entra en una partida toma el suyo.</summary>
    private async Task BudgetAsync(IReadOnlyList<OverlayItem> items, string part, double? price, bool priced)
    {
        OverlayItem? Now(OverlayItem i) => _items.FirstOrDefault(o => o.PageIndex == i.PageIndex && o.Index == i.Index && o.Spec?.Kind == i.Spec?.Kind);
        List<OverlayItem> asked = [.. items.Select(Now).OfType<OverlayItem>()];
        if (asked.Count == 0) return;
        string? UnitOf(OverlayItem i) => MeasuredOf(i)?.Main.Unit;
        List<(OverlayItem Item, string? Unit)> same = part.Length == 0 ? [] : [.. _items.Where(i => i.Spec is { IsMeasure: true, Item: { } own } && own.Trim() == part && !asked.Contains(i)).Select(i => (i, UnitOf(i)))];
        var changes = new List<(OverlayItem Item, OverlaySpec Spec)>();
        int others = 0;
        foreach (OverlayItem item in asked)
        {
            OverlaySpec spec = item.Spec!;
            double? each = price;
            if (!priced && (spec.Item?.Trim() ?? "") != part)
            {
                string? unit = UnitOf(item);
                // De una partida a otra no se lleva el precio de la primera.
                each = same.FirstOrDefault(s => s.Unit == unit && s.Item.Spec!.Price is not null).Item?.Spec!.Price ?? (string.IsNullOrWhiteSpace(spec.Item) ? spec.Price : null);
            }
            changes.Add((item, spec with { Item = part.Length > 0 ? part : null, Price = each }));
        }
        if (priced)
        {
            HashSet<string?> units = [.. asked.Select(UnitOf)];
            foreach (var (other, unit) in same.Where(s => units.Contains(s.Unit) && s.Item.Spec!.Price != price)) { changes.Add((other, other.Spec! with { Price = price })); others++; }
        }
        changes.RemoveAll(c => c.Spec == c.Item.Spec);
        if (changes.Count == 0) return;
        PageView? where = _picked?.Page;
        OverlayItem? picked = _picked?.Overlay;
        string done = others > 0 ? T($"Precio cambiado en las {others + asked.Count} medidas de «{part}».") : part.Length > 0 ? T($"Partida: {part}") : T("Cambiado.");
        if (!await RunEditAsync(b => OverlayService.SetSpecs(b, changes), done)) return;
        foreach (var (item, spec) in changes) if (asked.Contains(item)) RememberLook(spec);
        if (picked is not null && where is not null && _pages.Contains(where)) RepickLike(where, picked);
    }

    // ───────────────────────── Puntos ─────────────────────────

    /// <summary>Un punto de una forma que se puede coger. <paramref name="Ring"/> es 0 en el contorno y 1, 2… en sus huecos; <paramref name="Middle"/>, la mitad de un lado: al cogerla nace un punto.</summary>
    private readonly record struct Grip(Point At, int Ring, int Index, bool Middle);
    private const int MostGrips = 400;
    /// <summary>El que se ha elegido con un clic: Supr lo quita a él y no la forma.</summary>
    private (int Ring, int Index)? _markedPoint;

    private static List<Grip> GripsOf(OverlaySpec? spec, Rect r)
    {
        if (spec is not { Kind: OverlayKind.Perimeter or OverlayKind.Area or OverlayKind.Angle or OverlayKind.Polygon or OverlayKind.PolyLine or OverlayKind.Count or OverlayKind.Circle, Strokes: [{ Length: >= 2 }, ..] }) return [];
        var (points, holes, _) = ShapeOf(spec, r);
        List<List<Point>> rings = [points, .. holes];
        if (rings.Sum(p => p.Count) > MostGrips) return [];
        // Un círculo se mueve entero; lo que se coge es su borde.
        if (spec.Kind == OverlayKind.Circle) return points.Count > 1 ? [new(points[1], 0, 1, false)] : [];
        List<Grip> all = [.. rings.SelectMany((p, ring) => p.Select((at, i) => new Grip(at, ring, i, false)))];
        if (spec.Kind is OverlayKind.Count or OverlayKind.Angle) return all;
        for (int ring = 0; ring < rings.Count; ring++)
            for (int i = 0; i < rings[ring].Count - (spec.IsClosed ? 0 : 1); i++)
                if (rings[ring][i] is var a && rings[ring][(i + 1) % rings[ring].Count] is var b && Point.Distance(a, b) > 28) all.Add(new((a + b) / 2, ring, i, true));
        return all;
    }

    /// <summary>La forma con ese punto en otro sitio. Si se coge la mitad de un lado, con un punto más.</summary>
    private static List<List<Point>> Moved(OverlaySpec spec, Rect r, Grip grip, Point to)
    {
        var (points, holes, _) = ShapeOf(spec, r);
        List<List<Point>> rings = [points, .. holes];
        if (grip.Middle) rings[grip.Ring].Insert(grip.Index + 1, to); else rings[grip.Ring][grip.Index] = to;
        return rings;
    }

    private void DragPoint(Drag drag, Point point)
    {
        if (_picked?.Overlay is not { Spec: { } spec } item) return;
        PageView page = drag.Page;
        Rect r = page.FromUser(item.Bounds);
        List<Grip> grips = GripsOf(spec, r);
        if (drag.Handle >= grips.Count) return;
        Grip grip = grips[drag.Handle];
        point = new Point(Math.Clamp(point.X, 0, page.Width), Math.Clamp(point.Y, 0, page.Height));
        List<List<Point>> rings = drag.Rings = Moved(spec, r, grip, point);
        IPen pen = PenOf(page, spec);
        page.Preview = c =>
        {
            if (spec.Kind == OverlayKind.Count) DrawMark(c, page, spec, point);
            else if (spec.Kind == OverlayKind.Circle) { double radius = Point.Distance(rings[0][0], point); c.DrawEllipse(null, pen, rings[0][0], radius, radius); }
            else
                foreach (List<Point> ring in rings)
                    for (int i = 0; i < ring.Count - (spec.IsClosed ? 0 : 1); i++) c.DrawLine(pen, ring[i], ring[(i + 1) % ring.Count]);
            c.DrawEllipse(Brushes.White, pen, point, 4, 4);
        };
        page.Redraw();
        if (spec.HasScale || spec.Kind == OverlayKind.Angle) SetStatus(LabelOf(page, spec with { Text = "" }, rings[0], rings.Count > 1 ? [.. rings.Skip(1)] : null));
    }

    /// <summary>Al soltar un punto. Si no se ha movido, queda elegido.</summary>
    private async Task DropPointAsync(Drag drag)
    {
        DropMagnet();
        if (_picked?.Overlay is not { Spec: { } spec } item) return;
        if (!drag.Moved || drag.Rings is not { } rings)
        {
            List<Grip> grips = GripsOf(spec, drag.Page.FromUser(item.Bounds));
            if (drag.Handle < grips.Count && grips[drag.Handle] is { Middle: false } grip && spec.Kind is not (OverlayKind.Circle or OverlayKind.Angle)) { _markedPoint = (grip.Ring, grip.Index); ShowPicked(); SetStatus(T("Punto elegido: Supr lo quita.")); }
            return;
        }
        await ApplyShapeAsync(drag.Page, item, rings, null);
    }

    private async Task RemovePointAsync(PageView page, OverlayItem item, int ring, int index)
    {
        _markedPoint = null;
        if (item.Spec is not { } spec) return;
        var (points, holes, _) = ShapeOf(spec, page.FromUser(item.Bounds));
        List<List<Point>> rings = [points, .. holes];
        if (ring >= rings.Count || index >= rings[ring].Count) return;
        int least = ring > 0 ? 3 : spec.LeastPoints;
        if (rings[ring].Count <= least) { ShowPicked(); SetStatus(ring > 0 ? T("Un hueco necesita tres puntos. Para quitarlo entero, clic derecho en él.") : T($"Hacen falta al menos {least} puntos."), Paleta.Warn); return; }
        rings[ring].RemoveAt(index);
        await ApplyShapeAsync(page, item, rings, T("Punto quitado."));
    }

    /// <summary>Vuelve a dibujar una forma con otros puntos, y la mide otra vez.</summary>
    private async Task ApplyShapeAsync(PageView page, OverlayItem item, IReadOnlyList<List<Point>> rings, string? done)
    {
        OverlaySpec spec = item.Spec!;
        Point? label = ShapeOf(spec, page.FromUser(item.Bounds)).LabelAt;
        List<IReadOnlyList<Point>> holes = [.. rings.Skip(1)];
        if (holes.Any(h => !Overlaps(page, rings[0], h)))
        {
            page.Preview = null;
            ShowPicked();
            SetStatus(T("El hueco se quedaría fuera del área: no se ha cambiado."), Paleta.Bad);
            return;
        }
        (Rect box, OverlaySpec made) = ShapeBox(page, spec.IsMeasure ? spec with { Text = "" } : spec, rings[0], holes, label);
        await PutOverlayAsync(page, box, made, null, item, made.IsMeasure ? $"{item.Label}: {made.Text}" : done ?? T("Cambiado."));
    }

    private static bool Overlaps(PageView page, IReadOnlyList<Point> outline, IReadOnlyList<Point> hole)
    {
        (double, double)[] InPoints(IReadOnlyList<Point> of) => [.. of.Select(p => (p.X / page.Scale, p.Y / page.Scale))];
        // Con demasiados puntos no se sabe, y entonces tampoco se podría contar.
        return Takeoff.Covered(InPoints(outline), [InPoints(hole)]) is > 1e-3;
    }

    // ───────────────────────── Rótulo ─────────────────────────

    /// <summary>Dónde está el rótulo de una medida, en la página.</summary>
    private Rect? LabelRect(PageView page, OverlayItem item)
    {
        if (item.Spec is not { IsMeasure: true, Text.Length: > 0 } spec) return null;
        double s = page.Scale;
        var (points, holes, put) = ShapeOf(spec, page.FromUser(item.Bounds));
        if (points.Count < Math.Min(2, spec.LeastPoints)) return null;
        var (w, h) = Overlays.Measure(spec with { Kind = OverlayKind.Text });
        (double X, double Y)[] InPoints(IReadOnlyList<Point> of) => [.. of.Select(p => (p.X / s, p.Y / s))];
        Point at = put ?? (OverlayService.LabelSpot(spec, InPoints(points), [.. holes.Select(InPoints)], w, h) is var (x, y) ? new Point(x * s, y * s) : default);
        return Around(at, new Size(w * s, h * s));
    }

    private async Task MoveLabelAsync(PageView page, OverlayItem item, Point? to)
    {
        var (points, holes, _) = ShapeOf(item.Spec!, page.FromUser(item.Bounds));
        (Rect box, OverlaySpec made) = ShapeBox(page, item.Spec!, points, holes, to);
        await PutOverlayAsync(page, box, made, null, item, to is null ? T("El rótulo, en su sitio.") : T("Rótulo movido."));
    }

    // ───────────────────────── Huecos ─────────────────────────

    /// <summary>El área a la que se le está marcando un hueco.</summary>
    private OverlayItem? _holeOf;

    private async Task StartHoleAsync(OverlayItem item)
    {
        await PlaceAsync(OverlayKind.Area, item.Spec! with { Text = "", Holes = null, LabelAt = null, Height = null, Item = null, Price = null });
        if (_placing != OverlayKind.Area) return;
        _holeOf = item;
        UpdatePanel();
        SetStatus(T("Un clic en cada punto del hueco; doble clic para acabar. Retroceso quita el último."));
    }

    private async Task AddHoleAsync(PageView page, OverlayItem area, List<Point> hole)
    {
        OverlayItem? now = _items.FirstOrDefault(i => i.PageIndex == area.PageIndex && i.Index == area.Index && i.Spec?.Kind == OverlayKind.Area);
        if (now is null) return;
        Pick(page, now);
        var (points, holes, _) = ShapeOf(now.Spec!, page.FromUser(now.Bounds));
        if (page.PageIndex != area.PageIndex || !Overlaps(page, points, hole)) { SetStatus(T("El hueco cae fuera del área: no se ha restado."), Paleta.Bad); return; }
        if (holes.Count >= 500 || points.Count + holes.Sum(h => h.Count) + hole.Count > Takeoff.MostPoints) { SetStatus(T("Esta área ya tiene demasiados huecos."), Paleta.Bad); return; }
        await ApplyShapeAsync(page, now, [points, .. holes, hole], null);
    }

    /// <summary>Quita el hueco que hay bajo el puntero o, sin decir cuál, todos.</summary>
    private async Task RemoveHolesAsync(PageView page, OverlayItem item, int? which)
    {
        var (points, holes, _) = ShapeOf(item.Spec!, page.FromUser(item.Bounds));
        if (which is { } one && one < holes.Count) holes.RemoveAt(one); else holes.Clear();
        await ApplyShapeAsync(page, item, [points, .. holes], null);
    }

    /// <summary>En qué hueco del área se ha pulsado, o -1.</summary>
    private static int HoleAt(PageView page, OverlayItem item, Point point) =>
        item.Spec is { Kind: OverlayKind.Area, Holes: not null } spec ? ShapeOf(spec, page.FromUser(item.Bounds)).Holes.FindIndex(h => Inside(h, point)) : -1;

    private bool OnLabel(PageView page, OverlayItem item, Point point) => LabelRect(page, item) is { } label && label.Contains(point);

    /// <summary>El puntero está en la superficie de la forma, en su borde o en uno de sus símbolos.</summary>
    private static bool OnShape(PageView page, OverlayItem item, Rect r, Point point)
    {
        OverlaySpec spec = item.Spec!;
        var (points, holes, _) = ShapeOf(spec, r);
        double reach = 7 + spec.Stroke * page.Scale / 2;
        if (spec.Kind == OverlayKind.Count) return points.Any(p => Point.Distance(p, point) <= Math.Max(7, spec.Size * page.Scale * 0.6));
        if (spec.Kind == OverlayKind.Circle) return points.Count > 1 && Point.Distance(points[0], point) <= Point.Distance(points[0], points[1]) + reach;
        bool Edge(double[] ring) => NearStroke([.. ring, ring[0], ring[1]], r, point, reach);
        return spec.Strokes!.Concat(spec.Holes ?? []).Any(Edge) || Inside(points, point) && !holes.Any(h => Inside(h, point));
    }

    /// <summary>Lo propio de una forma en su menú: el punto, el hueco o el rótulo que hay debajo del puntero.</summary>
    private void ShapeItems(ContextMenu menu, PageView page, OverlayItem item, Point point)
    {
        if (item.Spec is not { } spec || _session is not { CanModify: true }) return;
        int before = menu.Items.Count;
        List<Grip> grips = GripsOf(spec, page.FromUser(item.Bounds));
        if (spec.Kind is not (OverlayKind.Circle or OverlayKind.Angle) && grips.FindIndex(g => !g.Middle && Point.Distance(g.At, point) <= 8) is >= 0 and var at)
            menu.Items.Add(Item(T("Quitar este punto"), "Delete", () => _ = RemovePointAsync(page, item, grips[at].Ring, grips[at].Index)));
        if (spec.Kind == OverlayKind.Count) menu.Items.Add(Item(T("Seguir contando"), "", () => _ = CountMoreAsync(page, item)));
        if (HoleAt(page, item, point) is >= 0 and var hole) menu.Items.Add(Item(T("Quitar este hueco"), "", () => _ = RemoveHolesAsync(page, item, hole)));
        if (spec.Kind == OverlayKind.Area) menu.Items.Add(Item(T("Restar un hueco"), "", () => _ = StartHoleAsync(item)));
        if (spec.Holes is { Length: > 1 }) menu.Items.Add(Item(T("Quitar todos los huecos"), "", () => _ = RemoveHolesAsync(page, item, null)));
        if (spec.LabelAt is not null) menu.Items.Add(Item(T("Devolver el rótulo a su sitio"), "", () => _ = MoveLabelAsync(page, item, null)));
        if (menu.Items.Count > before) menu.Items.Add(new Separator());
    }

    private static bool Inside(IReadOnlyList<Point> ring, Point p)
    {
        bool inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            if (ring[i].Y > p.Y != ring[j].Y > p.Y && p.X < (ring[j].X - ring[i].X) * (p.Y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X) inside = !inside;
        return inside;
    }

    // ───────────────────────── Contar ─────────────────────────

    /// <summary>Lo contado en una página: sus puntos, en puntos del PDF, y su sitio en el documento cuando ya está en él.</summary>
    private sealed class Counted
    {
        public List<Point> Points = [];
        public OverlayItem? Item;
        public bool Dirty;
        /// <summary>De qué documento es: con otro delante, no se escribe en él.</summary>
        public DocumentSession? Owner;
    }

    /// <summary>Los de esta vez, por página: al volver a una se sigue con el suyo.</summary>
    private readonly Dictionary<int, Counted> _counts = [];
    private Task<bool> _countSaving = Task.FromResult(true);
    private bool _counting => _placing == OverlayKind.Count;
    /// <summary>Hay algo contado que aún no está en el documento.</summary>
    private bool CountPending => _counting && _counts.Values.Any(c => c.Dirty) || !_countSaving.IsCompleted;

    private async Task CountMoreAsync(PageView page, OverlayItem item)
    {
        await PlaceAsync(OverlayKind.Count, item.Spec! with { Text = "" });
        if (!_counting || !_pages.Contains(page)) return;
        List<Point> points = ShapeOf(item.Spec!, page.FromUser(item.Bounds)).Points;
        _counts[page.PageIndex] = new Counted { Owner = _session, Item = item, Points = [.. points.Select(p => p / page.Scale)] };
        StartDrawing(page, points, points[^1]);
        ShowVertices();
    }

    /// <summary>Un clic, uno más. Encima de uno ya puesto, lo quita. En otra página empieza otro recuento, con el mismo aspecto y la misma partida.</summary>
    private void AddCounted(PageView page, Point point, int clicks)
    {
        // El segundo clic de un doble clic no cuenta otro en el mismo sitio.
        if (clicks > 1 && _vertices is { } same && same.Page == page && same.Points.Count > 0 && Point.Distance(same.Points[^1], point) < 6) return;
        if (_vertices?.Page != page)
        {
            _ = SaveCount();
            CancelVertices();
            if (!_counts.TryGetValue(page.PageIndex, out Counted? before)) _counts[page.PageIndex] = before = new Counted { Owner = _session };
            StartDrawing(page, [.. before.Points.Select(p => p * page.Scale)], point);
        }
        List<Point> points = _vertices!.Value.Points;
        int on = points.FindLastIndex(p => Point.Distance(p, point) < Math.Max(4, _placingSpec!.Size * page.Scale * 0.35));
        if (on >= 0) points.RemoveAt(on);
        else if (points.Count >= OverlaySpec.MostSymbols) { SetStatus(T("No caben más en un recuento: acaba este y empieza otro."), Paleta.Warn); return; }
        else points.Add(point);
        CountChanged();
        // Lo quitado sigue dibujado en la página hasta que se guarda.
        if (on >= 0 && _counts[page.PageIndex].Item is not null) _ = SaveCount();
    }

    private void CountChanged()
    {
        if (!_counting || _vertices is not { } drawn || !_counts.TryGetValue(drawn.Page.PageIndex, out Counted? count)) return;
        count.Points = [.. drawn.Points.Select(p => p / drawn.Page.Scale)];
        count.Dirty = true;
        ShowVertices();
    }

    /// <summary>Pasa al documento lo contado hasta ahora. Se sigue contando en el mismo. De uno en uno: el segundo tiene que encontrar ya puesto el primero.</summary>
    private Task<bool> SaveCount()
    {
        if (_placingSpec is { Kind: OverlayKind.Count } look)
            foreach (var (index, count) in _counts)
                if (count.Dirty && _pages.ElementAtOrDefault(index) is { } page) _countSaving = SaveAsync(_countSaving, page, count, look);
        return _countSaving;

        async Task<bool> SaveAsync(Task<bool> before, PageView page, Counted count, OverlaySpec look)
        {
            await before;
            if (!count.Dirty || count.Owner != _session || !_pages.Contains(page)) return true;
            count.Dirty = false;
            OverlayItem? item = count.Item is { } old ? _items.FirstOrDefault(i => i.PageIndex == old.PageIndex && i.Index == old.Index && i.Spec?.Kind == OverlayKind.Count) : null;
            if (count.Points.Count == 0)
            {
                if (item is null) return true;
                count.Item = null;
                return await RunEditAsync(b => OverlayService.Delete(b, [item]), T("Recuento vacío: se ha quitado."));
            }
            Point? label = item?.Spec is { LabelAt: not null } placed ? ShapeOf(placed, page.FromUser(item.Bounds)).LabelAt : null;
            (Rect box, OverlaySpec made) = ShapeBox(page, look with { Text = "" }, [.. count.Points.Select(p => p * page.Scale)], null, label);
            if (!await PutOverlayAsync(page, box, made, null, item, T($"Recuento: {made.Text}"), keepPlacing: true)) { count.Dirty = true; return false; }
            count.Item = item is null ? _items.Where(i => i.PageIndex == page.PageIndex).MaxBy(i => i.Index) : _items.FirstOrDefault(i => i.PageIndex == item.PageIndex && i.Index == item.Index);
            return true;
        }
    }

    /// <summary>Esc, Intro o «Terminar»: se guarda y queda elegido.</summary>
    private async Task EndCountAsync()
    {
        PageView? page = _vertices?.Page;
        Counted? count = page is null ? null : _counts.GetValueOrDefault(page.PageIndex);
        bool saved = await SaveCount();
        if (!_counting) return;
        StopPlacing();
        if (count?.Item is { } made && page is not null && _pages.Contains(page)) { RepickLike(page, made); if (saved) SetStatus(T($"Recuento: {made.Spec!.Text}"), Paleta.Good); }
        else SetStatus("");
    }

    /// <summary>Una marca de un recuento, antes de estar en la página.</summary>
    private static void DrawMark(DrawingContext c, PageView page, OverlaySpec spec, Point at)
    {
        double w = spec.Size * page.Scale, x = at.X - w / 2, y = at.Y - w / 2;
        IBrush ink = BrushOf(spec.Color, spec.Opacity);
        IPen line = new Pen(ink, Math.Max(1, w * 0.14), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        switch (spec.Symbol ?? OverlayKind.Dot)
        {
            case OverlayKind.Check: c.DrawLine(line, new(x + w * 0.14, y + w * 0.52), new(x + w * 0.40, y + w * 0.82)); c.DrawLine(line, new(x + w * 0.40, y + w * 0.82), new(x + w * 0.86, y + w * 0.16)); break;
            case OverlayKind.Cross: c.DrawLine(line, new(x + w * 0.16, y + w * 0.16), new(x + w * 0.84, y + w * 0.84)); c.DrawLine(line, new(x + w * 0.16, y + w * 0.84), new(x + w * 0.84, y + w * 0.16)); break;
            case OverlayKind.Rectangle: c.DrawRectangle(null, PenOf(page, spec), new Rect(x + w * 0.1, y + w * 0.1, w * 0.8, w * 0.8)); break;
            case OverlayKind.Ellipse: c.DrawEllipse(null, PenOf(page, spec), at, w * 0.4, w * 0.4); break;
            default: c.DrawEllipse(ink, null, at, w * 0.36, w * 0.36); break;
        }
    }

    private static string SymbolName(OverlayKind kind) => kind switch { OverlayKind.Check => T("Visto"), OverlayKind.Cross => T("Cruz"), OverlayKind.Rectangle => T("Cuadro"), OverlayKind.Ellipse => T("Aro"), _ => T("Punto") };

    private static Control SymbolPicker(OverlaySpec spec, Action<OverlayKind> changed)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var buttons = new List<Avalonia.Controls.Primitives.ToggleButton>();
        foreach (OverlayKind kind in OverlaySpec.Symbols)
        {
            string icon = kind switch { OverlayKind.Check => Icons.Check, OverlayKind.Cross => Icons.Cross, OverlayKind.Rectangle => Icons.Rectangle, OverlayKind.Ellipse => Icons.Ellipse, _ => Icons.Dot };
            var button = FormatControls.Toggle(Icons.Make(icon, 16), SymbolName(kind), (spec.Symbol ?? OverlayKind.Dot) == kind, _ => { });
            button.Click += (_, _) => { foreach (var b in buttons) b.IsChecked = ReferenceEquals(b, button); changed(kind); };
            buttons.Add(button);
            row.Children.Add(button);
        }
        return row;
    }

    // ───────────────────────── Lista de medidas ─────────────────────────

    private static bool IsMeasured(OverlayItem item) => item.Spec is { IsMeasure: true } || item.Spec is null && item.Subtype is "Line" or "Polygon" or "PolyLine" && TakeoffList.Of(item, 0) is not null;

    private void ShowMeasures()
    {
        if (_session is null) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!_items.Any(IsMeasured)) { SetStatus(T("Este PDF no tiene medidas. Se ponen en Comentar › Medir.")); return; }
        ShowSide(Side.Measures);
    }

    private sealed record MeasureRow(MeasuredGroup Group, Measured? One);
    private ListBox? _measureList;
    private int _measureBuild;

    /// <summary>Por partidas, con su total y su importe; debajo de cada una, sus medidas. Con Mayúsculas o Ctrl se eligen varias para ponerles la partida.</summary>
    private async Task BuildMeasuresAsync()
    {
        int build = ++_measureBuild;
        IReadOnlyList<Measured> all = await ReadMeasuresAsync();
        // Entretanto se ha podido rehacer el panel o pasar a otro.
        if (build != _measureBuild || _side != Side.Measures) return;
        IReadOnlyList<MeasuredGroup> groups = TakeoffList.Groups(all);
        List<Measured> angles = [.. all.Where(m => m.Main.Unit == "°")];
        const int MostRows = 5000;
        List<MeasureRow> rows = [.. groups.SelectMany(g => g.All.Select(m => new MeasureRow(g, m)).Prepend(new MeasureRow(g, null)))];
        if (angles.Count > 0) { var g = new MeasuredGroup("", T("Ángulos"), new Quantity(angles.Count, T("ud"), 0), null, angles); rows.Add(new MeasureRow(g, null)); rows.AddRange(angles.Select(m => new MeasureRow(g, m))); }
        bool canChange = _session is { CanModify: true };
        ListBox list = _measureList = new ListBox { Background = Brushes.Transparent, SelectionMode = SelectionMode.Multiple, ItemsSource = rows.Take(MostRows).ToList(), ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<MeasureRow>((row, _) => row is null ? null : MeasureCard(row)) };
        list.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x)) { Setters = { new Avalonia.Styling.Setter(PaddingProperty, new Thickness(12, 5)) } });
        var chosen = new StackPanel { Spacing = 6, IsVisible = false };
        list.SelectionChanged += (_, _) =>
        {
            List<Measured> some = Chosen();
            chosen.Children.Clear();
            chosen.IsVisible = some.Count > 1;
            if (some.Count == 1 && list.SelectedItems?.Count == 1 && list.SelectedItem is MeasureRow { One: { } only }) GoToItem(only.Item);
            if (some.Count < 2) return;
            chosen.Children.Add(new Label { Text = T($"{some.Count} elegidas: {TakeoffList.SumText(some)}"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMain });
            List<OverlayItem> own = [.. some.Where(m => m.Item.Spec is { IsMeasure: true }).Select(m => m.Item)];
            if (!canChange || own.Count == 0) return;
            string common = own.Select(i => i.Spec!.Item?.Trim() ?? "").Distinct().ToList() is [var same] ? same : "";
            chosen.Children.Add(FormatControls.Row(T("Partida"), PartBox(common, part => _ = BudgetAsync(own, part, null, priced: false))));
        };
        List<Measured> Chosen() => [.. (list.SelectedItems ?? new List<object>()).OfType<MeasureRow>().SelectMany(r => r.One is { } one ? [one] : r.Group.All).Distinct()];
        decimal total = groups.Sum(g => g.Amount ?? 0);
        var top = new StackPanel { Spacing = 6, Margin = new Thickness(10, 2, 10, 8) };
        top.Children.Add(new Label { Text = Plural(all.Count, T("medida"), T("medidas")) + (groups.Any(g => g.Amount is not null) ? " · " + T($"Importe: {total.ToString("N2", Texts.Culture)}") : ""), FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMuted });
        if (rows.Count > MostRows) top.Children.Add(Muted(T($"Se enseñan las {MostRows} primeras. En el Excel van todas.")));
        top.Children.Add(WideButton(Icons.Download, T("Exportar a Excel…"), () => _ = ExportMeasuresAsync()));
        top.Children.Add(chosen);
        _sideContent.Children.Clear();
        _sideContent.Children.Add(Docked(top, Dock.Top));
        _sideContent.Children.Add(list);
    }

    private static Control MeasureCard(MeasureRow row)
    {
        var (group, one) = row;
        string left = one is null ? group.Name : T($"{one.Item.Label} · pág. {one.Item.PageIndex + 1}");
        string right = one is null ? group.Total.ToString() : one.Main.ToString();
        var value = new Label { Text = right, FontSize = 12.5, FontWeight = one is null ? FontWeight.SemiBold : FontWeight.Normal, Foreground = Paleta.TextMain, Margin = new Thickness(8, 0, 0, 0) };
        var name = new Label { Text = left, FontSize = 12.5, FontWeight = one is null ? FontWeight.SemiBold : FontWeight.Normal, Foreground = one is null ? Paleta.TextMain : Paleta.TextMuted, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(one is null ? 0 : 10, 0, 0, 0) };
        var line = new DockPanel { Children = { Docked(value, Dock.Right), name } };
        if (one is not null || group.Amount is not { } amount) return line;
        return new StackPanel { Children = { line, new Label { Text = T($"{group.Price!.Value.ToString("#,##0.00####", Texts.Culture)} cada {group.Total.Unit} · {amount.ToString("N2", Texts.Culture)}"), FontSize = 11.5, Foreground = Paleta.TextMuted } } };
    }

    /// <summary>De varias cosas elegidas en la página, lo que suman sus medidas, y su partida.</summary>
    private void AddGroupMeasures(StackPanel panel)
    {
        List<Measured> some = [.. _group.Where(p => p.Overlay is not null).Select(p => MeasuredOf(p.Overlay!)).OfType<Measured>()];
        if (some.Count < 2) return;
        if (TakeoffList.SumText(some) is { Length: > 0 } sum) panel.Children.Add(new Label { Text = T($"Suman {sum}"), FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMain });
        List<OverlayItem> own = [.. some.Where(m => m.Item.Spec is { IsMeasure: true }).Select(m => m.Item)];
        if (own.Count == 0) return;
        string common = own.Select(i => i.Spec!.Item?.Trim() ?? "").Distinct().ToList() is [var same] ? same : "";
        panel.Children.Add(FormatControls.Row(T("Partida"), PartBox(common, part => _ = BudgetAsync(own, part, null, priced: false))));
    }
}

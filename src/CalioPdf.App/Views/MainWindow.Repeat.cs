using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Repetir marcas: «Mis herramientas», la misma marca en otras páginas, las numeradas, los grupos, cómo va el trazo y el tamaño exacto.</summary>
public sealed partial class MainWindow
{
    // ───────────────────────── Trazo ─────────────────────────

    private static ComboBox Choice(string name, int now, Action<int> changed, params string[] all)
    {
        var box = new ComboBox { ItemsSource = all, SelectedIndex = now, Width = 142, MinHeight = 30, FontSize = 13 };
        Avalonia.Automation.AutomationProperties.SetName(box, name);
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) changed(box.SelectedIndex); };
        return box;
    }

    /// <summary>Un texto corto. Avisa al salir del cuadro o con Intro.</summary>
    private static TextBox Entry(string name, string text, int most, Action<string> changed)
    {
        var box = new TextBox { Text = text, MaxLength = most, Width = 142, MinHeight = 30, FontSize = 13 };
        Avalonia.Automation.AutomationProperties.SetName(box, name);
        string last = text;
        void Fire() { if ((box.Text ?? "") == last) return; changed(last = box.Text ?? ""); }
        PanelBox.On(box, name, () => (box.Text ?? "") != last, Fire);
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Fire(); } };
        return box;
    }

    /// <param name="placed">Ya está en la página: se le puede cambiar la clase.</param>
    private static void StrokeControls(StackPanel panel, OverlaySpec spec, bool placed, Action<Func<OverlaySpec, OverlaySpec>> set)
    {
        void Row(string name, int now, Action<int> changed, params string[] all) => panel.Children.Add(FormatControls.Row(name, Choice(name, now, changed, all)));
        if (spec.HasDash) Row(T("Trazo"), spec.Dash is { } dash ? (int)dash + 1 : 0, v => set(s => s with { Dash = v == 0 ? null : (LineDash)(v - 1) }), T("Seguido"), T("Guiones"), T("Puntos"), T("Raya y punto"));
        if (spec.HasEnds)
        {
            string[] ends = [T("Nada"), T("Flecha"), T("Flecha abierta"), T("Punto"), T("Barra")];
            Row(T("Empieza en"), (int)spec.Ends.Tail, v => set(s => s with { Tail = v == 0 ? null : (LineEnd)v }), ends);
            Row(T("Acaba en"), (int)spec.Ends.Head, v => set(s => s with { Head = (LineEnd)v }), ends);
        }
        if (spec.HasHatch) Row(T("Rayado"), spec.Hatch is { } hatch ? (int)hatch + 1 : 0, v => set(s => s with { Hatch = v == 0 ? null : (Hatching)(v - 1) }), T("Ninguno"), T("Hacia arriba"), T("Hacia abajo"), T("Cruzado"), T("Horizontal"), T("Vertical"));
        if (!placed || spec.Kind is not (OverlayKind.Polygon or OverlayKind.Cloud)) return;
        var cloud = new CheckBox { Content = T("Borde de nube"), IsChecked = spec.Kind == OverlayKind.Cloud, FontSize = 13 };
        cloud.IsCheckedChanged += (_, _) => set(s => s with { Kind = cloud.IsChecked == true ? OverlayKind.Cloud : OverlayKind.Polygon });
        panel.Children.Add(cloud);
    }

    /// <summary>Un polígono y una nube son la misma forma con otro borde.</summary>
    private static bool SameShape(OverlayKind? a, OverlayKind b) => a == b || a is OverlayKind.Polygon or OverlayKind.Cloud && b is OverlayKind.Polygon or OverlayKind.Cloud;

    // ───────────────────────── Tamaño exacto ─────────────────────────

    /// <summary>El ancho, el alto o el largo, tecleados: en lo que mide de verdad, con la escala de su sitio.</summary>
    private void ExactSize(StackPanel panel, PageView page, OverlayItem item)
    {
        if (item.Spec is not { Kind: OverlayKind.Rectangle or OverlayKind.Ellipse or OverlayKind.Image or OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Distance or OverlayKind.Circle } spec) return;
        Rect rect = page.FromUser(item.Bounds);
        MeasureScale scale = spec.Scale ?? ScaleAt(page, rect.Center).Scale;
        double s = page.Scale, per = scale.PerPoint / s, step = Math.Pow(10, -scale.Decimals);
        void Field(string name, double now, double most, Action<double> to) =>
            panel.Children.Add(FormatControls.Row($"{name} ({scale.Unit})", FormatControls.Number(Math.Round(now * per, scale.Decimals), step, Math.Max(most * per, now * per + step), step * 10,
                "0." + new string('#', Math.Max(1, scale.Decimals)), T("Con la escala de la página"), v => to(v / per))));
        void Resize(Rect to) => _ = ReshapeAsync(new Picked(page, item, null), new Drag { Page = page, Mode = DragMode.Resize, From = rect, To = to });
        if (spec.Strokes is [{ Length: >= 4 }, ..] && (spec.IsLine || spec.Kind == OverlayKind.Circle))
        {
            var (points, _, labelAt) = ShapeOf(spec, rect);
            Point a = points[0], b = points[1];
            double length = Math.Max(0.01, Point.Distance(a, b));
            Field(spec.IsLine ? T("Largo") : T("Radio"), length, Math.Sqrt(page.Width * page.Width + page.Height * page.Height), v =>
            {
                Point end = a + (b - a) * (v / length);
                if (spec.IsLine)
                {
                    var drag = new Drag { Page = page, Mode = DragMode.Resize, From = rect, To = rect, HandleCount = 2 };
                    drag.Points.AddRange([a, end]);
                    _ = ReshapeAsync(new Picked(page, item, null), drag);
                    return;
                }
                var (box, made) = ShapeBox(page, spec with { Text = "" }, [a, end], null, labelAt);
                _ = PutOverlayAsync(page, box, made, null, item, T("Tamaño cambiado."));
            });
            return;
        }
        // De un recuadro se mide su línea, no el borde de fuera: con un trazo grueso, en un plano serían centímetros.
        double edge = spec.Kind == OverlayKind.Image ? 0 : spec.Stroke * s, tall = rect.Height / rect.Width;
        bool keeps = spec.Kind == OverlayKind.Image;
        Field(T("Ancho"), rect.Width - edge, page.Width, v => Resize(new Rect(rect.X, rect.Y, v + edge, keeps ? v * tall : rect.Height)));
        Field(T("Alto"), rect.Height - edge, page.Height, v => Resize(new Rect(rect.X, rect.Y, keeps ? v / tall : rect.Width, v + edge)));
    }

    // ───────────────────────── Grupos ─────────────────────────

    /// <summary>Los de su grupo en esa página; si no está en ninguno, él solo.</summary>
    private List<OverlayItem> Members(PageView page, OverlayItem item) => item is { Foreign: false, Spec.Group: { } group }
        ? [.. _items.Where(i => i.PageIndex == page.PageIndex && i is { Foreign: false, Spec: not null } && i.Spec.Group == group)] : [item];

    private IEnumerable<Piece> Whole(PageView page, IEnumerable<Piece> pieces) => pieces.SelectMany(p => p.Overlay is { } o ? Members(page, o).Select(m => new Piece(Overlay: m)) : [p]);

    /// <summary>Coge el grupo entero de lo que se ha pulsado. Si ya se había elegido él solo (con doble clic), no.</summary>
    private bool TakeGroup(PageView page, OverlayItem item)
    {
        if (_picked?.Overlay?.ObjectNumber == item.ObjectNumber || Members(page, item) is not { Count: > 1 } all) return false;
        SetGroup(page, all.Select(o => new Piece(Overlay: o)));
        return true;
    }

    /// <summary>Lo elegido en la página que se ha añadido y no es una marca sobre el texto.</summary>
    private List<OverlayItem> PickedMarks() => (_groupPage ?? _picked?.Page) is { } page ? [.. PiecesOf(page).Select(p => p.Overlay).OfType<OverlayItem>()] : [];

    private async Task GroupPickedAsync(bool join)
    {
        PageView? page = _groupPage ?? _picked?.Page;
        List<OverlayItem> items = [.. PickedMarks().Where(i => i is { Foreign: false, Spec: not null })];
        if (page is null || items.Count == 0) return;
        string? name = join ? Guid.NewGuid().ToString("N")[..12] : null;
        if (!await RunEditAsync(b => OverlayService.Group(b, items, name), join ? T("Agrupados: un clic los coge todos. Doble clic, solo uno.") : T("Ya no van juntos.")) || !_pages.Contains(page)) return;
        string said = _status.Text ?? "";
        PickAgain(page, items);
        SetStatus(said, Paleta.Good);
    }

    /// <summary>Vuelve a elegir lo de antes tras un cambio: los objetos tienen otro número, y el mismo puesto en la página.</summary>
    private void PickAgain(PageView page, IReadOnlyList<OverlayItem> old)
    {
        if (_pages.Contains(page)) SetGroup(page, _items.Where(i => i.PageIndex == page.PageIndex && old.Any(o => o.Index == i.Index)).Select(i => new Piece(Overlay: i)));
    }

    /// <summary>Elige los últimos que se han puesto en una página.</summary>
    private void PickLast(int page, int count) => SetGroup(_pages[page], _items.Where(i => i.PageIndex == page).OrderByDescending(i => i.Index).Take(count).Select(i => new Piece(Overlay: i)));

    // ───────────────────────── En otras páginas ─────────────────────────

    /// <summary>Una medida no: en otra página puede haber otra escala, y su número sería falso.</summary>
    private static bool Repeats(OverlayItem item) => item.Spec is not ({ IsMarkup: true } or { IsMeasure: true } or { Kind: OverlayKind.Seal or OverlayKind.Attachment }) && item.Subtype is not ("Highlight" or "Underline" or "StrikeOut" or "Squiggly" or "FileAttachment");

    private async Task RepeatPickedAsync()
    {
        PageView? page = _groupPage ?? _picked?.Page;
        List<OverlayItem> items = [.. PickedMarks().Where(Repeats)];
        if (_session is not { } session || page is null || items.Count == 0) return;
        int count = session.PageCount, here = page.PageIndex;
        if (count < 2) { SetStatus(T("Este PDF solo tiene una página.")); return; }
        var all = new RadioButton { Content = T($"Todas las demás ({count - 1})"), IsChecked = true, GroupName = "repetir" };
        var some = new RadioButton { Content = T("Estas:"), GroupName = "repetir" };
        var range = new TextBox { PlaceholderText = T("1-3, 5, pares"), Width = 170, FontSize = 13, MinHeight = 28 };
        Avalonia.Automation.AutomationProperties.SetName(range, T("Páginas"));
        range.TextChanged += (_, _) => { if (!string.IsNullOrEmpty(range.Text)) some.IsChecked = true; };
        var wrong = new Label { Foreground = Paleta.Bad, TextWrapping = TextWrapping.Wrap, IsVisible = false, FontSize = 12.5 };
        IReadOnlyList<int> chosen = [];
        var form = new StackPanel { Spacing = 8, Children = { all, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { some, range } }, wrong, Muted(T("Queda en el mismo sitio de cada página, contado desde el borde que tenga más cerca.")) } };
        bool Read()
        {
            try
            {
                chosen = [.. CalioPdf.Core.Tools.PageRange.Parse(all.IsChecked == true ? "" : string.IsNullOrWhiteSpace(range.Text) ? "0" : range.Text, count).Where(p => p != here)];
                wrong.Text = T("Ahí solo está la página en la que ya está.");
            }
            catch (ToolError e) { chosen = []; wrong.Text = Reason.Of(e); }
            wrong.IsVisible = chosen.Count == 0;
            return chosen.Count > 0;
        }
        if (!await Dialogs.FormAsync(this, T("Repetir en otras páginas"), 380, form, T("Repetir"), Read) || session != _session || !_pages.Contains(page)) return;
        PageGeometry[] sheets = [.. _pages.Select(p => p.Geometry.Turned(-p.Turn))];
        string seed = Guid.NewGuid().ToString("N")[..8], done = chosen.Count == 1 ? T($"Repetido en la página {chosen[0] + 1}.") : T($"Repetido en {chosen.Count} páginas.");
        if (!await RunEditAsync(b => OverlayService.Repeat(b, items, chosen, i => sheets[i], seed), done)) return;
        PickAgain(page, items);
        SetStatus(done, Paleta.Good);
    }

    // ───────────────────────── Marcas numeradas ─────────────────────────

    /// <summary>La que toca: se sabe desde la primera que se pone, y así dos clics seguidos no llevan el mismo número.</summary>
    private (int Value, bool Letters)? _numberNext;

    private string NextNumber(OverlaySpec spec)
    {
        string prefix = spec.Prefix ?? "";
        if (_numberNext is { } next) return prefix + Sequences.Write(next.Value, next.Letters);
        bool letters = false;
        // Como la última que haya con lo mismo delante: si va con letras, con letras.
        foreach (OverlayItem item in _items.Where(i => i.Spec is { Kind: OverlayKind.Number } own && (own.Prefix ?? "") == prefix)) if (Sequences.Value(item.Spec!.Text, prefix, out bool own) > 0) letters = own;
        return Sequences.Next(_items, prefix, letters);
    }

    /// <summary>Pone la siguiente donde se ha pulsado y deja todo listo para la otra.</summary>
    private async Task PutNumberAsync(PageView page, Point at, OverlaySpec spec)
    {
        string text = NextNumber(spec);
        int value = Sequences.Value(text, spec.Prefix, out bool letters);
        _numberNext = (value + 1, letters);
        spec = spec with { Text = text };
        var (w, h) = Overlays.NumberSize(spec);
        page.Preview = null;
        bool put = await PutOverlayAsync(page, Inside(page, Around(at, new Size(w * page.Scale, h * page.Scale))), spec, null, null, T($"Puesta la {text}. Sigue con un clic; Esc para terminar."), keepPlacing: true);
        if (!put) _numberNext = null;
        if (_placing == OverlayKind.Number) UpdatePanel();
    }

    /// <summary>Sigue la serie de una ya puesta: con lo que lleva delante, y con números o letras como ella.</summary>
    private async Task ContinueNumbersAsync(OverlaySpec like)
    {
        await PlaceAsync(OverlayKind.Number, like with { Text = "", Group = null, Turn = null });
        if (_placing != OverlayKind.Number || Sequences.Value(like.Text, like.Prefix, out bool letters) == 0) return;
        _numberNext = (Sequences.Value(Sequences.Next(_items, like.Prefix, letters), like.Prefix, out _), letters);
        UpdatePanel();
    }

    private void NumberFields(StackPanel panel, OverlaySpec spec, Action<Func<OverlaySpec, OverlaySpec>> set)
    {
        if (_placing == OverlayKind.Number)
        {
            panel.Children.Add(FormatControls.Row(T("Delante"), Entry(T("Delante"), spec.Prefix ?? "", 20, v => { _numberNext = null; set(s => s with { Prefix = v.Length == 0 ? null : v }); UpdatePanel(); })));
            panel.Children.Add(FormatControls.Row(T("Siguiente"), Entry(T("Siguiente"), NextNumber(spec)[(spec.Prefix ?? "").Length..], 5, v =>
            {
                if (Sequences.Value(v.Trim().ToUpperInvariant(), "", out bool letters) is > 0 and var value) _numberNext = (value, letters);
                else SetStatus(T("Escribe un número, o una letra para seguir con letras."), Paleta.Bad);
                UpdatePanel();
            })));
        }
        else if (_picked is not null) panel.Children.Add(FormatControls.Row(T("Número"), Entry(T("Número"), spec.Text, 40, v => { if (v.Trim().Length > 0) set(s => s with { Text = v.Trim() }); })));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var buttons = new List<Avalonia.Controls.Primitives.ToggleButton>();
        foreach (var (kind, icon, name) in new[] { (OverlayKind.Ellipse, Icons.Ellipse, T("Redonda")), (OverlayKind.Rectangle, Icons.Rectangle, T("Cuadrada")) })
        {
            var button = FormatControls.Toggle(Icons.Make(icon, 16), name, (spec.Symbol ?? OverlayKind.Ellipse) == kind, _ => { });
            button.Click += (_, _) => { foreach (var b in buttons) b.IsChecked = ReferenceEquals(b, button); set(s => s with { Symbol = kind }); };
            buttons.Add(button);
            row.Children.Add(button);
        }
        panel.Children.Add(FormatControls.Row(T("Forma"), row));
        panel.Children.Add(FormatControls.Row(T("Tamaño"), FormatControls.Number(spec.Size, 4, 300, 1, "0.#", T("En puntos"), v => set(s => s with { Size = v }))));
    }

    /// <summary>Quita los huecos y las repetidas de su serie, en todo el documento.</summary>
    private async Task RenumberAsync(OverlayItem like)
    {
        if (like.Spec is not { } spec) return;
        Sequences.Value(spec.Text, spec.Prefix, out bool letters);
        var next = Sequences.Renumbered(_items, spec.Prefix, letters);
        if (next.Count == 0) { SetStatus(T("Ya van seguidas.")); return; }
        Straighten();
        var work = next.Where(n => n.Item.PageIndex < _pages.Count).Select(n => (Page: _pages[n.Item.PageIndex], Made: Restyled(_pages[n.Item.PageIndex], n.Item, n.Item.Spec! with { Text = n.Text }))).Where(w => w.Made is not null)
            .Select(w => (w.Page.PageIndex, w.Page.Geometry.Rotation, Box: w.Page.ToUser(w.Made!.Value.Box), w.Made.Value.Spec, w.Made.Value.Item)).ToList();
        string done = work.Count == 1 ? T("Cambiada 1.") : T($"Cambiadas {work.Count}.");
        if (await RunEditAsync(b => work.Aggregate(b, (bytes, w) => Overlays.Add(bytes, w.PageIndex, w.Rotation, w.Box, w.Spec, null, AuthorName, w.Item)), done) && _pages.ElementAtOrDefault(like.PageIndex) is { } page) RepickLike(page, like);
    }

    // ───────────────────────── Mis herramientas ─────────────────────────

    private static string KeptPath => Path.Combine(Preferences.Folder, "herramientas.json");
    private List<KeptMark> _kept = [];
    private readonly Dictionary<byte[], Task<(Bitmap Picture, double Width, double Height)?>> _keptSeen = [];

    /// <summary>La que se está poniendo, con lo que ocupa en puntos.</summary>
    private (KeptMark Mark, Size Size, Bitmap? Picture)? _keptMark;

    /// <summary>Los cambios, de uno en uno: dos seguidos partirían de la misma lista y el segundo borraría lo del primero.</summary>
    private readonly SemaphoreSlim _keptGate = new(1, 1);
    /// <summary>Sin haberlas leído no se guarda: se perderían las que ya había.</summary>
    private bool _keptRead;

    private async Task LoadKeptAsync()
    {
        await _keptGate.WaitAsync();
        try { await ReadKeptAsync(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { CrashLog.Write(e); }
        finally { _keptGate.Release(); }
        if (_kept.Count > 0) UpdatePanel();
    }

    private async Task ReadKeptAsync()
    {
        if (_keptRead) return;
        _kept = await Task.Run(() =>
        {
            try { return KeptMarks.Load(KeptPath); }
            // Un fichero que no se entiende no se pisa: se aparta.
            catch (InvalidDataException e) { CrashLog.Write(e); File.Move(KeptPath, KeptPath + ".mal", overwrite: true); return []; }
        });
        _keptRead = true;
    }

    /// <summary>En el orden en que se enseñan: las que no tienen tema, primero.</summary>
    private List<KeptMark> KeptShown() => [.. _kept.GroupBy(k => k.Group).OrderBy(g => g.Key.Length > 0).SelectMany(g => g)];

    private async Task<bool> ChangeKeptAsync(Action<List<KeptMark>> change)
    {
        await _keptGate.WaitAsync();
        try
        {
            await ReadKeptAsync();
            var next = new List<KeptMark>(_kept);
            change(next);
            await Task.Run(() => KeptMarks.Save(KeptPath, next));
            _kept = next;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se pudo guardar: {Reason.Of(e)}"), Paleta.Bad); return false; }
        finally { _keptGate.Release(); }
        foreach (byte[] gone in _keptSeen.Keys.Where(k => !_kept.Any(m => ReferenceEquals(m.Pdf, k))).ToList()) _keptSeen.Remove(gone);
        UpdatePanel();
        return true;
    }

    /// <summary>De esto se guarda solo cómo es: otra medida es otra, otro resaltado va en otro texto, y otra numerada lleva otro número.</summary>
    private static bool OnlyLook(OverlaySpec spec) => spec.IsMarkup || spec.IsMeasure || spec.Kind == OverlayKind.Number;

    /// <summary>Lo que se dibuja de nuevo cada vez. Un sello sin su texto no es nada.</summary>
    private static bool Redraws(OverlaySpec spec) => spec.HasDash || spec.Kind is OverlayKind.Text or OverlayKind.Callout or OverlayKind.Note;

    private static bool Keeps(OverlayItem item) => item.Spec is not { Kind: OverlayKind.Seal or OverlayKind.Attachment } && item.Subtype != "FileAttachment" && (item.Spec is not null || Repeats(item));

    private async Task KeepPickedAsync()
    {
        PageView? page = _groupPage ?? _picked?.Page;
        List<OverlayItem> items = [.. PickedMarks().Where(Keeps)];
        if (_session is not { } session || page is null || items.Count == 0) return;
        if (_kept.Count >= KeptMarks.Most) { SetStatus(T($"Ya hay {KeptMarks.Most} guardadas: quita alguna antes."), Paleta.Bad); return; }
        if (items.Count > 1) items.RemoveAll(i => i.Spec is { } s && OnlyLook(s) && s.Kind != OverlayKind.Number);
        if (items.Count == 0) { SetStatus(T("Las medidas y los resaltados se guardan de uno en uno."), Paleta.Bad); return; }
        OverlaySpec? alone = items is [{ Foreign: false, Spec: { Stretches: false } only }] ? only : null;
        bool must = alone is not null && OnlyLook(alone);
        // Lo que lleva dentro puede ser de la página de otro: con su aspecto no se lleva nada.
        if (!session.CanCopy && !must) { SetStatus(T("El autor de este PDF no permite copiar su contenido."), Paleta.Bad); return; }
        string text = items.Select(i => i.Spec?.Text.Split('\n')[0].Trim()).FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? "";
        string proposed = must || text.Length == 0 ? alone?.Item is { Length: > 0 } part ? part : items[0].Label : text;
        var name = new TextBox { Text = Short(proposed), MaxLength = 60 };
        Avalonia.Automation.AutomationProperties.SetName(name, T("Nombre"));
        var theme = new AutoCompleteBox { Text = _lastTheme, PlaceholderText = T("Sin tema"), ItemsSource = _kept.Select(k => k.Group).Where(g => g.Length > 0).Distinct().ToList(), MinimumPrefixLength = 0, FilterMode = AutoCompleteFilterMode.ContainsOrdinal };
        Avalonia.Automation.AutomationProperties.SetName(theme, T("Tema"));
        var look = new CheckBox { Content = T("Solo su aspecto: se dibuja otra nueva"), IsChecked = must, IsVisible = alone is not null && !must && Redraws(alone) };
        var form = new StackPanel { Spacing = 8, Children = { new Label { Text = T("Nombre"), FontSize = 12.5, Foreground = Paleta.TextMain }, name, new Label { Text = T("Tema, para tenerlas ordenadas"), FontSize = 12.5, Foreground = Paleta.TextMain }, theme, look } };
        if (must) form.Children.Add(Muted(alone!.IsMeasure ? T("Se guarda cómo es, con su partida, su precio y su altura: al usarla se mide otra cosa.") : T("Se guarda cómo es: al usarla se pone otra nueva.")));
        if (!await Dialogs.FormAsync(this, T("Guardar en Mis herramientas"), 380, form, T("Guardar"), () => !string.IsNullOrWhiteSpace(name.Text)) || session != _session) return;
        PageGeometry sheet = page.Geometry.Turned(-page.Turn);
        byte[] bytes = session.Bytes, made;
        try { made = await Task.Run(() => KeptMarks.Make(bytes, items, sheet)); }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); SetStatus(T($"No se pudo guardar: {Reason.Of(e)}"), Paleta.Bad); return; }
        _lastTheme = theme.Text?.Trim() ?? "";
        if (_kept.Sum(k => (long)k.Pdf.Length) + made.Length > KeptMarks.MostBytes) { SetStatus(T("No cabe: esa marca y las que ya hay ocupan demasiado."), Paleta.Bad); return; }
        var mark = new KeptMark { Name = name.Text!.Trim(), Group = _lastTheme, Look = look.IsChecked == true, Pdf = made };
        if (!await ChangeKeptAsync(all => all.Add(mark))) return;
        int key = KeptShown().IndexOf(mark) + 1;
        SetStatus(key <= 9 && _prefs.LetterTools ? T($"«{mark.Name}», guardada en Mis herramientas. Se pone con la tecla {key}.") : T($"«{mark.Name}», guardada en Mis herramientas."), Paleta.Good);
    }

    private string _lastTheme = "";

    /// <summary>Su dibujo, en pequeño, y lo que ocupa.</summary>
    private Task<(Bitmap Picture, double Width, double Height)?> SeenAsync(KeptMark mark)
    {
        if (_keptSeen.TryGetValue(mark.Pdf, out var known)) return known;
        return _keptSeen[mark.Pdf] = Task.Run<(Bitmap, double, double)?>(() =>
        {
            try
            {
                var (_, width, height) = KeptMarks.Read(mark);
                using PdfiumDocument document = PdfiumDocument.Open(mark.Pdf);
                var (w, h) = document.GetGeometry(0).Displayed;
                return (PageView.ToBitmap(document.Render(0, Math.Clamp(220 / Math.Max(w, h), 0.02, 6))), width, height);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); return null; }
        });
    }

    private async Task PlaceKeptAsync(KeptMark mark)
    {
        if (_session is null) { SetStatus(T("Abre antes un PDF.")); return; }
        var seen = await SeenAsync(mark);
        IReadOnlyList<OverlayItem> items;
        try { items = seen is null ? [] : await Task.Run(() => KeptMarks.Read(mark).Items); }
        catch (Exception e) when (e is not OutOfMemoryException) { items = []; }
        if (items.Count == 0 || seen is not { } shown) { SetStatus(T($"«{mark.Name}» no se puede usar: está estropeada."), Paleta.Bad); return; }
        if (items is [{ Spec: { } spec }] && (mark.Look && Redraws(spec) || OnlyLook(spec)))
        {
            OverlaySpec like = spec with { Text = "", Strokes = null, Path = null, Quads = null, Holes = null, LabelAt = null, Group = null, Turn = null };
            if (like.IsMeasure)
            {
                // Su altura y su precio, en la unidad en que se va a medir ahora.
                MeasureScale now = ScaleNow;
                _placingUnit = now.Unit;
                if (like.HasScale && like.Scale is not null) like = like.Rescaled(now);
                like = like with { Scale = null };
            }
            await PlaceAsync(like.Kind, like);
            return;
        }
        await PlaceAsync(OverlayKind.Image, new OverlaySpec { Kind = OverlayKind.Image }, null, shown.Width / Math.Max(1, shown.Height));
        if (_placing != OverlayKind.Image || _placingImage is not null) return;
        _keptMark = (mark, new Size(shown.Width, shown.Height), shown.Picture);
        SetStatus(T($"Haz clic donde quieras poner «{mark.Name}». Con Mayúsculas pulsada, puedes poner varias."));
        UpdatePanel();
    }

    private async Task PutKeptAsync(PageView page, Point at, bool more)
    {
        if (_keptMark is not { } kept) return;
        double s = page.Scale;
        Rect box = Inside(page, Around(at, kept.Size * s));
        int index = page.PageIndex;
        PageGeometry to = page.Geometry;
        string author = AuthorName, seed = Guid.NewGuid().ToString("N")[..8];
        double x = box.X / s, y = box.Y / s;
        KeptMark mark = kept.Mark;
        page.Preview = null;
        if (more) _placingMany = true; else StopPlacing();
        int count = _items.Count(i => i.PageIndex == index);
        bool put = await RunEditAsync(b => KeptMarks.Place(b, mark, index, to, x, y, author, seed), more ? T($"{++_placedMany} puestos. Sigue con Mayúsculas pulsada para poner más; al soltarla, se acaba.") : T("Añadido. Arrástralo para moverlo; Supr lo borra."));
        if (more) { if (!_placingMany && _placing is null) SetStatus(T("Puestos."), Paleta.Good); return; }
        if (!put || !_pages.Contains(page)) return;
        string said = _status.Text ?? "";
        PickLast(index, _items.Count(i => i.PageIndex == index) - count);
        SetStatus(said, Paleta.Good);
    }

    /// <summary>La tecla de una: del 1 al 9, en el orden en que se ven.</summary>
    private bool KeptKey(Key key)
    {
        int at = key is >= Key.D1 and <= Key.D9 ? key - Key.D1 : key is >= Key.NumPad1 and <= Key.NumPad9 ? key - Key.NumPad1 : -1;
        if (at < 0 || !_prefs.LetterTools || _session is not { CanModify: true } || KeptShown().ElementAtOrDefault(at) is not { } mark) return false;
        _ = PlaceKeptAsync(mark);
        return true;
    }

    private void BuildKeptSection(StackPanel panel)
    {
        if (_kept.Count == 0 || _session is not { CanModify: true }) return;
        Button more = ToolButton(Icons.Down, T("Exportar o traer herramientas"), () => { });
        more.Flyout = new MenuFlyout { Items = { IconItem(Icons.Import, T("Traer de un fichero…"), () => _ = ImportKeptAsync()), IconItem(Icons.Download, T("Exportar a un fichero…"), () => _ = ExportKeptAsync()) } };
        panel.Children.Add(new DockPanel { Children = { Docked(more, Dock.Right), Heading(T("Mis herramientas")) } });
        int n = 0;
        foreach (var theme in KeptShown().GroupBy(k => k.Group))
        {
            if (theme.Key.Length > 0) panel.Children.Add(Muted(theme.Key));
            var wrap = new WrapPanel();
            foreach (KeptMark mark in theme) wrap.Children.Add(KeptButton(mark, ++n));
            panel.Children.Add(wrap);
        }
    }

    private Button KeptButton(KeptMark mark, int key)
    {
        var picture = new Image { Width = 50, Height = 34, Stretch = Stretch.Uniform };
        _ = ShowAsync();
        async Task ShowAsync() { if (await SeenAsync(mark) is { } seen) picture.Source = seen.Picture; }
        // Sobre blanco, que es donde se van a poner: en el tema oscuro una marca negra no se vería.
        var button = new Button
        {
            Content = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(3), Padding = new Thickness(3), Child = picture }, Padding = new Thickness(3), Margin = new Thickness(0, 0, 4, 4), Background = Paleta.ChromeAlt
        };
        string tip = key <= 9 && _prefs.LetterTools ? T($"{mark.Name} (tecla {key})") : mark.Name;
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetName(button, mark.Name);
        button.Click += (_, _) => _ = PlaceKeptAsync(mark);
        List<KeptMark> same = [.. _kept.Where(k => k.Group == mark.Group)];
        int at = same.IndexOf(mark);
        var menu = new ContextMenu();
        menu.Items.Add(Item(T("Cambiar el nombre o el tema…"), "", () => _ = RenameKeptAsync(mark)));
        if (at > 0) menu.Items.Add(Item(T("Ponerla antes"), "", () => _ = SwapKeptAsync(mark, same[at - 1])));
        if (at < same.Count - 1) menu.Items.Add(Item(T("Ponerla después"), "", () => _ = SwapKeptAsync(mark, same[at + 1])));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(T("Quitar"), "", () => _ = ForgetKeptAsync(mark)));
        button.ContextMenu = menu;
        return button;
    }

    private Task SwapKeptAsync(KeptMark a, KeptMark b) => ChangeKeptAsync(all => { int i = all.IndexOf(a), j = all.IndexOf(b); if (i >= 0 && j >= 0) (all[i], all[j]) = (all[j], all[i]); });

    private async Task ForgetKeptAsync(KeptMark mark)
    {
        if (await Dialogs.AskAsync(this, T("Quitar la herramienta"), T($"«{mark.Name}» se quita de Mis herramientas. Lo que ya hayas puesto en tus PDF no cambia."), T("Quitarla"), T("Cancelar")) == T("Quitarla"))
            await ChangeKeptAsync(all => all.Remove(mark));
    }

    private async Task RenameKeptAsync(KeptMark mark)
    {
        var name = new TextBox { Text = mark.Name, MaxLength = 60 };
        Avalonia.Automation.AutomationProperties.SetName(name, T("Nombre"));
        var theme = new TextBox { Text = mark.Group, MaxLength = 40, PlaceholderText = T("Sin tema") };
        Avalonia.Automation.AutomationProperties.SetName(theme, T("Tema"));
        var form = new StackPanel { Spacing = 8, Children = { new Label { Text = T("Nombre"), FontSize = 12.5, Foreground = Paleta.TextMain }, name, new Label { Text = T("Tema, para tenerlas ordenadas"), FontSize = 12.5, Foreground = Paleta.TextMain }, theme } };
        if (!await Dialogs.FormAsync(this, T("Mis herramientas"), 380, form, T("Guardar"), () => !string.IsNullOrWhiteSpace(name.Text))) return;
        await ChangeKeptAsync(all => { int i = all.IndexOf(mark); if (i >= 0) all[i] = mark with { Name = name.Text!.Trim(), Group = theme.Text?.Trim() ?? "" }; });
    }

    private async Task ExportKeptAsync()
    {
        IStorageFile? to = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = T("Exportar mis herramientas"), SuggestedFileName = T("Mis herramientas") + ".json", DefaultExtension = "json" });
        if (to?.TryGetLocalPath() is { } path) await ExportKeptAsync(path);
    }

    private async Task ExportKeptAsync(string path)
    {
        List<KeptMark> all = KeptShown();
        try { await Task.Run(() => KeptMarks.Save(path, all)); SetStatus(all.Count == 1 ? T("Exportada 1 herramienta.") : T($"Exportadas {all.Count} herramientas."), Paleta.Good); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se pudo guardar: {Reason.Of(e)}"), Paleta.Bad); }
    }

    private async Task ImportKeptAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Traer herramientas de un fichero"), FileTypeFilter = [new FilePickerFileType(T("Herramientas de Calio PDF")) { Patterns = ["*.json"] }] });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) await ImportKeptAsync(path);
    }

    private async Task ImportKeptAsync(string path)
    {
        try
        {
            List<KeptMark> own = _kept;
            // Cada una se abre antes de quedarse con ella: el fichero puede ser de cualquiera.
            var (good, bad) = await Task.Run(() =>
            {
                List<KeptMark> fine = [];
                int wrong = 0;
                foreach (KeptMark mark in KeptMarks.Load(path))
                {
                    if (own.Concat(fine).Any(k => k.Name == mark.Name && k.Pdf.AsSpan().SequenceEqual(mark.Pdf))) continue;
                    try { KeptMarks.Read(mark); fine.Add(mark); } catch (Exception e) when (e is not OutOfMemoryException) { wrong++; }
                }
                return (fine, wrong);
            });
            long used = own.Sum(k => (long)k.Pdf.Length);
            List<KeptMark> fit = [.. good.Take(Math.Max(0, KeptMarks.Most - own.Count)).TakeWhile(k => (used += k.Pdf.Length) <= KeptMarks.MostBytes)];
            if (fit.Count > 0 && !await ChangeKeptAsync(all => all.AddRange(fit))) return;
            string said = fit.Count switch { 0 => good.Count > 0 ? T("No caben más herramientas.") : T("No hay ninguna nueva en ese fichero."), 1 => T("Añadida 1 herramienta."), _ => T($"Añadidas {fit.Count} herramientas.") };
            if (fit.Count > 0 && fit.Count < good.Count) said += " " + T($"{good.Count - fit.Count} no caben.");
            if (bad > 0) said += " " + T($"{bad} estaban estropeadas.");
            SetStatus(said, fit.Count > 0 ? Paleta.Good : null);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { SetStatus(T($"No se pudo abrir: {Reason.Of(e)}"), Paleta.Bad); }
    }

    // ───────────────────────── Menú ─────────────────────────

    /// <summary>Lo de repetir, en el menú de lo elegido.</summary>
    private void RepeatItems(ContextMenu menu)
    {
        List<OverlayItem> items = PickedMarks(), own = [.. items.Where(i => i is { Foreign: false, Spec: { IsMarkup: false } })];
        if (items.Count == 0 || _session is not { CanModify: true } session) return;
        if (items is [{ Spec: { Kind: OverlayKind.Number } } number])
        {
            menu.Items.Add(Item(T("Seguir numerando"), "", () => _ = ContinueNumbersAsync(number.Spec!)));
            menu.Items.Add(Item(T("Renumerar sin huecos"), "", () => _ = RenumberAsync(number)));
        }
        if (own.Count > 1 && (own[0].Spec!.Group is not { } first || own.Any(i => i.Spec!.Group != first))) menu.Items.Add(Item(T("Agrupar"), "", () => _ = GroupPickedAsync(true)));
        if (own.Any(i => i.Spec!.Group is not null)) menu.Items.Add(Item(T("Desagrupar"), "", () => _ = GroupPickedAsync(false)));
        if (session.PageCount > 1 && items.Any(Repeats)) menu.Items.Add(Item(T("Repetir en otras páginas…"), "", () => _ = RepeatPickedAsync()));
        if (items.Any(Keeps)) menu.Items.Add(Item(T("Guardar en Mis herramientas…"), "", () => _ = KeepPickedAsync()));
    }
}

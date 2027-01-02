using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Formularios. Rellenar: un clic en la casilla y Tab para pasar a la siguiente. Preparar: poner casillas nuevas, moverlas y cambiarlas.</summary>
public sealed partial class MainWindow
{
    private IReadOnlyList<FormField> _fields = [];
    /// <summary>También las escondidas, que solo se ven al preparar el formulario.</summary>
    private IReadOnlyList<FormField> _everyField = [];
    private bool _preparing;
    /// <summary>La casilla a la que se ha llegado con Tab y que no se escribe (una para marcar, un desplegable): Espacio la cambia.</summary>
    private FormField? _focusField;
    private sealed record FillState(PageView Page, TextBox Box, FormField Field);
    private FillState? _filling;

    private static readonly IBrush FieldFill = new SolidColorBrush(Color.Parse("#2E3D8BFD"));
    private static readonly IPen RequiredPen = new Pen(new SolidColorBrush(Color.Parse("#C62828")), 1);
    private static readonly IPen FieldPen = new Pen(new SolidColorBrush(Color.Parse("#3D6FB6")), 1);

    private static readonly IPen UnseenPen = new Pen(new SolidColorBrush(Color.Parse("#8A8A8A")), 1, DashStyle.Dash);

    // ───────────────────────── Verlas ─────────────────────────

    private void ShowFields(IReadOnlyList<FormField> fields)
    {
        _everyField = fields;
        _fields = fields = _preparing ? fields : [.. fields.Where(f => f.Show != PdfFormFieldVisibility.Hidden)];
        if (_focusField is { } focus) _focusField = Same(focus);
        if (_filling is { } writing)
        {
            if (Same(writing.Field) is not { } now) StopFilling();
            else
            {
                // Se abre sin esperar a que entre la de antes: mientras nadie escriba en ella, enseña lo que vale ahora (un total, por ejemplo).
                bool untouched = (writing.Box.Text ?? "") == ShownIn(writing.Field);
                _filling = writing with { Field = now };
                if (untouched && writing.Box.Text != ShownIn(now)) { writing.Box.Text = ShownIn(now); writing.Box.SelectAll(); }
            }
        }
        foreach (PageView page in _pages)
        {
            PageView own = page;
            FormField[] mine = [.. fields.Where(f => f.Page == own.PageIndex)];
            page.Fields = mine.Length == 0 ? null : context => PaintFields(context, own, mine);
            page.Redraw();
        }
    }

    private void PaintFields(DrawingContext context, PageView page, FormField[] fields)
    {
        foreach (FormField f in fields)
        {
            Rect r = page.FromUser(f.Bounds);
            bool focus = _focusField is { } now && now.Name == f.Name && now.ObjectNumber == f.ObjectNumber;
            if (_preparing)
            {
                bool unseen = f.Show is PdfFormFieldVisibility.Hidden or PdfFormFieldVisibility.HiddenButPrintable;
                context.DrawRectangle(unseen ? null : FieldFill, unseen ? UnseenPen : FieldPen, r);
                if (_zone?.Draw is not null) continue;
                if (r.Width < 24 || r.Height < 9) continue;
                var name = new FormattedText(f.Name, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, Math.Clamp(r.Height * 0.55, 7, 12), FieldPen.Brush)
                    { MaxTextWidth = Math.Max(1, r.Width - 6), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                if (f.Value.Length == 0 || f.Kind is FormKind.Signature) context.DrawText(name, new Point(r.X + 3, r.Center.Y - name.Height / 2));
            }
            else if (f.Fillable && (_prefs.FieldHighlight || focus)) context.DrawRectangle(FieldFill, focus ? new Pen(Paleta.AccentBrush, 2) : f.Required && f.Value is "" or "Off" && f.Required ? RequiredPen : null, r);
        }
    }

    private FormField? FieldAt(PageView page, Point point) => _fields.LastOrDefault(f => f.Page == page.PageIndex && page.FromUser(f.Bounds).Inflate(f.Kind is FormKind.Check or FormKind.Radio ? 2 : 0).Contains(point));

    /// <summary>La misma casilla en la versión de ahora: su número de objeto puede haber cambiado; su nombre y su puesto, no.</summary>
    private FormField? Same(FormField old) => _fields.FirstOrDefault(f => f.Name == old.Name && f.ObjectNumber == old.ObjectNumber) ?? _fields.FirstOrDefault(f => f.Name == old.Name);

    private int WidgetOf(FormField field) => Math.Max(0, _fields.Where(f => f.Name == field.Name).ToList().FindIndex(f => f.ObjectNumber == field.ObjectNumber));

    /// <summary>El orden de Tab, página a página: por filas, por columnas o el que se le haya puesto a mano.</summary>
    private List<FormField> TabOrder() => [.. _fields.Where(f => f.Fillable || f is { Kind: FormKind.Signature, Value: "" } or { Kind: FormKind.Button }).GroupBy(f => f.Page).OrderBy(g => g.Key).SelectMany(g => InTabOrder(_pages[g.Key], g))];

    private static IEnumerable<FormField> InTabOrder(PageView view, IEnumerable<FormField> fields)
    {
        List<FormField> own = [.. fields];
        if (own.Count == 0) return own;
        if (own[0].Order == Core.Forms.TabOrder.List) return own.OrderBy(f => f.Place);
        // Por columnas es lo mismo con la página tumbada.
        bool down = own[0].Order == Core.Forms.TabOrder.Columns;
        var left = own.Select(f => (Field: f, Box: view.FromUser(f.Bounds) is var r && down ? new Rect(r.Y, r.X, r.Height, r.Width) : r)).OrderBy(f => f.Box.Top).ToList();
        var order = new List<FormField>();
        var taken = new bool[left.Count];
        for (int i = 0; i < left.Count; i++)
        {
            if (taken[i]) continue;
            var row = new List<(FormField Field, Rect Box)> { left[i] };
            // Van por altura: en cuanto una empieza por debajo de la fila, las demás también.
            for (int j = i + 1; j < left.Count && left[j].Box.Top < left[i].Box.Bottom; j++)
                if (!taken[j] && left[j].Box.Center.Y < left[i].Box.Bottom) { row.Add(left[j]); taken[j] = true; }
            order.AddRange(row.OrderBy(f => f.Box.Left).Select(f => f.Field));
        }
        return order;
    }

    private StandardCursorType? FieldCursor(PageView page, Point point) => _tool != Tool.Select || FieldAt(page, point) is not { } f || OverlayAt(page, point) is not null ? null
        : f is { Kind: FormKind.Signature, Value: "" } or { Kind: FormKind.Button } ? StandardCursorType.Hand : !f.Fillable ? null : f.Kind == FormKind.Text ? StandardCursorType.Ibeam : StandardCursorType.Hand;

    // ───────────────────────── Rellenar ─────────────────────────

    /// <summary>Un clic en una casilla. False: no hay ninguna que rellenar ahí y el clic es de quien siga.</summary>
    private bool FillPressed(PageView page, Point point)
    {
        // Si no vale lo escrito, se queda en ella con el motivo.
        if (_filling is not null && LeaveField() is null) return true;
        if (_focusField is not null) { _focusField = null; foreach (PageView p in _pages) p.Redraw(); }
        if (_tool is not (Tool.Select or Tool.Hand) || _session is not { CanFill: true } || OverlayAt(page, point) is not null || FieldAt(page, point) is not { } field) return false;
        if (field is { Kind: FormKind.Signature, Value: "" }) { _ = SignWithCertificateAsync(field); return true; }
        if (field.Kind == FormKind.Button) { _ = PressAsync(field); return true; }
        if (!field.Fillable) return false;
        Pick(null);
        ClearTextSelection();
        Enter(field, clicked: true);
        return true;
    }

    private void Enter(FormField field, bool clicked)
    {
        if (field.Kind == FormKind.Text) { StartFilling(field); return; }
        if (!clicked)
        {
            _focusField = field;
            PageView page = _pages[field.Page];
            ScrollTo(page, field.Bounds);
            _scroll.Focus();
            foreach (PageView p in _pages) p.Redraw();
            SetStatus(FieldHint(field));
            return;
        }
        if (field.Kind == FormKind.Signature) { _ = SignWithCertificateAsync(field); return; }
        if (field.Kind == FormKind.Button) { _ = PressAsync(field); return; }
        if (field.Kind == FormKind.Check) _ = FillAsync(field, field.On ? "" : "x");
        else if (field.Kind == FormKind.Radio) { if (!field.On) _ = FillAsync(field, field.OnValue); }
        else ShowOptions(field);
    }

    private async Task<bool> FillAsync(FormField field, params string[] values)
    {
        string name = field.Name;
        if (!await RunEditAsync(b => FormService.Fill(b, new Dictionary<string, IReadOnlyList<string>> { [name] = values }), T($"{field.Label}: hecho."), fill: true)) return false;
        // Con Tab ya se está en la siguiente: abajo se dice en cuál.
        if ((_filling?.Field ?? _focusField) is { } now && now.Name != name) SetStatus(FieldHint(now));
        return true;
    }

    private static string FieldHint(FormField field) => field.Kind switch
    {
        FormKind.Text => T($"{field.Label} · Tab, la siguiente · Esc, dejarla como estaba"),
        FormKind.Check or FormKind.Radio => T($"{field.Label}: Espacio la marca · Tab, la siguiente"),
        FormKind.Signature => T($"{field.Label}: falta firmar. Espacio la firma con tu certificado · Tab, la siguiente"),
        FormKind.Button => T($"{field.Label}: Espacio lo pulsa · Tab, la siguiente"),
        _ => T($"{field.Label}: las flechas la cambian · Espacio abre la lista · Tab, la siguiente")
    };

    private void ShowOptions(FormField field)
    {
        PageView page = _pages[field.Page];
        Rect r = page.FromUser(field.Bounds);
        var menu = new ContextMenu { Placement = PlacementMode.AnchorAndGravity, PlacementAnchor = PopupAnchor.BottomLeft, PlacementGravity = PopupGravity.BottomRight, PlacementRect = r, MinWidth = r.Width, MaxHeight = 340 };
        HashSet<string> now = [.. field.Values.Count > 0 ? field.Values : [field.Value]];
        // Cada opción es un control: con cien mil, la ventana se quedaba parada.
        foreach (var (value, text) in field.Options.Take(3000))
        {
            bool on = now.Contains(value);
            string chosen = value;
            MenuItem option = Item(text.Length > 0 ? text : " ", "", () =>
                _ = FillAsync(field, field.MultiSelect ? [.. field.Options.Select(o => o.Value).Where(v => v == chosen ? !on : now.Contains(v))] : [chosen]));
            (option.ToggleType, option.IsChecked) = (MenuItemToggleType.CheckBox, on);
            menu.Items.Add(option);
        }
        if (field.Editable) { menu.Items.Add(new Separator()); menu.Items.Add(Item(T("Escribir otra cosa…"), "", () => StartFilling(field))); }
        _openMenu = menu;
        // La flecha empieza por la elegida.
        int chosenAt = field.Options.Take(3000).ToList().FindIndex(o => now.Contains(o.Value));
        menu.Opened += (_, _) => Dispatcher.UIThread.Post(() => (menu.ContainerFromIndex(Math.Max(0, chosenAt)) as MenuItem)?.Focus(NavigationMethod.Directional), DispatcherPriority.Input);
        menu.Open(page);
    }

    /// <summary>Lo que pone en el cuadro al abrir la casilla.</summary>
    private static string ShownIn(FormField field) => field is { IsNumber: true, Point: false } ? field.Value.Replace('.', ',') : field.Value;

    /// <summary>El cuadro, encima de su casilla y con su letra, al zoom de ahora.</summary>
    private static void PlaceFieldBox(FillState f)
    {
        (PageView page, TextBox box, FormField field) = f;
        Rect r = page.FromUser(field.Bounds);
        double size = field.FontSize > 0 ? field.FontSize * page.Scale : Math.Min(r.Height * 0.68, 12 * page.Scale);
        (box.FontSize, box.Width, box.Height) = (Math.Max(6, size), r.Width, Math.Max(r.Height, size + 4));
        Canvas.SetLeft(box, r.X);
        Canvas.SetTop(box, r.Center.Y - box.Height / 2);
    }

    private void StartFilling(FormField field)
    {
        StopFilling();
        PageView page = _pages[field.Page];
        ScrollTo(page, field.Bounds);
        var box = new TextBox
        {
            Text = ShownIn(field), AcceptsReturn = field.Multiline, TextWrapping = field.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            FontFamily = new FontFamily("Arial, Liberation Sans, Inter"), MinHeight = 0, MinWidth = 0,
            Padding = new Thickness(2, 0), CornerRadius = new CornerRadius(0), BorderThickness = new Thickness(1), BorderBrush = Paleta.AccentBrush,
            VerticalContentAlignment = field.Multiline ? VerticalAlignment.Top : VerticalAlignment.Center, MaxLength = field.MaxLength,
            TextAlignment = field.Align switch { PdfTextFieldAlignment.Center => TextAlignment.Center, PdfTextFieldAlignment.Right => TextAlignment.Right, _ => TextAlignment.Left }
        };
        if (field.Password) box.PasswordChar = '•';
        box.Resources["TextControlBorderBrushFocused"] = Paleta.AccentBrush;
        SetPaper(box, Colors.White);
        box.Foreground = Brushes.Black;
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (OfferKey(e.Key)) { e.Handled = true; return; }
            if (e.Key == Key.Tab) { e.Handled = true; StepField(field, e.Held().HasFlag(KeyModifiers.Shift) ? -1 : 1); }
            else if (e.Key is Key.Enter && (!field.Multiline || e.Held().HasFlag(KeyModifiers.Control))) { e.Handled = true; _ = CommitFieldAsync(); }
            else if (e.Key == Key.Escape) { e.Handled = true; StopFilling(); SetStatus(""); }
        }, RoutingStrategies.Tunnel);
        _filling = new FillState(page, box, field);
        PlaceFieldBox(_filling);
        page.Children.Add(box);
        if (field.IsDate) FlyoutBase.SetAttachedFlyout(box, DateFlyout(box));
        else OfferWritten(page, box, field);
        FocusBox(box, all: true);
        if (field.IsDate && !_testing) Dispatcher.UIThread.Post(() => { if (_filling?.Box == box) FlyoutBase.ShowAttachedFlyout(box); }, DispatcherPriority.Input);
        SetStatus(FieldHint(field));
    }

    private Flyout DateFlyout(TextBox box)
    {
        var calendar = new Avalonia.Controls.Calendar { FirstDayOfWeek = DayOfWeek.Monday };
        if (DateTime.TryParseExact(box.Text, "dd/MM/yyyy", null, System.Globalization.DateTimeStyles.None, out DateTime now)) calendar.SelectedDate = calendar.DisplayDate = now;
        var flyout = new Flyout { Content = calendar, Placement = PlacementMode.BottomEdgeAlignedLeft, ShowMode = FlyoutShowMode.Transient };
        calendar.SelectedDatesChanged += (_, _) =>
        {
            if (calendar.SelectedDate is not { } day) return;
            box.Text = day.ToString("dd'/'MM'/'yyyy");
            flyout.Hide();
            _ = CommitFieldAsync();
        };
        return flyout;
    }

    private void StopFilling()
    {
        if (_filling is not { } f) return;
        _filling = null;
        FlyoutBase.GetAttachedFlyout(f.Box)?.Hide();
        CloseOffer();
        f.Page.Children.Remove(f.Box);
        _scroll.Focus();
    }

    /// <summary>Guarda lo escrito. False: no vale, y se queda escribiendo.</summary>
    /// <param name="stay">La casilla sigue abierta después.</param>
    private Task<bool> CommitFieldAsync(bool stay = false) => _filling is null ? Task.FromResult(true) : LeaveField(stay) ?? Task.FromResult(false);

    /// <summary>Mira si vale lo escrito, cierra la casilla y lo manda al documento: lo devuelto acaba cuando ha entrado. Null: no vale, y se queda escribiendo con el motivo a la vista.</summary>
    private Task<bool>? LeaveField(bool stay = false)
    {
        if (_filling is not { } f) return Task.FromResult(true);
        string text = f.Box.Text ?? "";
        if (f.Field.IsNumber && text.Trim().Length > 0 && FormService.ParseNumber(text, f.Field.Point) is null) { SetStatus(T($"{f.Field.Label}: ahí va un número."), Paleta.Bad); f.Box.Focus(); return null; }
        if (f.Field.IsDate && text.Trim().Length > 0)
        {
            string[] shapes = ["d/M/yyyy", "d-M-yyyy", "d.M.yyyy", "d/M/yy", "d-M-yy", "yyyy-MM-dd"];
            if (!DateTime.TryParseExact(text.Trim(), shapes, null, System.Globalization.DateTimeStyles.None, out DateTime day)) { SetStatus(T($"{f.Field.Label}: ahí va una fecha, como 31/12/2026."), Paleta.Bad); f.Box.Focus(); return null; }
            text = day.ToString("dd'/'MM'/'yyyy");
        }
        bool same = text.ReplaceLineEndings("\n") == f.Field.Value.ReplaceLineEndings("\n") || f.Field.IsNumber && text.Trim().Length > 0 && FormService.ParseNumber(text, f.Field.Point) == FormService.StoredNumber(f.Field.Value);
        // Lo que no se ha tocado no se mira: si ya venía mal, no se puede encerrar a nadie en la casilla.
        if (!same && f.Field.Rule?.Problem(text, f.Field.IsNumber ? f.Field.Point : DecimalPoint) is { } wrong) { SetStatus($"{f.Field.Label}: {wrong}", Paleta.Bad); f.Box.Focus(); return null; }
        if (!stay) StopFilling();
        if (same) return Task.FromResult(true);
        RememberWritten(f.Field, text);
        return FillWrittenAsync(f.Field, text);
    }

    private async Task<bool> FillWrittenAsync(FormField field, string text)
    {
        DocumentSession? session = _session;
        if (await FillAsync(field, text)) return true;
        // No ha entrado: lo escrito vuelve a su casilla, salvo que ya se esté escribiendo en otro sitio.
        string why = _status.Text ?? "";
        if (session == _session && _filling?.Field.Name == field.Name) return false;
        if (session == _session && _filling is null && !WritingOnPage && Same(field) is { } again)
        {
            StartFilling(again);
            if (_filling is { } f) { f.Box.Text = text; f.Box.CaretIndex = text.Length; }
            SetStatus(why, Paleta.Bad);
        }
        else TellLost(field.Label, text);
        return false;
    }

    /// <summary>Tab. La siguiente se abre ya, sin esperar a que entre la que se deja: quien rellena no para de teclear, y esas letras son de la siguiente. Lo que se calcula con
    /// la de antes (un total) se pone al día en cuanto entra.</summary>
    private void StepField(FormField from, int by)
    {
        if (_filling is not null && LeaveField() is null) return;
        List<FormField> order = TabOrder();
        if (order.Count == 0) return;
        int at = order.FindIndex(f => f.Name == from.Name && f.ObjectNumber == from.ObjectNumber);
        if (at < 0) at = order.FindIndex(f => f.Name == from.Name);
        _focusField = null;
        Enter(order[((at + by) % order.Count + order.Count) % order.Count], clicked: false);
    }

    /// <summary>Tab, Espacio e Intro en una casilla que no se escribe; Tab a secas empieza por la primera.</summary>
    private bool FieldKey(Key key, bool ctrl, bool shift)
    {
        if (_preparing || ctrl || _tool is not (Tool.Select or Tool.Hand)) return false;
        if (key == Key.Tab && _session is { CanFill: true })
        {
            List<FormField> order = TabOrder();
            if (order.Count == 0) return false;
            if (_focusField is { } from) StepField(from, shift ? -1 : 1);
            else Enter(order.FirstOrDefault(f => f.Page >= CurrentPage()) ?? order[0], clicked: false);
            return true;
        }
        if (_focusField is not { } focus) return false;
        if (key == Key.Escape) { _focusField = null; foreach (PageView p in _pages) p.Redraw(); SetStatus(""); return true; }
        if (key is Key.Up or Key.Down && focus is { Kind: not (FormKind.Check or FormKind.Radio or FormKind.Signature or FormKind.Button), MultiSelect: false, Options.Count: > 0 })
        {
            int at = focus.Options.ToList().FindIndex(o => o.Value == focus.Value), to = Math.Clamp(at + (key == Key.Down ? 1 : -1), 0, focus.Options.Count - 1);
            if (to != at) _ = FillAsync(focus, focus.Options[to].Value);
            return true;
        }
        if (key is not (Key.Space or Key.Enter)) return false;
        Enter(focus, clicked: true);
        return true;
    }

    // ───────────────────────── Preparar ─────────────────────────

    private async Task PrepareFormAsync()
    {
        if (_session is not { } session) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!session.CanModify) { SetStatus(LockedMessage, Paleta.Bad); return; }
        if (!await CommitAllAsync() || !await SignedChangeAcceptedAsync()) return;
        SetTool(Tool.Select);
        Straighten();
        _preparing = true;
        _focusField = null;
        ShowFields(_everyField);
        SetStatus(_fields.Count == 0 ? T("Pon casillas con el panel de la derecha, o deja que se reconozcan solas.") : T("Clic en una casilla para moverla o cambiarla; doble clic, sus propiedades."));
        UpdatePanel();
    }

    private void StopPreparing()
    {
        if (!_preparing) return;
        _preparing = false;
        StopZone();
        if (_picked?.Field is not null) Pick(null);
        ShowFields(_everyField);
        UpdatePanel();
        SetStatus("");
    }

    private void BuildPreparePanel(StackPanel panel)
    {
        panel.Children.Add(Heading(T("Preparar formulario")));
        panel.Children.Add(Muted(T("Elige una casilla y arrastra en la página, o haz un clic, para ponerla.")));
        panel.Children.Add(ToolGrid(
            (Icons.FieldText, T("Texto"), () => _ = NewFieldAsync(FormKind.Text)), (Icons.FieldCheck, T("Marcar"), () => _ = NewFieldAsync(FormKind.Check)), (Icons.FieldRadio, T("Opciones"), () => _ = NewOptionsAsync()),
            (Icons.FieldCombo, T("Desplegable"), () => _ = NewFieldAsync(FormKind.Combo)), (Icons.FieldList, T("Lista"), () => _ = NewFieldAsync(FormKind.List)), (Icons.Signature, T("Firma"), () => _ = NewFieldAsync(FormKind.Signature)),
            (Icons.Pointer, T("Botón"), () => _ = NewFieldAsync(FormKind.Button))));
        panel.Children.Add(WideButton(Icons.Detect, T("Reconocerlas solas"), () => _ = OpenToolAsync(ToolCatalog.Find("reconocer-casillas")!)));
        if (_fields.Count > 1) panel.Children.Add(WideButton(Icons.Interleave, T("Orden de Tab…"), () => _ = TabOrderAsync()));
        if (_fields.Count > 0) panel.Children.Add(Muted(Plural(_fields.Select(f => f.Name).Distinct().Count(), T("campo"), T("campos")) + T(" en el documento.")));
        panel.Children.Add(WideButton(Icons.Close, T("Terminar (Esc)"), StopPreparing));
    }

    private static string KindName(FormKind kind) => kind switch
    {
        FormKind.Text => T("Casilla de texto"), FormKind.Check => T("Casilla para marcar"), FormKind.Radio => T("Opción"), FormKind.Combo => T("Desplegable"), FormKind.List => T("Lista"), FormKind.Button => T("Botón"), _ => T("Casilla de firma")
    };

    private async Task NewFieldAsync(FormKind kind)
    {
        (double, double) size = kind switch { FormKind.Check => (13, 13), FormKind.List => (140, 60), FormKind.Signature => (170, 50), FormKind.Button => (96, 22), _ => (150, 18) };
        await StartZoneAsync(new ZoneMode(KindName(kind), T("Arrastra en la página para ponerla con su tamaño, o haz un clic."), T("Poner"))
        {
            Immediate = true, DefaultSize = size,
            Run = async zones =>
            {
                var (page, area) = zones[0];
                string name = FormService.FreeName(_fields, kind);
                var field = new FormField { Page = page, Name = name, Kind = kind, Bounds = area, OnValue = "Si", Multiline = kind == FormKind.Text && area.Height > 34 };
                if (kind == FormKind.Button) field = field with { Caption = T("Vaciar"), Fill = "#E6E6E6", Border = "#8A8A8A", Action = new FieldAction(ActionKind.Clear) };
                if (!await RunEditAsync(b => FormService.Add(b, field), T("Casilla puesta. Doble clic para sus propiedades."))) return false;
                StopZone();
                PickField(_fields.FirstOrDefault(f => f.Name == name));
                return true;
            }
        });
    }

    private async Task NewOptionsAsync() => await StartZoneAsync(new ZoneMode(T("Opciones"), T("Un clic donde vaya cada opción. Al marcar una se desmarcan las demás."), T("Poner"))
    {
        Many = true, DefaultSize = (13, 13),
        Run = async zones =>
        {
            if (zones.Count < 2) { SetStatus(T("Hacen falta al menos dos opciones."), Paleta.Warn); return false; }
            string name = FormService.FreeName(_fields, FormKind.Radio);
            var options = zones.Select((z, i) => (z.Page, z.Area, T($"Opcion {i + 1}"))).ToList();
            if (!await RunEditAsync(b => FormService.AddOptions(b, name, "", options, false), T("Opciones puestas."))) return false;
            StopZone();
            PickField(_fields.FirstOrDefault(f => f.Name == name));
            return true;
        }
    });

    private void PickField(FormField? field)
    {
        _picked = field is null ? null : new Picked(_pages[field.Page], null, null, field);
        ShowPicked();
        UpdatePanel();
    }

    private void BuildFieldPanel(StackPanel panel, FormField field)
    {
        panel.Children.Add(Heading(KindName(field.Kind)));
        panel.Children.Add(new Label { Text = field.Name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold });
        if (field.Tooltip.Length > 0 && field.Tooltip != field.Name) panel.Children.Add(Muted(field.Tooltip));
        panel.Children.Add(Muted(T("Arrástrala para moverla o usa los tiradores para cambiar su tamaño.")));
        panel.Children.Add(WideButton(Icons.Tools, T("Propiedades…"), () => _ = FieldPropertiesAsync(field)));
        if (field.Kind is not (FormKind.Radio or FormKind.Button)) panel.Children.Add(WideButton(Icons.Copy, T("Otra igual"), () => _ = CloneFieldAsync(field)));
        if (field.Kind is not (FormKind.Radio or FormKind.Signature)) panel.Children.Add(WideButton(Icons.Grid, T("Repetirla…"), () => _ = RepeatFieldAsync(field)));
        panel.Children.Add(WideButton(Icons.Trash, T("Quitarla"), () => _ = RemoveFieldAsync(field)));
        panel.Children.Add(WideButton(Icons.Close, T("Terminar (Esc)"), StopPreparing));
    }

    private void ShowFieldMenu(PageView page, FormField field)
    {
        PickField(field);
        var menu = new ContextMenu();
        menu.Items.Add(Item(T("Propiedades…"), "", () => _ = FieldPropertiesAsync(field)));
        if (field.Kind is not (FormKind.Radio or FormKind.Button)) menu.Items.Add(Item(T("Otra igual"), "", () => _ = CloneFieldAsync(field)));
        if (field.Kind is not (FormKind.Radio or FormKind.Signature)) menu.Items.Add(Item(T("Repetirla…"), "", () => _ = RepeatFieldAsync(field)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(T("Quitarla"), "Delete", () => _ = RemoveFieldAsync(field)));
        _openMenu = menu;
        menu.Open(page);
    }

    private async Task RemoveFieldAsync(FormField field)
    {
        string name = field.Name;
        PickField(null);
        await RunEditAsync(b => FormService.Remove(b, name), field.Kind == FormKind.Radio ? T("Opciones quitadas.") : T("Casilla quitada."));
    }

    private async Task MoveFieldAsync(FormField field, PdfContentBounds to, string done)
    {
        string name = field.Name;
        int widget = WidgetOf(field);
        if (await RunEditAsync(b => FormService.Move(b, name, widget, to), done)) PickField(_fields.Where(f => f.Name == name).ElementAtOrDefault(widget));
    }

    private async Task CloneFieldAsync(FormField field)
    {
        string name = FormService.FreeName(_fields, field.Kind);
        double down = field.Bounds.Height + 4;
        PdfContentBounds b = field.Bounds;
        var copy = field with { Name = name, Tooltip = "", Value = "", Values = [], Bounds = new(b.Left, b.Bottom - down, b.Right, b.Top - down) };
        if (await RunEditAsync(x => FormService.Add(x, copy), T("Casilla copiada debajo."))) PickField(_fields.FirstOrDefault(f => f.Name == name));
    }

    private async Task FieldPropertiesAsync(FormField field)
    {
        if (await FieldToolAsync(field) is not { } tool) return;
        await OpenToolAsync(tool, tool.Defaults());
        // Con otro nombre o en otro sitio ya no se encuentra sola.
        if (_preparing) PickField(_fields.FirstOrDefault(f => f.Name == _changedTo && f.Page == field.Page) ?? _fields.FirstOrDefault(f => f.Name == field.Name));
    }

    // ───────────────────────── Pruebas con guion ─────────────────────────

    /// <summary>fields · fill nombre|valor (como si se escribiera) · tabfield n · prepare · addfield tipo x,y [x,y] · pickfield nombre · fieldprops clave=valor|… · endprepare</summary>
    private async Task<bool> RunFormCommandAsync(string command, string arg, Action<string> log)
    {
        string[] parts = arg.Split('|');
        switch (command)
        {
            case "fields":
                log($"  casillas: {_fields.Count} · {string.Join(" | ", _fields.Take(40).Select(f => $"{f.Name}={(f.Kind is FormKind.Check or FormKind.Radio ? f.On ? "x" : "" : f.Value)}"))}");
                return true;
            case "fill":
            {
                if (_fields.FirstOrDefault(f => f.Name == parts[0]) is not { } field) { log($"  FALLO: no hay casilla «{parts[0]}»"); return true; }
                if (field.Kind == FormKind.Text) { StartFilling(field); await Settle(100); _filling!.Box.Text = parts[1]; if (!await CommitFieldAsync()) log($"  no vale: {_status.Text}"); }
                else await FillAsync(field, parts[1..]);
                await Settle(100);
                return true;
            }
            case "prepare": await PrepareFormAsync(); await Settle(200); return true;
            case "endprepare": StopPreparing(); await Settle(100); return true;
            case "addfield":
                if (parts[0] == "Radio") await NewOptionsAsync(); else await NewFieldAsync(Enum.Parse<FormKind>(parts[0]));
                await Settle(100);
                return true;
            case "pressbutton": if (_fields.FirstOrDefault(f => f.Name == arg) is { } push) { await PressAsync(push); await Settle(200); log($"  al pulsar: {_status.Text}"); } else log($"  FALLO: no hay botón «{arg}»"); return true;
            case "taborder": await TabOrderAsync(); await Settle(200); return true;
            case "tabs": log($"  orden de Tab: {string.Join(" > ", TabOrder().Select(f => f.Name))}"); return true;
            case "savetabs": if (_zone?.Draw is not null && _saveOrder is { } save) await save(); else log("  FALLO: no se está ordenando"); await Settle(200); return true;
            case "repeatfield":
            {
                if (_picked?.Field is not { } one) { log("  FALLO: no hay ninguna casilla elegida"); return true; }
                DocumentTool again = RepeatTool(one);
                Dictionary<string, string> asked = again.Defaults();
                foreach (string p in parts) { string[] kv = p.Split('=', 2); if (!asked.ContainsKey(kv[0])) log($"  FALLO: no existe «{kv[0]}»"); asked[kv[0]] = kv[1]; }
                log(await RunToolAsync(again, asked, _ => { }, CancellationToken.None) is { } no ? $"  no se pudo: {no}" : $"  {_status.Text}");
                await LoadOverlaysAsync();
                await Settle(200);
                return true;
            }
            case "applyzones": await ApplyZonesAsync(); await Settle(200); return true;
            case "pickfield": PickField(_fields.FirstOrDefault(f => f.Name == arg)); await Settle(100); return true;
            case "openfield": _ = FieldPropertiesAsync(_picked!.Field!); await Settle(500); return true;
            case "fieldprops":
            {
                if (_picked?.Field is not { } field || await FieldToolAsync(field) is not { } tool) { log("  FALLO: no hay ninguna casilla elegida"); return true; }
                Dictionary<string, string> values = tool.Defaults();
                foreach (string p in parts) { string[] kv = p.Split('=', 2); if (!values.ContainsKey(kv[0])) log($"  FALLO: no existe «{kv[0]}»"); values[kv[0]] = kv[1].Replace("\\n", "\n"); }
                if (await RunToolAsync(tool, values, _ => { }, CancellationToken.None) is { } problem) log($"  no se pudo: {problem}");
                await LoadOverlaysAsync();
                await Settle(200);
                return true;
            }
        }
        return false;
    }
}

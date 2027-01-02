using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;

namespace CalioPdf.App.Views;

/// <summary>Las propiedades de una casilla, sus copias, el orden de Tab y lo que hacen los botones.</summary>
public sealed partial class MainWindow
{
    private const double PointsPerMm = 72 / 25.4;

    /// <summary>Cómo se llama ahora la casilla que se acaba de cambiar.</summary>
    private string? _changedTo;

    // ───────────────────────── Propiedades ─────────────────────────

    /// <summary>Las propiedades de una casilla, con el mismo formulario que las herramientas.</summary>
    private DocumentTool FieldTool(FormField field, FormScripts now, FieldAction? does)
    {
        string old = field.Name;
        bool text = field.Kind == FormKind.Text, group = field.Kind == FormKind.Radio || _fields.Count(f => f.Name == old) > 1, button = field.Kind == FormKind.Button, check = field.Kind == FormKind.Check;
        string others = string.Join(", ", _fields.Where(f => f.Kind == FormKind.Text && f.Name != old).Select(f => f.Name).Distinct().Take(30));
        PageGeometry sheet = _pages[field.Page].Geometry;
        static string Say(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        static (string, string)[] Yes(params (string, string)[] all) => all;
        // La casilla tal como se ve, en milímetros desde la esquina de arriba a la izquierda.
        var (ax, ay) = sheet.ToDevice(field.Bounds.Left, field.Bounds.Bottom, 1 / PointsPerMm);
        var (bx, by) = sheet.ToDevice(field.Bounds.Right, field.Bounds.Top, 1 / PointsPerMm);
        double[] place = [Math.Round(Math.Min(ax, bx), 2), Math.Round(Math.Min(ay, by), 2), Math.Round(Math.Abs(ax - bx), 2), Math.Round(Math.Abs(ay - by), 2)];

        var asks = new List<ToolField>
        {
            new("nombre", T("Nombre"), FieldKind.Text, field.Name), new("ayuda", T("Ayuda"), FieldKind.Text, field.Tooltip == field.Name ? "" : field.Tooltip) { Hint = T("Lo que se lee al pasar por ella.") }
        };
        if (!button)
        {
            asks.Add(new("obligatoria", T("Obligatoria"), FieldKind.Check, field.Required ? "sí" : "no"));
            asks.Add(new("fija", T("Que no se pueda cambiar"), FieldKind.Check, field.ReadOnly ? "sí" : "no"));
        }
        asks.Add(new("ver", T("Cuándo se ve"), FieldKind.Choice, field.Show.ToString())
        {
            Choices = Yes(("Visible", T("Siempre")), ("VisibleButDoesNotPrint", T("En la pantalla; al imprimir, no")), ("HiddenButPrintable", T("Solo al imprimir")), ("Hidden", T("Nunca: escondida")))
        });
        if (button)
        {
            asks.Add(new("rótulo", T("Lo que pone"), FieldKind.Text, field.Caption));
            asks.Add(new("acción", T("Al pulsarlo"), FieldKind.Choice, (does?.Kind ?? ActionKind.Clear).ToString()) { Choices = Yes(("Clear", T("Vacía el formulario")), ("Print", T("Imprime")), ("Page", T("Va a una página")), ("Web", T("Abre una web"))) });
            asks.Add(new("página", T("Página"), FieldKind.Number, $"{(does?.Page ?? 0) + 1}") { Min = 1, Max = Math.Max(1, _pages.Count), When = "acción=Page" });
            asks.Add(new("dirección", T("Dirección"), FieldKind.Text, does?.Address ?? "") { Hint = T("https://…"), When = "acción=Web" });
        }
        if (text && !group)
        {
            asks.Add(new("líneas", T("Varias líneas"), FieldKind.Check, field.Multiline ? "sí" : "no") { Section = T("Lo que se escribe") });
            asks.Add(new("límite", T("Letras como mucho"), FieldKind.Number, field.MaxLength.ToString()) { Min = 0, Max = 5000, Hint = T("0: sin límite.") });
            asks.Add(new("cuadros", T("Un cuadro por letra"), FieldKind.Check, field.Comb ? "sí" : "no") { Hint = T("Necesita un límite. Para un IBAN o un código.") });
            if (now.Own) asks.Add(new("propio", T("Dejar sus cálculos como están"), FieldKind.Check, "sí") { Hint = T("Los puso otro programa.") });
            string? when = now.Own ? "propio=no" : null;
            asks.Add(new("formato", T("Formato"), FieldKind.Choice, now.Format.ToString()) { When = when, Choices = [("None", T("Ninguno")), ("Number", T("Número", "cifra")), ("Money", T("Euros")), ("Percent", T("Porcentaje")), ("Date", T("Fecha"))] });
            asks.Add(new("decimales", T("Decimales"), FieldKind.Number, now.Decimals.ToString()) { Min = 0, Max = 6, When = "formato=Number|Money|Percent" });
            asks.Add(new("admite", T("Solo admite"), FieldKind.Choice, (now.Rule?.Kind ?? RuleKind.None).ToString())
            {
                When = when, Choices = [("None", T("Cualquier cosa")), ("Range", T("Un número entre dos")), ("SpanishId", T("Un NIF, NIE o CIF")), ("Iban", T("Un IBAN")), ("PostCode", T("Un código postal")), ("Email", T("Un correo")), ("Mask", T("Un código con esta forma"))]
            });
            asks.Add(new("mínimo", T("Desde"), FieldKind.Text, now.Rule?.Min?.ToString("0.##########", Texts.Culture) ?? "") { When = "admite=Range", Hint = T("Vacío: sin mínimo") });
            asks.Add(new("máximo", T("Hasta"), FieldKind.Text, now.Rule?.Max?.ToString("0.##########", Texts.Culture) ?? "") { When = "admite=Range", Hint = T("Vacío: sin máximo") });
            asks.Add(new("máscara", T("Forma del código"), FieldKind.Text, now.Rule?.Mask ?? "") { When = "admite=Mask", Hint = T("9, una cifra; A, una letra; O, las dos; X, lo que sea") });
            asks.Add(new("cálculo", T("Se calcula sola"), FieldKind.Choice, now.Total.ToString()) { When = when, Choices = [("None", T("No")), ("Sum", T("Suma")), ("Product", T("Multiplicación")), ("Average", T("Media")), ("Minimum", T("La menor")), ("Maximum", T("La mayor")), ("Formula", T("Con una fórmula"))] });
            asks.Add(new("de", T("Con estas casillas"), FieldKind.Lines, string.Join('\n', now.Of)) { When = "cálculo=Sum|Product|Average|Minimum|Maximum", Hint = T("Una por línea. Hay: ") + others });
            asks.Add(new("fórmula", T("Fórmula"), FieldKind.Text, now.Formula) { When = "cálculo=Formula", Hint = T("Por ejemplo: (Cantidad * Precio) - Descuento. Hay: ") + others });
        }
        if (field.Kind is FormKind.Combo or FormKind.List && !group) asks.Add(new("opciones", T("Opciones"), FieldKind.Lines, string.Join('\n', field.Options.Select(o => o.Text))) { Hint = T("Una por línea.") });
        if (field.Kind == FormKind.Combo && !group) asks.Add(new("otra", T("Se puede escribir otra"), FieldKind.Check, field.Editable ? "sí" : "no"));
        if (!group)
        {
            asks.Add(new("borde", T("Borde"), FieldKind.Choice, field.Border is null ? "no" : field.Edge.ToString()) { Section = T("Aspecto"), Choices = [("no", T("Sin borde")), ("Solid", T("Continuo")), ("Dashed", T("Discontinuo")), ("Underline", T("Solo la línea de abajo")), ("Beveled", T("En relieve")), ("Inset", T("Hundido"))] });
            asks.Add(new("grosor", T("Grosor del borde"), FieldKind.Number, Say(field.Line)) { Min = 0.25, Max = 12, Step = 0.5, When = "borde=Solid|Dashed|Underline|Beveled|Inset" });
            asks.Add(new("color-borde", T("Color del borde"), FieldKind.Color, field.Border ?? "#000000") { When = "borde=Solid|Dashed|Underline|Beveled|Inset" });
            asks.Add(new("fondo", T("Con fondo"), FieldKind.Check, field.Fill is null ? "no" : "sí"));
            asks.Add(new("color-fondo", T("Color del fondo"), FieldKind.Color, field.Fill ?? "#FFFFFF") { When = "fondo=sí" });
            if (field.Kind != FormKind.Signature) asks.Add(new("color-letra", check ? T("Color de la marca") : T("Color de la letra"), FieldKind.Color, field.Ink));
            if (check) asks.Add(new("marca", T("Marca"), FieldKind.Choice, field.Mark.ToString()) { Choices = [("Check", T("Visto")), ("Cross", T("Cruz")), ("Circle", T("Círculo")), ("Square", T("Cuadrado")), ("Diamond", T("Rombo")), ("Star", T("Estrella"))] });
            if (!check && field.Kind != FormKind.Signature) asks.Add(new("letra", T("Tamaño de la letra"), FieldKind.Number, field.FontSize.ToString(CultureInfo.InvariantCulture)) { Min = 0, Max = 72, Hint = T("0: según la altura.") });
            if (text || field.Kind == FormKind.Combo) asks.Add(new("lado", T("Alineación"), FieldKind.Choice, field.Align.ToString()) { Choices = [("Left", T("Izquierda")), ("Center", T("Centro")), ("Right", T("Derecha"))] });
            string[] keys = ["izquierda", "arriba", "ancho", "alto"], labels = [T("Desde la izquierda"), T("Desde arriba"), T("Ancho"), T("Alto")];
            for (int n = 0; n < 4; n++) asks.Add(new(keys[n], labels[n], FieldKind.Number, Say(place[n])) { Min = n < 2 ? -1000 : 1, Max = 5000, Section = n == 0 ? T("Sitio y medida (mm)") : null });
        }

        return new DocumentTool("casilla", "", KindName(field.Kind), "", "", input =>
        {
            string name = input.Text("nombre").Trim();
            if (name.Length == 0) throw new ToolError(T("la casilla necesita un nombre."));
            if (name.Contains('.') && name != old) throw new ToolError(T("el nombre no puede llevar puntos."));
            string[] Lines(string key) => input.Text(key).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            FormField to = field with { Name = name, Tooltip = input.Text("ayuda").Trim(), Required = input.On("obligatoria"), ReadOnly = button ? field.ReadOnly : input.On("fija"), Show = Enum.TryParse(input.Text("ver"), out PdfFormFieldVisibility show) ? show : field.Show };
            if (text) to = to with { Multiline = input.On("líneas"), MaxLength = input.Integer("límite"), Comb = input.On("cuadros") && input.Integer("límite") > 0 };
            if (field.Kind is FormKind.Combo or FormKind.List && !group)
            {
                if (Lines("opciones") is not { Length: > 0 } options) throw new ToolError(T("hace falta al menos una opción."));
                // Lo que se ve puede no ser lo que se guarda («España», «ES»): la que sigue estando conserva lo suyo.
                to = to with { Options = options.SequenceEqual(field.Options.Select(o => o.Text)) ? field.Options : [.. options.Distinct().Select(o => (field.Options.FirstOrDefault(x => x.Text == o).Value ?? o, o))], Editable = input.On("otra") };
            }
            if (!group)
            {
                bool framed = Enum.TryParse(input.Text("borde"), out PdfFormFieldBorderStyle edge);
                to = to with
                {
                    FontSize = input.Number("letra", field.FontSize), Align = Enum.TryParse(input.Text("lado"), out PdfTextFieldAlignment side) ? side : field.Align, Border = framed ? input.Text("color-borde") : null, Edge = framed ? edge : default,
                    Line = framed ? input.Number("grosor", 1) : field.Line, Fill = input.On("fondo") ? input.Text("color-fondo") : null, Ink = input.Text("color-letra") is { Length: 7 } ink ? ink : field.Ink,
                    Mark = Enum.TryParse(input.Text("marca"), out PdfCheckBoxMark mark) ? mark : field.Mark
                };
                double[] asked = [input.Number("izquierda", place[0]), input.Number("arriba", place[1]), input.Number("ancho", place[2]), input.Number("alto", place[3])];
                // Solo si se ha cambiado: lo que se enseña va redondeado, y la casilla se iría corriendo un poco cada vez.
                if (asked.Zip(place).Any(p => Math.Abs(p.First - p.Second) > 0.004))
                {
                    var (x0, y0) = sheet.ToUser(asked[0], asked[1], 1 / PointsPerMm);
                    var (x1, y1) = sheet.ToUser(asked[0] + asked[2], asked[1] + asked[3], 1 / PointsPerMm);
                    to = to with { Bounds = new PdfContentBounds(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1)) };
                    if (to.Bounds.Right <= sheet.CropLeft || to.Bounds.Left >= sheet.CropRight || to.Bounds.Top <= sheet.CropBottom || to.Bounds.Bottom >= sheet.CropTop) throw new ToolError(T("con esas medidas la casilla queda fuera de la página."));
                }
            }
            if (button)
            {
                Enum.TryParse(input.Text("acción"), out ActionKind kind);
                to = to with { Caption = input.Text("rótulo").Trim(), Action = kind == ActionKind.Clear && does is { Kind: ActionKind.Clear } ? does : new FieldAction(kind, input.Integer("página", 1) - 1, input.Text("dirección").Trim()) };
            }
            FormScripts? scripts = null;
            if (text && !group && !(now.Own && input.On("propio")))
            {
                Enum.TryParse(input.Text("formato"), out FormFormat format);
                Enum.TryParse(input.Text("cálculo"), out FormTotal total);
                string[] of = Lines("de");
                HashSet<string> known = [.. FormService.Read(input.Bytes, hidden: true).Select(f => f.Name)];
                if (total == FormTotal.Formula)
                {
                    if (input.Text("fórmula").Trim().Length == 0) throw new ToolError(T("escribe la fórmula."));
                    if (Formula.Parse(input.Text("fórmula"), known, out string problem) is not { } formula) throw new ToolError(problem);
                    if (formula.Names.Contains(old)) throw new ToolError(T("una casilla no se puede calcular con ella misma."));
                }
                else if (total != FormTotal.None)
                {
                    if (of.Length == 0) throw new ToolError(T("escribe con qué casillas se calcula."));
                    if (of.FirstOrDefault(o => !known.Contains(o) || o == old) is { } wrong) throw new ToolError(T($"no hay otra casilla que se llame «{wrong}»."));
                }
                scripts = new FormScripts(format, input.Integer("decimales", 2), total) { Of = of, Formula = input.Text("fórmula"), Rule = Rule(input, format) };
            }
            byte[] made = FormService.Change(input.Bytes, old, to, scripts);
            _changedTo = FormService.After(old, name);
            return ToolResult.Of(made, T("Casilla cambiada."));
        }) { Fields = asks, Accept = T("Cambiar") };
    }

    /// <summary>Lo que se ha pedido que admita.</summary>
    private static FormRule? Rule(ToolInput input, FormFormat format)
    {
        if (!Enum.TryParse(input.Text("admite"), out RuleKind kind) || kind == RuleKind.None) return null;
        if (kind != RuleKind.Range && format != FormFormat.None) throw new ToolError(T("con un formato de número o de fecha solo se puede pedir «Un número entre dos»."));
        if (kind == RuleKind.Range && format == FormFormat.Date) throw new ToolError(T("una fecha no se puede comparar con un número."));
        if (kind == RuleKind.Mask)
        {
            string mask = input.Text("máscara").Trim();
            return mask.Length is > 0 and <= 60 ? new FormRule(kind, Mask: mask) : throw new ToolError(T("escribe la forma del código, como 99-AAA."));
        }
        if (kind != RuleKind.Range) return new FormRule(kind);
        double? Limit(string key) => input.Text(key).Trim() is not { Length: > 0 } said ? null : FormService.ParseNumber(said, Texts.DecimalPoint) ?? throw new ToolError(T($"«{said}» no es un número."));
        double? from = Limit("mínimo"), to = Limit("máximo");
        if (from is null && to is null) throw new ToolError(T("escribe desde qué número o hasta cuál."));
        return from > to ? throw new ToolError(T("el primer número es mayor que el segundo.")) : new FormRule(kind, from, to);
    }

    private async Task<DocumentTool?> FieldToolAsync(FormField field)
    {
        if (_session is not { } session) return null;
        byte[] bytes = session.Bytes;
        if (field.Kind == FormKind.Button)
        {
            if (await ActionOfAsync(session, field) is { } does) return FieldTool(field, new FormScripts(), does);
            SetStatus(T("Lo puso otro programa y hace algo que aquí no se entiende: solo se puede mover o quitar."), Paleta.Warn);
            return null;
        }
        FormScripts scripts = field.Kind == FormKind.Text ? await Task.Run(() => FormService.ReadScripts(bytes, field.Name)) : new FormScripts();
        return session == _session ? FieldTool(field, scripts, null) : null;
    }

    // ───────────────────────── Repetir ─────────────────────────

    /// <summary>Copias de una casilla: en otras páginas, o en filas y columnas.</summary>
    private DocumentTool RepeatTool(FormField field)
    {
        PageGeometry[] sheets = [.. _pages.Select(p => p.Geometry)];
        string name = field.Name;
        int widget = WidgetOf(field);
        bool button = field.Kind == FormKind.Button;
        List<ToolField> asks =
        [
            new("dónde", T("Dónde"), FieldKind.Choice, sheets.Length > 1 ? "páginas" : "tabla") { Choices = [("páginas", T("En el mismo sitio de otras páginas")), ("tabla", T("Aquí, en filas y columnas"))] },
            new("páginas", T("Páginas"), FieldKind.Pages) { When = "dónde=páginas" },
            new("filas", T("Filas"), FieldKind.Number, "5") { Min = 1, Max = 500, When = "dónde=tabla" }, new("columnas", T("Columnas"), FieldKind.Number, "1") { Min = 1, Max = 100, When = "dónde=tabla" },
            new("hueco-abajo", T("Hueco entre filas (mm)"), FieldKind.Number, "2") { Min = 0, Max = 500, Step = 0.5, When = "dónde=tabla" }, new("hueco-lado", T("Hueco entre columnas (mm)"), FieldKind.Number, "2") { Min = 0, Max = 500, Step = 0.5, When = "dónde=tabla" }
        ];
        if (!button) asks.Add(new("juntas", T("Con el mismo dato: lo que se escriba en una sale en todas"), FieldKind.Check, "no"));
        return new DocumentTool("repetir-casilla", "", T("Repetir la casilla"), "", T("Cada copia es igual que ella, con su formato y lo que admite"), input =>
        {
            List<(int Page, PdfContentBounds Bounds)> places = [];
            if (input.Text("dónde") == "tabla") places.AddRange(FormService.Grid(field, input.Integer("columnas", 1), input.Integer("filas", 1), input.Number("hueco-lado") * PointsPerMm, input.Number("hueco-abajo") * PointsPerMm, sheets[field.Page].Rotation));
            else
            {
                // El mismo sitio tal como se ve, contando desde arriba a la izquierda, aunque la otra página esté girada o recortada.
                var (ax, ay) = sheets[field.Page].ToDevice(field.Bounds.Left, field.Bounds.Bottom, 1);
                var (bx, by) = sheets[field.Page].ToDevice(field.Bounds.Right, field.Bounds.Top, 1);
                foreach (int page in Core.Tools.PageRange.Parse(input.Text("páginas"), sheets.Length).Where(p => p != field.Page))
                {
                    var (x0, y0) = sheets[page].ToUser(ax, ay, 1);
                    var (x1, y1) = sheets[page].ToUser(bx, by, 1);
                    places.Add((page, new PdfContentBounds(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1))));
                }
            }
            int all = places.Count;
            places.RemoveAll(p => sheets[p.Page] is var s && (p.Bounds.Right > s.CropRight + 1 || p.Bounds.Left < s.CropLeft - 1 || p.Bounds.Top > s.CropTop + 1 || p.Bounds.Bottom < s.CropBottom - 1));
            if (places.Count == 0) throw new ToolError(all == 0 ? T("con eso no sale ninguna copia.") : T("no cabe ninguna copia en la página."));
            return ToolResult.Of(FormService.Repeat(input.Bytes, name, widget, places, input.On("juntas")), (places.Count == 1 ? T("Una copia puesta.") : T($"{places.Count} copias puestas.")) + (all > places.Count ? T($" {all - places.Count} no caben y se han quedado fuera.") : ""));
        }) { Fields = asks, Accept = T("Repetir") };
    }

    private async Task RepeatFieldAsync(FormField field)
    {
        DocumentTool tool = RepeatTool(field);
        await OpenToolAsync(tool, tool.Defaults());
    }

    // ───────────────────────── El orden de Tab ─────────────────────────

    private static readonly IBrush OrderFill = new SolidColorBrush(Color.Parse("#3D6FB6")), OrderDone = new SolidColorBrush(Color.Parse("#2E7D32"));
    private Func<Task>? _saveOrder;

    /// <summary>Cada casilla enseña su número, y se pulsan en el orden en que se van a rellenar.</summary>
    private async Task TabOrderAsync()
    {
        var chosen = new List<FormField>();
        bool IsChosen(FormField f) => chosen.Any(c => c.Name == f.Name && c.ObjectNumber == f.ObjectNumber);
        List<FormField> Now(int page) => [.. chosen.Where(c => c.Page == page), .. InTabOrder(_pages[page], _fields.Where(f => f.Page == page)).Where(f => !IsChosen(f))];
        async Task Set(Core.Forms.TabOrder order)
        {
            int[] pages = [.. (order == Core.Forms.TabOrder.List ? chosen : _fields).Select(f => f.Page).Distinct()];
            var lists = pages.ToDictionary(p => p, p => order == Core.Forms.TabOrder.List ? Now(p).Select(f => (f.Name, WidgetOf(f))).ToList() : []);
            if (pages.Length == 0) { SetStatus(T("Pulsa antes las casillas, en su orden."), Paleta.Warn); return; }
            if (await RunEditAsync(b => pages.Aggregate(b, (bytes, p) => FormService.SetTabOrder(bytes, p, order, lists[p])), T("Orden de Tab cambiado."))) StopZone();
        }
        _saveOrder = () => Set(Core.Forms.TabOrder.List);
        await StartZoneAsync(new ZoneMode(T("Orden de Tab"), T("Pulsa las casillas en el orden en que se rellenan. Las que no pulses van detrás, como estaban."), "")
        {
            Immediate = true,
            Options = panel =>
            {
                panel.Children.Add(WideButton(Icons.Check, T("Guardar este orden"), () => _ = _saveOrder!()));
                if (chosen.Count > 0) panel.Children.Add(WideButton(Icons.Undo, T($"Quitar la última ({chosen.Count})"), () => { chosen.RemoveAt(chosen.Count - 1); ShowZones(); }));
                panel.Children.Add(WideButton(Icons.SpreadAcross, T("Ponerlas por filas"), () => _ = Set(Core.Forms.TabOrder.Rows)));
                panel.Children.Add(WideButton(Icons.EdgeLeft, T("Ponerlas por columnas"), () => _ = Set(Core.Forms.TabOrder.Columns)));
            },
            Click = (at, point) =>
            {
                if (FieldAt(at, point) is not { } field) return Task.CompletedTask;
                if (!IsChosen(field)) chosen.Add(field); else chosen.RemoveAll(c => c.Name == field.Name && c.ObjectNumber == field.ObjectNumber);
                ShowZones();
                return Task.CompletedTask;
            },
            Draw = (at, context) =>
            {
                int number = 0;
                foreach (FormField field in Now(at.PageIndex))
                {
                    Rect r = at.FromUser(field.Bounds);
                    var label = new FormattedText($"{++number}", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.White);
                    var badge = new Rect(r.X, r.Y, Math.Max(16, label.Width + 8), 16);
                    context.DrawRectangle(IsChosen(field) ? OrderDone : OrderFill, null, badge, 3, 3);
                    context.DrawText(label, new Point(badge.Center.X - label.Width / 2, badge.Center.Y - label.Height / 2));
                }
            },
            Run = _ => Task.FromResult(true)
        });
    }

    // ───────────────────────── Pulsar un botón ─────────────────────────

    private static Task<FieldAction?> ActionOfAsync(Core.Documents.DocumentSession session, FormField field) => Task.Run(() => { lock (session.EngineLock) return FormService.ActionOf(session.Engine, field); });

    /// <summary>Hace lo que dice un botón del formulario, si es de las cosas que se saben hacer. El programa que lleve dentro no se ejecuta nunca.</summary>
    private async Task PressAsync(FormField field)
    {
        if (_session is not { } session) return;
        FieldAction? does = await ActionOfAsync(session, field);
        if (session != _session) return;
        switch (does?.Kind)
        {
            case ActionKind.Clear: await RunEditAsync(b => FormService.Clear(b, out _, does.Clears), T("Formulario vaciado. Ctrl+Z lo devuelve."), fill: true); break;
            case ActionKind.Print: await PrintAsync(); break;
            case ActionKind.Page when does.Page < _pages.Count: GoToPage(does.Page); break;
            case ActionKind.Web: await FollowAsync(does.Address); break;
            default: SetStatus(T("Ese botón lleva un programa dentro del PDF, y aquí no se ejecuta.")); break;
        }
    }
}

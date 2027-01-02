using System.Globalization;
using System.Text.RegularExpressions;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Fonts;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Core.Forms;

public enum FormKind { Text, Check, Radio, Combo, List, Button, Signature }

/// <summary>Cómo se escribe lo que se rellena: lo que en Acrobat es la pestaña «Formato».</summary>
public enum FormFormat { None, Number, Money, Percent, Date }

/// <summary>Con qué se calcula solo: lo que en Acrobat es la pestaña «Calcular».</summary>
public enum FormTotal { None, Sum, Product, Average, Minimum, Maximum, Formula }

/// <summary>Cómo se pasa de una casilla a otra con Tab: lo que dice la página (<c>/Tabs</c>).</summary>
public enum TabOrder { Rows, Columns, List }

/// <summary>Lo que hace sola una casilla de texto: su formato, su cuenta y lo que admite.</summary>
public sealed record FormScripts(FormFormat Format = FormFormat.None, int Decimals = 2, FormTotal Total = FormTotal.None)
{
    /// <summary>Con qué casillas se calcula el total.</summary>
    public IReadOnlyList<string> Of { get; init; } = [];
    /// <summary>La cuenta escrita a mano, con <see cref="FormTotal.Formula"/>.</summary>
    public string Formula { get; init; } = "";
    public FormRule? Rule { get; init; }
    /// <summary>Los puso otro programa y no se entienden: al cambiar la casilla se dejan como están.</summary>
    public bool Own { get; init; }
}

/// <summary>Una casilla de un formulario en su página. Un campo puede tener varias (los botones de opción).</summary>
public sealed record FormField
{
    public int Page { get; init; }
    public int ObjectNumber { get; init; }
    public int Generation { get; init; }
    public string Name { get; init; } = "";
    public FormKind Kind { get; init; }
    /// <summary>En el espacio de usuario del PDF.</summary>
    public PdfContentBounds Bounds { get; init; } = new(0, 0, 0, 0);
    public string Value { get; init; } = "";
    public IReadOnlyList<string> Values { get; init; } = [];
    /// <summary>Casillas y botones de opción: lo que vale esta cuando está marcada.</summary>
    public string OnValue { get; init; } = "";
    public string Tooltip { get; init; } = "";
    public string Default { get; init; } = "";
    public IReadOnlyList<(string Value, string Text)> Options { get; init; } = [];
    public bool ReadOnly { get; init; }
    public bool Required { get; init; }
    public bool Multiline { get; init; }
    public bool Password { get; init; }
    public bool Comb { get; init; }
    public bool Editable { get; init; }
    public bool MultiSelect { get; init; }
    public int MaxLength { get; init; }
    /// <summary>0: la letra se ajusta sola a la casilla.</summary>
    public double FontSize { get; init; }
    public PdfTextFieldAlignment Align { get; init; }
    /// <summary>Se calcula sola con otras casillas.</summary>
    public bool Computed { get; init; }
    /// <summary>Día/mes/año.</summary>
    public bool IsDate { get; init; }
    /// <summary>Tiene formato de número, importe o porcentaje.</summary>
    public bool IsNumber { get; init; }
    /// <summary>Con número: su formato es «1,234.50», como en Estados Unidos. Lo escrito en ella se lee así, igual que en Acrobat.</summary>
    public bool Point { get; init; }
    /// <summary>Qué se admite en ella.</summary>
    public FormRule? Rule { get; init; }
    /// <summary>Color del borde, del fondo y de la letra, #RRGGBB. El borde y el fondo pueden faltar.</summary>
    public string? Border { get; init; } = "#000000";
    public string? Fill { get; init; } = "#FFFFFF";
    public string Ink { get; init; } = "#000000";
    public double Line { get; init; } = 1;
    public PdfFormFieldBorderStyle Edge { get; init; }
    /// <summary>Con qué se marca una casilla de marcar.</summary>
    public PdfCheckBoxMark Mark { get; init; }
    public PdfFormFieldVisibility Show { get; init; }
    /// <summary>Lo que pone en un botón, y lo que hace al pulsarlo.</summary>
    public string Caption { get; init; } = "";
    public FieldAction? Action { get; init; }
    /// <summary>Su puesto en la lista de la página, y si Tab va por esa lista.</summary>
    public int Place { get; init; }
    public TabOrder Order { get; init; }
    /// <summary>Sin borde ni fondo: para un impreso que ya trae dibujados sus huecos.</summary>
    public bool Bare { get => Border is null && Fill is null; init { if (value) Border = Fill = null; } }

    public bool On => Kind is FormKind.Check or FormKind.Radio && OnValue.Length > 0 && Value == OnValue;
    /// <summary>Se ve en la pantalla: ni está escondida ni mide tan poco que nadie sabría que está.</summary>
    public bool Visible { get; init; } = true;
    public bool Fillable => !ReadOnly && !Computed && Kind is not (FormKind.Button or FormKind.Signature);
    /// <summary>Lo que se enseña de ella: la ayuda que escribió su autor o, si no, su nombre.</summary>
    public string Label => Tooltip.Length > 0 ? Tooltip : Name;
}

/// <summary>Formularios: leer sus casillas, rellenarlas con sus cálculos y su formato, y crearlas o cambiarlas.</summary>
public static partial class FormService
{
    private const long ReadOnlyFlag = 1, RequiredFlag = 1 << 1, MultilineFlag = 1 << 12, PasswordFlag = 1 << 13, RadioFlag = 1 << 15, PushFlag = 1 << 16,
        ComboFlag = 1 << 17, EditFlag = 1 << 18, MultiFlag = 1 << 21, CombFlag = 1 << 24, HiddenFlag = 1 << 1;

    public static IReadOnlyList<FormField> Read(byte[] bytes, bool hidden = false) => Read(TextEditService.OpenDocument(bytes), hidden);

    /// <param name="hidden">También las que están escondidas: para prepararlas, para las cuentas y para no repetir un nombre.</param>
    public static IReadOnlyList<FormField> Read(PdfDocument document, bool hidden = false)
    {
        if (!HasForm(document)) return [];
        var fields = new List<FormField>();
        IReadOnlyList<PdfFormFieldScript> scripts;
        try { scripts = PdfFormCalculation.ReadScripts(document); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { scripts = []; }
        HashSet<string> computed = [.. scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Calculate).Select(s => s.FieldName)];
        HashSet<string> dates = [.. scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Format && s.Script.TrimStart().StartsWith("AFDate_", StringComparison.Ordinal) && s.Script.Contains("dd/mm/yyyy")).Select(s => s.FieldName)];
        HashSet<string> numbers = [.. scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Format && s.Script.Length < 2000 && NumberScript().IsMatch(s.Script)).Select(s => s.FieldName)];
        HashSet<string> points = [.. scripts.Where(s => numbers.Contains(s.FieldName) && s.Trigger == PdfFormScriptTrigger.Format && WithPoint(s.Script)).Select(s => s.FieldName)];
        ILookup<string, PdfFormFieldScript> checks = scripts.Where(s => s.Trigger is PdfFormScriptTrigger.Validate or PdfFormScriptTrigger.Keystroke).ToLookup(s => s.FieldName);
        IReadOnlyList<PageNode> nodes = PdfAccess.Pages(document);
        int pages = PdfDocumentInformation.Read(document).PageCount;
        for (int page = 0; page < pages; page++)
        {
            TabOrder order = page < nodes.Count ? OrderOf(document, nodes[page].Dictionary) : TabOrder.Rows;
            foreach (PdfFormWidgetInfo w in PdfFormWidgetReader.ReadPage(document, page))
            {
                if (w.FieldName.Length == 0 || !hidden && (w.AnnotationFlags & HiddenFlag) != 0) continue;
                FormKind? kind = w.FieldKind switch
                {
                    PdfFormFieldKind.Text => FormKind.Text,
                    PdfFormFieldKind.Button => (w.Flags & PushFlag) != 0 ? FormKind.Button : (w.Flags & RadioFlag) != 0 ? FormKind.Radio : FormKind.Check,
                    PdfFormFieldKind.Choice => (w.Flags & ComboFlag) != 0 ? FormKind.Combo : FormKind.List,
                    PdfFormFieldKind.Signature => FormKind.Signature,
                    _ => null
                };
                if (kind is not { } k) continue;
                Match size = FontSizeOf().Match(Short(w.DefaultAppearance, 500));
                PdfDictionary? marks = k is FormKind.Check or FormKind.Radio or FormKind.Button ? MarksOf(document, w.ObjectNumber, w.Generation) : null;
                double letter = size.Success && double.TryParse(size.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double said) && double.IsFinite(said) ? said : 0;
                fields.Add(new FormField
                {
                    Page = page, ObjectNumber = w.ObjectNumber, Generation = w.Generation, Name = w.FieldName, Kind = k,
                    Bounds = new PdfContentBounds(Math.Min(w.Left, w.Right), Math.Min(w.Bottom, w.Top), Math.Max(w.Left, w.Right), Math.Max(w.Bottom, w.Top)),
                    Value = k == FormKind.Signature ? HasSignature(document, w.ObjectNumber, w.Generation) ? "firmada" : "" : w.Value.TrimStart('/'), Values = w.Values, OnValue = w.OnValue.TrimStart('/'), Tooltip = w.Tooltip, Default = w.DefaultValue.TrimStart('/'),
                    Options = [.. w.Options.Select(o => (o.ExportValue, o.DisplayValue))],
                    Visible = (w.AnnotationFlags & 32) == 0 && Math.Abs(w.Right - w.Left) > 3 && Math.Abs(w.Top - w.Bottom) > 3,
                    ReadOnly = (w.Flags & ReadOnlyFlag) != 0, Required = (w.Flags & RequiredFlag) != 0,
                    Multiline = k == FormKind.Text && (w.Flags & MultilineFlag) != 0, Password = k == FormKind.Text && (w.Flags & PasswordFlag) != 0,
                    Comb = k == FormKind.Text && (w.Flags & CombFlag) != 0 && w.MaximumLength > 0, MaxLength = Math.Max(0, w.MaximumLength),
                    Editable = k == FormKind.Combo && (w.Flags & EditFlag) != 0, MultiSelect = k == FormKind.List && (w.Flags & MultiFlag) != 0,
                    FontSize = letter, Align = w.Alignment, Border = Hex(w.BorderColor), Fill = Hex(w.BackgroundColor), Ink = InkOf(Short(w.DefaultAppearance, 500)), Line = Math.Clamp(w.BorderWidth, 0, 12), Edge = w.BorderStyle,
                    Show = ShowOf(w.AnnotationFlags), Place = w.AnnotationIndex, Order = order,
                    Mark = k == FormKind.Button ? default : MarkOf(marks), Caption = k == FormKind.Button ? PdfAccess.ReadText(marks is null ? null : PdfAccess.Get(document, marks, "CA")) ?? "" : "",
                    Rule = k == FormKind.Text && checks.Contains(w.FieldName) ? FormRule.Read(checks[w.FieldName].FirstOrDefault(s => s.Trigger == PdfFormScriptTrigger.Validate)?.Script, checks[w.FieldName].FirstOrDefault(s => s.Trigger == PdfFormScriptTrigger.Keystroke)?.Script) : null,
                    Computed = computed.Contains(w.FieldName), IsDate = dates.Contains(w.FieldName), IsNumber = numbers.Contains(w.FieldName), Point = points.Contains(w.FieldName)
                });
            }
        }
        return fields;
    }

    public static bool HasForm(PdfDocument document) =>
        PdfAccess.Get(document, document.Trailer, "Root") is PdfDictionary root && PdfAccess.Get(document, root, "AcroForm") is PdfDictionary form
        && PdfAccess.Get(document, form, "Fields") is PdfArray { Count: > 0 };

    /// <summary>La casilla ya lleva una firma. Se mira en ella y en quien la contiene, que es donde la dejan algunos programas.</summary>
    private static bool HasSignature(PdfDocument document, int number, int generation)
    {
        PdfDictionary? node;
        try { node = PdfAccess.Resolve(document, new PdfIndirectReference(number, generation)) as PdfDictionary; }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return false; }
        for (int up = 0; node is not null && up < 32; up++)
        {
            // Un diccionario cualquiera no es una firma: con uno falso, el formulario se firmaba sin fijar el dibujo de las casillas.
            if (PdfAccess.Get(document, node, "V") is PdfDictionary v && PdfAccess.Get(document, v, "ByteRange") is PdfArray && PdfAccess.Get(document, v, "Contents") is PdfString) return true;
            node = PdfAccess.Get(document, node, "Parent") as PdfDictionary;
        }
        return false;
    }

    /// <summary>Muchos formularios traen las casillas sin dibujar y piden al visor que lo haga. Así no se pueden firmar: lo firmado sería una cosa y lo que se ve, otra.
    /// Se dibujan las que tienen algo escrito, con su mismo valor, y se quita la petición.</summary>
    public static byte[] Drawn(byte[] source)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        if (!Asks(document, out _)) return source;
        // Una firma de antes no se toca: rehacer las casillas la dejaría como «cambiado después de firmar».
        List<FormField> fields = [.. Read(document)];
        if (fields.Any(f => f is { Kind: FormKind.Signature, Value.Length: > 0 })) return source;
        // Un mismo campo puede tener varias casillas: con que a una le falte el dibujo, se rehacen todas.
        FormField[] bare = [.. fields.Where(f => f.Kind is FormKind.Text or FormKind.Combo or FormKind.List && (f.Value.Length > 0 || f.Values.Count > 0)).GroupBy(f => f.Name).Where(g => !g.All(Has)).Select(g => g.First())];
        if (bare.Length > 0)
        {
            var editor = new PdfIncrementalPageEditor(OpenUpright(ref source));
            foreach (FormField field in bare) Set(editor, field, field.Kind == FormKind.List && field.Values.Count > 0 ? field.Values : [field.Value]);
            source = editor.Build();
        }
        bool Has(FormField field) => PdfAccess.Resolve(document, new PdfIndirectReference(field.ObjectNumber, field.Generation)) is PdfDictionary widget
            && PdfAccess.Get(document, widget, "AP") is PdfDictionary look && PdfAccess.Get(document, look, "N") is PdfStream;
        document = OpenUpright(ref source);
        if (!Asks(document, out PdfDictionary form)) return source;
        var update = new PdfIncrementalUpdateBuilder(document);
        PdfDictionary quiet = PdfAccess.With(form, ("NeedAppearances", null));
        var reference = (PdfIndirectReference)document.Trailer[PdfAccess.N("Root")];
        var root = (PdfDictionary)PdfAccess.Resolve(document, reference);
        if (root.FirstOrDefault(e => e.Key.ValueAsLatin1() == "AcroForm").Value is PdfIndirectReference own) update.ReplaceObject(own.ObjectNumber, quiet);
        else update.ReplaceObject(reference.ObjectNumber, PdfAccess.With(root, ("AcroForm", quiet)));
        return update.Build();
    }

    /// <summary>Hay programas que escriben el rectángulo de la casilla empezando por arriba. La norma lo admite, y el motor no: se le da ya derecho.</summary>
    private static PdfDocument OpenUpright(ref byte[] source)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        if (!HasForm(document)) return document;
        PdfIncrementalUpdateBuilder? update = null;
        foreach (PageNode page in PdfAccess.Pages(document))
        {
            if (PdfAccess.Get(document, page.Dictionary, "Annots") is not PdfArray notes) continue;
            foreach (PdfObject note in notes)
            {
                if (note is not PdfIndirectReference own || PdfAccess.Resolve(document, own) is not PdfDictionary widget || PdfAccess.Get(document, widget, "Subtype") is not PdfName kind || kind.ValueAsLatin1() != "Widget"
                    || PdfAccess.Get(document, widget, "Rect") is not PdfArray { Count: 4 } rect) continue;
                double[] r = [.. rect.Select(v => PdfAccess.Number(PdfAccess.Resolve(document, v)))];
                if (r[0] <= r[2] && r[1] <= r[3]) continue;
                (update ??= new PdfIncrementalUpdateBuilder(document)).ReplaceObject(own.ObjectNumber, PdfAccess.With(widget, ("Rect", PdfAccess.Numbers(Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Max(r[0], r[2]), Math.Max(r[1], r[3])))));
            }
        }
        if (update is null) return document;
        source = update.Build();
        return TextEditService.OpenDocument(source);
    }

    /// <summary>El documento pide a quien lo abra que dibuje él las casillas.</summary>
    public static bool AsksToDraw(byte[] source) => Asks(TextEditService.OpenDocument(source), out _);

    private static bool Asks(PdfDocument document, out PdfDictionary form)
    {
        form = (PdfAccess.Get(document, document.Trailer, "Root") is PdfDictionary root ? PdfAccess.Get(document, root, "AcroForm") as PdfDictionary : null) ?? new PdfDictionary([]);
        return PdfAccess.Get(document, form, "NeedAppearances") is PdfBoolean { Value: true };
    }

    // ───────────────────────── Rellenar ─────────────────────────

    /// <summary>Pone los valores y rehace lo que se calcula con ellos. En una lista con varias elegidas van todas; una casilla se quita con vacío.</summary>
    /// <param name="stored">Los valores salen de otra casilla y no de una persona: «2.625» es dos coma seis.</param>
    public static byte[] Fill(byte[] source, IReadOnlyDictionary<string, IReadOnlyList<string>> values, bool stored = false)
    {
        if (values.Count == 0) return source;
        PdfDocument document = OpenUpright(ref source);
        ILookup<string, FormField> fields = Read(document, hidden: true).ToLookup(f => f.Name);
        var editor = new PdfIncrementalPageEditor(document);
        foreach (var (name, now) in values)
        {
            if (fields[name].FirstOrDefault() is not { } field) throw new NotSupportedException(T($"el formulario no tiene la casilla «{name}»."));
            Set(editor, field, now);
        }
        byte[] filled = editor.Build();
        return Recalculate(filled, [.. values.Keys], stored ? null : values.Keys.ToHashSet());
    }

    public static byte[] Fill(byte[] source, string name, string value) => Fill(source, new Dictionary<string, IReadOnlyList<string>> { [name] = [value] });

    private static void Set(PdfIncrementalPageEditor editor, FormField field, IReadOnlyList<string> now)
    {
        string first = now.Count > 0 ? now[0] : "";
        switch (field.Kind)
        {
            case FormKind.Text:
                string text = field.Multiline ? first.ReplaceLineEndings("\n") : first.ReplaceLineEndings(" ");
                if (field.MaxLength > 0 && text.Length > field.MaxLength) text = text[..field.MaxLength];
                editor.SetTextFieldValue(field.Name, text, FontFor(text));
                break;
            case FormKind.Check: editor.SetCheckBoxValue(field.Name, first.Length > 0 && first != "Off"); break;
            case FormKind.Radio: editor.SetRadioButtonValue(field.Name, first is "" or "Off" ? null : first); break;
            case FormKind.Combo: editor.SetChoiceFieldValue(field.Name, first, FontFor(Shown(field, first))); break;
            case FormKind.List: editor.SetChoiceFieldValues(field.Name, now, FontFor(string.Concat(now.Select(v => Shown(field, v))))); break;
            default: throw new NotSupportedException(T("esa casilla no se rellena."));
        }
    }

    private static string Shown(FormField field, string value) => field.Options.FirstOrDefault(o => o.Value == value).Text ?? value;

    /// <summary>La letra de fábrica no tiene ni «€»: para lo que se sale del alfabeto occidental se mete una que lo tenga.</summary>
    /// <summary>Lo que viene del PDF, con un largo razonable: las búsquedas cuestan el cuadrado, y se hacen en cada casilla.</summary>
    private static string Short(string? text, int most) => text is null ? "" : text.Length <= most ? text : text[..most];

    private static TrueTypeFont? FontFor(string text) =>
        text.All(c => c is < (char)0x80 or >= (char)0xA0 and <= (char)0xFF) ? null : SystemFontIndex.BundledLiberation("Sans", false, false);

    /// <summary>Los totales se rehacen y los números, importes y fechas se enseñan con su formato (el valor guardado queda sin él).</summary>
    /// <param name="touched">Las que hay que volver a dibujar aunque su valor sea el mismo.</param>
    /// <param name="typed">Las que traen lo que ha escrito una persona: ahí «2.625» son dos mil seiscientos. En las demás ya está guardado, y son dos coma seis.</param>
    private static byte[] Recalculate(byte[] source, IReadOnlyCollection<string> touched, IReadOnlySet<string>? typed = null)
    {
        PdfDocument document = OpenUpright(ref source);
        IReadOnlyList<PdfFormFieldScript> scripts = PdfFormCalculation.ReadScripts(document);
        if (scripts.Count == 0) return source;
        HashSet<string> computed = [.. scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Calculate).Select(s => s.FieldName)];
        HashSet<string> formatted = [.. scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Format).Select(s => s.FieldName)];
        IReadOnlyDictionary<string, string> stored = PdfFormCalculation.ReadValues(document);
        Dictionary<string, string> formats = scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Format).DistinctBy(s => s.FieldName).ToDictionary(s => s.FieldName, s => s.Script);
        // «259,25» también es un número para las cuentas, aunque la casilla no tenga formato. Sin formato ni cuenta, lo guardado es lo que se escribió.
        var numbers = new Dictionary<string, string>();
        foreach (var (name, said) in stored)
        {
            string? shape = formats.GetValueOrDefault(name) is { Length: < 2000 } f && NumberScript().IsMatch(f) ? f : null;
            bool byHand = typed?.Contains(name) == true || shape is null && !computed.Contains(name);
            // «21%» en una casilla de porcentaje son veintiuno por ciento; «21», como en Acrobat, dos mil cien.
            double? read = byHand ? ParseNumber(said, shape is null ? Texts.DecimalPoint : WithPoint(shape)) : StoredNumber(said);
            if (byHand && shape is not null && said.TrimEnd().EndsWith('%') && NumberScript().Match(shape).Groups[1].Value == "Percent") read /= 100;
            if (read is { } v) numbers[name] = v.ToString("0.##########", CultureInfo.InvariantCulture);
        }
        Dictionary<string, string> sums = scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Calculate).DistinctBy(s => s.FieldName).ToDictionary(s => s.FieldName, s => s.Script);
        Dictionary<string, Formula> written = Written(sums, [.. stored.Keys]);
        PdfFormCalculationReport report;
        try { report = Evaluate(document, numbers, written); }
        catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException or NotSupportedException) { return source; }
        ILookup<string, FormField> fields = Read(document, hidden: true).ToLookup(f => f.Name);
        var editor = new PdfIncrementalPageEditor(document);
        var raw = new Dictionary<string, string>();
        bool any = false;
        foreach (PdfFormCalculationEntry entry in report.Fields)
        {
            if (fields[entry.FieldName].FirstOrDefault() is not { Kind: FormKind.Text }) continue;
            // El estado junta la cuenta, el formato y la comprobación: que no se entienda una no quita que las otras estén bien.
            bool whole = entry.Status == PdfFormScriptStatus.Evaluated;
            bool counted = computed.Contains(entry.FieldName) && (whole || written.ContainsKey(entry.FieldName) || SimpleTotal().IsMatch(sums[entry.FieldName].Trim()));
            bool changed = counted && entry.Value != stored.GetValueOrDefault(entry.FieldName, "");
            if (!changed && !(touched.Contains(entry.FieldName) && formatted.Contains(entry.FieldName) && (whole || NumberScript().IsMatch(formats[entry.FieldName])))) continue;
            string value = formats.ContainsKey(entry.FieldName) || changed ? entry.Value : stored[entry.FieldName];
            if (formats.TryGetValue(entry.FieldName, out string? script) && script.Length < 2000 && NumberScript().IsMatch(script) && StoredNumber(numbers.GetValueOrDefault(entry.FieldName) is { } own && !changed ? own : value) is { } number) value = number.ToString("0.##########", CultureInfo.InvariantCulture);
            // Una cuenta sin formato se enseña con los decimales de aquí: «1.875» se leería como mil ochocientos.
            string display = script is not null ? Display(script, value) ?? entry.DisplayValue : counted && StoredNumber(value) is { } plain ? plain.ToString("0.##########", Texts.Culture) : value;
            editor.SetTextFieldValue(entry.FieldName, display, FontFor(display));
            any = true;
            if (display != value) raw[entry.FieldName] = value;
        }
        if (!any) return source;
        byte[] shown = editor.Build();
        if (raw.Count == 0) return shown;
        // El dibujo lleva el formato; el valor, el dato tal cual, que es lo que leen los demás programas y las cuentas.
        PdfDocument last = TextEditService.OpenDocument(shown);
        var update = new PdfIncrementalUpdateBuilder(last);
        foreach (var (name, value) in raw)
            if (FieldObject(last, fields[name].First()) is var (reference, dictionary)) update.ReplaceObject(reference.ObjectNumber, PdfAccess.With(dictionary, ("V", PdfAccess.Text(value))));
        return update.Build();
    }

    /// <summary>Un número escrito por una persona, como sea: «1234.5», «1.234,50», «259,25 €». «1.234» son mil doscientos treinta y cuatro. Lo que ya está guardado se lee con <see cref="StoredNumber"/>.</summary>
    /// <param name="point">La casilla es de las de «1,234.50»: ahí «1.234» es uno coma dos.</param>
    public static double? ParseNumber(string text, bool point = false)
    {
        if (text.Length > 64) return null;
        string t = text.Replace("€", "").Replace("$", "").Replace("%", "").Replace("\u00a0", "").Replace(" ", "");
        if (point && GroupedByComma().IsMatch(t)) t = t.Replace(",", "");
        else if (!point && Grouped().IsMatch(t)) t = t.Replace(".", "").Replace(',', '.');
        else if (t.Contains(',') && !t.Contains('.')) t = t.Replace(',', '.');
        return Plain().IsMatch(t) && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
    }

    /// <summary>El número de una casilla con formato o que se calcula, que se guarda con punto y sin miles: «2.625» son dos coma seis, no dos mil seiscientos veinticinco.</summary>
    public static double? StoredNumber(string text) =>
        text.Length <= 64 && Plain().IsMatch(text.Trim()) && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : ParseNumber(text);

    /// <summary>El formato separa los decimales con un punto.</summary>
    private static bool WithPoint(string script) => NumberScript().Match(script.Length < 2000 ? script : "") is { Success: true } m && m.Groups[2].Value.Split(',') is { Length: > 1 } a && a[1].Trim() is "0" or "1" or "4";

    /// <summary>El motor lee «1234.5» como 12.345 si el formato es el español: los números se escriben aquí. Null: no es de estos formatos.</summary>
    private static string? Display(string script, string value)
    {
        Match m = NumberScript().Match(script.Length < 2000 ? script : "");
        if (!m.Success) return null;
        if (value.Length == 0) return "";
        if (StoredNumber(value) is not { } number) return value;
        string[] a = [.. m.Groups[2].Value.Split(',').Select(x => x.Trim())];
        int Integer(int i) => a.Length > i && int.TryParse(a[i], out int n) ? n : 0;
        bool percent = m.Groups[1].Value == "Percent";
        int decimals = Math.Clamp(Integer(0), 0, 10), style = Integer(1);
        var form = new NumberFormatInfo { NumberGroupSeparator = style switch { 0 => ",", 2 => ".", 4 => "’", _ => "" }, NumberDecimalSeparator = style is 2 or 3 ? "," : "." };
        string text = Math.Abs(Math.Round(percent ? number * 100 : number, decimals, MidpointRounding.AwayFromZero)).ToString("N" + decimals, form);
        string sign = number < 0 && text.Any(c => c is >= '1' and <= '9') ? "-" : "";
        if (percent) return sign + text + "%";
        Match money = Quote().Match(m.Groups[2].Value);
        string currency = money.Success ? FromScript(money.Groups[1].Value) : "";
        text = m.Groups[2].Value.TrimEnd().EndsWith("true", StringComparison.Ordinal) ? currency + text : text + currency;
        return Integer(2) is 2 or 3 && sign.Length > 0 ? $"({text})" : sign + text;
    }

    /// <summary>El objeto que tiene el nombre y el valor: la propia casilla o, si comparte campo con otras, el de arriba.</summary>
    private static (PdfIndirectReference Reference, PdfDictionary Dictionary)? FieldObject(PdfDocument document, FormField field)
    {
        var reference = new PdfIndirectReference(field.ObjectNumber, field.Generation);
        for (int depth = 0; depth < 32; depth++)
        {
            if (document.Resolve(reference) is not PdfDictionary dictionary) return null;
            if (dictionary.ContainsKey(PdfAccess.N("T"))) return (reference, dictionary);
            if (!dictionary.TryGetValue(PdfAccess.N("Parent"), out PdfObject? parent) || parent is not PdfIndirectReference up) return null;
            reference = up;
        }
        return null;
    }

    /// <summary>Deja todo como estaba al abrir el formulario en blanco: cada casilla, con su valor inicial.</summary>
    /// <param name="only">Solo las que diga: un botón puede vaciar una parte.</param>
    public static byte[] Clear(byte[] source, out int count, Func<string, bool>? only = null)
    {
        PdfDocument document = OpenUpright(ref source);
        var editor = new PdfIncrementalPageEditor(document);
        count = 0;
        foreach (FormField field in Read(document, hidden: true).Where(f => f.Kind is not (FormKind.Button or FormKind.Signature) && (only is null || only(f.Name))).DistinctBy(f => f.Name))
        {
            if (field.Value == field.Default || field.Value is "" or "Off" && field.Default is "" or "Off") continue;
            editor.ResetFormField(field.Name, FontFor(field.Default));
            count++;
        }
        return count == 0 ? source : Recalculate(editor.Build(), []);
    }

    /// <summary>Las casillas dejan de serlo: lo escrito queda como parte de la página.</summary>
    public static byte[] Flatten(byte[] source) => PdfFormFlattener.Flatten(OpenUpright(ref source));

    // ───────────────────────── Crear y cambiar ─────────────────────────

    public static string FreeName(IEnumerable<FormField> fields, FormKind kind)
    {
        string root = kind switch
        {
            FormKind.Text => T("Texto"), FormKind.Check => T("Casilla"), FormKind.Radio => T("Opción"), FormKind.Combo => T("Desplegable"), FormKind.List => T("Lista"),
            FormKind.Button => T("Botón"), _ => T("Firma")
        };
        HashSet<string> taken = [.. fields.Select(f => f.Name)];
        for (int i = 1; ; i++) if (!taken.Contains(root + i)) return root + i;
    }

    public static byte[] Add(byte[] source, FormField field)
    {
        PdfDocument document = OpenUpright(ref source);
        var editor = new PdfIncrementalPageEditor(document);
        if (Read(document, hidden: true).Any(f => f.Name == field.Name)) throw new NotSupportedException(T($"ya hay una casilla que se llama «{field.Name}»."));
        Add(editor, field);
        byte[] made = editor.Build();
        return field.Kind == FormKind.Button ? WithAction(made, field) : made;
    }

    private static void Add(PdfIncrementalPageEditor editor, FormField f)
    {
        PdfContentBounds b = f.Bounds;
        var data = new PdfFormFieldMetadata { Tooltip = f.Tooltip.Length > 0 ? f.Tooltip : f.Name };
        var options = new PdfFormFieldOptions { ReadOnly = f.ReadOnly, Required = f.Required, Visibility = f.Show };
        string[] texts = f.Options.Count > 0 ? [.. f.Options.Select(o => o.Text)] : [T("Opción 1"), T("Opción 2")];
        string? chosen = texts.Contains(f.Value) ? f.Value : null;
        double size = f.FontSize > 0 ? f.FontSize : Math.Clamp(Math.Round(b.Height * 0.6), 6, 12);
        TrueTypeFont? font = FontFor(f.Value + string.Concat(texts));
        var style = new PdfFormFieldAppearanceStyle
        {
            BackgroundColor = f.Fill is { } fill ? Overlay.OverlayService.Rgb(fill) : null, BorderColor = f.Border is { } border ? Overlay.OverlayService.Rgb(border) : null, TextColor = Overlay.OverlayService.Rgb(f.Ink),
            BorderWidth = f.Border is null ? 0 : f.Line, BorderStyle = f.Edge
        };
        switch (f.Kind)
        {
            case FormKind.Text:
                editor.AddTextField(f.Page, f.Name, b.Left, b.Bottom, b.Width, b.Height, f.Value, size, new PdfTextFieldOptions
                {
                    ReadOnly = f.ReadOnly, Required = f.Required, Visibility = f.Show, Multiline = f.Multiline, Password = f.Password, Alignment = f.Align,
                    Comb = f.Comb && f.MaxLength > 0 && !f.Multiline && !f.Password, MaximumLength = f.MaxLength > 0 ? f.MaxLength : null
                }, FontFor(f.Value + f.Default), data, f.Default, appearanceStyle: style);
                break;
            case FormKind.Check: editor.AddCheckBox(f.Page, f.Name, b.Left, b.Bottom, b.Width, b.Height, f.On, Ascii(f.OnValue, "Yes"), data, options, f.Mark, appearanceStyle: style); break;
            case FormKind.Combo:
                editor.AddComboBox(f.Page, f.Name, b.Left, b.Bottom, b.Width, b.Height, texts, chosen, f.Editable, size, font, data, options, new PdfChoiceFieldOptions { Alignment = f.Align, AppearanceStyle = style });
                break;
            case FormKind.List: editor.AddListBox(f.Page, f.Name, b.Left, b.Bottom, b.Width, b.Height, texts, chosen, size, font, data, options, choiceOptions: new PdfChoiceFieldOptions { AppearanceStyle = style }); break;
            case FormKind.Signature: editor.AddSignatureField(f.Page, f.Name, b.Left, b.Bottom, b.Width, b.Height, data, options, appearanceStyle: style); break;
            // Se crea con el motor y después se le pone lo que hace: no trae la orden de imprimir.
            case FormKind.Button: editor.AddResetFormPushButton(f.Page, f.Name, b.Left, b.Bottom, b.Width, b.Height, f.Caption.Length > 0 ? f.Caption : f.Name, fontSize: size, embeddedFont: FontFor(f.Caption + f.Name), fieldMetadata: data, fieldOptions: options, appearanceStyle: style); break;
            default: throw new NotSupportedException(T("ese tipo de casilla no se crea así."));
        }
    }

    /// <summary>Un grupo de opciones: al marcar una se desmarcan las demás. Una casilla por opción.</summary>
    public static byte[] AddOptions(byte[] source, string name, string tooltip, IReadOnlyList<(int Page, PdfContentBounds Bounds, string Value)> options, bool required)
    {
        PdfDocument document = OpenUpright(ref source);
        if (Read(document, hidden: true).Any(f => f.Name == name)) throw new NotSupportedException(T($"ya hay una casilla que se llama «{name}»."));
        return new PdfIncrementalPageEditor(document).AddRadioGroup(name, options.Select(o => new PdfRadioButtonOption(o.Page, o.Bounds.Left, o.Bounds.Bottom, o.Bounds.Width, o.Bounds.Height, Ascii(o.Value, "1"))),
            null, new PdfFormFieldMetadata { Tooltip = tooltip.Length > 0 ? tooltip : name }, new PdfFormFieldOptions { Required = required }).Build();
    }

    /// <summary>Lo que vale una casilla marcada solo admite letras sin acentos ni espacios.</summary>
    private static string Ascii(string text, string empty)
    {
        string plain = string.Concat(text.Normalize(System.Text.NormalizationForm.FormD).Where(c => c is >= ' ' and <= '~')).Trim().Replace(' ', '_');
        return plain is "" or "Off" ? empty : plain;
    }

    public static byte[] Remove(byte[] source, string name) => new PdfIncrementalPageEditor(OpenUpright(ref source)).RemoveFormField(name).Build();

    public static byte[] Move(byte[] source, string name, int widget, PdfContentBounds to)
    {
        PdfDocument document = OpenUpright(ref source);
        FormField field = Find(document, name, widget);
        byte[] moved = new PdfIncrementalPageEditor(document).SetFormWidgetRectangle(field.ObjectNumber, field.Generation, to.Left, to.Bottom, to.Right, to.Top).Build();
        // Al cambiar de tamaño, el dibujo de dentro se estira: se rehace a su medida.
        bool stretched = Math.Abs(field.Bounds.Width - to.Width) > 0.1 || Math.Abs(field.Bounds.Height - to.Height) > 0.1;
        return stretched && field.Kind is FormKind.Text or FormKind.Combo && field.Value.Length > 0 && stretched ? Fill(moved, name, field.Value) : moved;
    }

    /// <summary>La casilla número <paramref name="widget"/> de las que tiene ese campo: su número de objeto cambia de una versión a otra; esto, no.</summary>
    public static FormField Find(PdfDocument document, string name, int widget) =>
        Read(document, hidden: true).Where(f => f.Name == name).ElementAtOrDefault(widget) ?? throw new NotSupportedException(T($"el formulario ya no tiene la casilla «{name}»."));

    /// <summary>Cambia cómo es una casilla. Se quita y se vuelve a poner con sus datos, y así vale para todo: opciones, letra, líneas, límite. Conserva su puesto en la lista de Tab.</summary>
    /// <param name="scripts">Su formato, su cuenta y lo que admite. Null: se dejan los que tenga.</param>
    public static byte[] Change(byte[] source, string name, FormField to, FormScripts? scripts)
    {
        PdfDocument document = OpenUpright(ref source);
        IReadOnlyList<FormField> all = Read(document, hidden: true);
        FormField[] widgets = [.. all.Where(f => f.Name == name)];
        if (widgets.Length == 0) throw new NotSupportedException(T($"el formulario ya no tiene la casilla «{name}»."));
        if (to.Name != name && all.Any(f => f.Name == to.Name || f.Name == After(name, to.Name))) throw new NotSupportedException(T($"ya hay una casilla que se llama «{to.Name}»."));
        FormField was = widgets[0];
        bool group = was.Kind == FormKind.Radio || widgets.Length > 1;
        // El nombre, la ayuda, el sitio o lo que hace se cambian sobre la que hay: rehacerla perdería lo que otro programa le puso y aquí no se lee.
        if (group || SameLook(was, to))
        {
            var editor = new PdfIncrementalPageEditor(document);
            editor.SetFormFieldMetadata(name, new PdfFormFieldMetadata { Tooltip = to.Tooltip.Length > 0 ? to.Tooltip : to.Name }).SetFormFieldFlags(name, to.ReadOnly, to.Required, false);
            foreach (FormField widget in widgets.Where(w => w.Show != to.Show)) editor.SetFormWidgetVisibility(widget.ObjectNumber, widget.Generation, to.Show);
            byte[] light = editor.Build();
            if (!group && to.Bounds != was.Bounds) light = Move(light, name, 0, to.Bounds);
            if (!group && was.Kind == FormKind.Button && to.Action is { } does && does != ActionOf(document, was)) light = WithAction(light, was with { Action = does });
            if (scripts is not null && was.Kind == FormKind.Text && !SameScripts(scripts, ReadScripts(source, name))) light = SetScripts(light, name, scripts);
            if (to.Name == name) return light;
            return Renamed(new PdfIncrementalPageEditor(TextEditService.OpenDocument(light)).RenameFormField(name, to.Name).Build(), name, After(name, to.Name));
        }
        PdfDictionary? before = FieldObject(document, was) is var (_, own) ? own : null;
        if (was.Kind == FormKind.Button && PdfAccess.Resolve(document, new PdfIndirectReference(was.ObjectNumber, was.Generation)) is PdfDictionary drawn && PdfAccess.Get(document, drawn, "MK") is PdfDictionary looks && PdfAccess.Get(document, looks, "I") is not null)
            throw new NotSupportedException(T("ese botón lleva una imagen, y al cambiar su aspecto la perdería. El nombre, la ayuda, el sitio y lo que hace sí se pueden cambiar."));
        PdfObject? kept = scripts is null || was.Kind == FormKind.Text && SameScripts(scripts, ReadScripts(source, name)) ? before is null ? null : PdfAccess.Get(document, before, "AA") : null;
        if (kept is not null) scripts = null;
        byte[] bytes = Add(Remove(source, name), to with { Page = was.Page });
        if (to.Kind is FormKind.Combo or FormKind.List) bytes = WithOptions(bytes, to, FlagsOf(document, before), [to.Name]);
        // Otra casilla que se calcule con esta la busca por su nombre: con otro, su total se quedaría parado.
        if (to.Name != name) bytes = Renamed(bytes, name, to.Name);
        if (was.Order == TabOrder.List)
            bytes = SetTabOrder(bytes, was.Page, TabOrder.List, [.. all.Where(f => f.Page == was.Page).OrderBy(f => f.Place).Select(f => (f.Name == name ? to.Name : f.Name, WidgetOf(all, f)))]);
        if (kept is not null)
        {
            PdfDocument made = TextEditService.OpenDocument(bytes);
            var (reference, dictionary) = FieldObject(made, Find(made, to.Name, 0))!.Value;
            var update = new PdfIncrementalUpdateBuilder(made);
            update.ReplaceObject(reference.ObjectNumber, PdfAccess.With(dictionary, ("AA", kept)));
            return Recalculate(InOrder(update.Build()), [to.Name]);
        }
        return to.Kind == FormKind.Text && scripts is not null ? SetScripts(bytes, to.Name, scripts, was.IsNumber || was.Computed) : bytes;
    }

    /// <summary>Cómo queda el nombre entero de una casilla al ponerle otro: el de delante del punto es el del grupo, y no cambia.</summary>
    public static string After(string name, string to) => to == name || !name.Contains('.') ? to : name[..(name.LastIndexOf('.') + 1)] + to;

    /// <summary>Solo cambian el nombre, la ayuda, el sitio, lo que hace o si es obligatoria: el dibujo y lo que se puede escribir son los mismos.</summary>
    private static bool SameLook(FormField a, FormField b) =>
        a.Kind == b.Kind && a.Value == b.Value && a.Values.SequenceEqual(b.Values) && a.Options.SequenceEqual(b.Options) && a.OnValue == b.OnValue && a.Default == b.Default && a.Caption == b.Caption
        && a.Multiline == b.Multiline && a.Password == b.Password && a.Comb == b.Comb && a.Editable == b.Editable && a.MultiSelect == b.MultiSelect && a.MaxLength == b.MaxLength && a.Mark == b.Mark
        && a.Align == b.Align && Math.Abs(a.FontSize - b.FontSize) < 0.01 && a.Ink == b.Ink && a.Fill == b.Fill && a.Border == b.Border && (a.Border is null || a.Edge == b.Edge && Math.Abs(a.Line - b.Line) < 0.01);

    private static bool SameScripts(FormScripts a, FormScripts b) =>
        a.Format == b.Format && (a.Format is FormFormat.None or FormFormat.Date || a.Decimals == b.Decimals) && a.Total == b.Total && a.Rule == b.Rule
        && a.Total switch { FormTotal.None => true, FormTotal.Formula => a.Formula.Trim() == b.Formula.Trim(), _ => a.Of.SequenceEqual(b.Of) };

    /// <summary>El motor crea las listas con lo que se ve y nada más: aquí se les pone lo que guarda cada opción, lo que había elegido y si admiten varias.</summary>
    private static byte[] WithOptions(byte[] source, FormField to, long flags, IReadOnlyList<string> names)
    {
        string[] chosen = [.. (to.Values.Count > 0 ? to.Values : to.Value.Length > 0 ? [to.Value] : []).Where(v => to.Editable || to.Options.Any(o => o.Value == v)).Distinct()];
        if (!to.MultiSelect && chosen.Length > 1) chosen = chosen[..1];
        if (to.Options.All(o => o.Value == o.Text) && !to.MultiSelect && chosen.Length == 0) return source;
        PdfDocument document = TextEditService.OpenDocument(source);
        ILookup<string, FormField> now = Read(document, hidden: true).ToLookup(f => f.Name);
        var update = new PdfIncrementalUpdateBuilder(document);
        foreach (string name in names)
        {
            if (now[name].FirstOrDefault() is not { } made || FieldObject(document, made) is not var (reference, dictionary)) continue;
            update.ReplaceObject(reference.ObjectNumber, PdfAccess.With(dictionary,
                // Ordenada, sin corrector y «avisar al elegir» no se enseñan, pero no se pueden perder.
                ("Ff", new PdfInteger(FlagsOf(document, dictionary) | flags & (1 << 19 | 1 << 22 | 1 << 26) | (to.MultiSelect ? (uint)MultiFlag : 0))), ("V", null), ("I", null),
                ("DV", to.Default.Length > 0 && to.Options.Any(o => o.Value == to.Default) ? PdfAccess.Text(to.Default) : null),
                ("Opt", new PdfArray(to.Options.Select(o => o.Value == o.Text ? PdfAccess.Text(o.Text) : (PdfObject)new PdfArray([PdfAccess.Text(o.Value), PdfAccess.Text(o.Text)]))))));
        }
        byte[] listed = update.Build();
        if (chosen.Length == 0) return listed;
        var editor = new PdfIncrementalPageEditor(TextEditService.OpenDocument(listed));
        Set(editor, to, chosen);
        return editor.Build();
    }

    private static long FlagsOf(PdfDocument document, PdfDictionary? field) => field is not null && PdfAccess.Get(document, field, "Ff") is PdfInteger flags ? flags.Value : 0;

    /// <summary>Cuál es entre las casillas que llevan su mismo nombre.</summary>
    private static int WidgetOf(IReadOnlyList<FormField> all, FormField field) => all.Where(f => f.Name == field.Name).TakeWhile(f => f.ObjectNumber != field.ObjectNumber).Count();

    /// <summary>Las cuentas que nombraban una casilla, con su nombre nuevo. Solo las que se entienden enteras: las de otros programas no se tocan.</summary>
    private static byte[] Renamed(byte[] source, string from, string to)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        string[] names = [.. PdfFormCalculation.ReadValues(document).Keys];
        foreach (PdfFormFieldScript s in PdfFormCalculation.ReadScripts(document).Where(s => s.Trigger == PdfFormScriptTrigger.Calculate && s.Script.Contains(Quoted(from), StringComparison.Ordinal)))
        {
            FormScripts now = ReadScripts(source, s.FieldName, from);
            if (now.Own) continue;
            if (now.Total != FormTotal.Formula) now = now with { Of = [.. now.Of.Select(o => o == from ? to : o)] };
            else if (Formula.Parse(now.Formula, [.. names, from], out _) is { } formula) now = now with { Formula = formula.With(from, to).ToString() };
            source = SetScripts(source, s.FieldName, now);
        }
        return source;
    }

    // ───────────────────────── Formato, cálculo y comprobación ─────────────────────────

    /// <summary>Un texto de un programa, sin sus barras. Una que no es de las conocidas deja la letra, como en JavaScript: aquí no puede fallar por lo que traiga un PDF.</summary>
    internal static string FromScript(string s) => s.Contains('\\') ? Escape().Replace(s, m => m.Groups[1].Value is { Length: > 1 } code ? ((char)int.Parse(code[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString()
        : m.Groups[1].Value switch { "n" => "\n", "r" => "\r", "t" => "\t", var same => same }) : s;

    internal static string Quoted(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";

    /// <summary>Las cuentas escritas a mano, por casilla.</summary>
    private static Dictionary<string, Formula> Written(IReadOnlyDictionary<string, string> sums, IReadOnlyCollection<string> names)
    {
        var found = new Dictionary<string, Formula>();
        foreach (var (field, script) in sums)
            if (Formula.Written(script) is { } text && Formula.Parse(text, names, out _, stored: true) is { } formula) found[field] = formula;
        return found;
    }

    /// <summary>Las cuentas del formulario, con las fórmulas escritas a mano, que el motor no sabe hacer. Una puede salir de otra: se repite hasta que nada cambia.</summary>
    private static PdfFormCalculationReport Evaluate(PdfDocument document, Dictionary<string, string> numbers, Dictionary<string, Formula> written)
    {
        PdfFormCalculationReport report = PdfFormCalculation.Evaluate(document, numbers);
        for (int round = 0; written.Count > 0 && round < 12; round++)
        {
            var now = report.Fields.ToDictionary(f => f.FieldName, f => f.Value);
            bool same = true;
            foreach (var (field, formula) in written)
            {
                string made = formula.Result(n => now.TryGetValue(n, out string? v) ? StoredNumber(v) : null) is { } result ? Math.Round(result, 10).ToString("0.##########", CultureInfo.InvariantCulture) : "";
                if (now.GetValueOrDefault(field, "") == made) continue;
                numbers[field] = now[field] = made;
                same = false;
            }
            if (same) break;
            report = PdfFormCalculation.Evaluate(document, numbers);
        }
        return report;
    }

    /// <summary>Los guarda con las órdenes de Acrobat, y así también valen al abrirlo allí.</summary>
    /// <param name="stored">Lo que tiene ya está guardado como número. Null: se mira en la casilla.</param>
    public static byte[] SetScripts(byte[] source, string name, FormScripts to, bool? stored = null)
    {
        PdfDocument document = OpenUpright(ref source);
        FormField field = Find(document, name, 0);
        if (FieldObject(document, field) is not var (reference, dictionary)) return source;
        bool written = !(stored ?? field.IsNumber || field.Computed);
        string args = $"{to.Decimals}, 2, 0, 0, \"{(to.Format == FormFormat.Money ? " €" : "")}\", false";
        (string? format, string? key) f = to.Format switch
        {
            FormFormat.Number or FormFormat.Money => ($"AFNumber_Format({args});", $"AFNumber_Keystroke({args});"),
            FormFormat.Percent => ($"AFPercent_Format({to.Decimals}, 2);", $"AFPercent_Keystroke({to.Decimals}, 2);"),
            FormFormat.Date => ("AFDate_FormatEx(\"dd/mm/yyyy\");", "AFDate_KeystrokeEx(\"dd/mm/yyyy\");"),
            _ => (null, null)
        };
        string? sum = null;
        if (to.Total == FormTotal.Formula)
            sum = (Formula.Parse(to.Formula, [.. PdfFormCalculation.ReadValues(document).Keys], out string problem) ?? throw new NotSupportedException(problem)).Script();
        else if (to.Total != FormTotal.None && to.Of.Count > 0)
            sum = $"AFSimple_Calculate(\"{to.Total switch { FormTotal.Sum => "SUM", FormTotal.Product => "PRD", FormTotal.Average => "AVG", FormTotal.Minimum => "MIN", _ => "MAX" }}\", new Array({string.Join(", ", to.Of.Select(Quoted))}));";
        if (sum is not null && Circle(document, name, sum) is { } other)
            throw new NotSupportedException(other == name ? T("una casilla no se puede calcular con ella misma.") : T($"«{other}» ya se calcula con «{name}»: no pueden salir la una de la otra."));
        var (check, typed) = to.Rule?.Scripts() ?? (null, null);
        var actions = new List<(string Key, PdfObject Value)>();
        void Script(string key, string? script) { if (script is not null) actions.Add((key, PdfAccess.Dict(("S", PdfAccess.N("JavaScript")), ("JS", PdfAccess.Text(script))))); }
        Script("F", f.format); Script("K", f.key ?? typed); Script("V", check); Script("C", sum);
        if (actions.Count == 0 && !dictionary.ContainsKey(PdfAccess.N("AA"))) return source;
        var update = new PdfIncrementalUpdateBuilder(document);
        update.ReplaceObject(reference.ObjectNumber, PdfAccess.With(dictionary, ("AA", actions.Count == 0 ? null : PdfAccess.Dict([.. actions]))));
        return Recalculate(InOrder(update.Build()), [name], written ? new HashSet<string> { name } : null);
    }

    /// <summary>De qué casilla de esa cuenta se vuelve a la misma. Null: de ninguna.</summary>
    private static string? Circle(PdfDocument document, string name, string sum)
    {
        PdfFormFieldScript[] all = [.. PdfFormCalculation.ReadScripts(document).Where(s => s.Trigger == PdfFormScriptTrigger.Calculate && s.FieldName != name)];
        if (sum.Contains(Quoted(name), StringComparison.Ordinal)) return name;
        foreach (PdfFormFieldScript first in all.Where(s => sum.Contains(Quoted(s.FieldName), StringComparison.Ordinal)))
        {
            var seen = new HashSet<string> { first.FieldName };
            var next = new Queue<PdfFormFieldScript>([first]);
            while (next.TryDequeue(out PdfFormFieldScript? one))
            {
                if (one.Script.Contains(Quoted(name), StringComparison.Ordinal)) return first.FieldName;
                foreach (PdfFormFieldScript other in all) if (one.Script.Contains(Quoted(other.FieldName), StringComparison.Ordinal) && seen.Add(other.FieldName)) next.Enqueue(other);
            }
        }
        return null;
    }

    /// <summary>Un total que se calcula con otro total va detrás de él.</summary>
    private static byte[] InOrder(byte[] bytes)
    {
        PdfDocument document = TextEditService.OpenDocument(bytes);
        IReadOnlyList<PdfFormFieldScript> all = [.. PdfFormCalculation.ReadScripts(document).Where(s => s.Trigger == PdfFormScriptTrigger.Calculate)];
        var order = new List<string>();
        var seen = new HashSet<string>();
        void Visit(string field)
        {
            // Un PDF de fuera puede traer dos que se calculan una con otra: cada una entra una vez.
            if (!seen.Add(field)) return;
            Limits.Deep();
            if (all.FirstOrDefault(s => s.FieldName == field)?.Script is { } script)
                foreach (PdfFormFieldScript other in all) if (other.FieldName != field && script.Contains(Quoted(other.FieldName))) Visit(other.FieldName);
            order.Add(field);
        }
        foreach (PdfFormFieldScript script in all) Visit(script.FieldName);
        return order.Count > 0 ? new PdfIncrementalPageEditor(document).SetFormCalculationOrder(order).Build() : bytes;
    }

    /// <summary>El formato, el cálculo y la comprobación que tiene puestos, si son de los que sabemos cambiar.</summary>
    /// <param name="gone">Un nombre que ya no está y que sus cuentas aún dicen: sin él, la fórmula no se entendería.</param>
    public static FormScripts ReadScripts(byte[] bytes, string name, string? gone = null)
    {
        PdfDocument document = TextEditService.OpenDocument(bytes);
        var found = new FormScripts();
        PdfFormFieldScript[] all = [.. PdfFormCalculation.ReadScripts(document).Where(s => s.FieldName == name)];
        string? Of(PdfFormScriptTrigger trigger) => all.FirstOrDefault(s => s.Trigger == trigger)?.Script.Trim();
        if (Of(PdfFormScriptTrigger.Format) is { } shape)
        {
            FormFormat format = shape.StartsWith("AFNumber_Format", StringComparison.Ordinal) ? shape.Contains("20ac", StringComparison.OrdinalIgnoreCase) || shape.Contains('€') ? FormFormat.Money : FormFormat.Number
                : shape.StartsWith("AFPercent_Format", StringComparison.Ordinal) ? FormFormat.Percent : shape.StartsWith("AFDate_Format", StringComparison.Ordinal) ? FormFormat.Date : FormFormat.None;
            // Con otra moneda, otros separadores u otra forma de fecha, ponerle el nuestro lo cambiaría.
            bool ours = format == FormFormat.Date ? shape.Contains("\"dd/mm/yyyy\"", StringComparison.Ordinal) : NumberScript().Match(shape) is { Success: true } parts && parts.Groups[2].Value.Split(',') is var a && a.Length > 1 && a[1].Trim() == "2"
                && (format == FormFormat.Percent || a.Length > 3 && a[2].Trim() == "0" && FromScript(Quote().Match(parts.Groups[2].Value).Groups[1].Value).Trim() is "" or "€");
            found = found with { Format = format, Own = format == FormFormat.None || !ours };
            if (format is not (FormFormat.None or FormFormat.Date) && FirstNumber().Match(shape) is { Success: true } digits) found = found with { Decimals = int.Parse(digits.Groups[1].Value, CultureInfo.InvariantCulture) };
        }
        if (Of(PdfFormScriptTrigger.Calculate) is { } sum)
        {
            if (SimpleTotal().Match(sum) is { Success: true } m)
                found = found with
                {
                    Total = m.Groups[1].Value switch { "SUM" => FormTotal.Sum, "PRD" => FormTotal.Product, "AVG" => FormTotal.Average, "MIN" => FormTotal.Minimum, _ => FormTotal.Maximum },
                    Of = [.. Quote().Matches(m.Groups[2].Value).Select(q => FromScript(q.Groups[1].Value))]
                };
            else if (Formula.Written(sum) is { } text && Formula.Parse(text, [.. PdfFormCalculation.ReadValues(document).Keys, .. gone is null ? [] : new[] { gone }], out _, stored: true) is { } formula) found = found with { Total = FormTotal.Formula, Formula = formula.ToString() };
            else found = found with { Own = true };
        }
        string? check = Of(PdfFormScriptTrigger.Validate), typed = Of(PdfFormScriptTrigger.Keystroke);
        FormRule? rule = FormRule.Read(check, typed);
        // Lo que se teclea suele ir con el formato («AFNumber_Keystroke»); solo es de otro si no va con ninguno.
        bool foreign = rule is null && (check is not null || typed is not null && found.Format == FormFormat.None);
        return found with { Rule = rule, Own = found.Own || foreign };
    }

    // ───────────────────────── Reconocer las casillas de un impreso ─────────────────────────

    private const int MostDetected = 20_000;

    /// <summary>Los cuadritos vacíos de una página, dibujados o escritos como letra, para marcarlos con un clic.</summary>
    public static TickBoxes Squares(PdfiumDocument render, int page) => FormDetector.Squares(render, page);

    /// <summary>Busca en la página los huecos, recuadros y líneas de puntos de un impreso y pone en cada uno su casilla.</summary>
    public static byte[] Detect(byte[] source, IReadOnlySet<int> pages, out int count, CancellationToken cancel = default)
    {
        PdfDocument document = OpenUpright(ref source);
        IReadOnlyList<FormField> already = Read(document, hidden: true);
        HashSet<string> names = [.. already.Select(f => f.Name)];
        var editor = new PdfIncrementalPageEditor(document);
        var last = new Dictionary<string, int>();
        count = 0;
        using PdfiumDocument render = PdfiumDocument.Open(source);
        foreach (FormField f in pages.Where(p => p >= 0 && p < render.PageCount).Order().SelectMany(p => { cancel.ThrowIfCancellationRequested(); return FormDetector.Find(render, p); }))
        {
            if (count >= MostDetected) break;
            if (already.Any(a => a.Page == f.Page && Math.Min(a.Bounds.Right, f.Bounds.Right) - Math.Max(a.Bounds.Left, f.Bounds.Left) > 1
                && Math.Min(a.Bounds.Top, f.Bounds.Top) - Math.Max(a.Bounds.Bottom, f.Bounds.Bottom) > 1)) continue;
            string clean = NotForName().Replace(f.Tooltip, " ").Trim(), root = clean.Length == 0 ? T("Campo") : clean.Length > 50 ? clean[..50].Trim() : clean, name = root;
            // Se sigue contando por donde iba: empezando desde el 2 cada vez, miles de casillas iguales no acabarían.
            while (!names.Add(name)) name = $"{root} {last[root] = last.GetValueOrDefault(root, 1) + 1}";
            Add(editor, f with { Name = name, Bare = true });
            count++;
        }
        return count == 0 ? source : editor.Build();
    }

    [GeneratedRegex(@"([0-9.]+)\s+Tf")] private static partial Regex FontSizeOf();
    [GeneratedRegex(@"^AF(Number|Percent)_Format\s*\((.*)\)\s*;?\s*$", RegexOptions.Singleline)] private static partial Regex NumberScript();
    [GeneratedRegex(@"^[-+]?[1-9]\d{0,2}(\.\d{3})+(,\d+)?$")] private static partial Regex Grouped();
    [GeneratedRegex(@"^[-+]?[1-9]\d{0,2}(,\d{3})+(\.\d+)?$")] private static partial Regex GroupedByComma();
    [GeneratedRegex(@"^[-+]?(\d+\.?\d*|\.\d+)$")] private static partial Regex Plain();
    [GeneratedRegex(@"\\(u[0-9a-fA-F]{4}|x[0-9a-fA-F]{2}|.)", RegexOptions.Singleline)] private static partial Regex Escape();
    [GeneratedRegex(@"\(\s*(\d+)")] private static partial Regex FirstNumber();
    [GeneratedRegex(@"^AFSimple_Calculate\(\s*""(\w+)""\s*,\s*new Array\s*\((.*)\)\s*\)\s*;?$", RegexOptions.Singleline)] private static partial Regex SimpleTotal();
    [GeneratedRegex(@"""((?:[^""\\]|\\.)*)""")] private static partial Regex Quote();
    [GeneratedRegex(@"[.\s:_…]+")] private static partial Regex NotForName();
}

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
public enum FormTotal { None, Sum, Product, Average, Minimum, Maximum }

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
    /// <summary>Sin borde ni fondo: para un impreso que ya trae dibujados sus huecos.</summary>
    public bool Bare { get; init; }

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

    public static IReadOnlyList<FormField> Read(byte[] bytes) => Read(TextEditService.OpenDocument(bytes));

    public static IReadOnlyList<FormField> Read(PdfDocument document)
    {
        if (!HasForm(document)) return [];
        var fields = new List<FormField>();
        IReadOnlyList<PdfFormFieldScript> scripts;
        try { scripts = PdfFormCalculation.ReadScripts(document); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { scripts = []; }
        HashSet<string> computed = [.. scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Calculate).Select(s => s.FieldName)];
        HashSet<string> dates = [.. scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Format && s.Script.TrimStart().StartsWith("AFDate_", StringComparison.Ordinal) && s.Script.Contains("dd/mm/yyyy")).Select(s => s.FieldName)];
        HashSet<string> numbers = [.. scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Format && s.Script.Length < 2000 && NumberScript().IsMatch(s.Script)).Select(s => s.FieldName)];
        int pages = PdfDocumentInformation.Read(document).PageCount;
        for (int page = 0; page < pages; page++)
            foreach (PdfFormWidgetInfo w in PdfFormWidgetReader.ReadPage(document, page))
            {
                if (w.FieldName.Length == 0 || (w.AnnotationFlags & HiddenFlag) != 0) continue;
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
                    FontSize = letter, Align = w.Alignment, Bare = w.BorderColor is null && w.BackgroundColor is null,
                    Computed = computed.Contains(w.FieldName), IsDate = dates.Contains(w.FieldName), IsNumber = numbers.Contains(w.FieldName)
                });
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
    public static byte[] Fill(byte[] source, IReadOnlyDictionary<string, IReadOnlyList<string>> values)
    {
        if (values.Count == 0) return source;
        PdfDocument document = OpenUpright(ref source);
        ILookup<string, FormField> fields = Read(document).ToLookup(f => f.Name);
        var editor = new PdfIncrementalPageEditor(document);
        foreach (var (name, now) in values)
        {
            if (fields[name].FirstOrDefault() is not { } field) throw new NotSupportedException(T($"el formulario no tiene la casilla «{name}»."));
            Set(editor, field, now);
        }
        byte[] filled = editor.Build();
        return Recalculate(filled, [.. values.Keys]);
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
    private static byte[] Recalculate(byte[] source, IReadOnlyCollection<string> touched)
    {
        PdfDocument document = OpenUpright(ref source);
        IReadOnlyList<PdfFormFieldScript> scripts = PdfFormCalculation.ReadScripts(document);
        if (scripts.Count == 0) return source;
        HashSet<string> computed = [.. scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Calculate).Select(s => s.FieldName)];
        HashSet<string> formatted = [.. scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Format).Select(s => s.FieldName)];
        IReadOnlyDictionary<string, string> stored = PdfFormCalculation.ReadValues(document);
        // «259,25» también es un número para las cuentas, aunque la casilla no tenga formato.
        var numbers = stored.Where(v => ParseNumber(v.Value) is not null).ToDictionary(v => v.Key, v => ParseNumber(v.Value)!.Value.ToString("0.##########", CultureInfo.InvariantCulture));
        PdfFormCalculationReport report;
        try { report = PdfFormCalculation.Evaluate(document, numbers); }
        catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException or NotSupportedException) { return source; }
        Dictionary<string, string> formats = scripts.Where(s => s.Trigger == PdfFormScriptTrigger.Format).DistinctBy(s => s.FieldName).ToDictionary(s => s.FieldName, s => s.Script);
        ILookup<string, FormField> fields = Read(document).ToLookup(f => f.Name);
        var editor = new PdfIncrementalPageEditor(document);
        var raw = new Dictionary<string, string>();
        bool any = false;
        foreach (PdfFormCalculationEntry entry in report.Fields)
        {
            if (entry.Status != PdfFormScriptStatus.Evaluated || fields[entry.FieldName].FirstOrDefault() is not { Kind: FormKind.Text } field) continue;
            bool changed = computed.Contains(entry.FieldName) && entry.Value != stored.GetValueOrDefault(entry.FieldName, "");
            if (!changed && !(touched.Contains(entry.FieldName) && formatted.Contains(entry.FieldName))) continue;
            string value = formats.ContainsKey(entry.FieldName) || changed ? entry.Value : stored[entry.FieldName];
            if (formats.TryGetValue(entry.FieldName, out string? script) && script.Length < 2000 && NumberScript().IsMatch(script) && ParseNumber(value) is { } number) value = number.ToString("0.##########", CultureInfo.InvariantCulture);
            string display = script is not null ? Display(script, value) ?? entry.DisplayValue : value;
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

    /// <summary>Un número escrito como sea: «1234.5», «1.234,50», «259,25 €». «1.234» son mil doscientos treinta y cuatro.</summary>
    public static double? ParseNumber(string text)
    {
        if (text.Length > 64) return null;
        string t = text.Replace("€", "").Replace("%", "").Replace("\u00a0", "").Replace(" ", "");
        if (Grouped().IsMatch(t)) t = t.Replace(".", "").Replace(',', '.');
        else if (t.Contains(',') && !t.Contains('.')) t = t.Replace(',', '.');
        return Plain().IsMatch(t) && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
    }

    /// <summary>El motor lee «1234.5» como 12.345 si el formato es el español: los números se escriben aquí. Null: no es de estos formatos.</summary>
    private static string? Display(string script, string value)
    {
        Match m = NumberScript().Match(script.Length < 2000 ? script : "");
        if (!m.Success) return null;
        if (value.Length == 0) return "";
        if (ParseNumber(value) is not { } number) return value;
        string[] a = [.. m.Groups[2].Value.Split(',').Select(x => x.Trim())];
        int Integer(int i) => a.Length > i && int.TryParse(a[i], out int n) ? n : 0;
        bool percent = m.Groups[1].Value == "Percent";
        int decimals = Math.Clamp(Integer(0), 0, 10), style = Integer(1);
        var form = new NumberFormatInfo { NumberGroupSeparator = style switch { 0 => ",", 2 => ".", 4 => "’", _ => "" }, NumberDecimalSeparator = style is 2 or 3 ? "," : "." };
        string text = Math.Abs(Math.Round(percent ? number * 100 : number, decimals, MidpointRounding.AwayFromZero)).ToString("N" + decimals, form);
        string sign = number < 0 && text.Any(c => c is >= '1' and <= '9') ? "-" : "";
        if (percent) return sign + text + "%";
        Match money = Quote().Match(m.Groups[2].Value);
        string currency = money.Success ? Regex.Unescape(money.Groups[1].Value) : "";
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
    public static byte[] Clear(byte[] source, out int count)
    {
        PdfDocument document = OpenUpright(ref source);
        var editor = new PdfIncrementalPageEditor(document);
        count = 0;
        foreach (FormField field in Read(document).Where(f => f.Kind is not (FormKind.Button or FormKind.Signature)).DistinctBy(f => f.Name))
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
        if (Read(document).Any(f => f.Name == field.Name)) throw new NotSupportedException(T($"ya hay una casilla que se llama «{field.Name}»."));
        Add(editor, field);
        return editor.Build();
    }

    private static void Add(PdfIncrementalPageEditor editor, FormField f)
    {
        PdfContentBounds b = f.Bounds;
        var data = new PdfFormFieldMetadata { Tooltip = f.Tooltip.Length > 0 ? f.Tooltip : f.Name };
        var options = new PdfFormFieldOptions { ReadOnly = f.ReadOnly, Required = f.Required };
        string[] texts = f.Options.Count > 0 ? [.. f.Options.Select(o => o.Text)] : [T("Opción 1"), T("Opción 2")];
        string? chosen = texts.Contains(f.Value) ? f.Value : null;
        double size = f.FontSize > 0 ? f.FontSize : Math.Clamp(Math.Round(b.Height * 0.6), 6, 12);
        TrueTypeFont? font = FontFor(f.Value + string.Concat(texts));
        PdfFormFieldAppearanceStyle? style = f.Bare ? new PdfFormFieldAppearanceStyle { BackgroundColor = null, BorderColor = null, BorderWidth = 0 } : null;
        switch (f.Kind)
        {
            case FormKind.Text:
                editor.AddTextField(f.Page, f.Name, b.Left, b.Bottom, b.Width, b.Height, f.Value, size, new PdfTextFieldOptions
                {
                    ReadOnly = f.ReadOnly, Required = f.Required, Multiline = f.Multiline, Password = f.Password, Alignment = f.Align,
                    Comb = f.Comb && f.MaxLength > 0 && !f.Multiline && !f.Password, MaximumLength = f.MaxLength > 0 ? f.MaxLength : null
                }, FontFor(f.Value + f.Default), data, f.Default, appearanceStyle: style);
                break;
            case FormKind.Check: editor.AddCheckBox(f.Page, f.Name, b.Left, b.Bottom, b.Width, b.Height, f.On, Ascii(f.OnValue, "Yes"), data, options, appearanceStyle: style); break;
            case FormKind.Combo:
                editor.AddComboBox(f.Page, f.Name, b.Left, b.Bottom, b.Width, b.Height, texts, chosen, f.Editable, size, font, data, options, new PdfChoiceFieldOptions { Alignment = f.Align, AppearanceStyle = style });
                break;
            case FormKind.List: editor.AddListBox(f.Page, f.Name, b.Left, b.Bottom, b.Width, b.Height, texts, chosen, size, font, data, options, choiceOptions: new PdfChoiceFieldOptions { AppearanceStyle = style }); break;
            case FormKind.Signature: editor.AddSignatureField(f.Page, f.Name, b.Left, b.Bottom, b.Width, b.Height, data, options, appearanceStyle: style); break;
            default: throw new NotSupportedException(T("ese tipo de casilla no se crea así."));
        }
    }

    /// <summary>Un grupo de opciones: al marcar una se desmarcan las demás. Una casilla por opción.</summary>
    public static byte[] AddOptions(byte[] source, string name, string tooltip, IReadOnlyList<(int Page, PdfContentBounds Bounds, string Value)> options, bool required)
    {
        PdfDocument document = OpenUpright(ref source);
        if (Read(document).Any(f => f.Name == name)) throw new NotSupportedException(T($"ya hay una casilla que se llama «{name}»."));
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
        Read(document).Where(f => f.Name == name).ElementAtOrDefault(widget) ?? throw new NotSupportedException(T($"el formulario ya no tiene la casilla «{name}»."));

    /// <summary>Cambia cómo es una casilla. Se quita y se vuelve a poner con sus datos, y así vale para todo: opciones, letra, líneas, límite.</summary>
    public static byte[] Change(byte[] source, string name, FormField to, FormFormat format, int decimals, FormTotal total, IReadOnlyList<string> of, bool keepScripts = false)
    {
        PdfDocument document = OpenUpright(ref source);
        FormField[] widgets = [.. Read(document).Where(f => f.Name == name)];
        if (widgets.Length == 0) throw new NotSupportedException(T($"el formulario ya no tiene la casilla «{name}»."));
        byte[] bytes = source;
        if (widgets[0].Kind is FormKind.Radio or FormKind.Button || widgets.Length > 1)
        {
            // De un grupo solo se cambian el nombre, la ayuda y si es obligatorio.
            var editor = new PdfIncrementalPageEditor(document);
            editor.SetFormFieldMetadata(name, new PdfFormFieldMetadata { Tooltip = to.Tooltip.Length > 0 ? to.Tooltip : to.Name }).SetFormFieldFlags(name, to.ReadOnly, to.Required, false);
            bytes = editor.Build();
            if (to.Name != name) bytes = new PdfIncrementalPageEditor(TextEditService.OpenDocument(bytes)).RenameFormField(name, to.Name).Build();
            return bytes;
        }
        if (to.Name != name && Read(document).Any(f => f.Name == to.Name)) throw new NotSupportedException(T($"ya hay una casilla que se llama «{to.Name}»."));
        PdfObject? scripts = keepScripts && FieldObject(document, widgets[0]) is var (_, was) ? PdfAccess.Get(document, was, "AA") : null;
        bytes = Add(Remove(source, name), to with { Page = widgets[0].Page });
        if (scripts is not null)
        {
            PdfDocument made = TextEditService.OpenDocument(bytes);
            var (reference, dictionary) = FieldObject(made, Find(made, to.Name, 0))!.Value;
            var update = new PdfIncrementalUpdateBuilder(made);
            update.ReplaceObject(reference.ObjectNumber, PdfAccess.With(dictionary, ("AA", scripts)));
            return Recalculate(update.Build(), [to.Name]);
        }
        return to.Kind == FormKind.Text ? SetScripts(bytes, to.Name, format, decimals, total, of) : bytes;
    }

    // ───────────────────────── Formato y cálculo ─────────────────────────

    /// <summary>Los guarda con las órdenes de Acrobat, y así también valen al abrirlo allí.</summary>
    public static byte[] SetScripts(byte[] source, string name, FormFormat format, int decimals, FormTotal total, IReadOnlyList<string> of)
    {
        PdfDocument document = OpenUpright(ref source);
        if (FieldObject(document, Find(document, name, 0)) is not var (reference, dictionary)) return source;
        string args = $"{decimals}, 2, 0, 0, \"{(format == FormFormat.Money ? " €" : "")}\", false";
        (string? format, string? key) f = format switch
        {
            FormFormat.Number or FormFormat.Money => ($"AFNumber_Format({args});", $"AFNumber_Keystroke({args});"),
            FormFormat.Percent => ($"AFPercent_Format({decimals}, 2);", $"AFPercent_Keystroke({decimals}, 2);"),
            FormFormat.Date => ("AFDate_FormatEx(\"dd/mm/yyyy\");", "AFDate_KeystrokeEx(\"dd/mm/yyyy\");"),
            _ => (null, null)
        };
        string? sum = total == FormTotal.None || of.Count == 0 ? null
            : $"AFSimple_Calculate(\"{total switch { FormTotal.Sum => "SUM", FormTotal.Product => "PRD", FormTotal.Average => "AVG", FormTotal.Minimum => "MIN", _ => "MAX" }}\", new Array({string.Join(", ", of.Select(Quoted))}));";
        var actions = new List<(string Key, PdfObject Value)>();
        void Script(string key, string? script) { if (script is not null) actions.Add((key, PdfAccess.Dict(("S", PdfAccess.N("JavaScript")), ("JS", PdfAccess.Text(script))))); }
        Script("F", f.format); Script("K", f.key); Script("C", sum);
        if (actions.Count == 0 && !dictionary.ContainsKey(PdfAccess.N("AA"))) return source;
        var update = new PdfIncrementalUpdateBuilder(document);
        update.ReplaceObject(reference.ObjectNumber, PdfAccess.With(dictionary, ("AA", actions.Count == 0 ? null : PdfAccess.Dict([.. actions]))));
        byte[] bytes = update.Build();
        document = TextEditService.OpenDocument(bytes);
        // Un total que se calcula con otro total va detrás de él.
        IReadOnlyList<PdfFormFieldScript> all = [.. PdfFormCalculation.ReadScripts(document).Where(s => s.Trigger == PdfFormScriptTrigger.Calculate)];
        var order = new List<string>();
        void Visit(string field, int depth)
        {
            if (order.Contains(field) || depth > 20) return;
            if (all.FirstOrDefault(s => s.FieldName == field)?.Script is { } script)
                foreach (PdfFormFieldScript other in all) if (other.FieldName != field && script.Contains(Quoted(other.FieldName))) Visit(other.FieldName, depth + 1);
            order.Add(field);
        }
        foreach (PdfFormFieldScript script in all) Visit(script.FieldName, 0);
        if (order.Count > 0) bytes = new PdfIncrementalPageEditor(document).SetFormCalculationOrder(order).Build();
        return Recalculate(bytes, [name]);

        static string Quoted(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>El formato y el cálculo que tiene puestos, si son de los que sabemos cambiar. «Propio»: los puso otro programa y no se entienden.</summary>
    public static (FormFormat Format, int Decimals, FormTotal Total, IReadOnlyList<string> Of, bool Own) ReadScripts(byte[] bytes, string name)
    {
        FormFormat format = FormFormat.None; int decimals = 2; FormTotal total = FormTotal.None; List<string> of = []; bool own = false;
        foreach (PdfFormFieldScript s in PdfFormCalculation.ReadScripts(TextEditService.OpenDocument(bytes)).Where(s => s.FieldName == name))
        {
            string script = s.Script.Trim();
            Match digits = FirstNumber().Match(script);
            if (s.Trigger == PdfFormScriptTrigger.Format)
            {
                format = script.StartsWith("AFNumber_Format", StringComparison.Ordinal) ? script.Contains("20ac", StringComparison.OrdinalIgnoreCase) || script.Contains('€') ? FormFormat.Money : FormFormat.Number
                    : script.StartsWith("AFPercent_Format", StringComparison.Ordinal) ? FormFormat.Percent : script.StartsWith("AFDate_Format", StringComparison.Ordinal) ? FormFormat.Date : FormFormat.None;
                own |= format == FormFormat.None;
                if (format is not (FormFormat.None or FormFormat.Date) && digits.Success) decimals = int.Parse(digits.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            else if (s.Trigger == PdfFormScriptTrigger.Calculate)
            {
                Match m = SimpleTotal().Match(script);
                if (!m.Success) { own = true; continue; }
                total = m.Groups[1].Value switch { "SUM" => FormTotal.Sum, "PRD" => FormTotal.Product, "AVG" => FormTotal.Average, "MIN" => FormTotal.Minimum, _ => FormTotal.Maximum };
                of = [.. Quote().Matches(m.Groups[2].Value).Select(q => Regex.Unescape(q.Groups[1].Value))];
            }
        }
        return (format, decimals, total, of, own);
    }

    // ───────────────────────── Reconocer las casillas de un impreso ─────────────────────────

    private const int MostDetected = 20_000;

    /// <summary>Busca en la página los huecos, recuadros y líneas de puntos de un impreso y pone en cada uno su casilla.</summary>
    public static byte[] Detect(byte[] source, IReadOnlySet<int> pages, out int count, CancellationToken cancel = default)
    {
        PdfDocument document = OpenUpright(ref source);
        IReadOnlyList<FormField> already = Read(document);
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
    [GeneratedRegex(@"^[-+]?\d{1,3}(\.\d{3})+(,\d+)?$")] private static partial Regex Grouped();
    [GeneratedRegex(@"^[-+]?(\d+\.?\d*|\.\d+)$")] private static partial Regex Plain();
    [GeneratedRegex(@"\(\s*(\d+)")] private static partial Regex FirstNumber();
    [GeneratedRegex(@"^AFSimple_Calculate\(\s*""(\w+)""\s*,\s*new Array\s*\((.*)\)\s*\)\s*;?$", RegexOptions.Singleline)] private static partial Regex SimpleTotal();
    [GeneratedRegex(@"""((?:[^""\\]|\\.)*)""")] private static partial Regex Quote();
    [GeneratedRegex(@"[.\s:_…]+")] private static partial Regex NotForName();
}

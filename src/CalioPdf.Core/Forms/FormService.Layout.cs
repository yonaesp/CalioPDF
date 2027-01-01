using System.Globalization;
using System.Text.RegularExpressions;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Forms;

public enum ActionKind { Clear, Print, Page, Web }

/// <summary>Lo que hace un botón al pulsarlo.</summary>
/// <param name="Page">A qué página va, desde 0.</param>
/// <param name="Only">Al vaciar, solo estas casillas; o todas menos estas, con <paramref name="Except"/>. Un nombre vale también para las que cuelgan de él.</param>
public sealed record FieldAction(ActionKind Kind, int Page = 0, string Address = "", IReadOnlyList<string>? Only = null, bool Except = false)
{
    public bool Clears(string field) => Only is null || Only.Any(o => field == o || field.StartsWith(o + ".", StringComparison.Ordinal)) != Except;
}

// Cómo se ven las casillas, en qué orden van, sus copias y los botones.
public static partial class FormService
{
    // ───────────────────────── Aspecto ─────────────────────────

    private static string? Hex(PdfRgbColor? color) => color is { } c ? Hex(c.Red, c.Green, c.Blue) : null;
    private static string Hex(double r, double g, double b)
    {
        static int Byte(double v) => double.IsFinite(v) ? (int)Math.Round(Math.Clamp(v, 0, 1) * 255) : 0;
        return $"#{Byte(r):X2}{Byte(g):X2}{Byte(b):X2}";
    }

    /// <summary>El color de la letra, de la orden con que se escribe («0 0 1 rg /Helv 12 Tf»).</summary>
    private static string InkOf(string appearance)
    {
        Match m = InkOrder().Match(appearance);
        if (!m.Success) return "#000000";
        double[] v = [.. m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(x => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : 0)];
        return m.Groups[2].Value switch
        {
            "g" when v.Length >= 1 => Hex(v[^1], v[^1], v[^1]),
            "rg" when v.Length >= 3 => Hex(v[^3], v[^2], v[^1]),
            "k" when v.Length >= 4 => Hex((1 - v[^4]) * (1 - v[^1]), (1 - v[^3]) * (1 - v[^1]), (1 - v[^2]) * (1 - v[^1])),
            _ => "#000000"
        };
    }

    private static PdfFormFieldVisibility ShowOf(long flags) => (flags & HiddenFlag) != 0 ? PdfFormFieldVisibility.Hidden : (flags & 32) != 0 ? PdfFormFieldVisibility.HiddenButPrintable
        : (flags & 4) != 0 ? PdfFormFieldVisibility.Visible : PdfFormFieldVisibility.VisibleButDoesNotPrint;

    private static PdfDictionary? MarksOf(PdfDocument document, int number, int generation) =>
        Resolve(document, new PdfIndirectReference(number, generation)) is PdfDictionary widget ? Get(document, widget, "MK") as PdfDictionary : null;

    private static PdfCheckBoxMark MarkOf(PdfDictionary? marks) => (marks?.FirstOrDefault(m => m.Key.ValueAsLatin1() == "CA").Value is PdfString s ? ReadText(s) : null) switch
    {
        "8" => PdfCheckBoxMark.Cross, "l" => PdfCheckBoxMark.Circle, "u" => PdfCheckBoxMark.Diamond, "n" => PdfCheckBoxMark.Square, "H" => PdfCheckBoxMark.Star, _ => PdfCheckBoxMark.Check
    };

    // ───────────────────────── El orden de Tab ─────────────────────────

    private static TabOrder OrderOf(PdfDocument document, PdfDictionary page) =>
        Get(document, page, "Tabs") is PdfName tabs ? tabs.ValueAsLatin1() switch { "C" => TabOrder.Columns, "A" or "W" => TabOrder.List, _ => TabOrder.Rows } : TabOrder.Rows;

    /// <summary>Cómo se pasa de una a otra en una página.</summary>
    /// <param name="first">Con <see cref="TabOrder.List"/>, las casillas en su orden: su nombre y cuál es de las que lo llevan. Las que no estén van detrás, como estaban.</param>
    public static byte[] SetTabOrder(byte[] source, int page, TabOrder order, IReadOnlyList<(string Name, int Widget)> first)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        PageNode node = Pages(document)[page];
        // «W» es el orden de las casillas en la lista de la página. Un visor viejo que no lo conozca usa el suyo.
        PdfDictionary made = With(node.Dictionary, ("Tabs", N(order switch { TabOrder.Columns => "C", TabOrder.List => "W", _ => "R" })));
        if (order == TabOrder.List && Get(document, node.Dictionary, "Annots") is PdfArray notes)
        {
            IReadOnlyList<FormField> all = Read(document, hidden: true);
            List<FormField> own = [.. all.Where(f => f.Page == page).OrderBy(f => f.Place)];
            var asked = first.Select(a => own.FirstOrDefault(f => f.Name == a.Name && WidgetOf(all, f) == a.Widget)).OfType<FormField>().DistinctBy(f => f.Place).ToList();
            int[] now = [.. asked.Concat(own.Except(asked)).Select(f => f.Place)], slots = [.. own.Select(f => f.Place)];
            PdfObject[] list = [.. notes];
            for (int n = 0; n < slots.Length; n++) list[slots[n]] = notes[now[n]];
            made = With(made, ("Annots", new PdfArray(list)));
        }
        var update = new PdfIncrementalUpdateBuilder(document);
        update.ReplaceObject(node.Reference.ObjectNumber, made);
        return update.Build();
    }

    // ───────────────────────── Copias ─────────────────────────

    /// <summary>Lo más que se repite de una vez: cada copia es un objeto del PDF y un control en la pantalla.</summary>
    public const int MostCopies = 2000;

    /// <summary>Repite una casilla en otros sitios.</summary>
    /// <param name="together">Con el mismo nombre: lo que se escribe en una sale en todas. Si no, cada una lleva el suyo («Cantidad1», «Cantidad2»…).</param>
    public static byte[] Repeat(byte[] source, string name, int widget, IReadOnlyList<(int Page, PdfContentBounds Bounds)> places, bool together)
    {
        if (places.Count == 0) return source;
        if (places.Count > MostCopies) throw new NotSupportedException(T($"son demasiadas copias: como mucho, {MostCopies}."));
        PdfDocument document = OpenUpright(ref source);
        FormField field = Find(document, name, widget);
        if (field.Kind is FormKind.Radio or FormKind.Signature) throw new NotSupportedException(T("esa casilla no se puede repetir."));
        if (together && field.Kind != FormKind.Button) return Joined(document, field, places);
        HashSet<string> taken = [.. Read(document, hidden: true).Select(f => f.Name)];
        string root = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        // «Fila1» sigue en «Fila2»; «Cantidad», en «Cantidad2».
        int number = root.Length < name.Length && root.Length > 0 && int.TryParse(name[root.Length..], out int own) && own < 1_000_000 ? own : 1;
        if (root.Length == 0) root = name + "_";
        var editor = new KillerPdf.Engine.Editing.PdfIncrementalPageEditor(document);
        var made = new List<string>();
        foreach (var (page, bounds) in places)
        {
            string fresh;
            do fresh = root + ++number; while (!taken.Add(fresh));
            made.Add(fresh);
            Add(editor, field with { Name = fresh, Page = page, Bounds = bounds, Tooltip = field.Tooltip == field.Name ? "" : field.Tooltip, Value = "", Values = [] });
        }
        byte[] bytes = editor.Build();
        if (field.Kind is FormKind.Combo or FormKind.List) bytes = WithOptions(bytes, field with { Value = "", Values = [] }, FlagsOf(document, FieldObject(document, field)?.Dictionary), made);
        if (field.Kind == FormKind.Button) return field.Action is null ? bytes : made.Aggregate(bytes, (b, n) => WithAction(b, field with { Name = n }));
        // El formato y lo que admite van también en las copias. La cuenta no: todas darían lo mismo que la primera.
        if (field.Kind != FormKind.Text || FieldObject(document, field) is not var (_, was) || Get(document, was, "AA") is not PdfDictionary scripts) return bytes;
        PdfDictionary kept = With(scripts, ("C", null));
        if (kept.Count == 0) return bytes;
        PdfDocument done = TextEditService.OpenDocument(bytes);
        var update = new PdfIncrementalUpdateBuilder(done);
        ILookup<string, FormField> now = Read(done, hidden: true).ToLookup(f => f.Name);
        foreach (string n in made)
            if (now[n].FirstOrDefault() is { } copy && FieldObject(done, copy) is var (reference, dictionary)) update.ReplaceObject(reference.ObjectNumber, With(dictionary, ("AA", kept)));
        return update.Build();
    }

    // Lo que es del dato y no de cada hueco: al tener varios, sube al campo.
    private static readonly string[] OfField = ["FT", "T", "TU", "TM", "Ff", "V", "DV", "AA", "DA", "Q", "DS", "RV", "Opt", "TI", "I", "MaxLen", "Lock", "SV"];

    /// <summary>Más huecos para el mismo dato. Si la casilla y el campo son el mismo objeto, que es lo corriente, antes se separan.</summary>
    private static byte[] Joined(PdfDocument document, FormField field, IReadOnlyList<(int Page, PdfContentBounds Bounds)> places)
    {
        var own = new PdfIndirectReference(field.ObjectNumber, field.Generation);
        var widget = (PdfDictionary)Resolve(document, own);
        if (FieldObject(document, field) is not var (reference, top)) throw new NotSupportedException(T("esa casilla no se puede repetir."));
        var update = new PdfIncrementalUpdateBuilder(document);
        PdfIndirectReference parent = reference;
        PdfDictionary box = widget;
        var kids = new List<PdfObject>();
        if (reference.ObjectNumber == own.ObjectNumber)
        {
            parent = update.ReserveObject();
            top = new PdfDictionary(widget.Where(e => OfField.Contains(e.Key.ValueAsLatin1()) || e.Key.ValueAsLatin1() == "Parent"));
            box = With(new PdfDictionary(widget.Where(e => !OfField.Contains(e.Key.ValueAsLatin1()))), ("Parent", parent));
            update.ReplaceObject(own.ObjectNumber, box);
            kids.Add(own);
            Hang(document, update, widget, own, parent);
        }
        else if (Get(document, top, "Kids") is PdfArray before) kids.AddRange(before);
        IReadOnlyList<PageNode> pages = Pages(document);
        foreach (var group in places.GroupBy(p => p.Page))
        {
            PageNode page = pages[group.Key];
            var notes = new List<PdfObject>(Get(document, page.Dictionary, "Annots") as PdfArray ?? new PdfArray([]));
            foreach (var (_, b) in group)
            {
                // Sin su sitio en las etiquetas de accesibilidad: es el de la primera.
                PdfIndirectReference copy = update.AddObject(With(box, ("Rect", Numbers(b.Left, b.Bottom, b.Right, b.Top)), ("P", page.Reference), ("Parent", parent), ("NM", null), ("StructParent", null)));
                notes.Add(copy);
                kids.Add(copy);
            }
            update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Annots", new PdfArray(notes))));
        }
        top = With(top, ("Kids", new PdfArray(kids)));
        if (parent.ObjectNumber == reference.ObjectNumber) update.ReplaceObject(parent.ObjectNumber, top); else update.SetObject(parent, top);
        return update.Build();
    }

    /// <summary>El campo nuevo ocupa el sitio del viejo: en la lista del formulario o en el grupo del que colgaba, y en el orden de las cuentas.</summary>
    private static void Hang(PdfDocument document, PdfIncrementalUpdateBuilder update, PdfDictionary widget, PdfIndirectReference from, PdfIndirectReference to)
    {
        PdfArray Swapped(PdfArray list) => new(list.Select(o => o is PdfIndirectReference r && r.ObjectNumber == from.ObjectNumber ? to : o));
        if (widget.TryGetValue(N("Parent"), out PdfObject? up) && up is PdfIndirectReference group && Resolve(document, group) is PdfDictionary above && Get(document, above, "Kids") is PdfArray kids)
            update.ReplaceObject(group.ObjectNumber, With(above, ("Kids", Swapped(kids))));
        var reference = (PdfIndirectReference)document.Trailer[N("Root")];
        var root = (PdfDictionary)Resolve(document, reference);
        var form = (PdfDictionary)Get(document, root, "AcroForm")!;
        PdfDictionary now = With(form, ("Fields", Swapped((PdfArray)Get(document, form, "Fields")!)));
        if (Get(document, form, "CO") is PdfArray order) now = With(now, ("CO", Swapped(order)));
        if (root[N("AcroForm")] is PdfIndirectReference own) update.ReplaceObject(own.ObjectNumber, now);
        else update.ReplaceObject(reference.ObjectNumber, With(root, ("AcroForm", now)));
    }

    /// <summary>Los sitios de una tabla de copias, contando desde la casilla: a su derecha y hacia abajo, tal como se ve la página. El suyo no entra.</summary>
    /// <param name="turn">El giro de la página, en cuartos de vuelta.</param>
    public static IReadOnlyList<(int Page, PdfContentBounds Bounds)> Grid(FormField field, int columns, int rows, double gapX, double gapY, int turn)
    {
        PdfContentBounds b = field.Bounds;
        bool lying = turn % 2 != 0;
        double stepX = (lying ? b.Height : b.Width) + gapX, stepY = (lying ? b.Width : b.Height) + gapY;
        var places = new List<(int, PdfContentBounds)>();
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
            {
                if (r == 0 && c == 0) continue;
                double right = c * stepX, down = r * stepY;
                var (x, y) = turn switch { 1 => (down, right), 2 => (-right, down), 3 => (-down, -right), _ => (right, -down) };
                places.Add((field.Page, new PdfContentBounds(b.Left + x, b.Bottom + y, b.Right + x, b.Top + y)));
            }
        return places;
    }

    // ───────────────────────── Botones ─────────────────────────

    /// <summary>Le pone a un botón lo que hace.</summary>
    private static byte[] WithAction(byte[] source, FormField field)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        FormField made = Find(document, field.Name, 0);
        var reference = new PdfIndirectReference(made.ObjectNumber, made.Generation);
        FieldAction does = field.Action ?? new FieldAction(ActionKind.Clear);
        if (does.Kind == ActionKind.Web && !(Uri.TryCreate(does.Address, UriKind.Absolute, out Uri? to) && to.Scheme is "http" or "https" or "mailto")) throw new NotSupportedException(T("escribe la dirección entera, como https://ejemplo.com."));
        IReadOnlyList<PageNode> pages = Pages(document);
        PdfDictionary action = does.Kind switch
        {
            ActionKind.Print => Dict(("S", N("Named")), ("N", N("Print"))),
            ActionKind.Page => Dict(("S", N("GoTo")), ("D", new PdfArray([pages[Math.Clamp(does.Page, 0, pages.Count - 1)].Reference, N("Fit")]))),
            ActionKind.Web => Dict(("S", N("URI")), ("URI", new PdfString(System.Text.Encoding.ASCII.GetBytes(new Uri(does.Address).AbsoluteUri), PdfStringForm.Literal))),
            _ => does.Only is { Count: > 0 } some ? Dict(("S", N("ResetForm")), ("Fields", new PdfArray(some.Select(Text))), ("Flags", new PdfInteger(does.Except ? 1 : 0))) : Dict(("S", N("ResetForm")))
        };
        var update = new PdfIncrementalUpdateBuilder(document);
        update.ReplaceObject(reference.ObjectNumber, With((PdfDictionary)Resolve(document, reference), ("A", action)));
        return update.Build();
    }

    /// <summary>Lo que hace un botón, si es de las cuatro cosas que se saben hacer sin ejecutar su programa. Null: no se sabe, y no se hace nada.</summary>
    public static FieldAction? ActionOf(PdfDocument document, FormField button)
    {
        if (Resolve(document, new PdfIndirectReference(button.ObjectNumber, button.Generation)) is not PdfDictionary widget) return null;
        // Unos lo dejan en «A» y otros, en lo que pasa al soltar el ratón.
        PdfDictionary? action = Get(document, widget, "A") as PdfDictionary ?? (Get(document, widget, "AA") is PdfDictionary when ? Get(document, when, "U") as PdfDictionary ?? Get(document, when, "D") as PdfDictionary : null);
        // Si detrás de una cosa viene otra, hacer solo la primera sería hacerlo a medias.
        if (action is null || Get(document, action, "Next") is not null || Get(document, action, "S") is not PdfName type) return null;
        switch (type.ValueAsLatin1())
        {
            case "ResetForm":
                string[]? only = Get(document, action, "Fields") is PdfArray { Count: > 0 } some ? [.. some.Select(f => NameOf(document, f)).OfType<string>()] : null;
                return new(ActionKind.Clear, Only: only, Except: only is not null && ((long)Number(Get(document, action, "Flags")) & 1) != 0);
            case "Named": return Get(document, action, "N") is PdfName named && named.ValueAsLatin1() == "Print" ? new(ActionKind.Print) : null;
            case "URI": return ReadText(Get(document, action, "URI")) is { Length: > 0 } address ? new(ActionKind.Web, Address: address) : null;
            case "GoTo":
                if (Get(document, action, "D") is not PdfArray { Count: > 0 } where) return null;
                int page = where[0] is PdfIndirectReference to ? Pages(document).ToList().FindIndex(p => p.Reference.ObjectNumber == to.ObjectNumber) : where[0] is PdfInteger n ? (int)Math.Clamp(n.Value, -1, int.MaxValue) : -1;
                return page >= 0 ? new(ActionKind.Page, page) : null;
            case "JavaScript":
                string script = Get(document, action, "JS") switch { PdfString s => ReadText(s) ?? "", _ => "" };
                return script.Length > 300 ? null : ResetOrder().IsMatch(script) ? new(ActionKind.Clear) : PrintOrder().IsMatch(script) ? new(ActionKind.Print) : null;
            default: return null;
        }
    }

    /// <summary>El nombre entero de un campo, de una lista que los da por su nombre o por su objeto.</summary>
    private static string? NameOf(PdfDocument document, PdfObject field)
    {
        if (Resolve(document, field) is PdfString text) return ReadText(text);
        var parts = new List<string>();
        var node = Resolve(document, field) as PdfDictionary;
        for (int up = 0; node is not null && up < 32; up++, node = Get(document, node, "Parent") as PdfDictionary)
            if (ReadText(Get(document, node, "T")) is { } part) parts.Insert(0, part);
        return parts.Count > 0 ? string.Join('.', parts) : null;
    }

    [GeneratedRegex(@"((?:[-+.\d]+\s+){1,4})(g|rg|k)\b")] private static partial Regex InkOrder();
    [GeneratedRegex(@"^\s*(this\.)?resetForm\(\s*\)\s*;?\s*$")] private static partial Regex ResetOrder();
    [GeneratedRegex(@"^\s*(this\.)?print\([^()]*\)\s*;?\s*$")] private static partial Regex PrintOrder();
}

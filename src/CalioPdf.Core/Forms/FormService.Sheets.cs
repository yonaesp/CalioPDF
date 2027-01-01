using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Core.Forms;

/// <summary>Lo escrito en las casillas de una página, para pasarlo a otra versión de la misma hoja.</summary>
/// <param name="Filled">Las que se han rellenado con lo que tenían en la antigua.</param>
/// <param name="Lost">Rellenas en la antigua y sin sitio en la nueva.</param>
/// <param name="Kept">La hoja nueva ya traía otro dato en ellas, y es el que queda.</param>
public sealed record PassedValues(byte[] Bytes, int Filled, IReadOnlyList<string> Lost, IReadOnlyList<string> Kept);

public static partial class FormService
{
    /// <summary>Las casillas que solo están en esas páginas dejan libre su nombre: lo van a usar las de la hoja que las sustituye, y las cuentas de otras páginas tienen que dar con las nuevas.</summary>
    /// <param name="freeze">La página se guarda como estaba: sus casillas ya no se escriben ni se calculan.</param>
    internal static byte[] Retire(byte[] source, IReadOnlySet<int> pages, bool freeze)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        if (PdfAccess.Get(document, document.Trailer, "Root") is not PdfDictionary root || PdfAccess.Get(document, root, "AcroForm") is not PdfDictionary form || PdfAccess.Get(document, form, "Fields") is not PdfArray fields) return source;
        IReadOnlyList<FormField> all = Read(document, hidden: true);
        var tops = fields.OfType<PdfIndirectReference>().Select(r => (Reference: r, Field: PdfAccess.Resolve(document, r) as PdfDictionary)).Where(t => t.Field is not null)
            .Select(t => (t.Reference, Field: t.Field!, Name: PdfAccess.ReadText(PdfAccess.Get(document, t.Field!, "T")) ?? "")).ToList();
        HashSet<string> taken = [.. tops.Select(t => t.Name)];
        var changed = new Dictionary<int, PdfDictionary>();
        foreach (var (reference, field, name) in tops)
        {
            FormField[] under = [.. all.Where(f => f.Name == name || f.Name.StartsWith(name + ".", StringComparison.Ordinal))];
            if (under.Length == 0 || !under.All(f => pages.Contains(f.Page))) continue;
            if (freeze)
                foreach (FormField one in under.DistinctBy(f => f.Name))
                    if (FieldObject(document, one) is var (own, dictionary))
                        changed[own.ObjectNumber] = PdfAccess.With(dictionary, ("AA", null), ("Ff", new PdfInteger(FlagsOf(document, dictionary) | 1)));
            string free = T($"{name} (anulada)");
            for (int n = 2; !taken.Add(free); n++) free = T($"{name} (anulada)") + $" {n}";
            changed[reference.ObjectNumber] = PdfAccess.With(changed.GetValueOrDefault(reference.ObjectNumber, field), ("T", PdfAccess.Text(free)));
        }
        if (changed.Count == 0) return source;
        var update = new PdfIncrementalUpdateBuilder(document);
        foreach (var (number, field) in changed) update.ReplaceObject(number, field);
        return update.Build();
    }

    /// <summary>Pasa lo escrito a las casillas que se llaman igual. Lo que ya trae la hoja nueva manda; lo que no cabe o no tiene dónde ir se cuenta.</summary>
    /// <param name="source">El documento, con la hoja nueva ya en su sitio.</param>
    /// <param name="was">Lo que tenía la antigua.</param>
    /// <param name="brought">Las casillas de la hoja nueva como se llamaban en su fichero, en la página que ocupan ahora.</param>
    internal static PassedValues Pass(byte[] source, IReadOnlyList<FormField> was, IReadOnlyList<FormField> brought)
    {
        IReadOnlyList<FormField> now = Read(source, hidden: true);
        var values = new Dictionary<string, IReadOnlyList<string>>();
        List<string> lost = [], kept = [];
        foreach (var same in was.GroupBy(f => (f.Page, f.Name)))
        {
            if (same.FirstOrDefault(Written) is not { Computed: false } old) continue;
            FormField? asked = brought.FirstOrDefault(f => f.Page == old.Page && f.Name == old.Name && f.Kind == old.Kind);
            // Con el mismo nombre en otra página, el motor le ha puesto otro: se la conoce por su sitio.
            FormField[] to = asked is null ? [] : [.. now.Where(f => f.Page == asked.Page && f.Kind == asked.Kind && Near(f.Bounds, asked.Bounds))];
            if (to.Length == 0) { lost.Add(old.Name); continue; }
            FormField[] field = [.. now.Where(f => f.Name == to[0].Name)];
            IReadOnlyList<string> value = old.Kind == FormKind.List ? old.Values : [old.Value];
            if (field.FirstOrDefault(Written) is { } other) { if (!(other.Kind == FormKind.List ? other.Values : [other.Value]).SequenceEqual(value)) kept.Add(old.Name); continue; }
            if (field[0].Computed) continue;
            bool fits = old.Kind switch
            {
                FormKind.Text => field[0].MaxLength == 0 || old.Value.Length <= field[0].MaxLength,
                FormKind.Combo or FormKind.List => field[0].Editable || value.All(v => field[0].Options.Any(o => o.Value == v)),
                FormKind.Radio => field.Any(f => f.OnValue == old.Value), _ => true
            };
            if (fits) values[field[0].Name] = value; else lost.Add(old.Name);
        }
        if (values.Count == 0) return new PassedValues(source, 0, lost, kept);
        try { return new PassedValues(Fill(source, values, stored: true), values.Count, lost, kept); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { }
        // Alguna no se deja: de una en una, y se dice cuál.
        int filled = 0;
        foreach (var (name, value) in values)
            try { source = Fill(source, new Dictionary<string, IReadOnlyList<string>> { [name] = value }, stored: true); filled++; }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { lost.Add(name); }
        return new PassedValues(source, filled, lost, kept);

        static bool Near(PdfContentBounds a, PdfContentBounds b) => Math.Abs(a.Left - b.Left) < 0.5 && Math.Abs(a.Bottom - b.Bottom) < 0.5 && Math.Abs(a.Right - b.Right) < 0.5 && Math.Abs(a.Top - b.Top) < 0.5;
    }

    /// <summary>Alguien ha escrito en ella: lleva algo, y no es lo que trae de fábrica.</summary>
    private static bool Written(FormField f) => f.Kind switch
    {
        FormKind.Check or FormKind.Radio => f.On && f.Value != f.Default,
        FormKind.List => f.Values.Count > 0 && !(f.Values.Count == 1 && f.Values[0] == f.Default),
        FormKind.Text => f.Value.Trim().Length > 0 && f.Value != f.Default,
        FormKind.Combo => f.Value.Length > 0 && f.Value != f.Default,
        _ => false
    };
}

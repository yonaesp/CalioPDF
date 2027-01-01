using System.Globalization;
using System.Text.RegularExpressions;
using CalioPdf.Core.Conversion;

namespace CalioPdf.Core.Overlay;

/// <summary>Una medida del documento con lo que da. <see cref="Takeoff"/> es null si la hizo otro programa: de esa solo se sabe lo que dice su texto.</summary>
public sealed record Measured(OverlayItem Item, Takeoff? Takeoff, Quantity Main)
{
    public string Part => Item.Spec?.Item?.Trim() ?? "";
    public double? Price => Item.Spec?.Price;
}

/// <summary>Las medidas de una misma partida, con la misma unidad y el mismo precio. Sin partida, las de la misma clase.</summary>
public sealed record MeasuredGroup(string Part, string Kind, Quantity Total, double? Price, IReadOnlyList<Measured> All)
{
    public decimal? Amount => Takeoff.Amount(Total, Price);
    public string Name => Part.Length > 0 ? Part : Kind;
}

/// <summary>Todas las medidas de un documento, por partidas: lo que enseña el panel «Medidas» y lo que va al Excel.</summary>
public static partial class TakeoffList
{
    /// <summary>De arriba abajo y página a página. <paramref name="rotation"/>, los cuartos de vuelta de cada página.</summary>
    public static IReadOnlyList<Measured> Read(IReadOnlyList<OverlayItem> items, Func<int, int> rotation)
    {
        var found = new List<Measured>();
        foreach (OverlayItem item in items.OrderBy(i => i.PageIndex).ThenByDescending(i => i.Bounds.Top))
            if (Of(item, rotation(item.PageIndex)) is { } measured) found.Add(measured);
        return found;
    }

    public static Measured? Of(OverlayItem item, int rotation)
    {
        if (item.Spec is { } spec)
        {
            if (!spec.IsMeasure) return null;
            bool side = (spec.Turn ?? rotation) % 2 != 0;
            if (Takeoff.Of(spec, side ? item.Bounds.Height : item.Bounds.Width, side ? item.Bounds.Width : item.Bounds.Height) is { } takeoff) return new Measured(item, takeoff, takeoff.Main);
        }
        else if (item.Subtype is not ("Line" or "Polygon" or "PolyLine")) return null;
        return Said(item.Spec is { Text.Length: > 0 } own ? own.Text : item.Contents) is { } said ? new Measured(item, null, said) : null;
    }

    /// <summary>Lo que dice el texto de una medida hecha con otro programa: «24,00 m²», «3.5 sq m».</summary>
    private static Quantity? Said(string text)
    {
        if (Written().Match(text.Trim()) is not { Success: true } m || SheetWriter.Number(m.Groups["n"].Value.Trim()) is not { } number) return null;
        string unit = Regex.Replace(m.Groups["u"].Value, @"^(sq|cu)\.?\s*(.+)$", x => x.Groups[2].Value + (x.Groups[1].Value == "sq" ? "²" : "³"));
        int point = number.Format.IndexOf('.');
        return new Quantity(number.Value, unit.Replace('2', '²').Replace('3', '³'), point < 0 ? 0 : number.Format.Length - point - 1);
    }

    [GeneratedRegex(@"^(?<n>-?[\d.,\u00A0\u202F]*\d)\s*(?<u>(sq\.?\s*|cu\.?\s*)?(mm|cm|dm|m|km|in|ft|yd)[²³23]?|°|ud)(?![\p{L}\d])", RegexOptions.CultureInvariant)] private static partial Regex Written();

    public static IReadOnlyList<MeasuredGroup> Groups(IReadOnlyList<Measured> all) =>
        // Los ángulos no se suman.
        [.. all.Where(m => m.Main.Unit != "°").GroupBy(m => (m.Part, Kind: m.Part.Length > 0 ? "" : m.Item.Label, m.Main.Unit, m.Price))
            .Select(g => new MeasuredGroup(g.Key.Part, g.Key.Kind, Sum(g), g.Key.Price, [.. g]))
            // Por su código, como en un presupuesto; las que no tienen partida, al final.
            .OrderBy(g => g.Part.Length == 0).ThenBy(g => g.Part, Codes)];

    /// <summary>«2.10» va detrás de «2.9».</summary>
    private static readonly IComparer<string> Codes = Comparer<string>.Create((a, b) =>
        string.Compare(Digits().Replace(a, m => m.Value.PadLeft(12, '0')), Digits().Replace(b, m => m.Value.PadLeft(12, '0')), Culture, CompareOptions.IgnoreCase));

    [GeneratedRegex(@"\d{1,12}")] private static partial Regex Digits();

    /// <summary>La suma de lo que se lee, no de lo que hay detrás del redondeo. Todas tienen que ir en la misma unidad.</summary>
    public static Quantity Sum(IEnumerable<Measured> all)
    {
        List<Measured> list = [.. all];
        return new Quantity((double)list.Sum(m => m.Main.Rounded), list[0].Main.Unit, list.Max(m => m.Main.Decimals));
    }

    /// <summary>Lo que suman varias, por unidades: «24,00 m² · 12,50 m».</summary>
    public static string SumText(IEnumerable<Measured> all) => string.Join(" · ", all.Where(m => m.Main.Unit != "°").GroupBy(m => m.Main.Unit).Select(g => Sum(g).ToString()));

    // ───────────────────────── Excel ─────────────────────────

    /// <summary>El ancho de una letra, en puntos.</summary>
    private const double Letter = 5.2;
    private static SheetCell Title(string text) => new(text, Bold: true);
    private static SheetCell Words(string text, bool bold = false) => new(text, Bold: bold) { Words = true };
    private static SheetCell Figure(Quantity q, bool bold = false) => new(q.Number, Bold: bold, Right: true) { Known = ((double)q.Rounded, "#,##0" + (q.Decimals > 0 ? "." + new string('0', Math.Min(8, q.Decimals)) : "")) };
    private static SheetCell Money(decimal v, bool bold = false) => new(v.ToString("N2", Culture), Bold: bold, Right: true) { Known = ((double)v, "#,##0.00") };

    /// <summary>Las hojas para Excel. Con partidas o precios, una con el resumen y otra con el detalle; sin ellos, una lista con los totales de cada clase.</summary>
    public static IReadOnlyList<(string Name, IReadOnlyList<SheetBlock> Blocks)> Sheets(IReadOnlyList<Measured> all)
    {
        bool budget = all.Any(m => m.Part.Length > 0 || m.Price is not null);
        SheetBlock detail = Detail(all, budget);
        return budget ? [(T("Resumen"), [Summary(all)]), (T("Medidas"), [detail])] : [(T("Medidas"), [detail])];
    }

    /// <summary>Todo en una tabla, para CSV.</summary>
    public static SheetBlock Detail(IReadOnlyList<Measured> all, bool budget)
    {
        bool steps = all.Any(m => m.Takeoff?.Steps().Count > 0), priced = all.Any(m => m.Price is not null);
        var columns = new List<(string Title, double Width, Func<Measured, SheetCell> Cell)>
        {
            (T("Pág."), 6, m => new($"{m.Item.PageIndex + 1}")), (T("Qué es"), 16, m => new(m.Item.Label)), (T("Medida"), 14, m => Figure(m.Main)), (T("Unidad"), 8, m => Words(m.Main.Unit)),
            (T("Nota"), 30, m => Words(Note(m))), (T("Quién"), 18, m => Words(m.Item.Author))
        };
        if (steps) columns.Insert(4, (T("De dónde sale"), 40, m => Words(string.Join(" · ", m.Takeoff?.Steps() ?? []))));
        if (priced) columns.Insert(4, (T("Precio"), 10, m => m.Price is { } each ? Price(each) : new("")));
        if (budget) columns.Insert(0, (T("Partida"), 34, m => Words(m.Part)));
        var rows = new List<IReadOnlyList<SheetCell?>> { columns.Select(c => (SheetCell?)Title(c.Title)).ToList() };
        foreach (Measured m in all) rows.Add([.. columns.Select(c => (SheetCell?)c.Cell(m))]);
        // Con partidas, los totales van en el resumen.
        if (!budget)
            foreach (MeasuredGroup g in Groups(all)) rows.Add([new(""), Title(T($"Total: {g.Kind}")), Figure(g.Total, true), Words(g.Total.Unit, true), .. Enumerable.Repeat<SheetCell?>(new(""), columns.Count - 4)]);
        return new SheetBlock(rows, [.. columns.Select(c => c.Width * Letter)], Ruled: false, Table: true);

        static string Note(Measured m) => m.Takeoff is null && m.Item.Spec is null || m.Item.Contents.Trim() == m.Item.Spec?.Text.Trim() ? "" : m.Item.Contents.Trim();
    }

    /// <summary>Un precio puede llevar más de dos decimales: 0,125 por metro.</summary>
    private static SheetCell Price(double each)
    {
        decimal price = (decimal)each;
        int decimals = Math.Clamp((price / 1.000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture) is var text && text.IndexOf('.') is >= 0 and var point ? text.Length - point - 1 : 0, 2, 6);
        return new(price.ToString("N" + decimals, Culture), Right: true) { Known = (each, "#,##0." + new string('0', decimals)) };
    }

    private static SheetBlock Summary(IReadOnlyList<Measured> all)
    {
        var rows = new List<IReadOnlyList<SheetCell?>> { new SheetCell?[] { Title(T("Partida")), Title(T("Medidas")), Title(T("Cantidad")), Title(T("Unidad")), Title(T("Precio")), Title(T("Importe")) } };
        IReadOnlyList<MeasuredGroup> groups = Groups(all);
        foreach (MeasuredGroup g in groups)
            rows.Add([Words(g.Part.Length > 0 ? g.Part : T($"Sin partida: {g.Kind}")), new($"{g.All.Count}"), Figure(g.Total), Words(g.Total.Unit), g.Price is { } each ? Price(each) : new(""), g.Amount is { } amount ? Money(amount) : new("")]);
        if (groups.Any(g => g.Amount is not null))
        {
            int without = groups.Where(g => g.Amount is null).Sum(g => g.All.Count);
            rows.Add([Words(without == 0 ? T("Total") : without == 1 ? T("Total, sin una medida que no tiene precio") : T($"Total, sin {without} medidas que no tienen precio"), true), new(""), new(""), new(""), new(""), Money(groups.Sum(g => g.Amount ?? 0), true)]);
        }
        return new SheetBlock(rows, [40 * Letter, 10 * Letter, 14 * Letter, 8 * Letter, 12 * Letter, 14 * Letter], Ruled: false, Table: true);
    }
}

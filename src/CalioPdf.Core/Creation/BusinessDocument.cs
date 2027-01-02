using System.Globalization;
using System.Text.RegularExpressions;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using KillerPdf.Engine.Authoring;

namespace CalioPdf.Core.Creation;

/// <summary>Quien hace el documento o quien lo recibe.</summary>
public sealed record Party(string Name, string TaxId, string Street, string Town, string Contact = "")
{
    /// <summary>«28013 Madrid» → 28013 y Madrid.</summary>
    public (string Code, string City) Place => Regex.Match(Town.Trim(), @"^(\d{4,5})[\s,·-]+(.+)$") is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Value) : ("", Town.Trim());
    public IEnumerable<string> Lines => new[] { TaxId.Length > 0 ? T($"NIF {TaxId}") : "", Street, Town }.Concat(Contact.Split('\n')).Select(l => l.Trim()).Where(l => l.Length > 0);
}

public sealed record DocumentLine(string What, decimal Quantity, decimal Price, decimal Tax)
{
    public decimal Amount => Money.Round(Quantity * Price);
    /// <summary>El precio que se escribió, con su IVA dentro. Manda él: lo que se cobra es justo eso.</summary>
    public decimal? Whole { get; init; }
}

public static partial class Money
{
    /// <summary>El IVA normal de cada país, para no tener que escribirlo en cada línea.</summary>
    public static string UsualTax => Texts.Language switch { "es" => "21", "fr" => "20", "de" => "19", "it" => "22", _ => "" };
    public static decimal Round(decimal value, int places = 2) => Math.Round(value, places, MidpointRounding.AwayFromZero);
    public static string Text(decimal value, bool sign = true)
    {
        if (Texts.Language != "es") return (value < 0 ? "−" : "") + Math.Abs(value).ToString(sign ? "C2" : "N2", Culture);
        // Con cuatro cifras el español no pone punto de miles, pero en un presupuesto se espera.
        string number = Math.Abs(value).ToString("#,##0.00", CultureInfo.InvariantCulture).Replace(',', ' ').Replace('.', ',').Replace(' ', '.');
        return (value < 0 ? "−" : "") + number + (sign ? " €" : "");
    }
    public static string Plain(decimal value) => value.ToString("0.####", Culture);

    /// <summary>«1.234,50», «1234.5», «1 234,5 €»: el último signo es el de los decimales, salvo un punto solo con tres cifras detrás («0.125» no: nadie escribe así los miles).</summary>
    public static decimal? Read(string text)
    {
        string s = Junk().Replace(text, "");
        if (s.Length == 0) return null;
        int comma = s.LastIndexOf(','), dot = s.LastIndexOf('.');
        if (comma >= 0 && dot >= 0) s = comma > dot ? s.Replace(".", "").Replace(',', '.') : s.Replace(",", "");
        else if (comma >= 0) s = Points && Regex.IsMatch(s, @"^-?[1-9]\d{0,2}(,\d{3})+$") ? s.Replace(",", "") : s.Replace(',', '.');
        else if (dot >= 0 && !Points && Regex.IsMatch(s, @"^-?[1-9]\d{0,2}(\.\d{3})+$")) s = s.Replace(".", "");
        return decimal.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out decimal v) ? v : null;
    }
    /// <summary>Los decimales van tras un punto: en inglés, «1,234» es mil y pico.</summary>
    private static bool Points => Culture.NumberFormat.NumberDecimalSeparator == ".";
    [GeneratedRegex(@"[\s€%£]|R?\$|EUR|USD|GBP|BRL|CHF|euros?", RegexOptions.IgnoreCase)] private static partial Regex Junk();
}

/// <summary>Un presupuesto, una proforma, un albarán o un recibo, con sus totales.</summary>
public record BusinessDocument
{
    public string Kind { get; init; } = "presupuesto";
    public string Number { get; init; } = "";
    public DateTime Date { get; init; } = DateTime.Today;
    public DateTime? Due { get; init; }
    public Party Seller { get; init; } = new("", "", "", "");
    public Party Buyer { get; init; } = new("", "", "", "");
    public IReadOnlyList<DocumentLine> Lines { get; init; } = [];
    /// <summary>Retención de IRPF, en tanto por ciento.</summary>
    public decimal Withholding { get; init; }
    public string Payment { get; init; } = "";
    public string Iban { get; init; } = "";
    public string Notes { get; init; } = "";
    public string Color { get; init; } = "#1F4E79";
    public (PdfImage Image, int Width, int Height)? Logo { get; init; }

    public decimal Base => Lines.Sum(l => l.Amount);
    /// <summary>El IVA se redondea por tipo, no por línea: es lo que hace Hacienda.</summary>
    public IReadOnlyList<(decimal Rate, decimal Base, decimal Tax)> Taxes => [.. Lines.GroupBy(l => l.Tax).OrderByDescending(g => g.Key).Select(g => (g.Key, g.Sum(l => l.Amount),
        g.All(l => l.Whole is not null) ? g.Sum(l => Money.Round(l.Quantity * l.Whole!.Value)) - g.Sum(l => l.Amount) : Money.Round(g.Sum(l => l.Amount) * g.Key / 100)))];
    public decimal Total => Base + Taxes.Sum(t => t.Tax);
    public decimal Withheld => Money.Round(Base * Withholding / 100);
    public decimal Payable => Total - Withheld;
    public bool Taxed => Kind is not "recibo" || Lines.Any(l => l.Tax > 0);

    public virtual string Title => Kind switch { "proforma" => T("Factura proforma"), "recibo" => T("Recibo"), "albarán" => T("Albarán"), _ => T("Presupuesto") };
    /// <summary>Más datos para la cabecera, debajo de las fechas.</summary>
    protected virtual IEnumerable<(string Name, string Value)> MoreFacts => [];

    // ───────────────────────── El papel ─────────────────────────

    public byte[] Build(FontResolver fonts, CancellationToken cancel = default)
    {
        string pale = Mix(Color, 0.9);
        var sheet = new Sheet
        {
            Title = $"{Title} {Number}".Trim(), Author = Seller.Name, Left = 48, Right = 48, Top = 44, Bottom = 48, Size = 10,
            Foot = (page, total) => total < 2 ? [] : [new Words(T($"{Title} {Number} · página {page} de {total}")) { Size = 8, Color = "#6B7280", Align = TextAlign.Right, After = 0 }]
        };
        var blocks = new List<Block>();
        IReadOnlyList<Block> brand = Logo is { } logo ? [Fitted(logo, 170, 62)] : [new Words(Seller.Name) { Size = 17, Bold = true, Color = Color, After = 0 }];
        var facts = new List<Block> { new Words(Title.ToUpper(Culture)) { Size = 19, Bold = true, Color = Color, Align = TextAlign.Right, After = 3, Heading = 1 } };
        void Fact(string name, string value) { if (value.Length > 0) facts.Add(new Words([new Run(name + "  ") { Color = "#6B7280" }, new Run(value) { Bold = true }]) { Align = TextAlign.Right, After = 1 }); }
        Fact(T("Número"), Number);
        Fact(T("Fecha"), Texts.Day(Date));
        if (Due is { } due) Fact(Kind is "presupuesto" or "proforma" ? T("Válido hasta") : T("Vence"), Texts.Day(due));
        foreach (var (name, value) in MoreFacts) Fact(name, value);
        blocks.Add(new Grid([new GridRow([new GridCell(brand), new GridCell(facts)])]) { Widths = [1, 1], Lines = null, Pad = 0, After = 18 });

        GridCell Who(string title, Party p) => new([new Words(title.ToUpper(Culture)) { Size = 8, Bold = true, Color = Color, After = 2 }, new Words(p.Name) { Bold = true, Size = 11, After = 1 }, .. p.Lines.Select(l => new Words(l) { Size = 9.5, After = 0.5 })]);
        blocks.Add(new Grid([new GridRow([Who(T("De"), Seller), Who(Kind == "recibo" ? T("Recibido de") : T("Para"), Buyer)])]) { Widths = [1, 1], Lines = null, Pad = 0, After = 18 });

        bool priced = Kind != "albarán" || Lines.Any(l => l.Price != 0);
        GridCell Head(string text, TextAlign align = TextAlign.Left) => new(text, align, true, "#FFFFFF");
        List<GridRow> rows = [new GridRow(priced ? [Head(T("Concepto")), Head(T("Cantidad"), TextAlign.Right), Head(T("Precio"), TextAlign.Right), .. Taxed ? new[] { Head(T("IVA"), TextAlign.Right) } : [], Head(T("Importe"), TextAlign.Right)] : [Head(T("Concepto")), Head(T("Cantidad"), TextAlign.Right)]) { Fill = Color }];
        foreach (DocumentLine l in Lines)
            rows.Add(new GridRow(priced ? [new GridCell(l.What), new GridCell(Money.Plain(l.Quantity), TextAlign.Right), new GridCell(Unit(l.Price), TextAlign.Right), .. Taxed ? new[] { new GridCell(Money.Plain(l.Tax) + " %", TextAlign.Right) } : [], new GridCell(Money.Text(l.Amount), TextAlign.Right)]
                : [new GridCell(l.What), new GridCell(Money.Plain(l.Quantity), TextAlign.Right)]));
        blocks.Add(new Grid(rows) { Header = 1, Widths = !priced ? [6, 1] : Taxed ? [5.4, 1.2, 1.5, 0.9, 1.6] : [5.4, 1.2, 1.5, 1.6], Open = true, Pad = 5, After = 12 });

        if (priced)
        {
            var sums = new List<GridRow>();
            void Sum(string name, decimal value, bool last = false) => sums.Add(new GridRow([new GridCell("") { Span = 1 }, new GridCell(name, TextAlign.Left, last) { Fill = last ? pale : null }, new GridCell([new Words(Money.Text(value)) { Align = TextAlign.Right, Bold = last, Size = last ? 12.5 : 0, After = 0 }]) { Fill = last ? pale : null }]));
            if (Taxed) { Sum(T("Base imponible"), Base); foreach (var (rate, on, tax) in Taxes) Sum(rate == 0 ? T("Exento de IVA") : T($"IVA {Money.Plain(rate)} %") + (Taxes.Count > 1 ? T($" de {Money.Text(on)}") : ""), tax); }
            if (Withheld != 0) Sum(T($"Retención IRPF {Money.Plain(Withholding)} %"), -Withheld);
            Sum(Kind == "recibo" ? T("Recibido") : T("Total"), Payable, last: true);
            blocks.Add(new Grid(sums) { Widths = [4.4, 3.2, 2], Lines = null, Pad = 4, After = 18 });
        }
        if (Payment.Length > 0 || Iban.Length > 0)
            blocks.Add(new Words([new Run(T("Forma de pago: ")) { Bold = true }, new Run(string.Join(" · ", new[] { Payment, Iban.Length > 0 ? "IBAN " + Spaced(Iban) : "" }.Where(t => t.Length > 0)))]) { After = 6 });
        foreach (string note in Notes.Split('\n').Where(n => n.Trim().Length > 0)) blocks.Add(new Words(note.Trim()) { Size = 9, Color = "#4B5563", After = 2 });
        if (Kind is "presupuesto" or "albarán") blocks.Add(new Words(Kind == "presupuesto" ? T("Conforme, el cliente:") : T("Recibido, el cliente:")) { Before = 26, Size = 9.5, After = 44 });
        return new Composer(fonts, sheet).Build(blocks, cancel);
    }

    private static string Unit(decimal price) => decimal.Round(price, 2) == price ? Money.Text(price) : Texts.Language == "es" ? price.ToString("#,##0.00##", Culture) + " €" : price.ToString("C4", Culture);
    public static string Spaced(string iban) => Regex.Replace(Regex.Replace(iban.ToUpperInvariant(), @"[\s-]", ""), ".{4}(?!$)", "$0 ");
    internal static Picture Fitted((PdfImage Image, int Width, int Height) p, double width, double height) { double k = Math.Min(width / p.Width, height / p.Height); return new Picture(p.Image, p.Width * k, p.Height * k) { Alt = T("Logotipo"), After = 0 }; }
    /// <summary>El color, aclarado hacia el blanco.</summary>
    internal static string Mix(string color, double white)
    {
        int rgb = int.Parse(color.TrimStart('#')[^6..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return "#" + string.Concat(new[] { 16, 8, 0 }.Select(s => ((int)Math.Round((rgb >> s & 255) * (1 - white) + 255 * white)).ToString("X2", CultureInfo.InvariantCulture)));
    }
}

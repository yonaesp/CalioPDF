using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Parsing;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Tools;

/// <summary>Documentos ya maquetados: se rellenan los datos y sale el PDF.</summary>
public static class TemplateTools
{
    private static string Group => T("Crear");
    private static readonly string[] Pictures = ["png", "jpg", "jpeg", "webp", "bmp"];
    private static string Today => Texts.Day(DateTime.Today);

    public static IEnumerable<DocumentTool> All() =>
    [
        new("presupuesto", Group, T("Presupuesto, albarán o recibo"), "Receipt", T("Se rellenan los datos y sale maquetado, con sus totales. No hace facturas: para eso hace falta un programa adaptado a Veri*factu"), Business)
        {
            Creates = true, Preview = true, Accept = T("Crear"), Words = T("presupuesto proforma recibo albarán oferta iva irpf cobrar"), Start = StartBusiness,
            Fields = BusinessFields([("presupuesto", T("Presupuesto")), ("proforma", T("Factura proforma")), ("albarán", T("Albarán")), ("recibo", T("Recibo"))], [], [])
        },
        new("currículum", Group, T("Currículum"), "User", T("Con foto, experiencia, estudios e idiomas, en una o dos páginas"), Resume)
        {
            Creates = true, Preview = true, Accept = T("Crear"), Words = T("cv curriculum vitae trabajo empleo hoja de vida"),
            Fields =
            [
                new("nombre", T("Nombre y apellidos"), FieldKind.Text), new("puesto", T("Profesión o puesto"), FieldKind.Text), new("contacto", T("Contacto, un dato por línea"), FieldKind.Lines) { Keep = true, Hint = T("Teléfono, correo, ciudad, web…") },
                new("foto", T("Foto (opcional)"), FieldKind.File) { Extensions = Pictures, Keep = true }, new("perfil", T("Sobre mí"), FieldKind.Lines) { Keep = true },
                new("experiencia", "", FieldKind.Table) { Section = T("Experiencia"), Keep = true, Columns = [(T("Fechas"), 1.2), (T("Puesto"), 1.8), (T("Empresa y lugar"), 1.8), (T("Qué hacías"), 2.6)] },
                new("estudios", "", FieldKind.Table) { Section = T("Estudios"), Keep = true, Columns = [(T("Fechas"), 1.2), (T("Título", "estudios"), 2.2), (T("Centro", "estudios"), 2.2)] },
                new("idiomas", "", FieldKind.Table) { Section = T("Idiomas"), Keep = true, Columns = [(T("Idioma"), 1), (T("Nivel"), 1)] },
                new("saber", T("Conocimientos, uno por línea"), FieldKind.Lines) { Keep = true }, new("otros", T("Otros datos"), FieldKind.Lines) { Keep = true, Hint = T("Carné de conducir, disponibilidad…") },
                new("color", T("Color"), FieldKind.Color, "#1F4E79")
            ]
        },
        new("carta", Group, T("Carta", "escrito"), "Letter", T("Con remitente, destinatario, fecha y asunto en su sitio"), Letter)
        {
            Creates = true, Preview = true, Accept = T("Crear"), Words = T("escrito solicitud reclamación instancia baja"), Start = last => new(last) { ["fecha"] = Today },
            Fields =
            [
                new("de", T("Quien la escribe"), FieldKind.Lines) { Keep = true, Hint = T("Nombre, dirección, teléfono…") }, new("para", T("A quién va"), FieldKind.Lines) { Hint = T("Nombre, empresa, dirección…") },
                new("lugar", T("Lugar"), FieldKind.Text), new("fecha", T("Fecha"), FieldKind.Text) { Hint = DayHint }, new("asunto", T("Asunto"), FieldKind.Text),
                new("texto", T("Texto"), FieldKind.Lines) { Hint = T("Se admite **negrita** y listas con guiones") }, new("firma", T("Firma"), FieldKind.Text) { Hint = T("El nombre que va debajo de la firma") }
            ]
        },
        new("tarjetas", Group, T("Tarjetas de visita"), "Card", T("Diez por hoja, de 85 × 55 mm, con marcas para cortarlas"), Cards)
        {
            Creates = true, Preview = true, Accept = T("Crear"), Words = T("tarjeta visita presentación contacto qr"),
            Fields =
            [
                new("nombre", T("Nombre"), FieldKind.Text), new("puesto", T("Puesto"), FieldKind.Text), new("empresa", T("Empresa"), FieldKind.Text), new("teléfono", T("Teléfono"), FieldKind.Text), new("correo", T("Correo"), FieldKind.Text),
                new("web", T("Web"), FieldKind.Text), new("dirección", T("Dirección"), FieldKind.Text), new("logo", T("Logotipo (opcional)"), FieldKind.File) { Extensions = Pictures, Keep = true },
                new("qr", T("Con un código QR para guardar el contacto"), FieldKind.Check, "sí"), new("color", T("Color"), FieldKind.Color, "#1F4E79"),
                new("hoja", T("Papel"), FieldKind.Choice, "a4") { Choices = [("a4", T("Hoja A4 con 10 tarjetas")), ("una", T("Una por página, para la imprenta"))] }
            ]
        }
    ];

    // ───────────────────────── Presupuesto, albarán o recibo ─────────────────────────

    /// <summary>Lo que se pregunta en todos los documentos con conceptos y totales; <paramref name="first"/> va tras las fechas y <paramref name="last"/>, al final.</summary>
    internal static ToolField[] BusinessFields((string, string)[] kinds, ToolField[] first, ToolField[] last) =>
    [
        new("tipo", T("Documento"), FieldKind.Choice, kinds[0].Item1) { Choices = kinds },
        new("número", T("Número"), FieldKind.Text) { Hint = "2026-001" }, new("fecha", T("Fecha"), FieldKind.Text) { Hint = DayHint }, new("vence", T("Vence o válido hasta (opcional)"), FieldKind.Text) { Hint = DayHint },
        .. first,
        new("mi-nombre", T("Nombre o empresa"), FieldKind.Text) { Section = T("Quién lo hace") }, new("mi-nif", T("NIF"), FieldKind.Text), new("mi-calle", T("Dirección"), FieldKind.Text), new("mi-ciudad", T("Código postal y población"), FieldKind.Text) { Hint = T("28013 Madrid") },
        new("mi-contacto", T("Teléfono, correo…"), FieldKind.Lines) { Keep = true }, new("logo", T("Logotipo (opcional)"), FieldKind.File) { Extensions = Pictures, Keep = true },
        new("cliente", T("Nombre o empresa"), FieldKind.Text) { Section = T("Cliente") }, new("su-nif", T("NIF"), FieldKind.Text), new("su-calle", T("Dirección"), FieldKind.Text), new("su-ciudad", T("Código postal y población"), FieldKind.Text),
        new("líneas", "", FieldKind.Table) { Section = T("Conceptos"), Columns = [(T("Concepto"), 3.4), (T("Cantidad"), 1), (T("Precio"), 1.2), (T("IVA %"), 0.8)], Hint = $"1||{Money.UsualTax}" },
        new("con-iva", T("Los precios ya llevan el IVA"), FieldKind.Check, "no"), new("irpf", T("Retención de IRPF (%)"), FieldKind.Number, "0") { Max = 50 },
        new("pago", T("Forma de pago"), FieldKind.Text) { Section = T("Al final"), Hint = T("Transferencia a 30 días") }, new("iban", T("IBAN"), FieldKind.Text), new("notas", T("Notas"), FieldKind.Lines),
        new("color", T("Color"), FieldKind.Color, "#1F4E79"),
        .. last
    ];

    internal static Dictionary<string, string> StartBusiness(Dictionary<string, string> last)
    {
        var next = new Dictionary<string, string>(last) { ["fecha"] = Today, ["vence"] = "" };
        foreach (string mine in new[] { "cliente", "su-nif", "su-calle", "su-ciudad" }) next[mine] = "";
        // El siguiente número: la última parte con cifras, más uno, con los mismos ceros.
        string number = last.GetValueOrDefault("número", "");
        if (Regex.Match(number, @"^(.*?)(\d+)(\D*)$", RegexOptions.RightToLeft) is { Success: true } m && long.TryParse(m.Groups[2].Value, out long n))
            next["número"] = m.Groups[1].Value + (n + 1).ToString(CultureInfo.InvariantCulture).PadLeft(m.Groups[2].Length, '0') + m.Groups[3].Value;
        else next["número"] = $"{DateTime.Today.Year}-001";
        return next;
    }

    internal static List<string[]> Table(ToolInput i, string key, int columns) => [.. i.Text(key).Split('\n').Select(r => r.TrimEnd('\r').Split('\t')).Where(r => r.Any(c => c.Trim().Length > 0)).Select(r => (string[])[.. r.Select(c => c.Trim()), .. Enumerable.Repeat("", Math.Max(0, columns - r.Length))])];

    private static DateTime? Day(ToolInput i, string key, string what)
    {
        string text = i.Text(key).Trim();
        if (text.Length == 0) return null;
        // Donde se escribe 12/31/2026, primero así.
        if (Language != "es" && DateTime.TryParse(text, Culture, DateTimeStyles.None, out DateTime local)) return local;
        if (DateTime.TryParseExact(text, ["d/M/yyyy", "d-M-yyyy", "d.M.yyyy", "d/M/yy", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day)) return day;
        throw new ToolError(T($"no entiendo {what} «{text}». Escríbela como {Today}."));
    }

    private static (PdfImage, int, int)? Photo(ToolInput i, string key)
    {
        string path = i.Text(key);
        if (path.Length == 0) return null;
        if (!File.Exists(path)) return i.Preview is null ? throw new ToolError(T($"ya no está la imagen {Path.GetFileName(path)}. Elígela otra vez.")) : null;
        PageImage image = PictureReader.Read(File.ReadAllBytes(path))[0];
        return (image.Image, image.Width, image.Height);
    }

    private static ToolResult Business(ToolInput i)
    {
        BusinessDocument document = ReadBusiness(i, new BusinessDocument());
        string total = Money.Text(document.Payable);
        return new ToolResult(document.Build(i.Fonts, i.Cancel), document.Kind == "proforma" ? T($"{document.Title} creada: {total}.") : T($"{document.Title} creado: {total}.")) { Title = $"{document.Title} {document.Number} {document.Buyer.Name}".Trim() };
    }

    /// <summary>Los datos del formulario, sobre <paramref name="empty"/>, que dice de qué clase es el documento.</summary>
    internal static TPaper ReadBusiness<TPaper>(ToolInput i, TPaper empty) where TPaper : BusinessDocument
    {
        string kind = i.Text("tipo");
        var lines = new List<DocumentLine>();
        foreach (string[] row in Table(i, "líneas", 4))
        {
            decimal Read(int at, decimal otherwise) => row[at].Length == 0 ? otherwise : Money.Read(row[at]) ?? throw new ToolError(T($"no entiendo «{row[at]}» en la línea «{row[0]}»."));
            decimal tax = Read(3, 0), price = Read(2, 0);
            if (row[0].Length == 0 && price == 0) continue;
            // Un recibo no lleva IVA aparte: lo cobrado es lo cobrado. El precio sin IVA se enseña con cuatro decimales, pero se cuenta con diez: con mil unidades, cuatro descuadraban la base.
            bool inside = i.On("con-iva") && kind != "recibo";
            lines.Add(new DocumentLine(row[0], Read(1, 1), inside ? Money.Round(price / (1 + tax / 100), 10) : price, kind == "recibo" ? 0 : tax) { Whole = inside ? price : null });
        }
        if (lines.Count == 0 && i.Preview is null) throw new ToolError(T("escribe al menos un concepto con su precio."));
        var document = (TPaper)(empty with
        {
            Kind = kind, Number = i.Text("número").Trim(), Date = Day(i, "fecha", T("la fecha")) ?? DateTime.Today, Due = Day(i, "vence", T("la fecha")),
            Seller = new(i.Text("mi-nombre").Trim(), i.Text("mi-nif").Trim(), i.Text("mi-calle").Trim(), i.Text("mi-ciudad").Trim(), i.Text("mi-contacto")),
            Buyer = new(i.Text("cliente").Trim(), i.Text("su-nif").Trim(), i.Text("su-calle").Trim(), i.Text("su-ciudad").Trim()),
            Lines = lines, Withholding = (decimal)i.Number("irpf"), Payment = i.Text("pago").Trim(), Iban = i.Text("iban").Trim(), Notes = i.Text("notas"), Color = i.Text("color"), Logo = Photo(i, "logo")
        });
        if (i.Preview is null && document.Seller.Name.Length == 0) throw new ToolError(T("falta tu nombre o el de tu empresa."));
        return document;
    }

    // ───────────────────────── Currículum ─────────────────────────

    private static ToolResult Resume(ToolInput i)
    {
        string name = i.Text("nombre").Trim(), color = i.Text("color");
        if (name.Length == 0) { if (i.Preview is null) throw new ToolError(T("falta el nombre.")); name = T("Nombre y apellidos"); }
        var sheet = new Sheet { Title = T($"Currículum de {name}"), Author = name, Left = 50, Right = 50, Top = 44, Bottom = 44, Size = 10.5 };
        var blocks = new List<Block>();
        string[] contact = [.. Lines(i, "contacto")];
        var who = new List<Block> { new Words(name) { Size = 24, Bold = true, Color = color, Heading = 1, After = 1 } };
        if (i.Text("puesto").Trim() is { Length: > 0 } role) who.Add(new Words(role) { Size = 13, Color = "#4B5563", After = 5 });
        if (contact.Length > 0) who.Add(new Words(string.Join("   ·   ", contact)) { Size = 9.5, Color = "#374151", After = 0 });
        if (Photo(i, "foto") is { } photo) blocks.Add(new Grid([new GridRow([new GridCell(who), new GridCell([BusinessDocument.Fitted(photo, 82, 96) with { Align = TextAlign.Right, Alt = T("Foto") }])])]) { Widths = [4.4, 1], Lines = null, Pad = 0, After = 8 });
        else blocks.AddRange(who);
        blocks.Add(new Line(color, 1.4) { Before = 4, After = 8 });
        void Section(string title, IEnumerable<Block> inside)
        {
            Block[] all = [.. inside];
            if (all.Length == 0) return;
            blocks.Add(new Words(title.ToUpper(Culture)) { Size = 10.5, Bold = true, Color = color, Heading = 2, Before = 7, After = 4, Keep = true });
            blocks.AddRange(all);
        }
        Section(T("Sobre mí"), Lines(i, "perfil").Select(t => new Words(t) { After = 3 }));
        // Fechas a la izquierda y lo demás a la derecha, como se lee de un vistazo.
        Block Entry(string dates, string title, string place, string text) => new Grid([new GridRow([new GridCell(dates, color: "#6B7280"), new GridCell(
            [new Words(place.Length > 0 && title.Length > 0 ? [new Run(title) { Bold = true }, new Run("  ·  " + place) { Color = "#4B5563" }] : [new Run(title + place) { Bold = true }]) { After = text.Length > 0 ? 1.5 : 0 }, .. text.Length > 0 ? new Block[] { new Words(text) { After = 0 } } : []])])])
        { Widths = [1.25, 5], Lines = null, Pad = 0, After = 6 };
        Section(T("Experiencia"), Table(i, "experiencia", 4).Select(r => Entry(r[0], r[1], r[2], r[3])));
        Section(T("Estudios"), Table(i, "estudios", 3).Select(r => Entry(r[0], r[1], r[2], "")));
        Section(T("Idiomas"), Table(i, "idiomas", 2).Select(r => new Words(r[1].Length > 0 ? [new Run(r[0]) { Bold = true }, new Run(": " + r[1])] : [new Run(r[0]) { Bold = true }]) { After = 2 }));
        Section(T("Conocimientos"), Lines(i, "saber").Select(t => new Words(t) { Mark = "•", Indent = 12, After = 2 }));
        Section(T("Otros datos"), Lines(i, "otros").Select(t => new Words(t) { After = 2 }));
        return new ToolResult(new Composer(i.Fonts, sheet).Build(blocks, i.Cancel), T("Currículum creado.")) { Title = T($"Currículum {name}") };
    }

    private static IEnumerable<string> Lines(ToolInput i, string key) => i.Text(key).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

    // ───────────────────────── Carta ─────────────────────────

    private static ToolResult Letter(ToolInput i)
    {
        string text = i.Text("texto"), subject = i.Text("asunto").Trim();
        if (text.Trim().Length == 0 && i.Preview is null) throw new ToolError(T("escribe el texto de la carta."));
        string[] from = [.. Lines(i, "de")], to = [.. Lines(i, "para")];
        var sheet = new Sheet { Title = subject.Length > 0 ? subject : T("Carta", "escrito"), Author = from.FirstOrDefault(), Left = 71, Right = 71, Top = 62, Bottom = 62 };
        var blocks = new List<Block>();
        for (int n = 0; n < from.Length; n++) blocks.Add(new Words(from[n]) { Bold = n == 0, After = 1 });
        for (int n = 0; n < to.Length; n++) blocks.Add(new Words(to[n]) { Before = n == 0 ? 26 : 0, Bold = n == 0, Indent = 250, After = 1 });
        DateTime day = Day(i, "fecha", T("la fecha")) ?? DateTime.Today;
        string place = i.Text("lugar").Trim();
        blocks.Add(new Words($"{(place.Length > 0 ? place + ", " : "")}{LongDay(day)}") { Before = 26, After = 20, Align = TextAlign.Right });
        if (subject.Length > 0) blocks.Add(new Words([new Run(T("Asunto: ")) { Bold = true }, new Run(subject) { Bold = true }]) { After = 16 });
        blocks.AddRange(TextReaders.Markdown(Regex.Replace(text.Replace("\r", ""), @"(?<!\n)\n(?!\n)", "  \n"), null, sheet.Width - sheet.Left - sheet.Right).Select(b => b with { After = Math.Max(b.After, 8) }));
        if (i.Text("firma").Trim() is { Length: > 0 } name) blocks.Add(new Words(T("Fdo.: ") + name) { Before = 58, After = 0 });
        return new ToolResult(new Composer(i.Fonts, sheet).Build(blocks, i.Cancel), T("Carta creada.")) { Title = subject.Length > 0 ? subject : T("Carta", "escrito") };
    }

    // ───────────────────────── Tarjetas ─────────────────────────

    private static ToolResult Cards(ToolInput i)
    {
        const double Mm = 72 / 25.4, W = 85 * Mm, H = 55 * Mm;
        string Get(string key) => i.Text(key).Trim();
        string name = Get("nombre"), color = Get("color");
        if (name.Length == 0) { if (i.Preview is null) throw new ToolError(T("falta el nombre.")); name = T("Nombre y apellidos"); }
        bool sheetful = Get("hoja") != "una", code = i.On("qr");
        var text = new List<Block> { new Words(name) { Size = 13.5, Bold = true, Color = color, After = 0.5 } };
        if (Get("puesto").Length > 0) text.Add(new Words(Get("puesto")) { Size = 8.5, Color = "#4B5563", After = 1 });
        if (Get("empresa").Length > 0) text.Add(new Words(Get("empresa")) { Size = 9.5, Bold = true, After = 1 });
        bool first = true;
        foreach (string line in new[] { Get("teléfono"), Get("correo"), Get("web"), Get("dirección") }.Where(l => l.Length > 0)) { text.Add(new Words(line) { Size = 8, Before = first ? 7 : 0, After = 0.8, Leading = 1.15 }); first = false; }
        var side = new List<Block>();
        if (Photo(i, "logo") is { } logo) side.Add(BusinessDocument.Fitted(logo, 60, 44) with { Align = TextAlign.Right, After = 6 });
        if (code) side.Add(Codes.Block(Codes.Card(name, Get("puesto"), Get("empresa"), Get("teléfono"), Get("correo"), Get("web"), Get("dirección")), 58) with { Align = TextAlign.Right, Alt = T("Código QR con el contacto") });
        // Una tarjeta suelta, con su franja de color; la hoja la repite diez veces.
        var sheet = new Sheet { Width = W, Height = H, Left = 15, Right = 13, Top = 16, Bottom = 6, Title = T($"Tarjeta de {name}"), Author = name };
        byte[] one = new Composer(i.Fonts, sheet).Build(side.Count > 0 ? [new Grid([new GridRow([new GridCell(text), new GridCell(side)])]) { Widths = [2.35, 1], Lines = null, Pad = 0, After = 0 }] : text, i.Cancel);
        return new ToolResult(Sheetful(one, color, W, H, sheetful), sheetful ? T("Hoja con 10 tarjetas. Imprímela al 100 %, sin ajustar al papel.") : T("Tarjeta creada.")) { Title = T($"Tarjetas {name}") };
    }

    /// <summary>Repite la tarjeta en la hoja, con sus marcas de corte. Va todo en la propia página: el texto se puede editar después.</summary>
    private static byte[] Sheetful(byte[] one, string color, double w, double h, bool repeat)
    {
        PdfDocument document = TextEditService.OpenDocument(one);
        PageNode page = Pages(document)[0];
        var card = new PdfContentStreamBuilder();
        int rgb = Convert.ToInt32(color.TrimStart('#')[^6..], 16);
        card.SetFillRgb((rgb >> 16 & 255) / 255.0, (rgb >> 8 & 255) / 255.0, (rgb & 255) / 255.0).Rectangle(0, 0, 5, h).Fill();
        // Diez copias no pueden compartir las mismas etiquetas de lectura.
        byte[] own = PdfContentStreamWriter.Write([.. new PdfPageContentReader(document).ReadInstructions(0).Where(o => o.Operator is not ("BDC" or "BMC" or "EMC" or "DP" or "MP"))]);
        byte[] strip = card.Build();
        double pw = repeat ? 595.28 : w, ph = repeat ? 841.89 : h, left = (pw - 2 * w) / 2, bottom = (ph - 5 * h) / 2;
        using var all = new MemoryStream();
        void Put(string text) => all.Write(Encoding.ASCII.GetBytes(text));
        for (int n = 0; n < (repeat ? 10 : 1); n++)
        {
            Put(FormattableString.Invariant($"q 1 0 0 1 {(repeat ? left + n % 2 * w : 0):0.###} {(repeat ? bottom + n / 2 * h : 0):0.###} cm\nq\n"));
            all.Write(strip);
            Put("\nQ\n");
            all.Write(own);
            Put("\nQ\n");
        }
        if (repeat)
        {
            Put("q 0.6 G 0.4 w\n");
            for (int c = 0; c <= 2; c++) Put(FormattableString.Invariant($"{left + c * w:0.###} {bottom - 14:0.###} m {left + c * w:0.###} {bottom - 4:0.###} l {left + c * w:0.###} {bottom + 5 * h + 4:0.###} m {left + c * w:0.###} {bottom + 5 * h + 14:0.###} l\n"));
            for (int r = 0; r <= 5; r++) Put(FormattableString.Invariant($"{left - 14:0.###} {bottom + r * h:0.###} m {left - 4:0.###} {bottom + r * h:0.###} l {left + 2 * w + 4:0.###} {bottom + r * h:0.###} m {left + 2 * w + 14:0.###} {bottom + r * h:0.###} l\n"));
            Put("S Q\n");
        }
        var update = new PdfIncrementalUpdateBuilder(document);
        var box = new PdfArray([new PdfInteger(0), new PdfInteger(0), new PdfReal(pw), new PdfReal(ph)]);
        update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("MediaBox", box), ("CropBox", null), ("TrimBox", null), ("BleedBox", null), ("StructParents", null), ("Contents", update.AddObject(Deflate(all.ToArray())))));
        var root = (PdfIndirectReference)document.Trailer[N("Root")];
        update.ReplaceObject(root.ObjectNumber, With((PdfDictionary)Resolve(document, root), ("StructTreeRoot", null), ("MarkInfo", null)));
        return update.Build();
    }
}

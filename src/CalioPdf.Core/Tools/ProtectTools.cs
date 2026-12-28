using System.Text.RegularExpressions;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Security;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Core.Tools;

/// <summary>Contraseñas, tachar datos, quitar lo oculto y aplanar.</summary>
public static partial class ProtectTools
{
    private const string Group = "Proteger";
    private static readonly ToolField PagesField = new("páginas", "Páginas", FieldKind.Pages) { Hint = "Todas. O, por ejemplo: 1-3, 7, 10-" };

    public static IEnumerable<DocumentTool> All() =>
    [
        new("proteger", Group, "Proteger con contraseña", "Lock", "Pide una contraseña para abrirlo, o limita lo que se puede hacer con él", Protect)
        {
            Words = "cifrar permisos clave seguridad bloquear encriptar", Accept = "Proteger",
            Fields =
            [
                new("abrir", "Contraseña para abrirlo", FieldKind.Password) { Hint = "Vacía: cualquiera lo abre, pero con los límites de abajo" },
                new("permisos", "Contraseña para cambiar los permisos", FieldKind.Password) { Hint = "Obligatoria si se quita algún permiso" },
                new("imprimir", "Dejar imprimir", FieldKind.Check, "sí"), new("copiar", "Dejar copiar el texto", FieldKind.Check, "sí"),
                new("modificar", "Dejar modificarlo", FieldKind.Check, "sí"), new("comentar", "Dejar comentar y rellenar formularios", FieldKind.Check, "sí")
            ]
        },
        new("desproteger", Group, "Quitar la contraseña", "Unlock", "Deja el PDF sin contraseña ni límites. Hay que saber la contraseña", i =>
        {
            using PdfiumDocument render = PdfiumDocument.Open(i.Bytes, i.Text("clave") is { Length: > 0 } key ? key : null);
            return ToolResult.Of(render.SaveCopy(removeSecurity: true), "Sin contraseña.");
        }) { Words = "desbloquear descifrar permisos", Fields = [new("clave", "Contraseña del PDF", FieldKind.Password)], Accept = "Quitar" },
        new("tachar-datos", Group, "Buscar y tachar datos", "Redact", "Borra de verdad un texto o los datos personales: no queda nada debajo de la caja negra", RedactFound)
        {
            Words = "censurar redactar ocultar dni nif iban teléfono correo anonimizar rgpd", Accept = "Tachar", Preview = true,
            Fields =
            [
                new("texto", "Texto que se tacha", FieldKind.Lines) { Hint = "Uno por línea. Puede quedar vacío" },
                new("palabras", "Solo palabras completas", FieldKind.Check, "sí"),
                new("dni", "DNI, NIE y CIF", FieldKind.Check, "no"), new("iban", "Cuentas bancarias (IBAN)", FieldKind.Check, "no"), new("tarjeta", "Tarjetas", FieldKind.Check, "no"),
                new("teléfono", "Teléfonos", FieldKind.Check, "no"), new("correo", "Correos electrónicos", FieldKind.Check, "no"),
                new("rótulo", "Escribir encima", FieldKind.Text) { Hint = "Por ejemplo: CONFIDENCIAL" }, PagesField
            ]
        },
        new("limpiar", Group, "Quitar datos ocultos", "Eraser", "Autor, fechas, adjuntos, comentarios, código y todo lo que no se ve", Sanitize)
        {
            Words = "metadatos sanear privacidad javascript adjuntos", Accept = "Quitar",
            Fields =
            [
                new("metadatos", "Autor, título, fechas y programa", FieldKind.Check, "sí"), new("adjuntos", "Ficheros adjuntos", FieldKind.Check, "sí"),
                new("código", "JavaScript y acciones al abrir", FieldKind.Check, "sí"), new("miniaturas", "Miniaturas guardadas", FieldKind.Check, "sí"),
                new("comentarios", "Comentarios y objetos añadidos", FieldKind.Check, "no"), new("marcadores", "Marcadores", FieldKind.Check, "no"),
                new("capas", "Capas ocultas", FieldKind.Check, "sí"), new("formularios", "Campos de formulario", FieldKind.Check, "no"),
                new("invisible", "Texto invisible (el que deja un OCR)", FieldKind.Check, "no")
            ]
        },
        new("aplanar", Group, "Aplanar", "Layers", "Los comentarios, los objetos añadidos y los formularios pasan a ser parte de la página", Flatten)
        {
            Words = "fijar formulario anotaciones fusionar",
            Fields = [new("objetos", "Comentarios y objetos añadidos", FieldKind.Check, "sí"), new("formularios", "Formularios", FieldKind.Check, "sí")]
        }
    ];

    public static PdfPasswordEncryptionOptions Options(ToolInput i)
    {
        string open = i.Text("abrir"), owner = i.Text("permisos");
        bool limits = !i.On("imprimir") || !i.On("copiar") || !i.On("modificar") || !i.On("comentar");
        if (open.Length == 0 && !limits) throw new ToolError("escribe una contraseña o quita algún permiso: así no protegería nada.");
        if (open.Length > 0 && open == owner) throw new ToolError("las dos contraseñas no pueden ser la misma: quien lo abra podría quitar los límites.");
        // Con límites y sin contraseña de permisos, ni quien lo protege podría volver a cambiarlo.
        if (limits && owner.Length == 0) throw new ToolError("escribe también la contraseña de permisos: sin ella, tú tampoco podrías volver a cambiarlo.");
        if (owner.Length == 0) owner = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        bool change = i.On("modificar"), comment = i.On("comentar") || change;
        return new PdfPasswordEncryptionOptions
        {
            UserPassword = open, OwnerPassword = owner, Algorithm = PdfPasswordEncryptionAlgorithm.Aes256Cbc,
            AllowLowQualityPrinting = i.On("imprimir"), AllowHighQualityPrinting = i.On("imprimir"), AllowContentCopying = i.On("copiar"),
            AllowDocumentModification = change, AllowDocumentAssembly = change, AllowAnnotationModification = comment, AllowFormFilling = comment
        };
    }

    private static ToolResult Protect(ToolInput i)
    {
        PdfPasswordEncryptionOptions options = Options(i);
        if (i.Bytes.AsSpan().IndexOf("/ByteRange"u8) >= 0) throw new ToolError("está firmado, y al ponerle contraseña la firma dejaría de valer. Protege primero y firma después.");
        return ToolResult.Of(PdfDocumentEncryptionWriter.EncryptWithPasswords(TextEditService.OpenDocument(i.Bytes), options), "Protegido con contraseña (AES de 256 bits).");
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:\d{8}[ \-]?[A-HJ-NP-TV-Z]|[XYZ][ \-]?\d{7}[ \-]?[A-HJ-NP-TV-Z]|\d{2}\.\d{3}\.\d{3}[ \-]?[A-HJ-NP-TV-Z]|[ABCDEFGHJNPQRSUVW][ \-]?\d{7}[ \-]?[0-9A-J])(?![A-Za-z0-9])")]
    private static partial Regex SpanishId();
    [GeneratedRegex(@"(?<![\d\w])(?:(?:\+|00)34[ .\-]?)?[6789]\d{2}(?:[ .\-]?\d{3}[ .\-]?\d{3}|[ .\-]?\d{2}[ .\-]?\d{2}[ .\-]?\d{2})(?![\d\w])")]
    private static partial Regex SpanishPhone();

    // Cuánto mide el IBAN de cada país. El motor lo busca sin saberlo: se lleva por delante la palabra corta de detrás («… 1332 los cinco»), no le cuadra y lo deja sin tachar.
    private static readonly (int Length, string Countries)[] IbanLengths =
    [
        (15, "NO"), (16, "BE"), (18, "DK|FI|FO|GL|NL"), (19, "MK|SI"), (20, "AT|BA|EE|KZ|LT|LU|XK"), (21, "CH|HR|LI|LV"), (22, "BG|BH|CR|DE|GB|GE|IE|ME|RS|VA"), (23, "AE|GI|IL|IQ|TL"),
        (24, "AD|CZ|ES|MD|PK|RO|SA|SE|SK|TN|VG"), (25, "PT|ST"), (26, "IS|TR"), (27, "FR|GR|IT|MC|MR|SM"), (28, "AL|AZ|BY|CY|DO|GT|HU|LB|PL|SV"), (29, "BR|EG|PS|QA|UA"), (30, "JO|KW|MU"), (31, "MT"), (32, "LC")
    ];
    private static readonly string Iban = "(?<![A-Z0-9])(?:" + string.Join('|', IbanLengths.Select(c => $@"(?:{c.Countries})\d{{2}}(?:[ .\-]?[A-Z0-9]){{{c.Length - 4}}}")) + ")(?![A-Z0-9])";
    // Igual con las tarjetas: detrás suele ir la caducidad o el código.
    private const string Card = @"(?<!\d)(?:[2-6]\d{3}(?:[ .\-]?\d{4}){3}|3[47]\d{2}[ .\-]?\d{6}[ .\-]?\d{5})(?!\d)";

    public static bool IsIban(string text)
    {
        string iban = Regex.Replace(text, @"[^A-Za-z0-9]", "").ToUpperInvariant();
        if (iban.Length < 15) return false;
        int rest = 0;
        foreach (char c in iban[4..] + iban[..4]) rest = char.IsAsciiDigit(c) ? (rest * 10 + c - '0') % 97 : (rest * 100 + c - 'A' + 10) % 97;
        return rest == 1;
    }

    public static bool IsCard(string text)
    {
        int sum = 0, n = 0;
        foreach (char c in text.Where(char.IsAsciiDigit).Reverse()) { int d = c - '0'; if (n++ % 2 == 1 && (d *= 2) > 9) d -= 9; sum += d; }
        return n >= 13 && sum % 10 == 0;
    }

    /// <summary>La letra tiene que cuadrar: así un número de pedido no se toma por un DNI.</summary>
    public static bool IsSpanishId(string text)
    {
        string id = Regex.Replace(text, @"[ .\-]", "").ToUpperInvariant();
        if (id.Length != 9) return false;
        string digits = id[0] is >= 'X' and <= 'Z' ? (id[0] - 'X') + id[1..8] : id[..8];
        if (digits.All(char.IsDigit) && int.TryParse(digits, out int n)) return "TRWAGMYFPDXBNJZSQVHLCKE"[n % 23] == id[8];
        if (!char.IsLetter(id[0]) || !id[1..8].All(char.IsDigit)) return false;
        int sum = 0;
        for (int k = 1; k < 8; k++) { int d = id[k] - '0'; sum += k % 2 == 1 ? d * 2 / 10 + d * 2 % 10 : d; }
        int control = (10 - sum % 10) % 10;
        return id[8] == '0' + control || id[8] == "JABCDEFGHI"[control];
    }

    /// <summary>Lo que se va a tachar, para enseñarlo antes.</summary>
    public static IReadOnlyList<(int Page, string Text, IReadOnlyList<PdfContentBounds> Areas)> Find(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        var reader = new PdfPageContentReader(document);
        var wanted = new HashSet<int>(i.Pages(reader.PageCount));
        var pages = Enumerable.Range(0, reader.PageCount).Select(p => wanted.Contains(p) ? reader.Read(p) : null).ToList();
        var found = new List<(int, string, IReadOnlyList<PdfContentBounds>)>();
        void Add(PdfRedactionSearchOptions options, Func<string, bool>? valid = null)
        {
            options = options with { Timeout = TimeSpan.FromSeconds(3) };
            // Lo que se ve en la página, y lo que está en las casillas de un formulario o en una nota: de esas se quita la casilla o la nota entera.
            PdfRedactionReview notes = PdfRedactionSearch.FindInAnnotations(document, options, i.Cancel);
            foreach (PdfRedactionMatch m in PdfRedactionSearch.Find(pages, options, i.Cancel).Matches.Concat(notes.Matches.Where(m => wanted.Contains(m.PageIndex))))
            {
                IReadOnlyList<PdfContentBounds> areas = m.Areas.Count > 0 ? m.Areas : [m.Bounds];
                // El mismo dato puede salir por dos caminos: se cuenta una vez.
                if ((valid is null || valid(m.Text)) && !found.Any(f => f.Item1 == m.PageIndex && Same(f.Item3[0], areas[0]))) found.Add((m.PageIndex, m.Text, areas));
            }
        }
        static bool Same(PdfContentBounds a, PdfContentBounds b) => Math.Abs(a.Left - b.Left) < 1 && Math.Abs(a.Right - b.Right) < 1 && Math.Abs(a.Bottom - b.Bottom) < 1;
        foreach (string line in i.Text("texto").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            Add(i.On("palabras")
                ? new() { Kind = PdfRedactionSearchKind.RegularExpression, Query = @"(?<!\w)" + Regex.Replace(Regex.Escape(line), @"(\\ )+", @"\s+") + @"(?!\w)" }
                : new() { Kind = PdfRedactionSearchKind.ExactText, Query = line });
        if (i.On("dni")) Add(new() { Kind = PdfRedactionSearchKind.RegularExpression, Query = SpanishId().ToString() }, IsSpanishId);
        if (i.On("teléfono")) Add(new() { Kind = PdfRedactionSearchKind.RegularExpression, Query = SpanishPhone().ToString() });
        if (i.On("iban")) { Add(new() { Kind = PdfRedactionSearchKind.RegularExpression, Query = Iban }, IsIban); Add(new() { Kind = PdfRedactionSearchKind.InternationalBankAccountNumber }); }
        if (i.On("tarjeta")) { Add(new() { Kind = PdfRedactionSearchKind.RegularExpression, Query = Card }, IsCard); Add(new() { Kind = PdfRedactionSearchKind.PaymentCardNumber }); }
        if (i.On("correo")) Add(new() { Kind = PdfRedactionSearchKind.EmailAddress });
        return found;
    }

    private static ToolResult RedactFound(ToolInput i)
    {
        if (i.Text("texto").Trim().Length == 0 && !new[] { "dni", "iban", "tarjeta", "teléfono", "correo" }.Any(i.On))
            throw new ToolError("escribe un texto o marca qué datos se tachan.");
        var found = Find(i);
        if (found.Count == 0) return new ToolResult(i.Preview is null ? null : i.Bytes, "No se ha encontrado nada que tachar.");
        byte[] done = Redact(i.Bytes, [.. found.SelectMany(f => f.Areas.Select(a => (f.Page, a)))], i.Text("rótulo"), i.Cancel, out string note);
        return ToolResult.Of(done, $"{(found.Count == 1 ? "Tachado 1 dato" : $"Tachados {found.Count} datos")}.{note}");
    }

    /// <summary>Borra lo que hay en esas zonas (texto, imagen y dibujo) y deja una caja negra. El motor relee el resultado y comprueba que no quede nada.</summary>
    public static byte[] Redact(byte[] source, IReadOnlyList<(int Page, PdfContentBounds Area)> zones, string label, CancellationToken cancel, out string note)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        var regions = zones.Select(z => new PdfRedactionRegion(z.Page, z.Area, null, label.Trim().Length > 0 ? label.Trim() : null)).ToList();
        PdfContentRedactionPlan plan = PdfContentRedaction.Analyze(document, regions, cancel);
        // Las páginas que el motor no sabe limpiar por piezas se convierten en imagen: es lo único seguro.
        PdfContentRedactionResult result = PdfContentRedaction.Apply(document, regions,
            new PdfContentRedactionOptions { ApprovedRasterPages = plan.RasterPages, RasterDpi = 220, ClearDocumentMetadata = false, AllowSignatureInvalidation = true, RemoveEncryption = true }, cancel);
        note = plan.RasterPages.Count == 0 ? "" : $" {(plan.RasterPages.Count == 1 ? "1 página ha pasado" : $"{plan.RasterPages.Count} páginas han pasado")} a ser una imagen, para que no quede nada debajo.";
        return result.Document.ToArray();
    }

    private static ToolResult Sanitize(ToolInput i)
    {
        byte[] source = i.On("invisible") ? Ocr.HiddenText.Remove(i.Bytes, Enumerable.Range(0, PdfAccess.Pages(TextEditService.OpenDocument(i.Bytes)).Count)).Bytes : i.Bytes;
        PdfDocument document = TextEditService.OpenDocument(source);
        PdfOptimizationOptions options = PdfOptimizationOptions.ForDocument(document) with
        {
            RemoveMetadata = i.On("metadatos"), RemoveAttachments = i.On("adjuntos"), RemoveDocumentJavaScript = i.On("código"), RemoveOpenAction = i.On("código"),
            RemovePageThumbnails = i.On("miniaturas"), RemoveComments = i.On("comentarios"), RemoveBookmarks = i.On("marcadores"), FlattenOptionalContent = i.On("capas"),
            RemoveFormFields = i.On("formularios"), RemoveXfaData = i.On("formularios"), PruneUnreachableObjects = true, AllowSignatureInvalidation = true
        };
        PdfOptimizationPlan plan = PdfOptimizer.CreatePlan(document, options);
        return ToolResult.Of(plan.Apply().Data.ToArray(), "Quitado. Guarda el documento para que el fichero quede limpio.");
    }

    private static ToolResult Flatten(ToolInput i)
    {
        byte[] bytes = Flat(i.Bytes, i.On("objetos"), i.On("formularios"), out int count);
        return count == 0 ? new ToolResult(null, "No hay nada que aplanar.") : ToolResult.Of(bytes, $"Aplanado: {count} {(count == 1 ? "elemento" : "elementos")} en la página.");
    }

    /// <summary>Los objetos y las casillas pasan a ser parte del dibujo de la página.</summary>
    internal static byte[] Flat(byte[] bytes, bool objects, bool forms, out int count)
    {
        count = 0;
        if (objects)
        {
            // Las notas no tienen dibujo que fijar: se quedan como están.
            var items = OverlayService.Read(TextEditService.OpenDocument(bytes)).Where(o => o.Subtype != "Text").ToList();
            foreach (OverlayItem item in items.OrderByDescending(o => o.Index))
                try { bytes = OverlayService.Flatten(bytes, [item]); count++; }
                catch (NotSupportedException) { }
        }
        if (!forms) return bytes;
        PdfDocument document = TextEditService.OpenDocument(bytes);
        // Una firma no se rellena ni se fija: si solo hay firmas, no hay nada que hacer (y el motor falla con las invisibles, como las del BOE).
        int fields = Forms.FormService.Read(document).Count(f => f.Kind != Forms.FormKind.Signature);
        if (fields == 0) return bytes;
        count += fields;
        return PdfFormFlattener.Flatten(document);
    }
}

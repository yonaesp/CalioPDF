using System.Text.RegularExpressions;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Security;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Core.Tools;

/// <summary>Contraseñas, tachar datos, quitar lo oculto y aplanar.</summary>
public static partial class ProtectTools
{
    private static string Group => T("Proteger");
    private static readonly ToolField PagesField = new("páginas", T("Páginas"), FieldKind.Pages) { Hint = T("Todas. O, por ejemplo: 1-3, 7, 10-") };

    public static IEnumerable<DocumentTool> All() =>
    [
        new("proteger", Group, T("Proteger con contraseña"), "Lock", T("Pide una contraseña para abrirlo, o limita lo que se puede hacer con él"), Protect)
        {
            Words = T("cifrar permisos clave seguridad bloquear encriptar"), Accept = T("Proteger"),
            Fields =
            [
                new("abrir", T("Contraseña para abrirlo"), FieldKind.Password) { Twice = true, Hint = T("Vacía: cualquiera lo abre, pero con los límites de abajo") },
                new("permisos", T("Contraseña para cambiar los permisos"), FieldKind.Password) { Twice = true, Hint = T("Obligatoria si se quita algún permiso") },
                new("imprimir", T("Dejar imprimir"), FieldKind.Check, "sí"), new("copiar", T("Dejar copiar el texto"), FieldKind.Check, "sí"),
                new("modificar", T("Dejar modificarlo"), FieldKind.Check, "sí"), new("comentar", T("Dejar comentar y rellenar formularios"), FieldKind.Check, "sí")
            ]
        },
        new("desproteger", Group, T("Quitar la contraseña"), "Unlock", T("Deja el PDF sin contraseña ni límites. Hay que saber la contraseña"), i =>
        {
            using PdfiumDocument render = PdfiumDocument.Open(i.Bytes, i.Text("clave") is { Length: > 0 } key ? key : null);
            // Con la contraseña de permisos están todos; con la de abrir, solo los que dejó el autor.
            if (!render.AllAllowed) throw new ToolError(T("su autor le puso límites, y para quitarlos hace falta la contraseña de permisos, que no es la de abrirlo."));
            return ToolResult.Of(render.SaveCopy(removeSecurity: true), T("Sin contraseña."));
        }) { Words = T("desbloquear descifrar permisos"), Fields = [new("clave", T("Contraseña del PDF"), FieldKind.Password)], Accept = T("Quitar") },
        new("tachar-datos", Group, T("Buscar y tachar datos"), "Redact", T("Borra de verdad un texto o los datos personales: no queda nada debajo de la caja negra"), RedactFound)
        {
            Words = T("censurar redactar ocultar dni nif iban teléfono correo anonimizar rgpd"), Accept = T("Tachar"), Preview = true,
            Fields =
            [
                new("texto", T("Texto que se tacha"), FieldKind.Lines) { Hint = T("Uno por línea. Puede quedar vacío") },
                new("palabras", T("Solo palabras completas"), FieldKind.Check, "sí"),
                new("dni", T("DNI, NIE y CIF"), FieldKind.Check, "no"), new("iban", T("Cuentas bancarias (IBAN)"), FieldKind.Check, "no"), new("tarjeta", T("Tarjetas"), FieldKind.Check, "no"),
                new("teléfono", T("Teléfonos"), FieldKind.Check, "no"), new("correo", T("Correos electrónicos"), FieldKind.Check, "no"),
                new("rótulo", T("Escribir encima"), FieldKind.Text) { Hint = T("Por ejemplo: CONFIDENCIAL") }, PagesField
            ]
        },
        new("limpiar", Group, T("Quitar datos ocultos"), "Eraser", T("Autor, fechas, adjuntos, código, capas y otras cosas que no se ven"), Sanitize)
        {
            Words = T("metadatos sanear privacidad javascript adjuntos"), Accept = T("Quitar"),
            Fields =
            [
                new("metadatos", T("Autor, título, fechas y programa"), FieldKind.Check, "sí"), new("adjuntos", T("Ficheros adjuntos"), FieldKind.Check, "sí"),
                new("código", T("JavaScript y acciones al abrir"), FieldKind.Check, "sí"), new("miniaturas", T("Miniaturas guardadas"), FieldKind.Check, "sí"),
                new("comentarios", T("Comentarios y objetos añadidos"), FieldKind.Check, "no"), new("marcadores", T("Marcadores"), FieldKind.Check, "no"),
                new("capas", T("Capas ocultas"), FieldKind.Check, "sí"), new("formularios", T("Campos de formulario"), FieldKind.Check, "no"),
                new("invisible", T("Texto invisible (el que deja un OCR)"), FieldKind.Check, "no")
            ]
        },
        new("aplanar", Group, T("Aplanar"), "Layers", T("Los comentarios, lo añadido y las casillas pasan a ser parte de la página, y ya no se pueden mover ni cambiar"), Flatten)
        {
            Words = T("fijar formulario anotaciones fusionar"),
            Fields = [new("objetos", T("Comentarios y objetos añadidos"), FieldKind.Check, "sí"), new("formularios", T("Formularios"), FieldKind.Check, "sí")]
        }
    ];

    public static PdfPasswordEncryptionOptions Options(ToolInput i)
    {
        string open = i.Text("abrir"), owner = i.Text("permisos");
        bool limits = !i.On("imprimir") || !i.On("copiar") || !i.On("modificar") || !i.On("comentar");
        if (open.Length == 0 && !limits) throw new ToolError(T("escribe una contraseña o quita algún permiso: así no protegería nada."));
        if (open.Length > 0 && open == owner) throw new ToolError(T("las dos contraseñas no pueden ser la misma: quien lo abra podría quitar los límites."));
        // Con límites y sin contraseña de permisos, ni quien lo protege podría volver a cambiarlo.
        if (limits && owner.Length == 0) throw new ToolError(T("escribe también la contraseña de permisos: sin ella, tú tampoco podrías volver a cambiarlo."));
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
        if (i.Bytes.AsSpan().IndexOf("/ByteRange"u8) >= 0) throw new ToolError(T("está firmado, y al ponerle contraseña la firma dejaría de valer. Protege primero y firma después."));
        return ToolResult.Of(PdfDocumentEncryptionWriter.EncryptWithPasswords(TextEditService.OpenDocument(i.Bytes), options), T("Protegido con contraseña (AES de 256 bits)."));
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:\d{8}[ \-]?[A-HJ-NP-TV-Z]|\d{2}[. ]\d{3}[. ]\d{3}[ \-]?[A-HJ-NP-TV-Z]|[XYZ][ .\-]?\d\.?\d{3}\.?\d{3}[ .\-]?[A-HJ-NP-TV-Z]|[KLM][ .\-]?\d\.?\d{3}\.?\d{3}[ .\-]?[A-Z]|[ABCDEFGHJNPQRSUVW][ .\-]?\d{2}\.?\d{3}\.?\d{2,3}[ .\-]?[0-9A-J])(?![A-Za-z0-9])")]
    private static partial Regex SpanishId();
    [GeneratedRegex(@"(?<![\d\w])(?:\(?(?:\+|00)34\)?[ .\-]?)?(?:[6789]\d{2}(?:[ .\-]?\d{3}[ .\-]?\d{3}|[ .\-]?\d{2}[ .\-]?\d{2}[ .\-]?\d{2})|(?<!97[89][ .\-])\(?[89]\d\)?[ .\-]\d{3}[ .\-]?\d{2}[ .\-]?\d{2})(?![\d\w])")]
    private static partial Regex SpanishPhone();
    // Los de fuera, solo con su prefijo escrito: sin él, cualquier número largo lo parecería.
    [GeneratedRegex(@"(?<![\d\w])(?:\+[1-9]|00[1-9]\d{0,2}[ .\-])(?:[ .\-()]{0,2}\d){7,14}(?![\d\w])")]
    private static partial Regex ForeignPhone();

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
        // K, L y M (menores, residentes fuera y extranjeros sin NIE) llevan la letra del DNI; las antiguas, la de las empresas.
        if (id[0] is 'K' or 'L' or 'M' && "TRWAGMYFPDXBNJZSQVHLCKE"[int.Parse(id[1..8]) % 23] == id[8]) return true;
        int sum = 0;
        for (int k = 1; k < 8; k++) { int d = id[k] - '0'; sum += k % 2 == 1 ? d * 2 / 10 + d * 2 % 10 : d; }
        int control = (10 - sum % 10) % 10;
        return id[8] == '0' + control || id[8] == "JABCDEFGHI"[control];
    }

    /// <summary>Tiene forma de cuenta o de tarjeta, aunque esté mal copiada: no se recuerda nunca. Las cuentas solas no bastan: 1 de cada 97 textos corrientes las cumple.</summary>
    public static bool IsBankData(string text) => Regex.IsMatch(Regex.Replace(text, @"[\s.\-]", ""), @"^[A-Za-z]{2}\d{2}[A-Za-z0-9]{11,}$") || text.Count(char.IsAsciiDigit) >= 13;

    /// <summary>Lo que se va a tachar, para enseñarlo antes.</summary>
    public static IReadOnlyList<(int Page, string Text, IReadOnlyList<PdfContentBounds> Areas)> Find(ToolInput i) => Find(i, out _, out _);

    /// <summary>Lo que hay que buscar, y con qué se comprueba que un número lo es de verdad.</summary>
    private static List<(PdfRedactionSearchOptions Options, Func<string, bool>? Valid)> Wanted(ToolInput i)
    {
        var all = new List<(PdfRedactionSearchOptions, Func<string, bool>?)>();
        void Add(PdfRedactionSearchOptions options, Func<string, bool>? valid = null) => all.Add((options with { Timeout = TimeSpan.FromSeconds(3) }, valid));
        foreach (string line in i.Text("texto").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // Los espacios valen también por un salto de línea: el texto puede estar partido entre dos renglones.
            string query = Regex.Replace(Regex.Escape(line), @"(\\ )+", @"\s+");
            Add(new() { Kind = PdfRedactionSearchKind.RegularExpression, Query = i.On("palabras") ? @"(?<!\w)" + query + @"(?!\w)" : query });
        }
        if (i.On("dni")) Add(new() { Kind = PdfRedactionSearchKind.RegularExpression, Query = SpanishId().ToString() }, IsSpanishId);
        if (i.On("teléfono")) Add(new() { Kind = PdfRedactionSearchKind.RegularExpression, Query = SpanishPhone().ToString() });
        if (i.On("teléfono")) Add(new() { Kind = PdfRedactionSearchKind.RegularExpression, Query = ForeignPhone().ToString() });
        if (i.On("iban")) { Add(new() { Kind = PdfRedactionSearchKind.RegularExpression, Query = Iban }, IsIban); Add(new() { Kind = PdfRedactionSearchKind.InternationalBankAccountNumber }); }
        if (i.On("tarjeta")) { Add(new() { Kind = PdfRedactionSearchKind.RegularExpression, Query = Card }, IsCard); Add(new() { Kind = PdfRedactionSearchKind.PaymentCardNumber }); }
        if (i.On("correo")) Add(new() { Kind = PdfRedactionSearchKind.EmailAddress });
        return all;
    }

    private static IReadOnlyList<(int Page, string Text, IReadOnlyList<PdfContentBounds> Areas)> Find(ToolInput i, out IReadOnlyList<int> unread, out IReadOnlyList<int> badNotes)
    {
        SortedSet<int> doubtful = [], damaged = [];
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        var reader = new PdfPageContentReader(document);
        var wanted = new HashSet<int>(i.Pages(reader.PageCount));
        var pages = EachPage.Read([.. Enumerable.Range(0, reader.PageCount)], p => wanted.Contains(p) ? reader.Read(p) : null, i.Cancel).ToList();
        var found = new List<(int, string, IReadOnlyList<PdfContentBounds>)>();
        var covered = new Dictionary<int, List<PdfContentBounds>>();
        foreach (var (options, valid) in Wanted(i))
        {
            // Lo que se ve en la página, y lo que está en las casillas de un formulario o en una nota: de esas se quita la casilla o la nota entera.
            PdfRedactionReview notes = PdfRedactionSearch.FindInAnnotations(document, options, i.Cancel);
            damaged.UnionWith(notes.UnreadableAnnotationPages.Where(wanted.Contains));
            foreach (PdfRedactionMatch m in PdfRedactionSearch.Find(pages, options, i.Cancel).Matches.Concat(notes.Matches.Where(m => wanted.Contains(m.PageIndex))))
            {
                IReadOnlyList<PdfContentBounds> areas = m.Areas.Count > 0 ? m.Areas : [m.Bounds];
                if (valid is not null && !valid(m.Text)) continue;
                if (!covered.TryGetValue(m.PageIndex, out List<PdfContentBounds>? done)) covered[m.PageIndex] = done = [];
                // El mismo dato puede salir por dos caminos: se cuenta una vez, pero solo si ya estaba entero («Juan» no cubre a «Juan Pérez»).
                if (areas.All(a => done.Any(b => Covers(b, a)))) continue;
                found.Add((m.PageIndex, m.Text, areas));
                done.AddRange(areas);
            }
        }
        static bool Covers(PdfContentBounds b, PdfContentBounds a) => a.Left > b.Left - 1 && a.Right < b.Right + 1 && a.Bottom > b.Bottom - 1 && a.Top < b.Top + 1;
        // Una hoja escaneada sin texto se ve, pero no se puede buscar en ella: callarlo sería decir que está limpia.
        using (PdfiumDocument render = PdfiumDocument.Open(i.Bytes))
            foreach (int p in wanted)
            {
                i.Cancel.ThrowIfCancellationRequested();
                // También la que solo tiene un pie o un sello de texto: lo demás es una foto.
                if (Ocr.OcrService.NeedsText(render, p) && Ocr.OcrService.ImageCover(render, p) is var cover && (cover > 0.2 || cover < 0.02 && render.GetObjects(p).Count(o => o.Type is 2 or 5) > 200)) doubtful.Add(p);
            }
        (unread, badNotes) = ([.. doubtful], [.. damaged]);
        return found;
    }

    private static ToolResult RedactFound(ToolInput i) => RedactFound(i, null, []);

    /// <summary>Lo mismo, después de revisar la lista: se tachan esas zonas, y fuera de la página todo lo buscado menos los textos que se han perdonado.</summary>
    public static ToolResult RedactChosen(ToolInput i, IReadOnlyList<(int Page, PdfContentBounds Area)> zones, IReadOnlyCollection<string> spared, IReadOnlyList<string>? byHand = null, int? count = null) => RedactFound(i, zones, spared, byHand, count);

    private static ToolResult RedactFound(ToolInput i, IReadOnlyList<(int Page, PdfContentBounds Area)>? chosen, IReadOnlyCollection<string> spared, IReadOnlyList<string>? byHand = null, int? data = null)
    {
        if (i.Text("texto").Trim().Length == 0 && !new[] { "dni", "iban", "tarjeta", "teléfono", "correo" }.Any(i.On))
            throw new ToolError(T("escribe un texto o marca qué datos se tachan."));
        var found = Find(i, out IReadOnlyList<int> unread, out IReadOnlyList<int> badNotes);
        byte[] source = i.Bytes;
        int outside = 0, hard = 0;
        bool whole = i.Pages(PdfAccess.Pages(TextEditService.OpenDocument(source)).Count).Count() == PdfAccess.Pages(TextEditService.OpenDocument(source)).Count;
        // El mismo dato suele estar también en el título, en un marcador o en la descripción de una imagen.
        Func<string, string> asked = Struck(i, spared), same = Same(byHand ?? []);
        if (whole) (source, outside, hard) = HiddenData.RewriteTexts(source, t => same(asked(t)), i.Cancel);
        string left = unread.Count == 0 ? "" : T($" Ojo: no se ha podido mirar {Named(unread)}, porque {(unread.Count == 1 ? T("es una imagen o casi no tiene") : T("son imágenes o casi no tienen"))} texto: pasa antes «Reconocer texto (OCR)».");
        if (Pictured(source, i, unread) is > 0 and var pictured) left += T($" En {(pictured == 1 ? T("1 página") : T($"{pictured} páginas"))} hay imágenes: si llevan datos escritos dentro, tápalos tú.");
        if (badNotes.Count > 0) left += T($" Hay anotaciones mal escritas que no se han podido mirar en {Named(badNotes)}.");
        if (hard > 0) left += T(" Hay partes del fichero mal escritas que no se han podido mirar.");
        bool attached = InfoTools.HasAttachments(TextEditService.OpenDocument(source));
        if (attached) left += T(" Los ficheros adjuntos no se han mirado.");
        if (!whole) left += T(" Lo que haya fuera de esas páginas (propiedades, marcadores) sigue igual.");
        // Un dato partido en dos renglones son dos zonas y un solo dato.
        int count = chosen is null ? found.Count : chosen.Count == 0 ? 0 : data ?? chosen.Count;
        if (count == 0 && outside == 0) return new ToolResult(i.Preview is null ? null : i.Bytes, T("No se ha encontrado nada que tachar.") + left) { NothingDone = true };
        string note = "";
        byte[] done = source;
        if (count > 0) done = Redact(source, chosen ?? [.. found.SelectMany(f => f.Areas.Select(a => (f.Page, a)))], i.Text("rótulo"), i.Cancel, out note);
        if (outside > 0) note += count > 0 ? T(" También estaba en las propiedades, los marcadores u otros textos que no se ven, y se ha tapado.") : "";
        string said = count switch { 0 => T("Solo estaba en las propiedades, los marcadores u otros textos que no se ven: se ha tapado"), 1 => T("Tachado 1 dato"), _ => T($"Tachados {count} datos") };
        // Al cambiar solo los textos de fuera, lo de antes sigue en el fichero, detrás de lo nuevo: se rehace entero.
        if (count == 0) done = Rebuilt(done);
        return ToolResult.Of(done, $"{said}.{note}{left}") with { LookAgain = unread.Count > 0 || badNotes.Count > 0 || hard > 0 || attached };
    }

    /// <summary>Cuántas páginas llevan una imagen grande además de su texto: en lo que diga la imagen no se busca.</summary>
    private static int Pictured(byte[] source, ToolInput i, IReadOnlyList<int> unread)
    {
        using PdfiumDocument render = PdfiumDocument.Open(source);
        return i.Pages(render.PageCount).Count(p => { i.Cancel.ThrowIfCancellationRequested(); return !unread.Contains(p) && Ocr.OcrService.ImageCover(render, p) > 0.15; });
    }

    /// <summary>El fichero escrito de nuevo, sin nada de sus versiones anteriores.</summary>
    private static byte[] Rebuilt(byte[] source)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        try { return PdfOptimizer.CreatePlan(document, PdfOptimizationOptions.ForDocument(document) with { PruneUnreachableObjects = true, AllowSignatureInvalidation = true }).Apply().Data.ToArray(); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { using PdfiumDocument render = PdfiumDocument.Open(source); return render.SaveCopy(); }
    }

    /// <summary>«la página 3», «las páginas 3, 5 y 8».</summary>
    private static string Named(IReadOnlyList<int> pages) => pages.Count == 1 ? T($"la página {pages[0] + 1}")
        : pages.Count <= 20 ? T($"las páginas {string.Join(", ", pages.SkipLast(1).Select(p => p + 1))} y {pages[^1] + 1}") : T($"{pages.Count} páginas ({string.Join(", ", pages.Take(20).Select(p => p + 1))}…)");

    /// <summary>Un texto con lo buscado tapado.</summary>
    private static Func<string, string> Struck(ToolInput i, IReadOnlyCollection<string> spared)
    {
        var wanted = Wanted(i);
        var known = new Dictionary<string, string>();
        return text =>
        {
            if (text.Length < 2) return text;
            if (known.TryGetValue(text, out string? before)) return before;
            // Todo se busca en el texto de verdad: tras tapar «Juan», «Juan Pérez» ya no aparecería.
            char[]? made = null;
            foreach (var (options, valid) in wanted)
                foreach (var (start, length, _) in PdfRedactionSearch.FindInText(text, options, i.Cancel).Where(m => (valid is null || valid(m.Value)) && !spared.Contains(m.Value, StringComparer.OrdinalIgnoreCase)))
                    (made ??= text.ToCharArray()).AsSpan(start, length).Fill('█');
            string done = made is null ? text : new string(made);
            if (known.Count < 50_000 && text.Length < 500) known[text] = done;
            return done;
        };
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
        note = plan.RasterPages.Count == 0 ? "" : T($" {(plan.RasterPages.Count == 1 ? T("1 página ha pasado") : T($"{plan.RasterPages.Count} páginas han pasado"))} a ser una imagen, para que no quede nada debajo.");
        return Behind(result.Document.ToArray());
    }

    /// <summary>Lo que guarda aparte el programa que hizo el PDF, que puede ser una copia entera de lo escrito. El de cada página lo quita ya el motor, pero no el del documento.</summary>
    private static byte[] Behind(byte[] source)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        if (!document.Trailer.TryGetValue(PdfAccess.N("Root"), out PdfObject? at) || at is not PdfIndirectReference root || PdfAccess.Resolve(document, root) is not PdfDictionary catalog || !catalog.ContainsKey(PdfAccess.N("PieceInfo"))) return source;
        var update = new PdfIncrementalUpdateBuilder(document);
        update.ReplaceObject(root.ObjectNumber, PdfAccess.With(catalog, ("PieceInfo", null)));
        return Rebuilt(update.Build());
    }

    /// <summary>Tacha unas zonas marcadas a mano y tapa lo que decían también donde se repita fuera de las páginas: el título, un marcador, la descripción de una imagen.</summary>
    public static byte[] RedactZones(byte[] source, IReadOnlyList<(int Page, PdfContentBounds Area)> zones, IReadOnlyList<string> texts, string label, CancellationToken cancel, out string note)
    {
        (source, int outside, int hard) = HiddenData.RewriteTexts(source, Same(texts), cancel);
        byte[] made = Redact(source, zones, label, cancel, out note);
        if (outside > 0) note += T(" También estaba en las propiedades, los marcadores u otros textos que no se ven, y se ha tapado.");
        if (hard > 0) note += T(" Hay partes del fichero mal escritas que no se han podido mirar.");
        if (InfoTools.HasAttachments(TextEditService.OpenDocument(made))) note += T(" Los ficheros adjuntos no se han mirado.");
        return made;
    }

    /// <summary>Un texto con esos otros tapados, sin mirar mayúsculas ni cuántos espacios hay. Los de menos de cuatro letras no se buscan: «el» está en todas partes.</summary>
    private static Func<string, string> Same(IReadOnlyList<string> texts)
    {
        string[] wanted = [.. texts.SelectMany(t => t.Split('\n').Append(t)).Select(t => Regex.Replace(t, @"\s+", " ").Trim()).Where(t => t.Count(char.IsLetterOrDigit) >= 4).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(t => t.Length)];
        Regex[] all = [.. wanted.Select(t => new Regex((char.IsLetterOrDigit(t[0]) ? @"(?<![\p{L}\p{N}])" : "") + Regex.Escape(t).Replace(@"\ ", @"\s+") + (char.IsLetterOrDigit(t[^1]) ? @"(?![\p{L}\p{N}])" : ""), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(3)))];
        return text => { foreach (Regex one in all) text = one.Replace(text, m => new string('█', m.Length)); return text; };
    }

    private static ToolResult Sanitize(ToolInput i)
    {
        byte[] source = i.Bytes;
        int count = PdfAccess.Pages(TextEditService.OpenDocument(source)).Count;
        var left = new List<string>();
        (byte[] clean, int written, IReadOnlyList<int> unread) = Ocr.HiddenText.Remove(source, Enumerable.Range(0, count), i.Cancel);
        if (i.On("invisible"))
        {
            source = clean;
        }
        else if (written > 0) left.Add(T($"Queda texto invisible en {written} {(written == 1 ? T("página") : T("páginas"))}: marca «Texto invisible» si también sobra."));
        if (unread.Count > 0) left.Add(T($"No se ha podido mirar si hay texto invisible en {Named(unread)}."));
        if (i.On("código"))
        {
            (source, _, int hard) = HiddenData.RemoveActions(source, i.Cancel);
            if (hard > 0) left.Add(T("Hay partes del fichero mal escritas que no se han podido mirar."));
        }
        if (i.On("código") && !i.On("formularios") && HiddenData.HasFormScript(source)) left.Add(T("El formulario lleva código propio (XFA) que no se ha quitado: marca también «Campos de formulario» para que se vaya."));
        int cropped = Cropped(source);
        if (cropped > 0) left.Add(T($"{(cropped == 1 ? T("1 página está recortada") : T($"{cropped} páginas están recortadas"))}: lo que quedó fuera sigue en el fichero. Para quitarlo, táchalo."));
        PdfDocument document = TextEditService.OpenDocument(source);
        PdfOptimizationOptions options = PdfOptimizationOptions.ForDocument(document) with
        {
            RemoveMetadata = i.On("metadatos"), RemoveAttachments = i.On("adjuntos"), RemoveDocumentJavaScript = i.On("código"), RemoveOpenAction = i.On("código"),
            RemovePageThumbnails = i.On("miniaturas"), RemoveComments = i.On("comentarios"), RemoveBookmarks = i.On("marcadores"), FlattenOptionalContent = i.On("capas"),
            RemoveFormFields = i.On("formularios"), RemoveXfaData = i.On("formularios"), PruneUnreachableObjects = true, AllowSignatureInvalidation = true
        };
        PdfOptimizationPlan plan = PdfOptimizer.CreatePlan(document, options);
        return ToolResult.Of(plan.Apply().Data.ToArray(), T("Quitado. Guarda el documento para que el fichero quede limpio.") + string.Concat(left.Select(l => " " + l))) with { LookAgain = left.Count > 0 };
    }

    /// <summary>Cuántas páginas enseñan menos de lo que tienen.</summary>
    private static int Cropped(byte[] source)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        return PdfAccess.Pages(document).Count(p => PdfAccess.NumberArray(document, PdfAccess.Inherited(document, p.Dictionary, "CropBox")) is { Length: 4 } crop
            && PdfAccess.NumberArray(document, PdfAccess.Inherited(document, p.Dictionary, "MediaBox")) is { Length: 4 } paper
            && (Math.Min(crop[0], crop[2]) > Math.Min(paper[0], paper[2]) + 1 || Math.Min(crop[1], crop[3]) > Math.Min(paper[1], paper[3]) + 1
                || Math.Max(crop[0], crop[2]) < Math.Max(paper[0], paper[2]) - 1 || Math.Max(crop[1], crop[3]) < Math.Max(paper[1], paper[3]) - 1));
    }

    private static ToolResult Flatten(ToolInput i)
    {
        byte[] bytes = Flat(i.Bytes, i.On("objetos"), i.On("formularios"), out int count, out int skipped);
        string left = skipped == 0 ? "" : skipped == 1 ? T(" Ojo: 1 no se ha podido y sigue suelto.") : T($" Ojo: {skipped} no se han podido y siguen sueltos.");
        return count == 0 ? new ToolResult(null, T("No hay nada que aplanar.") + left) { NothingDone = skipped > 0 } : ToolResult.Of(bytes, T($"Aplanado: {count} {(count == 1 ? T("elemento") : T("elementos"))} en la página.{left}"));
    }

    /// <summary>Los objetos y las casillas pasan a ser parte del dibujo de la página.</summary>
    internal static byte[] Flat(byte[] bytes, bool objects, bool forms, out int count, out int skipped)
    {
        count = skipped = 0;
        if (objects)
        {
            // Las notas no tienen dibujo que fijar: se quedan como están.
            var items = OverlayService.Read(TextEditService.OpenDocument(bytes)).Where(o => o.Subtype != "Text").ToList();
            foreach (OverlayItem item in items.OrderByDescending(o => o.Index))
                try { bytes = OverlayService.Flatten(bytes, [item]); count++; }
                catch (NotSupportedException) { skipped++; }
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

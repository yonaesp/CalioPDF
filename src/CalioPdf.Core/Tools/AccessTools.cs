using System.Globalization;
using CalioPdf.Core.Access;
using CalioPdf.Core.Conversion;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Diagnostics;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Objects;

namespace CalioPdf.Core.Tools;

/// <summary>Accesibilidad: que un lector de pantalla pueda leer el documento.</summary>
public static class AccessTools
{
    private static readonly IReadOnlyList<(string, string)> Languages =
        [("es-ES", "Español"), ("ca-ES", "Valenciano o catalán"), ("gl-ES", "Gallego"), ("eu-ES", "Euskera"), ("en-GB", "Inglés"), ("fr-FR", "Francés"), ("de-DE", "Alemán"), ("it-IT", "Italiano"), ("pt-PT", "Portugués")];

    public static IEnumerable<DocumentTool> All() =>
    [
        new("accesibilidad", "Comprobar", "Comprobar la accesibilidad", "Access", "Mira si un lector de pantalla puede leer el documento y dice qué le falta", Check)
            { Words = "accesible accesibilidad lector pantalla ciegos discapacidad etiquetas pdf/ua contraste", Accept = "Comprobar" },
        new("hacer-accesible", "Comprobar", "Hacer accesible", "Access", "Etiqueta títulos, párrafos, listas, tablas, imágenes y enlaces, y pone el idioma y el título. La página se ve igual", Tag)
        {
            Words = "accesible accesibilidad etiquetar etiquetas tags estructura idioma título pdf/ua",
            Fields =
            [
                new("idioma", "Idioma del documento", FieldKind.Choice, "es-ES") { Choices = Languages },
                new("título", "Título", FieldKind.Text, "") { Hint = "Vacío: el que tiene o el nombre del archivo" },
                new("rehacer", "Si ya tiene etiquetas, hacerlas de nuevo", FieldKind.Check, "no"),
            ]
        },
    ];

    private static ToolResult Tag(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        string title = i.Text("título").Trim();
        if (title.Length == 0) title = InfoTools.Current(document).GetValueOrDefault("título", "").Trim();
        if (title.Length == 0) title = Path.GetFileNameWithoutExtension(i.Name);
        bool tagged = Tagger.IsTagged(document);
        byte[] bytes = i.Bytes;
        string message;
        if (tagged && !i.On("rehacer")) message = "Ya tenía etiquetas: se han puesto el idioma y el título.";
        else
        {
            TagOutcome made = Tagger.Tag(bytes, i.Text("idioma"), i.Cancel, i.Progress);
            bytes = made.Document;
            string[] parts = [.. new (int N, string One, string Many)[] { (made.Headings, "título", "títulos"), (made.Paragraphs, "párrafo", "párrafos"), (made.Lists, "lista", "listas"), (made.Tables, "tabla", "tablas"),
                (made.Figures, "imagen", "imágenes"), (made.Links, "enlace", "enlaces"), (made.Fields, "campo", "campos") }.Where(p => p.N > 0).Select(p => $"{p.N:N0} {(p.N == 1 ? p.One : p.Many)}")];
            message = parts.Length == 0 ? "Etiquetado. No hay texto: pasa antes «Reconocer texto (OCR)»." : $"Etiquetado: {string.Join(", ", parts)}.";
        }
        bytes = Identify(bytes, title, i.Text("idioma"));
        int bare = PdfAccessibilityInspector.Inspect(TextEditService.OpenDocument(bytes)).Findings.Count(f => f.Code == PdfAccessibilityFindingCode.MissingFigureAlternateDescription);
        if (bare > 0) message += bare == 1 ? " Falta describir una imagen: botón derecho sobre ella, «Describir imagen»." : $" Falta describir {bare} imágenes: botón derecho sobre cada una, «Describir imagen».";
        return ToolResult.Of(bytes, message);
    }

    private static byte[] Identify(byte[] bytes, string title, string language)
    {
        PdfDocument document = TextEditService.OpenDocument(bytes);
        Dictionary<string, string> old = InfoTools.Current(document);
        var info = PdfAccess.Get(document, document.Trailer, "Info") as PdfDictionary;
        string? Raw(string key) => info is null ? null : PdfAccess.ReadText(PdfAccess.Get(document, info, key));
        string? Kept(string key) => old.GetValueOrDefault(key, "") is { Length: > 0 } text ? text : null;
        bytes = new PdfIncrementalPageEditor(document).SetMetadata(new PdfDocumentMetadata
        {
            Title = title, Author = Kept("autor"), Subject = Kept("asunto"), Keywords = Kept("claves"), Creator = Raw("Creator"), Producer = Raw("Producer"),
            CreationDate = Raw("CreationDate") is { } made ? Overlay.OverlayService.ReadDate(made) : null, ModificationDate = DateTimeOffset.Now
        }).SetViewerPreferences(new PdfViewerPreferences { DisplayDocumentTitle = true }).Build();
        document = TextEditService.OpenDocument(bytes);
        var plan = PdfPreflightCorrectionPlan.SetDocumentLanguage(document, language);
        return plan.ChangesDocument ? plan.Apply() : bytes;
    }

    // ───────────────────────── Comprobación ─────────────────────────

    private static ToolResult Check(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        PdfAccessibilityReport report = PdfAccessibilityInspector.Inspect(document);
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        var root = PdfAccess.Get(document, document.Trailer, "Root") as PdfDictionary;
        bool tagged = Tagger.IsTagged(document);
        var wrong = new List<(string, string)>();
        var right = new List<string>();
        void Rate(string name, bool good, string problem) { if (good) right.Add(name); else wrong.Add((name, problem)); }
        int Count(PdfAccessibilityFindingCode code) => report.Findings.Count(f => f.Code == code);
        string Where(PdfAccessibilityFindingCode code) => On(report.Findings.Where(f => f.Code == code && f.PageIndex is not null).Select(f => f.PageIndex!.Value));

        int[] scanned = [.. Enumerable.Range(0, render.PageCount).Where(p => !render.GetText(p).Letters.Any(l => l.HasBox) && Ocr.OcrService.ImageCover(render, p) > 0.5)];
        Rate("Texto que se puede leer", scanned.Length == 0, $"{Plural(scanned.Length, "página es", "páginas son")} una foto sin texto{On(scanned)}. Pasa «Reconocer texto (OCR)».");
        Rate("Etiquetas", tagged && Count(PdfAccessibilityFindingCode.InvalidStructureTree) == 0, tagged ? "Las que tiene están mal hechas. Pasa «Hacer accesible» y marca «hacerlas de nuevo»." : "No tiene: un lector de pantalla no sabe qué es un título o una tabla. Pasa «Hacer accesible».");
        Rate("Idioma", Count(PdfAccessibilityFindingCode.MissingDocumentLanguage) + Count(PdfAccessibilityFindingCode.InvalidDocumentLanguage) == 0, "No dice en qué idioma está. Pasa «Hacer accesible».");
        bool named = InfoTools.Current(document).GetValueOrDefault("título", "").Trim().Length > 0
            && root is not null && PdfAccess.Get(document, root, "ViewerPreferences") is PdfDictionary view && PdfAccess.Get(document, view, "DisplayDocTitle") is PdfBoolean { Value: true };
        Rate("Título", named, "No tiene, o la ventana enseña el nombre del archivo en su lugar.");
        if (tagged)
        {
            PdfUaReport rules = PdfUaValidator.Validate(document);
            PdfUaFailure[] Of(params string[] conditions) => [.. rules.Failures.Where(f => conditions.Any(f.Condition.StartsWith))];
            int bare = Count(PdfAccessibilityFindingCode.MissingFigureAlternateDescription);
            Rate("Imágenes con descripción", bare == 0, $"{Plural(bare, "imagen", "imágenes")} sin describir. Botón derecho sobre la imagen, «Describir imagen».");
            int tables = Count(PdfAccessibilityFindingCode.MissingTableHeader);
            Rate("Cabeceras de las tablas", tables == 0, $"{Plural(tables, "tabla", "tablas")} sin cabecera marcada.");
            PdfUaFailure[] loose = Of("01-");
            Rate("Todo está etiquetado", loose.Length == 0, $"Hay contenido sin etiquetar{On(loose.Where(f => f.PageIndex is not null).Select(f => f.PageIndex!.Value))}.");
            Rate("Orden de los títulos", Of("14-").Length == 0, "Los títulos se saltan niveles (de uno de primero a uno de tercero).");
            PdfUaFailure[] tabs = Of("28-009");
            Rate("Orden al pulsar Tab", tabs.Length == 0, "No sigue el orden de lectura.");
        }
        int links = Count(PdfAccessibilityFindingCode.MissingLinkDescription), fields = Count(PdfAccessibilityFindingCode.MissingFormFieldDescription);
        Rate("Descripción de los enlaces", links == 0, $"{Plural(links, "enlace", "enlaces")} sin descripción{Where(PdfAccessibilityFindingCode.MissingLinkDescription)}.");
        Rate("Descripción de los campos", fields == 0, $"{Plural(fields, "campo", "campos")} de formulario sin descripción{Where(PdfAccessibilityFindingCode.MissingFormFieldDescription)}.");
        if (render.PageCount > 20) Rate("Marcadores", InfoTools.ReadBookmarks(document).Count > 0, "Con más de 20 páginas hacen falta para moverse. Pasa «Crear marcadores».");
        var pale = Pale(document, render, i);
        Rate("Contraste del texto", pale.Count == 0, $"{Plural(pale.Count, "texto", "textos")} con poco contraste{On(pale.Select(p => p.Page))}. Por ejemplo: «{(pale.Count > 0 ? pale[0].Text : "")}».");

        var rows = new List<(string, string)>(wrong);
        if (right.Count > 0) rows.Add(("Bien", string.Join(", ", right.Select((r, n) => n == 0 ? r : char.ToLower(r[0], CultureInfo.CurrentCulture) + r[1..])) + "."));
        rows.Add(("Para mirar a ojo", "Que el orden de lectura tenga sentido y que la información no dependa solo del color."));
        return new ToolResult(null, wrong.Count == 0 ? "No se ha encontrado ningún problema de accesibilidad." : $"{Plural(wrong.Count, "problema", "problemas")} de accesibilidad.") { Report = rows };
    }

    private static string Plural(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";

    private static string On(IEnumerable<int> pages) => AnalyzeTools.On(pages);

    /// <summary>Los textos que se distinguen mal del fondo: menos de 4,5 a 1, o de 3 a 1 si son grandes (WCAG, nivel AA).</summary>
    private static List<(int Page, string Text)> Pale(PdfDocument document, PdfiumDocument render, ToolInput i)
    {
        var found = new List<(int, string)>();
        for (int p = 0; p < render.PageCount && found.Count < 500; p++)
        {
            i.Cancel.ThrowIfCancellationRequested();
            i.Progress?.Invoke($"Mirando el contraste: página {p + 1} de {render.PageCount}");
            PageGeometry g = render.GetGeometry(p);
            PageBitmap? picture = null;
            foreach (FlowText t in FlowStyles.Texts(PageLayout.Read(document, render, p, i.Cancel).Items))
            {
                i.Cancel.ThrowIfCancellationRequested();
                if (t.Text.Count(char.IsLetterOrDigit) < 2) continue;
                FlowRun run = t.Runs.MaxBy(r => r.Text.Length)!;
                if (Parse(run.Color) is not { } ink) continue;
                picture ??= render.Render(p, Math.Min(1.5, 1600 / Math.Max(g.Width, g.Height)));
                var (ax, ay) = Compare.DocumentComparer.Shown(g, t.Box.Left + g.CropLeft, t.Box.Bottom + g.CropBottom);
                var (bx, by) = Compare.DocumentComparer.Shown(g, t.Box.Right + g.CropLeft, t.Box.Top + g.CropBottom);
                if (Back(picture, Math.Min(ax, bx) / g.Displayed.Width, Math.Min(ay, by) / g.Displayed.Height, Math.Max(ax, bx) / g.Displayed.Width, Math.Max(ay, by) / g.Displayed.Height) is not { } paper) continue;
                double a = Light(ink), b = Light(paper), ratio = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
                // Con 1 a 1 no hay texto visible: es una capa de OCR o texto tapado.
                if (ratio > 1.15 && ratio < (run.Size >= 18 || run.Size >= 14 && run.Bold ? 3 : 4.5)) found.Add((p, t.Text.Length > 60 ? t.Text[..60].TrimEnd() + "…" : t.Text));
            }
        }
        return found;
    }

    private static (int R, int G, int B)? Parse(string color) => color.TrimStart('#') is { Length: 6 } hex && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v) ? (v >> 16, v >> 8 & 255, v & 255) : null;

    private static double Light((int R, int G, int B) c)
    {
        static double Linear(int v) => v / 255.0 is var s && s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    /// <summary>El color de fondo de una zona: el que más se repite.</summary>
    private static (int R, int G, int B)? Back(PageBitmap map, double left, double top, double right, double bottom)
    {
        var seen = new Dictionary<int, (int N, int R, int G, int B)>();
        // En una zona grande basta con mirar uno de cada tantos puntos.
        int step = Math.Max(1, (int)Math.Sqrt(Math.Max(0, (right - left) * map.Width * (bottom - top) * map.Height) / 40_000));
        for (int y = Math.Max(0, (int)(top * map.Height)); y < Math.Min(map.Height, bottom * map.Height); y += step)
            for (int x = Math.Max(0, (int)(left * map.Width)); x < Math.Min(map.Width, right * map.Width); x += step)
            {
                int at = y * map.Stride + x * 4, b = map.Bgra[at], g = map.Bgra[at + 1], r = map.Bgra[at + 2], key = r >> 4 << 8 | g >> 4 << 4 | b >> 4;
                var old = seen.GetValueOrDefault(key);
                seen[key] = (old.N + 1, old.R + r, old.G + g, old.B + b);
            }
        if (seen.Count == 0) return null;
        var most = seen.Values.MaxBy(v => v.N);
        return (most.R / most.N, most.G / most.N, most.B / most.N);
    }
}

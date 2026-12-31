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
        [.. (((string Value, string Text)[])
        [("es-ES", T("Español")), ("ca-ES", T("Valenciano o catalán")), ("gl-ES", T("Gallego")), ("eu-ES", T("Euskera")), ("en-GB", T("Inglés")), ("fr-FR", T("Francés")), ("de-DE", T("Alemán")), ("it-IT", T("Italiano")), ("pt-PT", T("Portugués"))]).Select(l => l.Value[..2] == Texts.Language ? (Texts.DocumentLanguage, l.Text) : l)];

    public static IEnumerable<DocumentTool> All() =>
    [
        new("accesibilidad", T("Comprobar"), T("Comprobar la accesibilidad"), "Access", T("Mira si un lector de pantalla puede leer el documento y dice qué le falta"), Check)
            { Words = T("accesible accesibilidad lector pantalla ciegos discapacidad etiquetas pdf/ua contraste"), Accept = T("Comprobar") },
        new("hacer-accesible", T("Comprobar"), T("Hacer accesible"), "Access", T("Etiqueta títulos, párrafos, listas, tablas, imágenes y enlaces, y pone el idioma y el título. La página se ve igual"), Tag)
        {
            Words = T("accesible accesibilidad etiquetar etiquetas tags estructura idioma título pdf/ua"),
            Fields =
            [
                new("idioma", T("Idioma del documento"), FieldKind.Choice, Texts.DocumentLanguage) { Choices = Languages },
                new("título", T("Título"), FieldKind.Text, "") { Hint = T("Vacío: el que tiene o el nombre del archivo") },
                new("rehacer", T("Si ya tiene etiquetas, hacerlas de nuevo"), FieldKind.Check, "no"),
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
        if (tagged && !i.On("rehacer")) message = T("Ya tenía etiquetas: se han puesto el idioma y el título.");
        else
        {
            TagOutcome made = Tagger.Tag(bytes, i.Text("idioma"), i.Cancel, i.Progress);
            bytes = made.Document;
            string[] parts = [.. new (int N, string One, string Many)[] { (made.Headings, T("título"), T("títulos")), (made.Paragraphs, T("párrafo"), T("párrafos")), (made.Lists, T("lista"), T("listas")), (made.Tables, T("tabla"), T("tablas")),
                (made.Figures, T("imagen"), T("imágenes")), (made.Links, T("enlace"), T("enlaces")), (made.Fields, T("campo"), T("campos")) }.Where(p => p.N > 0).Select(p => $"{p.N:N0} {(p.N == 1 ? p.One : p.Many)}")];
            message = parts.Length == 0 ? T("Etiquetado. No hay texto: pasa antes «Reconocer texto (OCR)».") : T($"Etiquetado: {string.Join(", ", parts)}.");
        }
        bytes = Identify(bytes, title, i.Text("idioma"));
        int bare = PdfAccessibilityInspector.Inspect(TextEditService.OpenDocument(bytes)).Findings.Count(f => f.Code == PdfAccessibilityFindingCode.MissingFigureAlternateDescription);
        if (bare > 0) message += bare == 1 ? T(" Falta describir una imagen: botón derecho sobre ella, «Describir imagen».") : T($" Falta describir {bare} imágenes: botón derecho sobre cada una, «Describir imagen».");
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
        Rate(T("Texto que se puede leer"), scanned.Length == 0, T($"{Plural(scanned.Length, T("página es"), T("páginas son"))} una foto sin texto{On(scanned)}. Pasa «Reconocer texto (OCR)»."));
        Rate(T("Etiquetas"), tagged && Count(PdfAccessibilityFindingCode.InvalidStructureTree) == 0, tagged ? T("Las que tiene están mal hechas. Pasa «Hacer accesible» y marca «hacerlas de nuevo».") : T("No tiene: un lector de pantalla no sabe qué es un título o una tabla. Pasa «Hacer accesible»."));
        Rate(T("Idioma"), Count(PdfAccessibilityFindingCode.MissingDocumentLanguage) + Count(PdfAccessibilityFindingCode.InvalidDocumentLanguage) == 0, T("No dice en qué idioma está. Pasa «Hacer accesible»."));
        bool named = InfoTools.Current(document).GetValueOrDefault("título", "").Trim().Length > 0
            && root is not null && PdfAccess.Get(document, root, "ViewerPreferences") is PdfDictionary view && PdfAccess.Get(document, view, "DisplayDocTitle") is PdfBoolean { Value: true };
        Rate(T("Título"), named, T("No tiene, o la ventana enseña el nombre del archivo en su lugar."));
        if (tagged)
        {
            PdfUaReport rules = PdfUaValidator.Validate(document);
            PdfUaFailure[] Of(params string[] conditions) => [.. rules.Failures.Where(f => conditions.Any(f.Condition.StartsWith))];
            int bare = Count(PdfAccessibilityFindingCode.MissingFigureAlternateDescription);
            Rate(T("Imágenes con descripción"), bare == 0, T($"{Plural(bare, T("imagen"), T("imágenes"))} sin describir. Botón derecho sobre la imagen, «Describir imagen»."));
            int tables = Count(PdfAccessibilityFindingCode.MissingTableHeader);
            Rate(T("Cabeceras de las tablas"), tables == 0, T($"{Plural(tables, T("tabla"), T("tablas"))} sin cabecera marcada."));
            PdfUaFailure[] loose = Of("01-");
            Rate(T("Todo está etiquetado"), loose.Length == 0, T($"Hay contenido sin etiquetar{On(loose.Where(f => f.PageIndex is not null).Select(f => f.PageIndex!.Value))}."));
            Rate(T("Orden de los títulos"), Of("14-").Length == 0, T("Los títulos se saltan niveles (de uno de primero a uno de tercero)."));
            PdfUaFailure[] tabs = Of("28-009");
            Rate(T("Orden al pulsar Tab"), tabs.Length == 0, T("No sigue el orden de lectura."));
        }
        int links = Count(PdfAccessibilityFindingCode.MissingLinkDescription), fields = Count(PdfAccessibilityFindingCode.MissingFormFieldDescription);
        Rate(T("Descripción de los enlaces"), links == 0, T($"{Plural(links, T("enlace"), T("enlaces"))} sin descripción{Where(PdfAccessibilityFindingCode.MissingLinkDescription)}."));
        Rate(T("Descripción de los campos"), fields == 0, T($"{Plural(fields, T("campo"), T("campos"))} de formulario sin descripción{Where(PdfAccessibilityFindingCode.MissingFormFieldDescription)}."));
        if (render.PageCount > 20) Rate(T("Marcadores"), InfoTools.ReadBookmarks(document).Count > 0, T("Con más de 20 páginas hacen falta para moverse. Pasa «Generar marcadores»."));
        var pale = Pale(document, render, i);
        Rate(T("Contraste del texto"), pale.Count == 0, T($"{Plural(pale.Count, T("texto"), T("textos"))} con poco contraste{On(pale.Select(p => p.Page))}. Por ejemplo: «{(pale.Count > 0 ? pale[0].Text : "")}»."));

        var rows = new List<(string, string)>(wrong);
        if (right.Count > 0) rows.Add((T("Bien"), string.Join(", ", right.Select((r, n) => n == 0 ? r : Inside(r))) + "."));
        rows.Add((T("Para mirar a ojo"), T("Que el orden de lectura tenga sentido y que la información no dependa solo del color.")));
        return new ToolResult(null, wrong.Count == 0 ? T("No se ha encontrado ningún problema de accesibilidad.") : T($"{Plural(wrong.Count, T("problema"), T("problemas"))} de accesibilidad.")) { Report = rows };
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
            i.Progress?.Invoke(T($"Mirando el contraste: página {p + 1} de {render.PageCount}"));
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

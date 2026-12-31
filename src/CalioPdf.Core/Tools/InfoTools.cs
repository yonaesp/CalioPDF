using System.Text.RegularExpressions;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Core.Tools;

/// <summary>Marcadores, enlaces, ficheros adjuntos, propiedades y cómo se abre el documento.</summary>
public static partial class InfoTools
{
    private static string Group => T("Documento");
    private static readonly (string Field, string Key)[] InfoKeys = [("título", "Title"), ("autor", "Author"), ("asunto", "Subject"), ("claves", "Keywords")];

    public static IEnumerable<DocumentTool> All() =>
    [
        new("marcadores", Group, T("Generar marcadores"), "Bookmark", T("Un índice con los títulos del documento"), Bookmarks)
        {
            Words = T("índice esquema capítulos"), Accept = T("Generar"),
            Fields =
            [
                new("tamaño", T("Letra mínima de un título"), FieldKind.Number, "14") { Min = 8, Max = 60 },
                new("niveles", T("Niveles"), FieldKind.Number, "3") { Min = 1, Max = 6 },
                new("sustituir", T("Quitar los que ya haya"), FieldKind.Check, "sí")
            ]
        },
        new("enlaces", Group, T("Enlaces de las direcciones web"), "Link", T("Que se pueda pulsar en las webs y correos escritos"), Links)
        {
            Words = T("url hipervínculos quitar"), Accept = T("Aplicar"),
            Fields = [new("modo", T("Qué se hace"), FieldKind.Choice, "crear") { Choices = [("crear", T("Crear los que falten")), ("quitar", T("Quitar todos los enlaces"))] }, new("páginas", T("Páginas"), FieldKind.Pages) { Hint = T("Todas. O, por ejemplo: 1-3, 7, 10-") }]
        },
        new("adjuntar", Group, T("Adjuntar un fichero"), "Attach", T("Mete otro fichero dentro del PDF"), Attach)
        {
            Words = T("adjunto insertar clip"), Accept = T("Adjuntar"),
            Fields = [new("fichero", T("Fichero"), FieldKind.File), new("descripción", T("Descripción"), FieldKind.Text)]
        },
        new("propiedades", Group, T("Título, autor y vista inicial"), "Info", T("Lo que dice de sí mismo y cómo se abre"), Properties)
        {
            Words = T("metadatos propiedades palabras clave"), Accept = T("Cambiar"),
            Fields =
            [
                new("título", T("Título"), FieldKind.Text), new("autor", T("Autor"), FieldKind.Text), new("asunto", T("Asunto"), FieldKind.Text), new("claves", T("Palabras clave"), FieldKind.Text),
                new("panel", T("Al abrirlo, enseñar"), FieldKind.Choice, "igual") { Choices = [("igual", T("Lo que ya tenga puesto")), ("nada", T("Solo la página")), ("marcadores", T("Los marcadores")), ("miniaturas", T("Las miniaturas")), ("completa", T("Pantalla completa"))] },
                new("disposición", T("Páginas"), FieldKind.Choice, "igual") { Choices = [("igual", T("Lo que ya tenga puesto")), ("una", T("De una en una")), ("seguidas", T("Seguidas")), ("dos", T("De dos en dos")), ("libro", T("De dos en dos, con portada"))] },
                new("nombre", T("Enseñar el título en vez del nombre del fichero"), FieldKind.Check, "no")
            ]
        }
    ];

    /// <summary>Si lleva ficheros dentro, sin leerlos.</summary>
    public static bool HasAttachments(PdfDocument document) => Listed(document)
        // Los que van pegados a una página, con su clip.
        || PdfAccess.Pages(document).Any(p => PdfAccess.Get(document, p.Dictionary, "Annots") is PdfArray notes && notes.Any(n => PdfAccess.Resolve(document, n) is PdfDictionary note
            && PdfAccess.Get(document, note, "Subtype") is PdfName kind && kind.ValueAsLatin1() == "FileAttachment"));

    private static bool Listed(PdfDocument document) => PdfAccess.Get(document, document.Trailer, "Root") is PdfDictionary root
        && PdfAccess.Get(document, root, "Names") is PdfDictionary names && PdfAccess.Get(document, names, "EmbeddedFiles") is PdfDictionary files
        && (PdfAccess.Get(document, files, "Names") is PdfArray { Count: > 0 } || PdfAccess.Get(document, files, "Kids") is PdfArray { Count: > 0 });

    // ───────────────────────── Marcadores ─────────────────────────

    public static IReadOnlyList<PdfBookmarkOutlineItem> ReadBookmarks(PdfDocument document) => PdfBookmarkOutline.Read(document).Items;

    public static byte[] SetBookmarks(byte[] source, IReadOnlyList<PdfBookmarkOutlineItem> items)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        return items.Count == 0 ? new PdfIncrementalPageEditor(document).ClearBookmarks().Build() : new PdfBookmarkOutline(items).Apply(document);
    }

    private static ToolResult Bookmarks(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        int depth = i.Integer("niveles", 3);
        var found = PdfBookmarkGeneration.DetectHeadings(document, new PdfBookmarkDetectionOptions { MinimumPointSize = i.Number("tamaño", 14), MaximumDepth = depth }, i.Cancel);
        if (found.Count == 0) return new ToolResult(null, T("No se han encontrado títulos. Prueba con una letra mínima más pequeña."));
        List<PdfBookmarkOutlineItem> items = i.On("sustituir") ? [] : [.. ReadBookmarks(document)];
        int before = items.Count;
        foreach (PdfBookmarkProposal p in found)
        {
            // Un título de tercer nivel sin uno de segundo encima se sube: un marcador no puede saltarse niveles.
            int level = Math.Clamp(p.Level, 0, items.Count == before ? 0 : items[^1].Level + 1);
            items.Add(new PdfBookmarkOutlineItem { Title = p.Title.Trim(), Level = level, PageIndex = p.PageIndex, Destination = PdfDestination.At(null, p.Bounds.Top + 8), IsOpen = level == 0 });
        }
        return ToolResult.Of(new PdfBookmarkOutline(items).Apply(document), found.Count == 1 ? T("1 marcador creado.") : T($"{found.Count} marcadores creados."));
    }

    // ───────────────────────── Enlaces ─────────────────────────

    [GeneratedRegex(@"(?:https?://|www\.)[^\s<>""']+[^\s<>""'.,;:!?)\]]|[\w.+-]+@[\w-]+(?:\.[\w-]+)+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    private static ToolResult Links(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        var content = new PdfPageContentReader(document);
        var pages = i.Pages(content.PageCount);
        var reader = new PdfLinkReader(document);
        if (i.Text("modo") == "quitar")
        {
            var gone = pages.SelectMany(p => reader.ReadLinkAnnotationIndexes(p).Select(n => (Page: p, Index: n))).ToList();
            return gone.Count == 0 ? new ToolResult(null, T("No hay enlaces.")) : ToolResult.Of(RemoveLinks(document, gone), gone.Count == 1 ? T("1 enlace quitado.") : T($"{gone.Count} enlaces quitados."));
        }
        var wanted = new HashSet<int>(pages);
        var text = EachPage.Read([.. Enumerable.Range(0, content.PageCount)], p => wanted.Contains(p) ? content.Read(p) : null, i.Cancel).ToList();
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        var links = new List<(int Page, PdfContentBounds Zone, string Address)>();
        foreach (PdfRedactionMatch m in PdfRedactionSearch.Find(text, new PdfRedactionSearchOptions { Kind = PdfRedactionSearchKind.RegularExpression, Query = Address().ToString(), Timeout = TimeSpan.FromSeconds(3) }, i.Cancel).Matches)
        {
            string to = m.Text.Contains("://") ? m.Text : m.Text.Contains('@') ? "mailto:" + m.Text : "https://" + m.Text;
            if (!Uri.TryCreate(to, UriKind.Absolute, out Uri? address)) continue;
            // El lector de texto cuenta desde la esquina de la parte visible; las anotaciones, desde el origen de la página.
            var (dx, dy) = (render.GetGeometry(m.PageIndex).CropLeft, render.GetGeometry(m.PageIndex).CropBottom);
            var have = reader.ReadPage(m.PageIndex);
            foreach (PdfContentBounds a in m.Areas.Count > 0 ? m.Areas : [m.Bounds])
            {
                double left = a.Left + dx, bottom = a.Bottom + dy, right = a.Right + dx, top = a.Top + dy;
                if (have.Any(l => Math.Min(l.Right, right) - Math.Max(l.Left, left) > 1 && Math.Min(l.Top, top) - Math.Max(l.Bottom, bottom) > 1)) continue;
                links.Add((m.PageIndex, new(left, bottom, right, top), address.AbsoluteUri));
            }
        }
        if (links.Count == 0) return new ToolResult(null, T("No hay direcciones sin enlace."));
        byte[] linked = AnnotationAdder.Add(document, links.Select(l => l.Page), d =>
        {
            var editor = new PdfIncrementalAnnotationEditor(d);
            foreach (var (page, zone, address) in links) editor.AddUriLink(page, zone.Left, zone.Bottom, zone.Width, zone.Height, address, contents: address);
            return editor.Build();
        });
        return ToolResult.Of(linked, links.Count == 1 ? T("1 enlace creado.") : T($"{links.Count} enlaces creados."));
    }

    private static byte[] RemoveLinks(PdfDocument document, IReadOnlyList<(int Page, int Index)> links)
    {
        try
        {
            var editor = new PdfIncrementalAnnotationEditor(document);
            // De atrás adelante: así no cambian los números de los que faltan.
            foreach (var (page, index) in links.OrderByDescending(l => l.Page).ThenByDescending(l => l.Index)) editor.RemoveAnnotationAt(page, index);
            return editor.Build();
        }
        // Otra anotación de la página está mal escrita, y el motor no toca ninguna: se quitan aquí. Si lo prohíbe el certificado del documento, no se quita nada.
        catch (Exception e) when (AnnotationAdder.IsAboutNotes(e)) { return OverlayService.RemoveAt(document, links); }
    }

    public static byte[] RemoveLink(byte[] source, int page, int index) => RemoveLinks(TextEditService.OpenDocument(source), [(page, index)]);

    /// <summary>El mismo enlace, con otro destino. Se cambia en su sitio: quitarlo y ponerlo otra vez perdería su aspecto y su lugar en un documento accesible.</summary>
    public static byte[] ChangeLink(byte[] source, int page, int index, string? address, int? target)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        PageNode node = PdfAccess.Pages(document)[page];
        if (PdfAccess.Get(document, node.Dictionary, "Annots") is not PdfArray notes || index >= notes.Count || PdfAccess.Resolve(document, notes[index]) is not PdfDictionary link) throw new NotSupportedException(T("ese enlace ya no está."));
        PdfObject? action = address is null ? null : PdfAccess.Dict(("Type", PdfAccess.N("Action")), ("S", PdfAccess.N("URI")), ("URI", PdfAccess.Text(address)));
        PdfObject? jump = target is { } to ? new PdfArray([PdfAccess.Pages(document)[to].Reference, PdfAccess.N("Fit")]) : null;
        PdfDictionary changed = PdfAccess.With(link, ("A", action), ("Dest", jump), ("PA", null), ("Contents", PdfAccess.Text(address ?? T($"Ir a la página {target + 1}"))));
        var update = new PdfIncrementalUpdateBuilder(document);
        if (notes[index] is PdfIndirectReference own) update.ReplaceObject(own.ObjectNumber, changed);
        else update.ReplaceObject(node.Reference.ObjectNumber, PdfAccess.With(node.Dictionary, ("Annots", new PdfArray(notes.Select((n, i) => i == index ? changed : n)))));
        return update.Build();
    }

    /// <summary>Un enlace invisible sobre esa zona (espacio de usuario): a una dirección o a una página.</summary>
    public static byte[] AddLink(byte[] source, int page, PdfContentBounds zone, string? address, int? target) => AnnotationAdder.Add(TextEditService.OpenDocument(source), [page], d =>
    {
        var editor = new PdfIncrementalAnnotationEditor(d);
        if (target is { } to) editor.AddPageLink(page, zone.Left, zone.Bottom, zone.Width, zone.Height, to, contents: T($"Ir a la página {to + 1}"));
        else editor.AddUriLink(page, zone.Left, zone.Bottom, zone.Width, zone.Height, address!, contents: address);
        return editor.Build();
    });

    // ───────────────────────── Adjuntos ─────────────────────────

    private static ToolResult Attach(ToolInput i)
    {
        string path = i.Text("fichero");
        if (path.Length == 0) throw new ToolError(T("elige el fichero que se adjunta."));
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        string name = Path.GetFileName(path), stem = Path.GetFileNameWithoutExtension(name), extension = Path.GetExtension(name);
        var used = PdfAttachmentReader.Read(document).Select(a => a.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int n = 2; used.Contains(name); n++) name = $"{stem} ({n}){extension}";
        string note = i.Text("descripción").Trim();
        return ToolResult.Of(new PdfIncrementalPageEditor(document).AddAttachment(name, i.File("fichero"), MimeOf(extension), note.Length > 0 ? note : null, modificationDate: DateTimeOffset.Now).Build(), T($"«{name}» va ahora dentro del PDF."));
    }

    public static string MimeOf(string extension) => extension.ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf", ".xml" => "text/xml", ".txt" => "text/plain", ".csv" => "text/csv", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".zip" => "application/zip",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        _ => "application/octet-stream"
    };

    // ───────────────────────── Propiedades ─────────────────────────

    /// <summary>Lo que dice ahora el documento, para rellenar el formulario.</summary>
    public static Dictionary<string, string> Current(PdfDocument document)
    {
        var info = PdfAccess.Get(document, document.Trailer, "Info") as PdfDictionary;
        return InfoKeys.ToDictionary(k => k.Field, k => info is null ? "" : PdfAccess.ReadText(PdfAccess.Get(document, info, k.Key)) ?? "");
    }

    private static ToolResult Properties(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        string? Value(string key) => i.Text(key).Trim() is { Length: > 0 } text ? text : null;
        var info = PdfAccess.Get(document, document.Trailer, "Info") as PdfDictionary;
        string? Old(string key) => info is null ? null : PdfAccess.ReadText(PdfAccess.Get(document, info, key));
        var editor = new PdfIncrementalPageEditor(document).SetMetadata(new PdfDocumentMetadata
        {
            Title = Value("título"), Author = Value("autor"), Subject = Value("asunto"), Keywords = Value("claves"),
            Creator = Old("Creator"), Producer = Old("Producer"), CreationDate = Old("CreationDate") is { } made ? OverlayService.ReadDate(made) : null, ModificationDate = DateTimeOffset.Now
        });
        if (i.Text("panel") is not "igual" and var panel) editor.SetPageMode(panel switch { "marcadores" => PdfPageMode.UseOutlines, "miniaturas" => PdfPageMode.UseThumbs, "completa" => PdfPageMode.FullScreen, _ => PdfPageMode.UseNone });
        if (i.Text("disposición") is not "igual" and var layout) editor.SetPageLayout(layout switch { "una" => PdfPageLayout.SinglePage, "dos" => PdfPageLayout.TwoColumnLeft, "libro" => PdfPageLayout.TwoColumnRight, _ => PdfPageLayout.OneColumn });
        if (i.On("nombre"))
        {
            if (Value("título") is null) throw new ToolError(T("para enseñar el título, antes hay que escribirlo."));
            editor.SetViewerPreferences(new PdfViewerPreferences { DisplayDocumentTitle = true });
        }
        return ToolResult.Of(editor.Build(), T("Propiedades cambiadas."));
    }
}

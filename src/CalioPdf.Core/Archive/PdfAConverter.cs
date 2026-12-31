using System.Globalization;
using System.Security;
using System.Text;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Filters;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Parsing;
using KillerPdf.Engine.Writing;
using SkiaSharp;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Archive;

public sealed record ArchiveOutcome(byte[] Document, int Part, int Fonts, IReadOnlyList<int> Pictures, bool Code, int Attachments)
{
    /// <summary>Anotaciones ocultas, o ficheros pegados que no se querían, que se han quitado.</summary>
    public int Hidden { get; init; }
    public int Shown { get; init; }
}

/// <summary>Convierte a PDF/A-2b (o 3b si lleva adjuntos): todo lo que hace falta para verlo igual dentro de muchos años va dentro, y lo que depende de otro
/// programa se quita. La página que no se pueda archivar tal cual pasa a ser una imagen con su texto detrás.</summary>
public sealed class PdfAConverter
{
    private static readonly HashSet<string> Banned = ["Launch", "Sound", "Movie", "ResetForm", "ImportData", "Hide", "SetOCGState", "Rendition", "Trans", "GoTo3DView", "JavaScript", "SetState", "NoOp"];

    private readonly PdfDocument _document;
    private readonly PdfIncrementalUpdateBuilder _update;
    private readonly Dictionary<int, PdfObject> _given = [];
    private readonly Queue<(PdfIndirectReference Reference, string Role, PdfDictionary? Around)> _waiting = new();
    private readonly HashSet<int> _seen = [];
    private readonly bool _attachments;
    private PdfObject? _cmyk;
    private bool _code;
    private string _extraXmp = "";

    private PdfAConverter(PdfDocument document, bool attachments) => (_document, _update, _attachments) = (document, new PdfIncrementalUpdateBuilder(document), attachments);

    public static ArchiveOutcome Convert(byte[] source, FontResolver fonts, string title, bool keepAttachments, CancellationToken cancel = default, Action<string>? progress = null, string extraXmp = "")
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        return new PdfAConverter(document, keepAttachments) { _extraXmp = extraXmp }.Run(source, fonts, title, cancel, progress);
    }

    private ArchiveOutcome Run(byte[] source, FontResolver fonts, string title, CancellationToken cancel, Action<string>? progress)
    {
        if (!_document.Trailer.TryGetValue(N("Root"), out PdfObject? top) || top is not PdfIndirectReference rootReference || Resolve(_document, top) is not PdfDictionary root) throw new FormatException(T("el documento no tiene catálogo."));
        IReadOnlyList<PageNode> pages = Pages(_document);
        var usage = new FontUsage(_document, cancel);
        for (int p = 0; p < pages.Count; p++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(T($"Mirando las fuentes: página {p + 1} de {pages.Count}"));
            usage.ReadPage(p, pages[p].Dictionary, pages[p].Resources);
        }

        // Primero las que ya se sabe que irán como imagen: sus fuentes no hacen falta.
        var embedder = new FontEmbedder(_document, fonts);
        var embedded = new HashSet<string>();
        var made = new Dictionary<int, PdfDictionary>();
        foreach (var (number, entry) in usage.Fonts.OrderBy(f => f.Key))
        {
            if (entry.Pages.All(usage.Hard.Contains) || FontEmbedder.HasProgram(_document, entry.Font)) continue;
            if (number > 0 && embedder.Embed(entry, _update) is { } whole) { made[number] = whole; embedded.Add(FontNames.Parse((Get(_document, entry.Font, "BaseFont") as PdfName)?.ValueAsLatin1() ?? $"{number}").WithoutSubset); }
            else usage.Hard.UnionWith(entry.Pages);
        }
        foreach (var (number, font) in made) _given[number] = font;

        int[] pictures = [.. usage.Hard.Order()];
        using (PdfiumDocument render = PdfiumDocument.Open(source))
            foreach (int p in pictures)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Invoke(T($"Pasando a imagen la página {p + 1}"));
                _given[pages[p].Reference.ObjectNumber] = Picture(render, pages[p], p);
            }

        progress?.Invoke(T("Escribiendo el PDF/A"));
        if (UsesCmyk(pages)) _cmyk = new PdfArray([N("ICCBased"), _update.AddObject(Deflate(ColorProfiles.Cmyk(), ("N", new PdfInteger(4)), ("Alternate", N("DeviceCMYK"))))]);
        var info = Get(_document, _document.Trailer, "Info") as PdfDictionary;
        var files = _attachments ? Attachments(root) : [];
        int part = files.Count > 0 ? 3 : 2;
        string? Read(string key) => info is null ? null : ReadText(Get(_document, info, key)) is { } t && t.Trim().Length > 0 ? t.Trim() : null;
        DateTimeOffset now = DateTimeOffset.Now, born = OverlayService.ReadDate(Read("CreationDate")) ?? now;
        string name = Read("Title") ?? title;
        PdfDictionary catalog = With(root, ("AA", null), ("OpenAction", root.TryGetValue(N("OpenAction"), out PdfObject? opening) && Allowed(opening) ? opening : null), ("Requirements", null), ("NeedsRendering", null), ("Version", null), ("Perms", null), ("Legal", null),
            ("Names", Names(root)), ("AF", files.Count > 0 ? new PdfArray(files) : null),
            ("Metadata", _update.AddObject(new PdfStream(Dict(("Type", N("Metadata")), ("Subtype", N("XML"))), Xmp(part, name, Read("Author"), Read("Subject"), Read("Keywords"), Read("Creator"), Read("Producer"), born, now, _extraXmp)))),
            ("OutputIntents", new PdfArray([_update.AddObject(Dict(("Type", N("OutputIntent")), ("S", N("GTS_PDFA1")), ("OutputConditionIdentifier", Text("sRGB IEC61966-2.1")), ("Info", Text("sRGB IEC61966-2.1")),
                ("DestOutputProfile", _update.AddObject(Deflate(ColorProfiles.Srgb(), ("N", new PdfInteger(3)), ("Alternate", N("DeviceRGB")))))))])));
        if (catalog.TryGetValue(N("OpenAction"), out _) is false && opening is not null) _code = true;
        if (Get(_document, root, "AcroForm") is PdfDictionary form)
        {
            if (Get(_document, form, "XFA") is not null) _code = true;
            catalog = With(catalog, ("AcroForm", With(form, ("XFA", null), ("NeedAppearances", null))));
        }
        if (Get(_document, root, "OCProperties") is PdfDictionary layers) catalog = With(catalog, ("OCProperties", Layers(layers)));
        _given[rootReference.ObjectNumber] = catalog;
        foreach (PageNode page in pages)
        {
            var facts = (PdfDictionary)_given.GetValueOrDefault(page.Reference.ObjectNumber, page.Dictionary);
            // Los recursos heredados se escriben en cada página.
            if (Get(_document, facts, "Resources") is null) facts = With(facts, ("Resources", page.Resources));
            // Lo que está oculto no se puede quedar oculto en un PDF/A: se quita, en vez de sacarlo a la vista. Y los ficheros pegados, si no se quieren.
            if (Get(_document, facts, "Annots") is PdfArray marks)
            {
                PdfObject[] stay = [.. marks.Where(a => Resolve(_document, a) is not PdfDictionary m || !Unwanted(m))];
                if (stay.Length < marks.Count) { _hidden += marks.Count - stay.Length; facts = With(facts, ("Annots", stay.Length == 0 ? null : new PdfArray(stay))); }
                // Las quitadas pueden seguir nombradas en otra parte (las etiquetas, una respuesta): se quedan en nada.
                foreach (PdfObject gone in marks.Except(stay)) if (gone is PdfIndirectReference dead) _given[dead.ObjectNumber] = PdfNull.Instance;
            }
            _given[page.Reference.ObjectNumber] = facts;
        }

        // Primero lo que tiene un papel claro: a una página se puede llegar también por un enlace, y entonces no se sabría qué es.
        void Start(PdfObject value, string role) { if (value is PdfIndirectReference reference && _seen.Add(reference.ObjectNumber)) _waiting.Enqueue((reference, role, null)); }
        var entered = new HashSet<int>();
        var lists = new HashSet<PdfArray>(ReferenceEqualityComparer.Instance);
        void Fields(PdfObject? list, int depth)
        {
            if (depth > 32 || list is null || Resolve(_document, list) is not PdfArray items || !lists.Add(items)) return;
            foreach (PdfObject item in items) { Start(item, "Fields"); if (item is PdfIndirectReference r && !entered.Add(r.ObjectNumber)) continue; if (Resolve(_document, item) is PdfDictionary field) Fields(Get(_document, field, "Kids"), depth + 1); }
        }
        Start(rootReference, "Catalog");
        foreach (PageNode page in pages) Start(page.Reference, "Page");
        foreach (PageNode page in pages) if (Get(_document, (PdfDictionary)_given[page.Reference.ObjectNumber], "Annots") is PdfArray annots) foreach (PdfObject annot in annots) Start(annot, "Annots");
        if (Get(_document, root, "AcroForm") is PdfDictionary fields) Fields(Get(_document, fields, "Fields"), 0);
        while (_waiting.TryDequeue(out var next))
        {
            cancel.ThrowIfCancellationRequested();
            bool given = _given.TryGetValue(next.Reference.ObjectNumber, out PdfObject? value);
            PdfObject old;
            if (given) old = value!;
            else
                try { old = _document.Resolve(next.Reference); }
                catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { continue; }
            PdfObject fixed_ = Fix(old, next.Role, next.Around);
            if (given || !ReferenceEquals(fixed_, old)) _update.ReplaceObject(next.Reference.ObjectNumber, fixed_);
        }
        _update.SetDocumentInformation(_update.AddObject(Info(name, Read("Author"), Read("Subject"), Read("Keywords"), Read("Creator"), Read("Producer"), born, now)));

        PdfDocument whole2 = TextEditService.OpenDocument(Identified(_update.Build()));
        byte[] result = PdfDocumentWriter.Write(whole2, new PdfDocumentWriteOptions
        {
            RemoveEncryption = true, PruneUnreachableObjects = true, ReplaceDanglingReferences = true, AllowSignatureInvalidation = true, UseObjectStreams = true, CompressStructuralStreams = true,
            CrossReferenceFormat = PdfCrossReferenceFormat.Stream, TargetVersion = whole2.Header.Version.Major == 1 ? KillerPdf.Engine.Syntax.PdfVersion.Pdf17 : null, PreserveDocumentIdentifiers = true
        });
        if (result.AsSpan().StartsWith("%PDF-2.0"u8) || result.AsSpan().StartsWith("%PDF-1."u8)) (result[5], result[7]) = ((byte)'1', (byte)'7');
        return new ArchiveOutcome(result, part, embedded.Count, pictures, _code, files.Count) { Hidden = _hidden, Shown = _shown };
    }

    /// <summary>El fichero con su identificador, que es obligatorio. Se escribe en la última tabla: lo que hay antes no se mueve de sitio.</summary>
    private static byte[] Identified(byte[] bytes)
    {
        if (TextEditService.OpenDocument(bytes).Trailer.ContainsKey(N("ID"))) return bytes;
        int mark = bytes.AsSpan().LastIndexOf("startxref"u8);
        if (mark < 0 || !int.TryParse(new string([.. Encoding.ASCII.GetString(bytes, mark + 9, Math.Min(24, bytes.Length - mark - 9)).SkipWhile(char.IsWhiteSpace).TakeWhile(char.IsDigit)]), out int table) || table >= mark) return bytes;
        int at = bytes.AsSpan(table).IndexOf("<<"u8);
        if (at < 0) return bytes;
        at += table + 2;
        string id = System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes).AsSpan(0, 16));
        return [.. bytes.AsSpan(0, at), .. Encoding.ASCII.GetBytes($"/ID [<{id}> <{id}>] "), .. bytes.AsSpan(at)];
    }

    // ───────────────────────── Recorrido ─────────────────────────

    private PdfObject Fix(PdfObject value, string role, PdfDictionary? around)
    {
        switch (value)
        {
            case PdfIndirectReference reference:
                if (_seen.Add(reference.ObjectNumber)) _waiting.Enqueue((reference, role, around));
                return value;
            case PdfArray list:
            {
                PdfObject[] items = [.. list.Select(i => Fix(i, role, around))];
                return items.Zip(list).All(p => ReferenceEquals(p.First, p.Second)) ? value : new PdfArray(items);
            }
            case PdfStream stream:
            {
                PdfDictionary facts = FixDictionary(stream.Dictionary, role, around);
                byte[]? plain = null;
                // LZW y el cifrado por partes no se admiten.
                if (Filters(stream.Dictionary) is { Length: > 0 } filters && filters.Any(f => f is "LZWDecode" or "LZW" or "Crypt") && !filters.Any(f => f is "DCTDecode" or "JPXDecode" or "CCITTFaxDecode" or "JBIG2Decode"))
                    try { plain = PdfStreamDecoder.Decode(stream).ToArray(); }
                    catch (Exception e) when (e is FormatException or NotSupportedException or InvalidOperationException) { }
                if (plain is not null)
                {
                    PdfStream packed = Deflate(plain);
                    return new PdfStream(With(facts, ("Filter", N("FlateDecode")), ("DecodeParms", null), ("DL", null), ("Length", null)), packed.EncodedData.Span);
                }
                return ReferenceEquals(facts, stream.Dictionary) ? value : new PdfStream(With(facts, ("Length", null)), stream.EncodedData.Span);
            }
            case PdfDictionary dictionary: return FixDictionary(dictionary, role, around);
            default: return value;
        }
    }

    private string[] Filters(PdfDictionary stream) => Get(_document, stream, "Filter") switch
    {
        PdfName one => [one.ValueAsLatin1()],
        PdfArray many => [.. many.Select(f => (Resolve(_document, f) as PdfName)?.ValueAsLatin1() ?? "")],
        _ => []
    };

    private PdfDictionary FixDictionary(PdfDictionary source, string role, PdfDictionary? around)
    {
        PdfDictionary d = source;
        string Type(string key) => (Get(_document, d, key) as PdfName)?.ValueAsLatin1() ?? "";
        string subtype = Type("Subtype");
        void Drop(params string[] keys) { if (keys.Any(k => d.ContainsKey(N(k)))) d = With(d, [.. keys.Select(k => (k, (PdfObject?)null))]); }

        // Una acción prohibida se quita esté donde esté: a un objeto se puede llegar antes por otro camino, y entonces no se sabe qué es.
        if (role is not ("Fields" or "Annots") && d.TryGetValue(N("A"), out PdfObject? act) && Resolve(_document, act) is PdfDictionary doing && Get(_document, doing, "S") is PdfName && !Allowed(act)) { _code = true; Drop("A"); }
        if (role is not ("Fields" or "Annots") && Get(_document, d, "AA") is PdfDictionary) { _code = true; Drop("AA"); }
        if (Type("S") is "JavaScript" or "Rendition") { _code = true; Drop("JS"); }
        if (!_attachments && role != "Catalog") Drop("AF");
        // El fichero pegado se va aunque se llegue a él por otro camino, como la ventana de su nota.
        if (!_attachments && d.ContainsKey(N("EF"))) Drop("EF", "RF");
        // Lo que viene detrás de una acción, igual: tampoco importa por dónde se haya llegado.
        if (role is not ("Next" or "Action") && d.ContainsKey(N("S")) && d.TryGetValue(N("Next"), out PdfObject? after)) d = With(d, ("Next", OnlyAllowed(after)));
        switch (role)
        {
            case "Page": Drop("AA", "PresSteps", "Trans", "Dur"); break;
            case "Annots": d = Annotation(d, subtype); break;
            case "Fields": if (d.ContainsKey(N("AA"))) { _code = true; Drop("AA"); } if (d.ContainsKey(N("A"))) { _code = true; Drop("A"); } break;
            case "Outline": Drop("AA"); if (d.TryGetValue(N("A"), out PdfObject? go) && !Allowed(go)) { _code = true; Drop("A"); } break;
            case "Next" or "Action": if (d.TryGetValue(N("Next"), out PdfObject? then)) d = With(d, ("Next", OnlyAllowed(then))); break;
            case "GraphicsState":
                Drop("TR", "HTP", "HT");
                if (d.ContainsKey(N("TR2")) && Type("TR2") != "Default") Drop("TR2");
                if (_cmyk is not null && Number(Get(_document, d, "OPM")) != 0) d = With(d, ("OPM", new PdfInteger(0)));
                break;
            case "Resources":
                if (_cmyk is not null)
                {
                    var spaces = Get(_document, d, "ColorSpace") as PdfDictionary ?? Dict();
                    if (!spaces.ContainsKey(N("DefaultCMYK"))) d = With(d, ("ColorSpace", With(spaces, ("DefaultCMYK", _cmyk))));
                }
                break;
            case "FontDescriptor": Drop("CIDSet", "CharSet"); break;
            case "DescendantFonts" when subtype == "CIDFontType2" && !d.ContainsKey(N("CIDToGIDMap")): d = With(d, ("CIDToGIDMap", N("Identity"))); break;
        }
        // Los datos sueltos de una imagen o de una página usan esquemas que la norma no conoce.
        if (role != "Catalog") Drop("Metadata");
        if (subtype == "Image") { Drop("Alternates", "OPI"); if (Get(_document, d, "Interpolate") is PdfBoolean { Value: true }) Drop("Interpolate"); }
        else if (subtype == "Form" || role == "XObject")
        {
            Drop("OPI", "PS", "Ref", "Subtype2");
            if (subtype == "Form" && around is not null && Get(_document, d, "Resources") is null) d = With(d, ("Resources", around));
        }

        Dictionary<PdfName, PdfObject>? changed = null;
        foreach (var pair in d)
        {
            string key = pair.Key.ValueAsLatin1();
            string next = role is "ExtGState" ? "GraphicsState" : role is "XObject*" ? "XObject" : key switch
            {
                "Kids" when role is "Pages" => "Pages", "Pages" => "Pages", "Annots" => "Annots", "Popup" or "Parent" when role is "Annots" => key == "Popup" ? "Annots" : "Fields", "IRT" => "Annots",
                "Fields" => "Fields", "Kids" when role is "Fields" or "Annots" => "Fields", "Outlines" => "Outline", "First" or "Last" or "Next" or "Prev" when role is "Outline" => "Outline", "A" or "OpenAction" when role is "Outline" or "Annots" or "Catalog" => "Action", "Next" when role is "Action" => "Action",
                "Resources" or "DR" => "Resources", "ExtGState" when role is "Resources" => "ExtGState", "XObject" when role is "Resources" => "XObject*", "FontDescriptor" => "FontDescriptor", "DescendantFonts" => "DescendantFonts", _ => ""
            };
            // Un nodo del árbol de páginas es página si no tiene hijas.
            if (next == "Pages" && pair.Value is PdfIndirectReference leaf && Resolve(_document, leaf) is PdfDictionary node && Get(_document, node, "Kids") is null) next = "Page";
            PdfObject fixed_;
            if (key == "Kids" && role == "Pages" && Resolve(_document, pair.Value) is PdfArray kids)
                fixed_ = new PdfArray(kids.Select(k => Fix(k, k is PdfIndirectReference r && Resolve(_document, r) is PdfDictionary n && Get(_document, n, "Kids") is null ? "Page" : "Pages", null)));
            else if (key == "P" && role == "Annots" || key == "Parent" && role is "Page" or "Pages") fixed_ = pair.Value is PdfIndirectReference ? pair.Value : Fix(pair.Value, "", null);
            else fixed_ = Fix(pair.Value, next, next == "XObject*" ? Bare(d) : role == "XObject*" ? around : null);
            if (!ReferenceEquals(fixed_, pair.Value)) (changed ??= [])[pair.Key] = fixed_;
        }
        if (changed is null) return d;
        var entries = d.ToDictionary(p => p.Key, p => p.Value);
        foreach (var (key, value) in changed) entries[key] = value;
        return new PdfDictionary(entries);
    }

    /// <summary>Los recursos que hereda un grupo que no trae los suyos.</summary>
    private static PdfDictionary Bare(PdfDictionary resources) => resources;

    /// <summary>Lo que viene detrás de una acción puede ser otra o una lista: se quedan solo las que admite la norma.</summary>
    private PdfObject? OnlyAllowed(PdfObject next)
    {
        if (Resolve(_document, next) is not PdfArray list) { if (Allowed(next)) return next; _code = true; return null; }
        PdfObject[] good = [.. list.Where(a => Resolve(_document, a) is PdfDictionary && Allowed(a))];
        if (good.Length == list.Count) return next;
        _code = true;
        return good.Length == 0 ? null : new PdfArray(good);
    }

    private bool Allowed(PdfObject action)
    {
        if (Resolve(_document, action) is not PdfDictionary facts) return true;
        string kind = (Get(_document, facts, "S") as PdfName)?.ValueAsLatin1() ?? "";
        return !Banned.Contains(kind) && (kind != "Named" || Get(_document, facts, "N") is PdfName n && n.ValueAsLatin1() is "NextPage" or "PrevPage" or "FirstPage" or "LastPage");
    }

    /// <summary>Cuántas anotaciones se han quitado por estar ocultas o ser adjuntos que no se quieren.</summary>
    private int _hidden;
    /// <summary>Casillas que estaban ocultas y que ahora se ven, porque la norma no admite nada oculto.</summary>
    private int _shown;

    private bool Unwanted(PdfDictionary annotation)
    {
        string subtype = (Get(_document, annotation, "Subtype") as PdfName)?.ValueAsLatin1() ?? "";
        if (!_attachments && subtype == "FileAttachment") return true;
        // La ventana de una nota que se quita, con ella.
        if (subtype == "Popup") return Get(_document, annotation, "Parent") is PdfDictionary owner && (Get(_document, owner, "Subtype") as PdfName)?.ValueAsLatin1() != "Popup" && Unwanted(owner);
        return subtype is not ("Popup" or "Widget" or "Link") && ((int)Number(Get(_document, annotation, "F")) & (2 | 32)) != 0;
    }

    private PdfDictionary Annotation(PdfDictionary d, string subtype)
    {
        if (d.ContainsKey(N("AA"))) { _code = true; d = With(d, ("AA", null)); }
        if (d.TryGetValue(N("A"), out PdfObject? action) && (subtype == "Widget" || !Allowed(action))) { _code = true; d = With(d, ("A", null)); }
        if (subtype == "Popup") return d;
        // Se ve y se imprime: nada de anotaciones ocultas.
        int flags = (int)Number(Get(_document, d, "F"));
        int wanted = flags & ~(1 | 2 | 32 | 256) | 4;
        if (subtype == "Text") wanted |= 8 | 16;
        if (subtype == "Widget" && (flags & (2 | 32)) != 0) _shown++;
        if (wanted != flags || !d.ContainsKey(N("F"))) d = With(d, ("F", new PdfInteger(wanted)));
        if (Get(_document, d, "AP") is PdfDictionary look && look.TryGetValue(N("N"), out PdfObject? normal))
        {
            bool button = subtype == "Widget" && FieldType(d) == "Btn";
            PdfObject shown = normal;
            // Una casilla lleva un dibujo por estado; lo demás, uno solo.
            if (button && Resolve(_document, normal) is PdfStream) { shown = Dict(("Off", normal)); d = With(d, ("AS", N("Off"))); }
            else if (!button && Resolve(_document, normal) is PdfDictionary states) shown = Get(_document, d, "AS") is PdfName state && states.TryGetValue(state, out PdfObject? one) ? one : states.Select(s => s.Value).FirstOrDefault() ?? normal;
            if (look.Count() > 1 || !ReferenceEquals(shown, normal)) d = With(d, ("AP", Dict(("N", shown))));
        }
        else if (subtype != "Link" && NumberArray(_document, Get(_document, d, "Rect")) is { Length: 4 } box && box[0] != box[2] && box[1] != box[3])
        {
            PdfIndirectReference empty = _update.AddObject(Deflate(Array.Empty<byte>(), ("Type", N("XObject")), ("Subtype", N("Form")), ("BBox", Numbers(0, 0, Math.Abs(box[2] - box[0]), Math.Abs(box[3] - box[1]))), ("Resources", Dict())));
            _seen.Add(empty.ObjectNumber);
            d = subtype == "Widget" && FieldType(d) == "Btn" ? With(d, ("AP", Dict(("N", Dict(("Off", empty))))), ("AS", N("Off"))) : With(d, ("AP", Dict(("N", empty))));
        }
        return d;
    }

    private string FieldType(PdfDictionary field)
    {
        for (int depth = 0; depth < 16; depth++)
        {
            if (Get(_document, field, "FT") is PdfName type) return type.ValueAsLatin1();
            if (Get(_document, field, "Parent") is not PdfDictionary parent) break;
            field = parent;
        }
        return "";
    }

    // ───────────────────────── Catálogo ─────────────────────────

    private PdfObject? Names(PdfDictionary root)
    {
        if (Get(_document, root, "Names") is not PdfDictionary names) return null;
        if (names.ContainsKey(N("JavaScript"))) _code = true;
        return With(names, ("JavaScript", null), ("Renditions", null), ("AlternatePresentations", null), ("EmbeddedFiles", _attachments && names.TryGetValue(N("EmbeddedFiles"), out PdfObject? files) ? files : null));
    }

    /// <summary>Los adjuntos, cada uno con lo que pide la parte 3: nombre, tipo y qué relación tiene con el documento.</summary>
    private List<PdfObject> Attachments(PdfDictionary root)
    {
        var found = new List<PdfObject>();
        var seen = new HashSet<int>();
        void Take(PdfObject? value)
        {
            if (value is not PdfIndirectReference reference || !seen.Add(reference.ObjectNumber) || Resolve(_document, reference) is not PdfDictionary file || Get(_document, file, "EF") is not PdfDictionary inside) return;
            string name = ReadText(Get(_document, file, "UF")) ?? ReadText(Get(_document, file, "F")) ?? "adjunto";
            _given[reference.ObjectNumber] = With(file, ("Type", N("Filespec")), ("F", Text(name)), ("UF", Text(name)), ("AFRelationship", Get(_document, file, "AFRelationship") ?? N(name == "factur-x.xml" ? "Alternative" : "Unspecified")));
            foreach (var entry in inside)
                if (entry.Value is PdfIndirectReference data && Resolve(_document, data) is PdfStream stream)
                    _given[data.ObjectNumber] = new PdfStream(With(stream.Dictionary, ("Type", N("EmbeddedFile")), ("Subtype", N(Mime(name))), ("Length", null), ("Params", With(Get(_document, stream.Dictionary, "Params") as PdfDictionary ?? Dict(),
                        ("ModDate", Get(_document, stream.Dictionary, "Params") is PdfDictionary old && Get(_document, old, "ModDate") is { } when_ ? when_ : Date(DateTimeOffset.Now))))), stream.EncodedData.Span);
            found.Add(reference);
        }
        var walked = new HashSet<PdfDictionary>();
        void Walk(PdfDictionary node, int depth)
        {
            if (depth > 32 || !walked.Add(node)) return;
            if (Get(_document, node, "Names") is PdfArray pairs) for (int i = 1; i < pairs.Count; i += 2) Take(pairs[i]);
            if (Get(_document, node, "Kids") is PdfArray kids) foreach (PdfObject kid in kids) if (Resolve(_document, kid) is PdfDictionary child) Walk(child, depth + 1);
        }
        if (Get(_document, root, "Names") is PdfDictionary names && Get(_document, names, "EmbeddedFiles") is PdfDictionary tree) Walk(tree, 0);
        foreach (PageNode page in Pages(_document))
            if (Get(_document, page.Dictionary, "Annots") is PdfArray annots)
                foreach (PdfObject a in annots) if (Resolve(_document, a) is PdfDictionary annot && annot.TryGetValue(N("FS"), out PdfObject? file)) Take(file);
        return found;
    }

    private static string Mime(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf", ".xml" => "text/xml", ".txt" => "text/plain", ".csv" => "text/csv", ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".html" or ".htm" => "text/html", ".zip" => "application/zip",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", _ => "application/octet-stream"
    };

    private PdfDictionary Layers(PdfDictionary layers)
    {
        // Sin repetidos y con un tope: cada configuración guarda la lista entera de capas.
        PdfObject[] all = Get(_document, layers, "OCGs") is PdfArray groups ? [.. groups.DistinctBy(g => g is PdfIndirectReference r ? (object)r.ObjectNumber : g).Take(20_000)] : [];
        PdfDictionary Named(PdfDictionary config, string name)
        {
            config = With(config, ("AS", null), ("Name", ReadText(Get(_document, config, "Name")) is { Length: > 0 } ? Get(_document, config, "Name") : Text(name)));
            // Si hay un orden, tiene que nombrarlas todas.
            if (Get(_document, config, "Order") is PdfArray order)
            {
                var listed = new HashSet<int>();
                var entered = new HashSet<PdfArray>();
                void Collect(PdfArray list) { Limits.Deep(); if (entered.Add(list) && entered.Count < 10_000) foreach (PdfObject item in list) { if (item is PdfIndirectReference r) listed.Add(r.ObjectNumber); if (Resolve(_document, item) is PdfArray inner) Collect(inner); } }
                Collect(order);
                PdfObject[] missing = [.. all.Where(g => g is PdfIndirectReference r && !listed.Contains(r.ObjectNumber))];
                if (missing.Length > 0) config = With(config, ("Order", new PdfArray([.. order, .. missing])));
            }
            return config;
        }
        PdfDictionary result = With(layers, ("D", Named(Get(_document, layers, "D") as PdfDictionary ?? Dict(), "Capas")));
        if (Get(_document, layers, "Configs") is PdfArray configs) result = With(result, ("Configs", new PdfArray(configs.DistinctBy(c => c is PdfIndirectReference r ? (object)r.ObjectNumber : c).Take(100).Select((c, n) => Resolve(_document, c) is PdfDictionary one ? Named(one, $"Capas {n + 2}") : c))));
        return result;
    }

    private bool UsesCmyk(IReadOnlyList<PageNode> pages)
    {
        var reader = new PdfPageContentReader(_document);
        for (int p = 0; p < pages.Count; p++)
            if (!(_given.ContainsKey(pages[p].Reference.ObjectNumber)) && reader.ReadInstructions(p).Any(i => i.Operator is "k" or "K")) return true;
        var seen = new HashSet<int>();
        var waiting = new Stack<PdfObject>(pages.Select(p => (PdfObject)p.Reference));
        while (waiting.TryPop(out PdfObject? item))
        {
            if (item is PdfIndirectReference reference)
            {
                if (!seen.Add(reference.ObjectNumber)) continue;
                try { item = _given.GetValueOrDefault(reference.ObjectNumber) ?? _document.Resolve(reference); }
                catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { continue; }
            }
            if (item is PdfName name && name.ValueAsLatin1() == "DeviceCMYK") return true;
            if (item is PdfArray list) { foreach (PdfObject child in list) waiting.Push(child); continue; }
            PdfDictionary? facts = item is PdfStream s ? s.Dictionary : item as PdfDictionary;
            if (facts is null) continue;
            if (item is PdfStream form && (facts.ContainsKey(N("BBox")) || Get(_document, facts, "Subtype") is PdfName kind && kind.ValueAsLatin1() == "Form"))
                try { if (PdfContentStreamReader.Read(PdfStreamDecoder.Decode(form)).Any(i => i.Operator is "k" or "K")) return true; }
                catch (Exception e) when (e is FormatException or NotSupportedException or InvalidOperationException) { }
            foreach (var pair in facts) if (pair.Key.ValueAsLatin1() is not ("Parent" or "P" or "StructParent")) waiting.Push(pair.Value);
        }
        return false;
    }

    // ───────────────────────── Página como imagen ─────────────────────────

    private PdfDictionary Picture(PdfiumDocument render, PageNode page, int index)
    {
        PageGeometry g = render.GetGeometry(index);
        var (w, h) = g.Displayed;
        double scale = Math.Min(200 / 72.0, Math.Sqrt(24e6 / (w * h)));
        PageBitmap shot = render.Render(index, scale, annotations: false);
        using SKBitmap bitmap = Raster.ToBitmap(shot);
        PdfIndirectReference image = _update.AddObject(new PdfStream(Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", new PdfInteger(shot.Width)), ("Height", new PdfInteger(shot.Height)), ("BitsPerComponent", new PdfInteger(8)),
            ("ColorSpace", N("DeviceRGB")), ("Filter", N("DCTDecode"))), Raster.Encode(bitmap, true, 88)));
        // El texto se queda, sin pintarse, para poder buscarlo y copiarlo.
        var content = new List<PdfContentInstruction>();
        foreach (PdfContentInstruction ins in new PdfPageContentReader(_document).ReadInstructions(index))
        {
            if (ins.Operator is not ("BT" or "ET" or "Tf" or "Td" or "TD" or "Tm" or "T*" or "Tc" or "Tw" or "Tz" or "TL" or "Ts" or "Tj" or "TJ" or "'" or "\"" or "q" or "Q" or "cm" or "BMC" or "BDC" or "EMC")) continue;
            content.Add(ins);
            if (ins.Operator == "BT") content.Add(new PdfContentInstruction("Tr", 0, [new PdfInteger(3)]));
        }
        Affine m = new Affine(w, 0, 0, h, 0, 0).Then(PageMarks.Upright(g.Width, g.Height, g.Rotation * 90).Inverse()).Then(Affine.Translate(g.CropLeft, g.CropBottom));
        content.AddRange([new("q", 0, []), new("cm", 0, [R(m.A), R(m.B), R(m.C), R(m.D), R(m.E), R(m.F)]), new("Do", 0, [N("EPpagina")]), new("Q", 0, [])]);
        var kept = new List<(string, PdfObject)> { ("XObject", Dict(("EPpagina", image))) };
        if (Get(_document, page.Resources, "Font") is { } fonts) kept.Add(("Font", fonts));
        if (Get(_document, page.Resources, "Properties") is { } properties) kept.Add(("Properties", properties));
        return With(page.Dictionary, ("Contents", _update.AddObject(Deflate(PdfContentStreamWriter.Write(content)))), ("Resources", Dict([.. kept])), ("Group", null));
    }

    // ───────────────────────── Datos del documento ─────────────────────────

    private static PdfString Date(DateTimeOffset d) => new(Encoding.ASCII.GetBytes("D:" + d.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + (d.Offset < TimeSpan.Zero ? "-" : "+") + d.Offset.ToString("hh\\'mm\\'", CultureInfo.InvariantCulture)), PdfStringForm.Literal);

    private static PdfDictionary Info(string title, string? author, string? subject, string? keywords, string? creator, string? producer, DateTimeOffset born, DateTimeOffset now) =>
        Dict([.. new (string, string?)[] { ("Title", title), ("Author", author), ("Subject", subject), ("Keywords", keywords), ("Creator", creator), ("Producer", producer) }.Where(p => p.Item2 is not null).Select(p => (p.Item1, (PdfObject)Text(p.Item2!))),
            ("CreationDate", Date(born)), ("ModDate", Date(now))]);

    private static byte[] Xmp(int part, string title, string? author, string? subject, string? keywords, string? creator, string? producer, DateTimeOffset born, DateTimeOffset now, string extra)
    {
        static string E(string text) => SecurityElement.Escape(new string([.. text.Where(c => c >= ' ' && c is not ('\uFFFE' or '\uFFFF'))])) ?? "";
        static string D(DateTimeOffset d) => d.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        var x = new StringBuilder("<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n"
            + "<rdf:Description rdf:about=\"\" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmlns:pdf=\"http://ns.adobe.com/pdf/1.3/\">\n");
        x.Append(CultureInfo.InvariantCulture, $"<pdfaid:part>{part}</pdfaid:part>\n<pdfaid:conformance>B</pdfaid:conformance>\n<dc:format>application/pdf</dc:format>\n<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">{E(title)}</rdf:li></rdf:Alt></dc:title>\n");
        if (author is not null) x.Append($"<dc:creator><rdf:Seq><rdf:li>{E(author)}</rdf:li></rdf:Seq></dc:creator>\n");
        if (subject is not null) x.Append($"<dc:description><rdf:Alt><rdf:li xml:lang=\"x-default\">{E(subject)}</rdf:li></rdf:Alt></dc:description>\n");
        if (keywords is not null) x.Append($"<pdf:Keywords>{E(keywords)}</pdf:Keywords>\n");
        if (producer is not null) x.Append($"<pdf:Producer>{E(producer)}</pdf:Producer>\n");
        if (creator is not null) x.Append($"<xmp:CreatorTool>{E(creator)}</xmp:CreatorTool>\n");
        x.Append($"<xmp:CreateDate>{D(born)}</xmp:CreateDate>\n<xmp:ModifyDate>{D(now)}</xmp:ModifyDate>\n<xmp:MetadataDate>{D(now)}</xmp:MetadataDate>\n</rdf:Description>\n{extra}</rdf:RDF>\n</x:xmpmeta>\n<?xpacket end=\"w\"?>");
        return new UTF8Encoding(false).GetBytes(x.ToString());
    }
}

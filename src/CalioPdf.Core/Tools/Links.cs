using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Tools;

/// <summary>Cómo se ve un enlace: sin nada, con un recuadro o subrayado.</summary>
public enum LinkFrame { None, Box, Line }

public sealed record LinkLook(LinkFrame Frame = LinkFrame.None, string Color = "#1473E6", double Width = 1);

/// <summary>Adónde lleva: a una dirección, a una página de este documento o a otro fichero (en un PDF, a una de sus páginas). Las páginas, desde cero.</summary>
public sealed record LinkGoal(string? Address = null, int? Page = null, string? File = null, int? FilePage = null);

/// <summary>Por qué no se abre el fichero de un enlace.</summary>
public enum LinkRefusal { None, Network, Kind, Nowhere, Missing }

/// <summary>Enlaces a otros ficheros y el aspecto de todos. Lo que dice un enlace lo puede haber escrito cualquiera: aquí se decide qué se puede abrir.</summary>
public static class Links
{
    /// <summary>Con esto delante va, en <see cref="PdfLinkInfo.Uri"/>, el fichero al que lleva un enlace.</summary>
    public const string FilePrefix = "fichero:";

    // Documentos que se miran. Nada que se ejecute, ni páginas web del disco: su programa correría con los permisos del usuario.
    private static readonly HashSet<string> Openable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".docx", ".doc", ".xlsx", ".xls", ".pptx", ".ppt", ".odt", ".ods", ".odp", ".rtf", ".txt", ".csv", ".md", ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".dwg", ".dxf"
    };

    public static IReadOnlyCollection<string> Kinds => Openable;

    /// <summary>Los enlaces de una página, con los que llevan a otro fichero, que el motor no cuenta.</summary>
    public static IReadOnlyList<PdfLinkInfo> Read(PdfDocument document, PdfLinkReader reader, int page)
    {
        IReadOnlyList<PdfLinkInfo> links = reader.ReadPage(page);
        if (At(document, page, 0).Notes is not { } notes) return links;
        var known = links.Where(l => l.Uri is not null || l.DestinationPageIndex is not null).Select(l => l.AnnotationIndex).ToHashSet();
        var found = new List<PdfLinkInfo>();
        for (int n = 0; n < notes.Count; n++)
        {
            if (known.Contains(n) || Resolve(document, notes[n]) is not PdfDictionary link || (Get(document, link, "Subtype") as PdfName)?.ValueAsLatin1() != "Link") continue;
            if (FileOf(document, link) is not { File: { } file } to || NumberArray(document, Get(document, link, "Rect")) is not { Length: 4 } r) continue;
            found.Add(new PdfLinkInfo
            {
                PageIndex = page, AnnotationIndex = n, Uri = FilePrefix + file + (to.FilePage is { } at ? $"#page={at + 1}" : ""),
                Left = Math.Min(r[0], r[2]), Bottom = Math.Min(r[1], r[3]), Right = Math.Max(r[0], r[2]), Top = Math.Max(r[1], r[3])
            });
        }
        return found.Count == 0 ? links : [.. links.Where(l => known.Contains(l.AnnotationIndex)), .. found];
    }

    /// <summary>El fichero y la página de un enlace leído con <see cref="Read"/>; null si no es de esos.</summary>
    public static (string File, int? Page)? FileOf(string? uri)
    {
        if (uri is null || !uri.StartsWith(FilePrefix, StringComparison.Ordinal)) return null;
        string rest = uri[FilePrefix.Length..];
        int mark = rest.LastIndexOf("#page=", StringComparison.Ordinal);
        return mark >= 0 && int.TryParse(rest.AsSpan(mark + 6), out int page) ? (rest[..mark], Math.Max(1, page) - 1) : (rest, null);
    }

    private static LinkGoal? FileOf(PdfDocument document, PdfDictionary? link)
    {
        if (link is null || Get(document, link, "A") is not PdfDictionary action || (Get(document, action, "S") as PdfName)?.ValueAsLatin1() is not ("GoToR" or "Launch")) return null;
        PdfObject? spec = Get(document, action, "F") ?? (Get(document, action, "Win") is PdfDictionary win ? Get(document, win, "F") : null);
        string? file = spec is PdfDictionary d ? ReadText(Get(document, d, "UF")) ?? ReadText(Get(document, d, "F")) : ReadText(spec);
        int? page = Get(document, action, "D") is PdfArray { Count: > 0 } to && Resolve(document, to[0]) is PdfInteger n && n.Value is >= 0 and < 1_000_000 ? (int)n.Value : null;
        return string.IsNullOrWhiteSpace(file) || file.Length > 1000 || file.Any(char.IsControl) ? null : new LinkGoal(File: file.Trim(), FilePage: page);
    }

    /// <summary>La ruta de verdad de un enlace, contada desde la carpeta del documento. Una carpeta de otro equipo de la red nunca se abre: bastaría con mirarla para
    /// mandarle a ese equipo la contraseña de Windows. Solo vale la misma en la que está el propio documento.</summary>
    public static (string Path, LinkRefusal Why) Locate(string file, string? document, bool windows)
    {
        string plain = file.Replace('\\', '/');
        // Así se escribe en un PDF la unidad de Windows: «/C/carpeta/fichero».
        if (windows && plain.Length > 3 && plain[0] == '/' && char.IsAsciiLetter(plain[1]) && plain[2] == '/') plain = $"{plain[1]}:{plain[2..]}";
        bool drive = windows && plain.Length > 2 && char.IsAsciiLetter(plain[0]) && plain[1] == ':' && plain[2] == '/';
        if (plain.StartsWith("//", StringComparison.Ordinal)) return ("", LinkRefusal.Network);
        // Dos puntos en otro sitio: una dirección, un dispositivo o un flujo escondido de un fichero.
        if (plain.IndexOf(':', drive ? 2 : 0) >= 0) return ("", LinkRefusal.Kind);
        if (!Openable.Contains(Path.GetExtension(plain.TrimEnd(' ', '.')))) return ("", LinkRefusal.Kind);
        bool whole = drive || plain[0] == '/';
        if (!whole && document is null) return ("", LinkRefusal.Nowhere);
        string folder = whole ? "" : document!.Replace('\\', '/');
        string root = "";
        if (!whole)
        {
            folder = folder[..Math.Max(0, folder.LastIndexOf('/'))];
            // «//equipo/carpeta» es la raíz: de ahí no se sale subiendo.
            if (folder.StartsWith("//", StringComparison.Ordinal)) { string[] top = folder[2..].Split('/'); root = "//" + string.Join('/', top.Take(2)); folder = string.Join('/', top.Skip(2)); }
            else if (folder.Length > 1 && folder[1] == ':') (root, folder) = (folder[..2], folder[2..]);
            plain = folder + "/" + plain;
        }
        else if (drive) (root, plain) = (plain[..2], plain[2..]);
        var steps = new List<string>();
        foreach (string step in plain.Split('/'))
            if (step == "..") { if (steps.Count > 0) steps.RemoveAt(steps.Count - 1); }
            else if (step.Length > 0 && step != ".") steps.Add(step);
        string path = root + "/" + string.Join('/', steps);
        return (windows ? path.Replace('/', '\\') : path, LinkRefusal.None);
    }

    /// <summary>La ruta que se guarda en el enlace: desde la carpeta del documento, para que siga valiendo si se mueven juntos. En otra unidad, la entera.</summary>
    public static string Relative(string file, string document)
    {
        string path = Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(document))!, file).Replace('\\', '/');
        return path.Length > 1 && path[1] == ':' ? $"/{path[0]}{path[2..]}" : path;
    }

    private static (PageNode Node, PdfArray? Notes, PdfDictionary? Link) At(PdfDocument document, int page, int index)
    {
        PageNode node = Pages(document)[page];
        var notes = Get(document, node.Dictionary, "Annots") as PdfArray;
        return (node, notes, notes is not null && index >= 0 && index < notes.Count ? Resolve(document, notes[index]) as PdfDictionary : null);
    }

    public static LinkLook LookOf(PdfDocument document, int page, int index)
    {
        if (At(document, page, index).Link is not { } link) return new LinkLook();
        var style = Get(document, link, "BS") as PdfDictionary;
        double width = style is not null && NumberArray(document, new PdfArray([Get(document, style, "W") ?? new PdfInteger(1)])) is [var w] ? w
            : NumberArray(document, Get(document, link, "Border") is PdfArray { Count: >= 3 } border ? new PdfArray(border.Take(3)) : null) is [_, _, var edge] ? edge : 1;
        double[]? ink = NumberArray(document, Get(document, link, "C"));
        string color = ink switch
        {
            [var g] => Hex(g, g, g), [var r, var g, var b] => Hex(r, g, b), [var c, var m, var y, var k] => Hex((1 - c) * (1 - k), (1 - m) * (1 - k), (1 - y) * (1 - k)), _ => "#000000"
        };
        bool line = style is not null && (Get(document, style, "S") as PdfName)?.ValueAsLatin1() == "U";
        return width > 0 && ink is not { Length: 0 } ? new LinkLook(line ? LinkFrame.Line : LinkFrame.Box, color, Math.Min(width, 40)) : new LinkLook();
        static string Hex(double r, double g, double b) => $"#{Byte(r):X2}{Byte(g):X2}{Byte(b):X2}";
        static int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
    }

    /// <summary>El mismo enlace, con otro destino y otro aspecto. Se cambia en su sitio: quitarlo y ponerlo otra vez perdería su lugar en un documento accesible.</summary>
    /// <param name="goal">Null: sigue llevando adonde llevaba, tal como estaba escrito.</param>
    public static byte[] Change(byte[] source, int page, int index, LinkGoal? goal, LinkLook? look = null)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        var (node, notes, link) = At(document, page, index);
        if (notes is null || link is null || (Get(document, link, "Subtype") as PdfName)?.ValueAsLatin1() != "Link") throw new NotSupportedException(T("ese enlace ya no está."));
        PdfObject? action = goal switch
        {
            { Address: { } address } => Dict(("Type", N("Action")), ("S", N("URI")), ("URI", Text(address))),
            { File: { } file } when file.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) => Dict(("Type", N("Action")), ("S", N("GoToR")), ("F", Spec(file)),
                ("D", new PdfArray([new PdfInteger(goal!.FilePage ?? 0), N("Fit")])), ("NewWindow", new PdfBoolean(true))),
            { File: { } file } => Dict(("Type", N("Action")), ("S", N("Launch")), ("F", Spec(file)), ("NewWindow", new PdfBoolean(true))),
            _ => null
        };
        PdfObject? jump = goal?.Page is { } to ? new PdfArray([Pages(document)[to].Reference, N("Fit")]) : null;
        var update = new PdfIncrementalUpdateBuilder(document);
        string said = goal?.Address ?? (goal?.File is { } f ? T($"Abrir el fichero {f}") : T($"Ir a la página {goal?.Page + 1}"));
        PdfDictionary changed = goal is null ? link : With(link, ("A", action), ("Dest", jump), ("PA", null), ("Contents", Text(said)));
        if (look is not null) changed = With(changed, Dressed(document, update, link, look));
        if (notes[index] is PdfIndirectReference own) update.ReplaceObject(own.ObjectNumber, changed);
        else update.ReplaceObject(node.Reference.ObjectNumber, With(node.Dictionary, ("Annots", new PdfArray(notes.Select((n, i) => i == index ? changed : n)))));
        return update.Build();
    }

    private static PdfDictionary Spec(string file) => Dict(("Type", N("Filespec")), ("F", Text(file)), ("UF", Text(file)));

    /// <summary>El marco va como lo dice la norma y, además, dibujado: muchos programas solo enseñan lo dibujado.</summary>
    private static (string, PdfObject?)[] Dressed(PdfDocument document, PdfIncrementalUpdateBuilder update, PdfDictionary link, LinkLook look)
    {
        if (look.Frame == LinkFrame.None || NumberArray(document, Get(document, link, "Rect")) is not { Length: 4 } r)
            return [("Border", Numbers(0, 0, 0)), ("BS", null), ("C", null), ("AP", null)];
        double w = Math.Abs(r[2] - r[0]), h = Math.Abs(r[3] - r[1]), line = Math.Clamp(look.Width, 0.25, Math.Max(0.25, Math.Min(w, h) / 2));
        PdfRgbColor ink = OverlayService.Rgb(look.Color);
        var c = new PdfContentStreamBuilder().SetStrokeRgb(ink.Red, ink.Green, ink.Blue).SetLineWidth(line);
        if (look.Frame == LinkFrame.Box) c.Rectangle(line / 2, line / 2, w - line, h - line).Stroke();
        else c.MoveTo(0, line / 2).LineTo(w, line / 2).Stroke();
        PdfIndirectReference drawn = update.AddObject(new PdfStream(Dict(("Type", N("XObject")), ("Subtype", N("Form")), ("BBox", Numbers(0, 0, w, h))), c.Build()));
        return [("Border", Numbers(0, 0, line)), ("BS", Dict(("W", new PdfReal(line)), ("S", N(look.Frame == LinkFrame.Line ? "U" : "S")))), ("C", Numbers(ink.Red, ink.Green, ink.Blue)), ("AP", Dict(("N", drawn)))];
    }

    /// <summary>Un enlace sobre esa zona (espacio de usuario).</summary>
    public static byte[] Add(byte[] source, int page, PdfContentBounds zone, LinkGoal goal, LinkLook look)
    {
        // Lo pone el motor, que sabe qué le hace falta en un documento accesible; después se le da su destino y su aspecto.
        byte[] added = InfoTools.AddLink(source, page, zone, goal.Page is null ? goal.Address ?? "https://localhost/" : null, goal.Page);
        if (goal.File is null && look.Frame == LinkFrame.None) return added;
        PdfDocument document = TextEditService.OpenDocument(added);
        return At(document, page, 0).Notes is { Count: > 0 } notes ? Change(added, page, notes.Count - 1, goal, look) : throw new NotSupportedException(T("ese enlace ya no está."));
    }
}

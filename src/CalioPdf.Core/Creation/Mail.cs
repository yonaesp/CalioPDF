using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Editing;
using MimeKit;
using MimeKit.Text;
using MimeKit.Tnef;

namespace CalioPdf.Core.Creation;

/// <summary>Un correo guardado (.eml o .msg). El cuerpo es HTML siempre: el de solo texto se pasa.</summary>
internal sealed class Mail
{
    public string Subject = "", From = "", To = "", Cc = "";
    public DateTimeOffset? Date;
    public string Html = "";
    /// <summary>Las imágenes que el cuerpo puede llamar, por su «cid:» o su dirección.</summary>
    public readonly Dictionary<string, byte[]> Images = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<(string Name, byte[] Data, string? Id)> Files = [];
    /// <summary>El cuerpo se ha sacado sin su formato.</summary>
    public bool Rough;

    /// <summary>MimeKit pide las páginas de códigos de Windows (la 1252 es la de medio correo español) y .NET no las trae puestas.</summary>
    static Mail() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>El correo y lo que hay que avisar.</summary>
    public static (byte[] Pdf, string? Note) ToPdf(byte[] data, string ext, FontResolver fonts, ImportOptions options, string title, CancellationToken cancel) => (ext == ".msg" ? OutlookMail.Read(data, fonts, options, cancel) : Read(data, cancel)).Print(fonts, options, title, cancel);

    // ───────────────────────── Leer un .eml ─────────────────────────

    private static Mail Read(byte[] data, CancellationToken cancel)
    {
        MimeMessage message;
        try { message = MimeMessage.Load(new MemoryStream(data), cancel); }
        catch (FormatException) { throw new NotSupportedException(T("no parece un correo.")); }
        if (message.From.Count == 0 && message.Date == default && string.IsNullOrEmpty(message.Subject)) throw new NotSupportedException(T("no parece un correo."));
        var mail = new Mail { Subject = message.Subject ?? "", From = Names(message.From), To = Names(message.To), Cc = Names(message.Cc), Date = message.Date == default ? null : message.Date };
        try { mail.Take(message.Body, cancel); }
        catch (Exception e) when (e is FormatException or ArgumentException or EndOfStreamException or InvalidOperationException) { throw new NotSupportedException(T("el correo está dañado.")); }
        return mail;
        static string Names(InternetAddressList list) => string.Join("; ", list.Select(a => a is MailboxAddress m ? Person(m.Name, m.Address) : a.Name));
    }

    /// <summary>«Ana Pérez &lt;ana@ejemplo.es&gt;», o lo que haya.</summary>
    public static string Person(string? name, string? address) =>
        string.IsNullOrWhiteSpace(name) || name == address ? address ?? "" : string.IsNullOrWhiteSpace(address) ? name : $"{name} <{address}>";

    private void Take(MimeEntity? part, CancellationToken cancel)
    {
        Limits.Deep();
        cancel.ThrowIfCancellationRequested();
        switch (part)
        {
            case null: return;
            case MultipartAlternative choice:
                // El mismo mensaje escrito de varias maneras: la última que se sepa leer es la buena. La cita de una reunión va aparte.
                MimeEntity? best = choice.LastOrDefault(HasHtml) ?? choice.LastOrDefault(p => p is TextPart { IsPlain: true }) ?? choice.LastOrDefault(p => p is Multipart);
                Take(best, cancel);
                foreach (MimeEntity other in choice) if (other != best && other is MimePart file && (file is not TextPart || file.ContentType.IsMimeType("text", "calendar"))) Keep(file, cancel);
                return;
            case Multipart several: foreach (MimeEntity child in several) Take(child, cancel); return;
            case MessagePart inner:
                using (var whole = new MemoryStream()) { inner.Message?.WriteTo(whole, cancel); Files.Add((NameOf(inner.Message?.Subject, T("Correo"), ".eml"), whole.ToArray(), null)); }
                return;
            case TnefPart winmail:
                foreach (MimeEntity file in winmail.ExtractAttachments()) Take(file, cancel);
                return;
            case TextPart text when !text.IsAttachment && (text.IsHtml || text.IsPlain && string.IsNullOrEmpty(text.FileName)):
                Html += text.IsHtml ? text.Text : FromText(text.IsFlowed ? new FlowedToText().Convert(text.Text) : text.Text);
                return;
            case TextPart rich when rich.IsRichText && !rich.IsAttachment && string.IsNullOrEmpty(rich.FileName):
                // El cuerpo que Outlook mete en su «winmail.dat». Si ya había texto, es el mismo.
                if (Html.Length == 0) { var (text2, isHtml) = OutlookMail.Unwrap(rich.Text); Html = isHtml ? text2 : FromText(text2); Rough = !isHtml; }
                return;
            case MimePart seal when seal.ContentType.IsMimeType("application", "pkcs7-mime") || seal.ContentType.IsMimeType("application", "x-pkcs7-mime"):
                TakeSigned(Bytes(seal, cancel), cancel);
                return;
            case MimePart sign when sign.ContentType.MediaSubtype is "pkcs7-signature" or "x-pkcs7-signature" or "pgp-signature": return;
            case MimePart file: Keep(file, cancel); return;
        }

        static bool HasHtml(MimeEntity p) => p is TextPart { IsHtml: true } || p is Multipart m && m.Any(HasHtml);
    }

    /// <summary>Un mensaje firmado: con la firma al lado, o dentro de ella.</summary>
    public void TakeSigned(byte[] data, CancellationToken cancel)
    {
        // 0x30: así empieza lo que va dentro de una firma. Lo otro es ya el mensaje.
        if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x30]))
        {
            var cms = new SignedCms();
            try { cms.Decode(data); }
            catch (CryptographicException) { throw new NotSupportedException(T("el correo está cifrado: solo lo abre quien tiene el certificado.")); }
            data = cms.ContentInfo.Content;
        }
        try { Take(MimeEntity.Load(new MemoryStream(data), cancel), cancel); }
        catch (FormatException) { throw new NotSupportedException(T("el correo está dañado.")); }
    }

    private void Keep(MimePart file, CancellationToken cancel)
    {
        byte[] data = Bytes(file, cancel);
        if (data.Length == 0) return;
        string? id = file.ContentId is { Length: > 0 } cid ? "cid:" + cid : file.ContentLocation?.OriginalString;
        if (id is not null && Kind(data) is not null) Images[id] = data;
        Files.Add((NameOf(file.FileName, T("adjunto"), file.ContentType.IsMimeType("text", "calendar") ? ".ics" : Kind(data) is { } kind ? "." + kind[6..].Replace("jpeg", "jpg") : data.AsSpan().StartsWith("%PDF"u8) ? ".pdf" : ""), data, id));
    }

    private static byte[] Bytes(MimePart part, CancellationToken cancel)
    {
        using var to = new MemoryStream();
        part.Content?.DecodeTo(to, cancel);
        return to.ToArray();
    }

    /// <summary>El nombre que trae el correo no se usa tal cual: puede llevar una ruta o letras que no valen. Lo que falte se pone.</summary>
    public static string NameOf(string? given, string other, string ext)
    {
        string name = string.Concat((given ?? "").Split('/', '\\')[^1].Where(c => !char.IsControl(c) && !"<>:\"|?*".Contains(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)).Trim(' ', '.');
        if (name.Length == 0) name = other;
        if (Path.GetExtension(name).Length is < 2 or > 6) name += ext;
        return name.Length <= 120 ? name : name[..100] + Path.GetExtension(name);
    }

    public static string FromText(string text) => "<div>" + WebUtility.HtmlEncode(text.Replace("\r\n", "\n").Trim('\n')).Replace("\n\n", "<br>&nbsp;<br>").Replace("\n", "<br>") + "</div>";

    /// <summary>Qué imagen es, por sus primeros bytes. Null si el navegador no la pinta.</summary>
    public static string? Kind(ReadOnlySpan<byte> d) =>
        d.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? "image/png" : d.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg" : d.StartsWith("GIF8"u8) ? "image/gif"
        : d.StartsWith("BM"u8) ? "image/bmp" : d.Length > 12 && d.StartsWith("RIFF"u8) && d[8..].StartsWith("WEBP"u8) ? "image/webp" : null;

    // ───────────────────────── Pasarlo a PDF ─────────────────────────

    public (byte[] Pdf, string? Note) Print(FontResolver fonts, ImportOptions options, string title, CancellationToken cancel)
    {
        var body = new MailBody(Html, Images);
        List<(string Name, byte[] Data)> files = [];
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var last = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, data, id) in Files)
        {
            // La que ya se ve en el texto no es un adjunto.
            // Esa misma: otro fichero puede llevar su identificador para que no se vea que está.
            if (id is not null && body.Used.Contains(id) && Images.TryGetValue(id, out byte[]? shown) && ReferenceEquals(shown, data)) continue;
            string one = name;
            for (int n = last.GetValueOrDefault(name, 1) + 1; !taken.Add(one); last[name] = n++) one = $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}";
            files.Add((one, data));
        }
        string subject = Subject.Trim().Length > 0 ? Subject.Trim() : T("(Sin asunto)");
        (string Label, string Text)[] head = [.. new[]
        {
            (T("De"), From), (T("Para"), To), (T("Copia"), Cc),
            (T("Fecha"), Date is { } d ? LongDayAndTime(d.LocalDateTime) : ""),
            (files.Count == 1 ? T("Adjunto") : T("Adjuntos"), string.Join(", ", files.Select(f => $"{f.Name} ({Size(f.Data.Length)})"))),
        }.Where(r => r.Item2.Trim().Length > 0)];

        Sheet sheet = Importer.Page(options, title, false) with { Title = subject };
        byte[]? pdf = null;
        bool plain = false;
        if (Programs.Browser() is not null)
        {
            string folder = Brand.NewTempFolder(), page = Path.Combine(folder, "correo.html");
            try
            {
                File.WriteAllText(page, body.Page(subject, head, sheet), new UTF8Encoding(false));
                pdf = Programs.Page(page, cancel);
            }
            catch (NotSupportedException) { plain = true; }
            finally { try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        }
        else plain = true;
        pdf ??= new Composer(fonts, sheet).Build(body.Blocks(subject, head, sheet), cancel);
        if (files.Count > 0)
        {
            var editor = new PdfIncrementalPageEditor(TextEditService.OpenDocument(pdf));
            foreach (var (name, data) in files) editor = editor.AddAttachment(name, data, InfoTools.MimeOf(Path.GetExtension(name)), null, modificationDate: Date ?? DateTimeOffset.Now);
            pdf = editor.Build();
        }
        string note = string.Join(" ", new[]
        {
            body.Remote ? T("No se han cargado las imágenes de internet: avisarían a quien mandó el correo.") : "",
            body.Heavy ? T("Hay imágenes repetidas tantas veces que se han dejado de poner.") : "",
            plain && body.Styled || Rough ? T("El correo se ha pasado con su formato básico.") : "",
        }.Where(n => n.Length > 0));
        return (pdf, note.Length > 0 ? note : null);
    }

    private static string Size(long bytes) => bytes < 1024 ? $"{bytes} bytes" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0} KB" : (bytes / 1048576.0).ToString("0.0", Culture) + " MB";
}

/// <summary>El HTML de un correo, rehecho con solo lo que hace falta para leerlo: ni programas, ni formularios, ni nada que se pida a otro sitio (al abrirlo, avisaría a quien lo mandó).</summary>
internal sealed class MailBody
{
    private readonly XElement _root = new("div");
    private readonly Dictionary<string, byte[]> _images;
    /// <summary>Las imágenes que se ven en el texto.</summary>
    public readonly HashSet<string> Used = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Lleva imágenes de internet, que no se cargan.</summary>
    public bool Remote { get; private set; }
    public bool Styled { get; private set; }
    /// <summary>Repite tanto sus imágenes que no caben todas las veces.</summary>
    public bool Heavy { get; private set; }
    private long _drawn;

    private static readonly HashSet<string>
        Dropped = ["script", "template", "iframe", "noembed", "noframes", "svg", "math", "title"],
        Unwrapped = ["html", "head", "meta", "link", "base", "input", "embed", "form", "button", "frameset", "frame", "source", "track", "param", "option", "label", "fieldset", "noscript", "object", "applet", "select", "textarea", "audio", "video"],
        Void = ["br", "hr", "img", "col", "wbr", "area"],
        Blocks_ = ["p", "div", "table", "ul", "ol", "dl", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "hr", "center", "address", "section", "article"],
        Kept = ["style", "class", "id", "align", "valign", "width", "height", "bgcolor", "color", "face", "size", "border", "cellpadding", "cellspacing", "colspan", "rowspan", "alt", "dir", "lang", "type", "start", "span", "nowrap", "hspace", "vspace"];

    public MailBody(string html, Dictionary<string, byte[]> images)
    {
        _images = images;
        var open = new List<XElement> { _root };
        var tokens = new HtmlTokenizer(new StringReader(html));
        string? skipping = null;
        int depth = 0;
        while (tokens.ReadNextToken(out HtmlToken token))
        {
            if (token is HtmlTagToken tag)
            {
                string name = Plain(tag.Name);
                if (skipping is not null)
                {
                    if (name == skipping) depth += tag.IsEndTag ? -1 : tag.IsEmptyElement ? 0 : 1;
                    if (depth <= 0) skipping = null;
                    continue;
                }
                if (Dropped.Contains(name)) { if (!tag.IsEndTag && !tag.IsEmptyElement) (skipping, depth) = (name, 1); continue; }
                if (name.Length == 0 || Unwrapped.Contains(name)) continue;
                if (tag.IsEndTag) End(open, name); else Start(open, name, tag);
            }
            else if (skipping is null && token is HtmlDataToken { Data.Length: > 0 } text)
            {
                if (open[^1].Name.LocalName is "table" or "tr" or "tbody" && string.IsNullOrWhiteSpace(text.Data)) continue;
                open[^1].Add(new XText(open[^1].Name.LocalName == "style" ? Safe(text.Data) : text.Data));
            }
        }
        Styled = _root.Descendants().Any(e => e.Name.LocalName is "table" or "img" or "style" || e.Attribute("style") is not null);
    }

    /// <summary>«o:p» → «p». Lo que no sea una palabra corta no es una etiqueta.</summary>
    private static string Plain(string name)
    {
        string plain = name[(name.LastIndexOf(':') + 1)..].ToLowerInvariant();
        return name.Contains(':') ? "span" : plain.Length is > 0 and < 20 && char.IsAsciiLetter(plain[0]) && plain.All(char.IsAsciiLetterOrDigit) ? plain : "";
    }

    private void Start(List<XElement> open, string name, HtmlTagToken tag)
    {
        // Más hondo no va ningún correo de verdad, y lo que venga después lo recorre todo por dentro: el texto se queda en el último nivel.
        if (open.Count > 250 && !Void.Contains(name)) return;
        // Lo que el HTML deja sin cerrar.
        if (Blocks_.Contains(name)) Close(open, ["p"], ["td", "th", "table", "li", "div", "blockquote"]);
        switch (name)
        {
            case "li": Close(open, ["li"], ["ul", "ol", "table"]); break;
            case "dt" or "dd": Close(open, ["dt", "dd"], ["dl", "table"]); break;
            case "td" or "th": Close(open, ["td", "th"], ["table"]); break;
            case "tr": Close(open, ["tr"], ["table"]); break;
            case "tbody" or "thead" or "tfoot": Close(open, ["tbody", "thead", "tfoot"], ["table"]); break;
        }
        // La hoja de estilo del correo habla de sus «div»: su cuerpo no puede pasar por uno más.
        var made = new XElement(name == "body" ? "main" : name);
        foreach (HtmlAttribute a in tag.Attributes)
        {
            string key = a.Name.ToLowerInvariant(), value = a.Value ?? "";
            if (key == "style") made.SetAttributeValue("style", (string?)made.Attribute("style") + Safe(value));
            else if (key == "bgcolor" && name == "body") made.SetAttributeValue("style", $"background:{Safe(value).Replace(";", "")};{(string?)made.Attribute("style")}");
            else if (Kept.Contains(key)) made.SetAttributeValue(key, value);
            else if (key == "href" && name == "a" && Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? to) && to.Scheme is "http" or "https" or "mailto" or "tel") made.SetAttributeValue("href", to.AbsoluteUri);
            else if (key == "background" && value.Contains("//")) Remote = true;
        }
        if (name == "img" && !Picture(made, (tag.Attributes.FirstOrDefault(a => a.Name.Equals("src", StringComparison.OrdinalIgnoreCase))?.Value ?? "").Trim())) return;
        open[^1].Add(made);
        if (!Void.Contains(name) && !(tag.IsEmptyElement && name != "style" && !Blocks_.Contains(name))) open.Add(made);
    }

    /// <summary>La imagen, si viene en el correo.</summary>
    private bool Picture(XElement image, string source)
    {
        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && source.IndexOf("base64,", StringComparison.OrdinalIgnoreCase) is > 0 and var at)
        {
            try
            {
                byte[] data = Convert.FromBase64String(Uri.UnescapeDataString(source[(at + 7)..]));
                if (Mail.Kind(data) is null) return false;
                source = $"dentro:{_images.Count}";
                _images[source] = data;
            }
            catch (FormatException) { return false; }
        }
        else if (!_images.ContainsKey(source)) source = Uri.UnescapeDataString(source);
        if (!_images.TryGetValue(source, out byte[]? bytes) || Mail.Kind(bytes) is null)
        {
            // Las de un punto por un punto solo sirven para saber si se ha abierto: no se echan en falta.
            if (source.Contains("//") && !((string?)image.Attribute("width") is "1" or "0" || (string?)image.Attribute("height") is "1" or "0")) Remote = true;
            if ((string?)image.Attribute("alt") is not { Length: > 0 } alt) return false;
            image.Name = "span";
            image.RemoveAttributes();
            image.Add(new XText($"[{alt}]"));
            return true;
        }
        Used.Add(source);
        image.SetAttributeValue("src", source);
        return true;
    }

    /// <summary>Cierra lo abierto de <paramref name="names"/>, sin salir de lo que lo encierra.</summary>
    private static void Close(List<XElement> open, string[] names, string[] walls)
    {
        for (int i = open.Count - 1; i > 0; i--)
        {
            if (names.Contains(open[i].Name.LocalName)) { open.RemoveRange(i, open.Count - i); return; }
            if (walls.Contains(open[i].Name.LocalName)) return;
        }
    }

    private static void End(List<XElement> open, string name)
    {
        if (name == "body") return;
        Close(open, [name], name is "table" ? [] : name is "tr" or "td" or "th" or "tbody" or "thead" or "tfoot" ? ["table"] : ["td", "th", "table"]);
    }

    /// <summary>Un estilo sin nada que se pida fuera. La barra invertida se quita: con ella se puede escribir «url(» de otra manera.</summary>
    private string Safe(string css)
    {
        var made = new StringBuilder();
        string text = css.Replace("\\", "").Replace("<", "");
        // Se recuerda dónde está lo siguiente: con miles de «@import», buscarlo cada vez desde el principio no acababa.
        int nextBrace = -1, nextSemi = -1;
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == '@' && Has(text, i, "@import") || text[i] == '@' && Has(text, i, "@page") || text[i] == '@' && Has(text, i, "@font-face"))
            {
                int brace = nextBrace = nextBrace >= i ? nextBrace : text.IndexOf('{', i) is >= 0 and var b ? b : int.MaxValue, semi = nextSemi = nextSemi >= i ? nextSemi : text.IndexOf(';', i) is >= 0 and var s ? s : int.MaxValue;
                if (brace == int.MaxValue) brace = -1;
                if (semi == int.MaxValue) semi = -1;
                int end = semi >= 0 && (brace < 0 || semi < brace) ? semi : brace >= 0 ? text.IndexOf('}', brace) : -1;
                i = end < 0 ? text.Length : end + 1;
            }
            else if (text[i] is 'u' or 'U' && Has(text, i, "url("))
            {
                int end = text.IndexOf(')', i);
                if (text.AsSpan(i, (end < 0 ? text.Length : end) - i).Contains("//", StringComparison.Ordinal)) Remote = true;
                made.Append("none");
                i = end < 0 ? text.Length : end + 1;
            }
            else made.Append(text[i++]);
        }
        return made.ToString();
        static bool Has(string all, int at, string what) => string.Compare(all, at, what, 0, what.Length, StringComparison.OrdinalIgnoreCase) == 0;
    }

    /// <summary>La hoja de estilo del correo, que solo vale para el correo: con ella se podía quitar de la vista nuestra cabecera y poner otra con otro remitente.</summary>
    private static string Enclosed(string css)
    {
        var made = new StringBuilder("@scope (#correo){");
        int depth = 0, from = made.Length;
        for (int i = 0; i < css.Length; i++)
        {
            char c = css[i];
            if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                int end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                made.Append(' ');
                if (end < 0) break;
                i = end + 1;
            }
            else if (c is '"' or '\'')
            {
                // Un texto entre comillas acaba en la misma línea. Sus llaves no cuentan, y se quitan para que no las cuente nadie.
                int end = css.AsSpan(i + 1).IndexOfAny(c, '\n', '\r') is >= 0 and var e ? i + 1 + e : css.Length;
                if (end < css.Length && css[end] == c) made.Append(c).Append(css[(i + 1)..end].Replace("{", "").Replace("}", "").Replace("\f", "")).Append(c);
                i = end;
            }
            else if (c == '{')
            {
                // «body» y «html» son ahora el recuadro del correo.
                string rule = made.ToString(from, made.Length - from);
                if (!rule.TrimStart().StartsWith("@keyframes", StringComparison.OrdinalIgnoreCase)) { made.Length = from; made.Append(Regex.Replace(rule, @"(?<![\w.#-])(?:html\s*>?\s*)?(?:body|html)(?![\w-])", ":scope", RegexOptions.IgnoreCase)); }
                made.Append(c);
                (depth, from) = (depth + 1, made.Length);
            }
            else if (c == '}') { if (depth > 0) { made.Append(c); depth--; from = made.Length; } }
            else { made.Append(c); if (c == ';') from = made.Length; }
        }
        return made.Append('}', depth + 1).ToString();
    }

    // ───────────────────────── Para el navegador ─────────────────────────

    /// <summary>La página que imprime el navegador. Las normas de arriba le prohíben pedir nada, y la cabecera va por encima de todo: un correo no puede taparla ni cambiarla.</summary>
    public string Page(string subject, (string Label, string Text)[] head, Sheet sheet)
    {
        static string E(string text) => WebUtility.HtmlEncode(text);
        static string Mm(double points) => (points / 72 * 25.4).ToString("0.#", CultureInfo.InvariantCulture) + "mm";
        const string Reset = "all:initial!important;font-family:'Segoe UI',Carlito,Arial,sans-serif!important;color:#222!important;";
        var html = new StringBuilder("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'\"><style>body{font-family:Calibri,Carlito,Arial,sans-serif;font-size:11pt}</style><title>")
            .Append(E(subject)).Append("</title></head><body style=\"margin:0!important;display:block!important\"><div style=\"").Append(Reset)
            .Append("display:block!important;position:relative!important;z-index:2147483647!important;background:#fff!important;border-bottom:1px solid #999!important;padding-bottom:10px!important;margin-bottom:14px!important\"><div style=\"")
            .Append(Reset).Append("display:block!important;font-size:19px!important;font-weight:600!important;margin-bottom:8px!important\">").Append(E(subject)).Append("</div>");
        foreach (var (label, text) in head)
            html.Append("<div style=\"").Append(Reset).Append("display:block!important;font-size:12.5px!important;line-height:1.5!important;overflow-wrap:anywhere!important\"><b style=\"").Append(Reset)
                .Append("font-size:12.5px!important;font-weight:600!important\">").Append(E(label)).Append(":</b> ").Append(E(text)).Append("</div>");
        html.Append("</div><div id=\"correo\" style=\"display:block!important;position:relative!important;inset:auto!important;margin:0!important;transform:none!important;translate:none!important;float:none!important;z-index:0!important;isolation:isolate!important;-webkit-print-color-adjust:exact;overflow-wrap:break-word\">");
        Write(html, _root);
        // Al final, para que mande sobre lo que diga el correo.
        return html.Append("</div><style>@page{size:").Append(Mm(sheet.Width)).Append(' ').Append(Mm(sheet.Height)).Append(";margin:").Append(Mm(sheet.Left)).Append("}img{max-width:100%}</style></body></html>").ToString();
    }

    private void Write(StringBuilder to, XElement e)
    {
        Limits.Deep();
        foreach (XNode node in e.Nodes())
        {
            if (node is XText text) { to.Append(e.Name.LocalName == "style" ? Enclosed(text.Value) : WebUtility.HtmlEncode(text.Value)); continue; }
            if (node is not XElement child) continue;
            to.Append('<').Append(child.Name.LocalName);
            foreach (XAttribute a in child.Attributes())
                // Cada vez que se repite una imagen se escribe entera.
                if (a.Name.LocalName == "src" && (_drawn += _images[a.Value].Length) > 150_000_000) Heavy = true;
                else to.Append(' ').Append(a.Name.LocalName).Append("=\"").Append(a.Name.LocalName == "src" ? $"data:{Mail.Kind(_images[a.Value])};base64,{Convert.ToBase64String(_images[a.Value])}" : WebUtility.HtmlEncode(a.Value)).Append('"');
            to.Append('>');
            if (Void.Contains(child.Name.LocalName)) continue;
            Write(to, child);
            to.Append("</").Append(child.Name.LocalName).Append('>');
        }
    }

    // ───────────────────────── Sin navegador ─────────────────────────

    public List<Block> Blocks(string subject, (string Label, string Text)[] head, Sheet sheet)
    {
        var rows = new List<Run>();
        foreach (var (label, text) in head) { if (rows.Count > 0) rows.Add(new Run("\n")); rows.Add(new Run(label + ": ") { Bold = true }); rows.Add(new Run(text)); }
        List<Block> blocks = [new Words(subject) { Heading = 1, After = 6 }, new Words(rows) { Size = 10, After = 14 }, new Line { After = 10 }];
        // Las tablas que solo colocan (una dentro de otra, o de una columna) se leen seguidas.
        List<XElement> tables = [.. _root.Descendants("table")];
        var holders = tables.Select(t => t.Ancestors("table").FirstOrDefault()).OfType<XElement>().ToHashSet();
        foreach (XElement table in tables)
        {
            List<XElement> groups = [.. table.Elements().Where(g => g.Name.LocalName is "tbody" or "thead" or "tfoot")], lines = [.. table.Elements("tr"), .. groups.Elements("tr")];
            if (!holders.Contains(table) && lines.Any(l => l.Elements().Skip(1).Any())) continue;
            foreach (XElement part in lines.Elements().Where(c => c.Name.LocalName is "td" or "th").Concat(lines).Concat(groups).Append(table).ToList()) part.Name = "div";
        }
        blocks.AddRange(PageReader.Read(_root, sheet.Width - sheet.Left - sheet.Right, source => _images.GetValueOrDefault(source)));
        return blocks;
    }
}

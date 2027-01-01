using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using CalioPdf.Core.Editing;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Overlay;

/// <summary>Llevar los comentarios de un PDF a otra copia del mismo, en XFDF (ISO 19444-1), el formato que también leen Acrobat y Foxit.</summary>
public static class CommentExchange
{
    private static readonly XNamespace Ns = "http://ns.adobe.com/xfdf/";
    /// <summary>Lo nuestro que XFDF no sabe decir: la escala, los huecos, la partida. Los demás programas no lo miran.</summary>
    private static readonly XNamespace Own = "https://caliopdf.com/xfdf/";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public sealed record Comment(int Page, PdfContentBounds Box, OverlaySpec Spec, string Author, IReadOnlyList<CommentReply> Replies);

    private static string F(double v) => v.ToString("0.###", Inv);

    /// <summary>Los que no se pueden describir en XFDF (imágenes, sellos, firmas) se cuentan aparte.</summary>
    public static (byte[] Xml, int Written, int Left) Export(IReadOnlyList<OverlayItem> items, string file)
    {
        var list = new XElement(Ns + "annots");
        int written = 0, left = 0;
        foreach (OverlayItem item in items)
        {
            // En XFDF los puntos van sobre el papel, y la ficha los lleva como se ve la página.
            if (item.Spec?.Framed(0) is not { } spec || Element(item, spec) is not { } element) { left++; continue; }
            string name = $"c{item.PageIndex + 1}-{item.Index}";
            Common(element, item.PageIndex, item.Bounds, name, item.Author, item.Modified);
            element.SetAttributeValue("color", spec.Color);
            if (spec.Opacity < 1) element.SetAttributeValue("opacity", F(spec.Opacity));
            if (spec.IsMeasure) element.SetAttributeValue(Own + "medida", Clean(spec.ToJson()));
            string text = spec.IsMeasure || spec.Kind == OverlayKind.Callout ? spec.Text : item.Contents.Length > 0 ? item.Contents : spec.Text;
            if (text.Length > 0) element.Add(new XElement(Ns + "contents", Clean(text)));
            list.Add(element);
            written++;
            int n = 0;
            foreach (CommentReply reply in item.Replies)
            {
                var answer = new XElement(Ns + "text", new XAttribute("icon", "Comment"), new XAttribute("inreplyto", name), new XElement(Ns + "contents", Clean(reply.Text)));
                if (reply.State is { } state) { answer.SetAttributeValue("state", state.ToString()); answer.SetAttributeValue("statemodel", "Review"); }
                Common(answer, item.PageIndex, item.Bounds, $"{name}-r{++n}", reply.Author, reply.Modified);
                answer.SetAttributeValue("flags", "hidden,print,nozoom,norotate");
                list.Add(answer);
            }
        }
        var root = new XElement(Ns + "xfdf", new XAttribute(XNamespace.Xml + "space", "preserve"), new XAttribute(XNamespace.Xmlns + "calio", Own.NamespaceName), list, new XElement(Ns + "f", new XAttribute("href", file)));
        using var memory = new MemoryStream();
        using (var writer = XmlWriter.Create(memory, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false })) new XDocument(root).Save(writer);
        return (memory.ToArray(), written, left);
    }

    /// <summary>XML no admite algunos caracteres de control que sí aparecen en los comentarios.</summary>
    private static string Clean(string text) => string.Concat(text.Where(c => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c)));

    private static void Common(XElement element, int page, PdfContentBounds box, string name, string author, DateTimeOffset? modified)
    {
        element.SetAttributeValue("page", page);
        element.SetAttributeValue("rect", string.Join(",", new[] { box.Left, box.Bottom, box.Right, box.Top }.Select(F)));
        element.SetAttributeValue("name", name);
        element.SetAttributeValue("flags", "print");
        if (author.Length > 0) element.SetAttributeValue("title", Clean(author));
        if (modified is { } m) element.SetAttributeValue("date", string.Create(Inv, $"D:{m:yyyyMMddHHmmss}{(m.Offset < TimeSpan.Zero ? '-' : '+')}{Math.Abs(m.Offset.Hours):00}'{Math.Abs(m.Offset.Minutes):00}'"));
    }

    private static XElement? Element(OverlayItem item, OverlaySpec spec)
    {
        PdfContentBounds box = item.Bounds;
        (double X, double Y)[] Points(double[] s) => [.. Enumerable.Range(0, s.Length / 2).Select(i => (box.Left + s[2 * i] * box.Width, box.Top - s[2 * i + 1] * box.Height))];
        string Pair((double X, double Y) p) => $"{F(p.X)},{F(p.Y)}";
        XElement Make(string name, params object?[] content) => new(Ns + name, content);
        XElement Shape(string name, params object?[] content)
        {
            XElement e = Make(name, content);
            e.SetAttributeValue("width", F(spec.Stroke));
            if (spec is { Dash: { } dash, HasDash: true }) { e.SetAttributeValue("style", "dash"); e.SetAttributeValue("dashes", string.Join(",", OverlayService.DashOf(dash, spec.Stroke).Select(v => F(Math.Max(0.5, v))))); }
            if (spec.Fill is { } fill) e.SetAttributeValue("interior-color", fill);
            return e;
        }
        double[] first = spec.Strokes?.FirstOrDefault() ?? [];
        switch (spec.Kind)
        {
            case OverlayKind.Note: return Make("text", new XAttribute("icon", "Comment"));
            case OverlayKind.Highlight or OverlayKind.Underline or OverlayKind.StrikeOut or OverlayKind.Squiggly:
                return Make(spec.Kind.ToString().ToLowerInvariant(), new XAttribute("coords", string.Join(",", (spec.Quads ?? []).SelectMany(q => new[] { q[0], q[3], q[2], q[3], q[0], q[1], q[2], q[1] }).Select(F))));
            case OverlayKind.Text or OverlayKind.Callout:
                var c = OverlayService.Rgb(spec.Color);
                XElement text = Make("freetext", new XAttribute("justification", spec.Align.ToString().ToLowerInvariant() switch { "center" => "centered", var other => other }),
                    Make("defaultappearance", $"{F(c.Red)} {F(c.Green)} {F(c.Blue)} rg /Helv {F(spec.Size)} Tf"));
                if (spec.Kind == OverlayKind.Callout && first.Length >= 4) { text.SetAttributeValue("intent", "FreeTextCallout"); text.SetAttributeValue("callout", string.Join(",", Points(first).Select(Pair)));
                    double[] f = spec.Frame ?? [0, 0, 1, 1];
                    text.SetAttributeValue("fringe", string.Join(",", new[] { f[0] * box.Width, (1 - f[3]) * box.Height, (1 - f[2]) * box.Width, f[1] * box.Height }.Select(F))); }
                return text;
            case OverlayKind.Rectangle: return Shape("square");
            case OverlayKind.Ellipse or OverlayKind.Circle: return Shape("circle");
            case OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Distance when first.Length >= 4:
                var ends = Points(first);
                return Shape("line", spec.IsMeasure ? new XAttribute("IT", "LineDimension") : null, new XAttribute("start", Pair(ends[0])), new XAttribute("end", Pair(ends[1])), new XAttribute("head", OverlayService.EndName(spec.Ends.Tail)), new XAttribute("tail", OverlayService.EndName(spec.Ends.Head)));
            case OverlayKind.Polygon or OverlayKind.Area or OverlayKind.Cloud when first.Length >= 4:
                XElement polygon = Shape("polygon", Make("vertices", string.Join(";", Points(first).Select(Pair))));
                if (spec.IsMeasure) polygon.SetAttributeValue("IT", "PolygonDimension");
                if (spec.Kind == OverlayKind.Cloud) { polygon.SetAttributeValue("style", "cloudy"); polygon.SetAttributeValue("intensity", "1"); }
                return polygon;
            case OverlayKind.PolyLine or OverlayKind.Perimeter when first.Length >= 4: return Shape("polyline", spec.IsMeasure ? new XAttribute("IT", "PolyLineDimension") : null, spec.HasEnds ? new XAttribute("head", OverlayService.EndName(spec.Ends.Tail)) : null, spec.HasEnds ? new XAttribute("tail", OverlayService.EndName(spec.Ends.Head)) : null, Make("vertices", string.Join(";", Points(first).Select(Pair))));
            case OverlayKind.Angle when first.Length >= 6: return Shape("polyline", new XAttribute("IT", "PolyLineAngle"), Make("vertices", string.Join(";", Points(first).Select(Pair))));
            case OverlayKind.Ink: return Shape("ink", Make("inklist", (spec.Strokes ?? []).Select(s => Make("gesture", string.Join(";", Points(s).Select(Pair))))));
            default: return null;
        }
    }

    public static IReadOnlyList<Comment> Import(byte[] xml)
    {
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document = XDocument.Load(reader);
        }
        catch (XmlException e) { throw new FormatException(T("no es un fichero XFDF, o está dañado."), e); }
        var found = new List<(string Name, Comment Comment)>();
        var replies = new List<(string To, CommentReply Reply)>();
        foreach (XElement e in document.Descendants().Where(e => e.Name.LocalName == "annots").Elements())
        {
            string Attribute(string name) => (string?)e.Attribute(name) ?? "";
            string Child(string name) => e.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value ?? "";
            double[] List(string text) => [.. text.Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(t => double.TryParse(t, NumberStyles.Float, Inv, out double v) && double.IsFinite(v) ? v : 0)];
            string contents = Child("contents");
            if (contents.Length == 0) contents = Child("contents-richtext").Trim();
            string author = Attribute("title");
            if (Attribute("inreplyto") is { Length: > 0 } to)
            {
                ReviewState? state = Attribute("state") is { Length: > 0 } s ? Enum.TryParse(s, out ReviewState known) ? known : ReviewState.None : null;
                if (replies.Count >= MaxComments) throw new InvalidDataException(T("trae demasiados comentarios."));
                if (Attribute("statemodel") != "Marked") replies.Add((to, new CommentReply(author, contents, OverlayService.ReadDate(Attribute("date")), state)));
                continue;
            }
            if (!int.TryParse(Attribute("page"), NumberStyles.Integer, Inv, out int page) || page < 0 || List(Attribute("rect")) is not { Length: 4 } r) continue;
            var box = new PdfContentBounds(Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Max(r[0], r[2]), Math.Max(r[1], r[3]));
            if (box.Width < 0.5 || box.Height < 0.5) box = new PdfContentBounds(box.Left - 0.5, box.Bottom - 0.5, box.Right + 0.5, box.Top + 0.5);
            double[] Unit(double[] p) => [.. Enumerable.Range(0, p.Length / 2).SelectMany(i => new[] { (p[2 * i] - box.Left) / box.Width, (box.Top - p[2 * i + 1]) / box.Height })];
            static string? Color(string text) => System.Text.RegularExpressions.Regex.IsMatch(text, "^#[0-9A-Fa-f]{6}$") ? text.ToUpperInvariant() : null;
            var spec = new OverlaySpec
            {
                Text = contents, Color = Color(Attribute("color")) ?? "#000000", Fill = Color(Attribute("interior-color")),
                Stroke = List(Attribute("width")) is [var width, ..] ? Math.Clamp(width, 0, 100) : 1, Opacity = List(Attribute("opacity")) is [var opacity, ..] ? Math.Clamp(opacity, 0.05, 1) : 1
            };
            bool cloudy = Attribute("style") == "cloudy";
            if (Attribute("style") == "dash") spec = spec with { Dash = OverlayService.DashLike(List(Attribute("dashes")), spec.Stroke) };
            OverlaySpec? made = e.Name.LocalName switch
            {
                "text" => spec with { Kind = OverlayKind.Note, Color = Color(Attribute("color")) ?? "#FFD54A" },
                "highlight" or "underline" or "strikeout" or "squiggly" when List(Attribute("coords")) is { Length: >= 8 } q => spec with
                {
                    Kind = Enum.Parse<OverlayKind>(e.Name.LocalName, ignoreCase: true),
                    Quads = [.. Enumerable.Range(0, q.Length / 8).Select(i => q.AsSpan(8 * i, 8).ToArray()).Select(p => new[]
                    {
                        new[] { p[0], p[2], p[4], p[6] }.Min(), new[] { p[1], p[3], p[5], p[7] }.Min(), new[] { p[0], p[2], p[4], p[6] }.Max(), new[] { p[1], p[3], p[5], p[7] }.Max()
                    })]
                },
                "freetext" when Attribute("intent") == "FreeTextCallout" && List(Attribute("callout")) is { Length: >= 4 } call => FreeText(spec, Child("defaultappearance"), Attribute("justification")) with
                {
                    Kind = OverlayKind.Callout, Fill = "#FFFFFF", Stroke = 1, Strokes = [Unit(call)],
                    Frame = List(Attribute("fringe")) is { Length: 4 } g ? [g[0] / box.Width, g[3] / box.Height, 1 - g[2] / box.Width, 1 - g[1] / box.Height] : [0, 0, 1, 1]
                },
                "line" when Attribute("IT") == "LineDimension" && List(Attribute("start") + "," + Attribute("end")) is { Length: 4 } m => spec with { Kind = OverlayKind.Distance, Size = 9, Strokes = [Unit(m)] },
                "polygon" when Attribute("IT") == "PolygonDimension" && List(Child("vertices")) is { Length: >= 6 } m => spec with { Kind = OverlayKind.Area, Size = 9, Strokes = [Unit(m)] },
                "polyline" when Attribute("IT") == "PolyLineDimension" && List(Child("vertices")) is { Length: >= 4 } m => spec with { Kind = OverlayKind.Perimeter, Size = 9, Strokes = [Unit(m)] },
                "polyline" when Attribute("IT") == "PolyLineAngle" && List(Child("vertices")) is { Length: 6 } m => spec with { Kind = OverlayKind.Angle, Size = 9, Strokes = [Unit(m)] },
                "freetext" => FreeText(spec, Child("defaultappearance"), Attribute("justification")),
                "square" when !cloudy => spec with { Kind = OverlayKind.Rectangle },
                "square" => spec with { Kind = OverlayKind.Cloud, Strokes = [[0, 0, 1, 0, 1, 1, 0, 1]] },
                "circle" => spec with { Kind = OverlayKind.Ellipse },
                "line" when List(Attribute("start") + "," + Attribute("end")) is { Length: 4 } l =>
                    OverlayService.WithEnds(spec with { Kind = OverlayKind.Line, Strokes = [Unit(l)] }, Attribute("head"), Attribute("tail")) ?? spec with { Kind = Attribute("tail").Contains("Arrow") ? OverlayKind.Arrow : OverlayKind.Line, Strokes = [Unit(l)] },
                "polyline" when List(Child("vertices")) is { Length: >= 4 } v && OverlayService.WithEnds(spec with { Kind = OverlayKind.PolyLine, Strokes = [Unit(v)] }, Attribute("head"), Attribute("tail")) is { } tipped => tipped,
                "polygon" or "polyline" when List(Child("vertices")) is { Length: >= 4 } v => spec with
                    { Kind = e.Name.LocalName == "polyline" ? OverlayKind.PolyLine : cloudy ? OverlayKind.Cloud : OverlayKind.Polygon, Strokes = [Unit(v)] },
                "ink" => spec with { Kind = OverlayKind.Ink, Strokes = [.. e.Descendants().Where(x => x.Name.LocalName == "gesture").Select(g => Unit(List(g.Value))).Where(g => g.Length >= 2)] },
                _ => null
            };
            // Una medida nuestra viene entera, si nadie la ha tocado por el camino.
            if (OverlaySpec.FromJson((string?)e.Attribute(Own + "medida")) is { IsMeasure: true } whole && whole.Text == contents) made = whole;
            if (made is null or { Kind: OverlayKind.Ink, Strokes.Length: 0 }) continue;
            // Lo mismo que se le exige a la ficha de un PDF: medidas con sentido y todo lo que hace falta para dibujarlo.
            if (OverlaySpec.FromJson(made.ToJson()) is null) continue;
            if (found.Count >= MaxComments || replies.Count >= MaxComments) throw new InvalidDataException(T("trae demasiados comentarios."));
            found.Add((Attribute("name"), new Comment(page, box, made, author, [])));
        }
        // Cada respuesta, a un solo comentario: con el nombre repetido se multiplicarían.
        ILookup<string, CommentReply> answers = replies.ToLookup(r => r.To, r => r.Reply);
        var named = new HashSet<string>();
        return [.. found.Select(f => f.Name.Length > 0 && named.Add(f.Name) ? f.Comment with { Replies = [.. answers[f.Name]] } : f.Comment)];
    }

    private const int MaxComments = 5000;

    private static OverlaySpec FreeText(OverlaySpec spec, string look, string align)
    {
        string[] t = look.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        double Value(int at) => at >= 0 && at < t.Length && double.TryParse(t[at], NumberStyles.Float, Inv, out double n) ? Math.Clamp(n, 0, 1000) : 0;
        int tf = Array.LastIndexOf(t, "Tf"), rg = Array.LastIndexOf(t, "rg");
        static int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return spec with
        {
            Kind = OverlayKind.Text, Fill = null, Size = Value(tf - 1) is > 0 and var size ? size : 12, Align = align switch { "centered" => TextAlign.Center, "right" => TextAlign.Right, _ => TextAlign.Left },
            Color = rg >= 3 ? $"#{Byte(Value(rg - 3)):X2}{Byte(Value(rg - 2)):X2}{Byte(Value(rg - 1)):X2}" : "#000000"
        };
    }

    /// <summary>Los añade al documento. Los de páginas que no tiene se dejan fuera.</summary>
    public static (byte[] Document, int Added, int Skipped) Apply(OverlayService overlays, byte[] source, IReadOnlyList<Comment> comments, CancellationToken cancel = default)
    {
        byte[] current = source;
        PdfDocument document = TextEditService.OpenDocument(source);
        int[] turns = [.. Pdf.PdfAccess.Pages(document).Select(p => OverlayService.TurnOf(document, p))];
        int pages = turns.Length, added = 0, skipped = 0;
        foreach (Comment comment in comments)
        {
            cancel.ThrowIfCancellationRequested();
            if (comment.Page >= pages) { skipped++; continue; }
            // Derecho como se ve la página. Lo que va pegado al texto no gira: sus zonas ya están sobre el papel.
            int turn = comment.Spec.Quads is null ? turns[comment.Page] : 0;
            current = overlays.Add(current, comment.Page, turn, comment.Box, (comment.Spec with { Turn = comment.Spec.Turn ?? 0 }).Framed(turn), null, comment.Author.Length > 0 ? comment.Author : null);
            added++;
            if (comment.Replies.Count == 0) continue;
            OverlayItem item = OverlayService.Read(TextEditService.OpenDocument(current)).Last(i => i.PageIndex == comment.Page);
            foreach (CommentReply reply in comment.Replies) current = OverlayService.Reply(current, item, reply.Text, reply.Author, reply.State);
        }
        return (current, added, skipped);
    }
}

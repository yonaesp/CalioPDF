using System.Text;
using CalioPdf.Core.Editing;
using KillerPdf.Engine.Documents;
using static CalioPdf.Core.Conversion.Package;

namespace CalioPdf.Core.Conversion;

/// <summary>Un Word que se parece a la página y se puede editar: párrafos de verdad, tablas, listas e imágenes.</summary>
public static partial class WordWriter
{
    private const string Ns = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" "
        + "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\" "
        + "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\"";

    /// <param name="still">Cada cosa en su sitio exacto, en cuadros de texto. Si no, el texto fluye de una página a otra, que es lo cómodo para seguir escribiendo.</param>
    public static byte[] Write(IReadOnlyList<FlowPage> pages, string title, bool still = false)
    {
        var build = new Builder(pages);
        string body = still ? build.Still() : build.Body();
        var zip = new Package();
        zip.Add("[Content_Types].xml", Xml + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
            + "<Default Extension=\"xml\" ContentType=\"application/xml\"/><Default Extension=\"png\" ContentType=\"image/png\"/><Default Extension=\"jpg\" ContentType=\"image/jpeg\"/>"
            + "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>"
            + "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>"
            + "<Override PartName=\"/word/numbering.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml\"/>"
            + "<Override PartName=\"/word/fontTable.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.fontTable+xml\"/>"
            + string.Concat(build.Parts.Select((p, i) => $"<Override PartName=\"/word/borde{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.{p.Kind}+xml\"/>"))
            + "<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/></Types>");
        zip.Add("_rels/.rels", Xml + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>"
            + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/></Relationships>");
        zip.Add("docProps/core.xml", Xml + "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:title>" + Esc(title) + "</dc:title></cp:coreProperties>");
        zip.Add("word/document.xml", Xml + $"<w:document {Ns}><w:body>{body}</w:body></w:document>");
        zip.Add("word/styles.xml", build.Styles());
        // Si el equipo no tiene la letra, con esto Word pone una de la misma clase.
        zip.Add("word/fontTable.xml", Xml + $"<w:fonts {Ns}>" + string.Concat(build.Fonts.Select(f => $"<w:font w:name=\"{Esc(f)}\"><w:family w:val=\"{(CalioPdf.Core.Fonts.FontNames.Normalize(f) is var k && CalioPdf.Core.Fonts.FontNames.LooksMono(k) ? "modern" : CalioPdf.Core.Fonts.FontNames.LooksSerif(k) ? "roman" : "swiss")}\"/></w:font>")) + "</w:fonts>");
        zip.Add("word/numbering.xml", Xml + $"<w:numbering {Ns}>" + List(0, "•") + List(1, "–") + "<w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num><w:num w:numId=\"2\"><w:abstractNumId w:val=\"1\"/></w:num></w:numbering>");
        for (int i = 0; i < build.Parts.Count; i++)
        {
            string tag = build.Parts[i].Kind == "header" ? "hdr" : "ftr";
            zip.Add($"word/borde{i + 1}.xml", Xml + $"<w:{tag} {Ns}>{build.Parts[i].Xml}</w:{tag}>");
        }
        var rels = new StringBuilder(Xml + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rIdS\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>"
            + "<Relationship Id=\"rIdN\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering\" Target=\"numbering.xml\"/>"
            + "<Relationship Id=\"rIdF\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/fontTable\" Target=\"fontTable.xml\"/>");
        for (int i = 0; i < build.Media.Count; i++)
        {
            string file = $"imagen{i + 1}.{(build.Media[i].Jpeg ? "jpg" : "png")}";
            zip.Add("word/media/" + file, build.Media[i].Data, store: true);
            rels.Append($"<Relationship Id=\"rIdM{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/{file}\"/>");
        }
        // Las cabeceras llevan su propia lista: con las mismas imágenes, y sin las demás partes.
        string Image(int n) => $"<Relationship Id=\"rIdM{n}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/imagen{n}.{(build.Media[n - 1].Jpeg ? "jpg" : "png")}\"/>";
        IEnumerable<int> Used(string xml) => Enumerable.Range(1, build.Media.Count).Where(n => xml.Contains($"\"rIdM{n}\""));
        for (int i = 0; i < build.Parts.Count; i++)
        {
            zip.Add($"word/_rels/borde{i + 1}.xml.rels", Xml + $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{string.Concat(Used(build.Parts[i].Xml).Select(n => Image(n)))}</Relationships>");
            rels.Append($"<Relationship Id=\"rIdP{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/{build.Parts[i].Kind}\" Target=\"borde{i + 1}.xml\"/>");
        }
        zip.Add("word/_rels/document.xml.rels", rels.Append("</Relationships>").ToString());
        return zip.Close();

        static string List(int id, string mark) => $"<w:abstractNum w:abstractNumId=\"{id}\"><w:multiLevelType w:val=\"singleLevel\"/><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"bullet\"/><w:lvlText w:val=\"{mark}\"/><w:lvlJc w:val=\"left\"/>"
            + "<w:pPr><w:ind w:left=\"360\" w:hanging=\"360\"/></w:pPr><w:rPr><w:rFonts w:ascii=\"Arial\" w:hAnsi=\"Arial\" w:hint=\"default\"/></w:rPr></w:lvl></w:abstractNum>";
    }

    private sealed partial class Builder(IReadOnlyList<FlowPage> pages)
    {
        private readonly FlowStyles _styles = new(pages);
        private readonly StringBuilder _out = new();
        public List<FlowImage> Media { get; } = [];
        private readonly Dictionary<string, int> _media = [];
        private int _drawn;
        public SortedSet<string> Fonts { get; } = [];

        public string Styles()
        {
            string heads = string.Concat(Enumerable.Range(1, 3).Select(n => $"<w:style w:type=\"paragraph\" w:styleId=\"Ttulo{n}\"><w:name w:val=\"heading {n}\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:qFormat/><w:pPr><w:keepNext/><w:outlineLvl w:val=\"{n - 1}\"/></w:pPr></w:style>"));
            string font = Esc(_styles.Family);
            return Xml + $"<w:styles {Ns}><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"{font}\" w:hAnsi=\"{font}\" w:cs=\"{font}\" w:eastAsia=\"{font}\"/><w:sz w:val=\"{I(_styles.Body * 2)}\"/><w:szCs w:val=\"{I(_styles.Body * 2)}\"/><w:lang w:val=\"{Texts.DocumentLanguage}\"/></w:rPr></w:rPrDefault>"
                + "<w:pPrDefault><w:pPr><w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults><w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/><w:qFormat/></w:style>" + heads + "</w:styles>";
        }

        /// <summary>Lo que falta para llenar la página se quita de los huecos grandes: si la letra del equipo es algo más ancha y una línea se parte, el
        /// final no salta a otra hoja.</summary>
        private double _slack, _given;
        private int? _field;
        public List<(string Kind, string Xml)> Parts { get; } = [];

        /// <summary>La cabecera y el pie de unas páginas. Si llevan cifras que cambian, tienen que ser el número de la página: Word lo pondrá solo.</summary>
        private static (List<FlowItem> Above, List<FlowItem> Below, HashSet<string> Keys) Edges(FlowPage[] pages)
        {
            HashSet<string> keys = FlowStyles.Repeated(pages, 2);
            keys.RemoveWhere(k =>
            {
                FlowItem?[] seen = [.. pages.Select(p => p.Items.FirstOrDefault(i => FlowStyles.IsEdge(i, p) && FlowStyles.Key(i) == k))];
                if (seen.Any(i => i is null)) return true;
                string[][] digits = [.. seen.Select(i => FlowStyles.Digits().Matches(SheetWriter.Plain(i!)).Select(m => m.Value).ToArray())];
                return Enumerable.Range(0, digits[0].Length).Any(n => digits.Any(d => d[n] != digits[0][n]) && Enumerable.Range(0, pages.Length).Any(p => digits[p][n] != (pages[p].Index + 1).ToString()));
            });
            // Solo si todo lo demás queda por dentro: una cabecera con texto propio por encima no se puede separar.
            FlowPage first = pages[0];
            FlowItem[] found = [.. first.Items.Where(i => FlowStyles.IsEdge(i, first) && keys.Contains(FlowStyles.Key(i)))];
            var above = found.Where(i => i.Box.Bottom > first.Height / 2).ToList();
            var below = found.Where(i => i.Box.Bottom <= first.Height / 2).ToList();
            IEnumerable<PdfContentBounds> Rest(FlowPage p) => p.Items.Where(i => !(FlowStyles.IsEdge(i, p) && keys.Contains(FlowStyles.Key(i)))).Select(i => i.Box);
            if (above.Count > 0 && above.Min(i => i.Box.Bottom) is var low && pages.Any(p => Rest(p).Any(b => b.Top > low + 2))) above.Clear();
            if (below.Count > 0 && below.Max(i => i.Box.Top) is var high && pages.Any(p => Rest(p).Any(b => b.Bottom < high - 2))) below.Clear();
            return (above, below, [.. above.Concat(below).Select(FlowStyles.Key)]);
        }

        public string Body()
        {
            for (int from = 0; from < pages.Count;)
            {
                int to = from + 1;
                while (to < pages.Count && Math.Abs(pages[to].Width - pages[from].Width) < 2 && Math.Abs(pages[to].Height - pages[from].Height) < 2) to++;
                FlowPage[] same = [.. pages.Skip(from).Take(to - from)];
                double w = same[0].Width, h = same[0].Height;
                string edges = "", numbers = "";
                double head = 0, foot = 0;
                (List<FlowItem> above, List<FlowItem> below, HashSet<string> keys) = Edges(same);
                same = [.. same.Select(p => p with { Items = [.. p.Items.Where(i => !(FlowStyles.IsEdge(i, p) && keys.Contains(FlowStyles.Key(i))))] })];
                PdfContentBounds[] boxes = [.. same.SelectMany(p => p.Items).Concat(above).Concat(below).Select(i => i.Box)];
                PdfContentBounds[] body = [.. same.SelectMany(p => p.Items).Select(i => i.Box)];
                double left = boxes.Length == 0 ? 56 : Math.Clamp(boxes.Min(b => b.Left), 0, w * 0.4), right = boxes.Length == 0 ? w - 56 : Math.Clamp(boxes.Max(b => b.Right), w * 0.6, w);
                double top = body.Length == 0 ? h - 56 : Math.Clamp(body.Max(b => b.Top) + 2, h * 0.4, h), bottom = body.Length == 0 ? 56 : Math.Clamp(body.Min(b => b.Bottom) * 0.5, 0, 36);
                if (above.Count > 0)
                {
                    head = Math.Max(0, h - above.Max(i => i.Box.Top) - 2);
                    top = Math.Min(top, above.Min(i => i.Box.Bottom) - 1);
                    edges += Part("header", above, h - head);
                }
                if (below.Count > 0)
                {
                    double high = below.Max(i => i.Box.Top) + 2;
                    foot = Math.Max(0, below.Min(i => i.Box.Bottom) - 4);
                    bottom = Math.Max(high, Math.Min(bottom, high));
                    edges += Part("footer", below, high);
                }
                if (above.Concat(below).Any(i => FlowStyles.Key(i).Contains('#'))) numbers = $"<w:pgNumType w:start=\"{same[0].Index + 1}\"/>";
                for (int p = 0; p < same.Length; p++) { _slack = Math.Min(40, h * 0.045); Items(same[p].Items, left, right, top, p > 0, cell: false); }
                string section = $"<w:sectPr>{edges}<w:pgSz w:w=\"{I(w * 20)}\" w:h=\"{I(h * 20)}\"{(w > h ? " w:orient=\"landscape\"" : "")}/><w:pgMar w:top=\"{I((h - top) * 20)}\" w:right=\"{I((w - right) * 20)}\" w:bottom=\"{I(bottom * 20)}\" w:left=\"{I(left * 20)}\" w:header=\"{I(head * 20)}\" w:footer=\"{I(foot * 20)}\" w:gutter=\"0\"/>{numbers}</w:sectPr>";

                string Part(string kind, List<FlowItem> items, double y)
                {
                    int start = _out.Length;
                    (_field, _slack) = (same[0].Index + 1, 0);
                    Items([.. items.OrderByDescending(i => i.Box.Top)], left, right, y, false, cell: false);
                    _field = null;
                    Parts.Add((kind, _out.ToString(start, _out.Length - start)));
                    _out.Length = start;
                    return $"<w:{kind}Reference w:type=\"default\" r:id=\"rIdP{Parts.Count}\"/>";
                }
                // La última va suelta al final del documento; las demás, dentro de un párrafo.
                _out.Append(to == pages.Count ? section : $"<w:p><w:pPr><w:spacing w:line=\"20\" w:lineRule=\"exact\"/>{section}</w:pPr></w:p>");
                from = to;
            }
            return _out.ToString();
        }

        /// <summary>Lo de una página o una celda, de arriba abajo. <paramref name="y"/> es por dónde va el texto: el hueco de cada cosa se calcula desde ahí,
        /// así que lo que se desvía una línea se corrige en la siguiente.</summary>
        private void Items(IReadOnlyList<FlowItem> items, double left, double right, double y, bool newPage, bool cell)
        {
            bool table = false;
            if (newPage && (items.Count == 0 || items[0] is FlowTable)) { Spacer(1, true); y -= 1; newPage = false; }
            foreach (FlowItem item in items)
            {
                switch (item)
                {
                    case FlowText t: y = Text(t, left, right, y, newPage, cell); table = false; break;
                    case FlowLine l:
                    {
                        double size = l.Parts.Max(p => p.Size), line = Math.Max(size * 1.17, l.Box.Height), before = Before(l.Box, line, y, cell);
                        var tabs = new StringBuilder();
                        foreach (FlowText p in l.Parts.Skip(1))
                            tabs.Append(p.Align == TextAlign.Right ? $"<w:tab w:val=\"right\" w:pos=\"{Math.Max(1, I((p.Box.Right - left) * 20))}\"/>" : $"<w:tab w:val=\"left\" w:pos=\"{Math.Max(1, I((p.Box.Left - left) * 20))}\"/>");
                        _out.Append("<w:p><w:pPr>").Append(newPage ? "<w:pageBreakBefore/>" : "").Append($"<w:tabs>{tabs}</w:tabs>").Append(Spacing(before, line)).Append(Indent(l.Box.Left - left, 0)).Append("</w:pPr>");
                        for (int i = 0; i < l.Parts.Count; i++) { if (i > 0) _out.Append("<w:r><w:tab/></w:r>"); if (l.Parts[i].Mark is { } mark) Runs([l.Parts[i].Runs[0] with { Text = mark + " " }]); Runs(l.Parts[i].Runs); }
                        _out.Append("</w:p>");
                        y -= before + line;
                        table = false;
                        break;
                    }
                    case FlowImage i:
                    {
                        double before = Give(Math.Max(0, y - i.Box.Top), cell);
                        int id = Stored(i);
                        long cx = (long)(i.Box.Width * 12700), cy = (long)(i.Box.Height * 12700);
                        _out.Append("<w:p><w:pPr>").Append(newPage ? "<w:pageBreakBefore/>" : "").Append($"<w:spacing w:before=\"{I(before * 20)}\" w:after=\"0\"/>").Append(Indent(i.Box.Left - left, 0)).Append("</w:pPr><w:r><w:rPr><w:sz w:val=\"2\"/></w:rPr>")
                            .Append($"<w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"><wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:docPr id=\"{++_drawn}\" name=\"Imagen {id}\"/><a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">")
                            .Append($"<pic:pic><pic:nvPicPr><pic:cNvPr id=\"{id}\" name=\"Imagen {id}\"/><pic:cNvPicPr/></pic:nvPicPr><pic:blipFill><a:blip r:embed=\"rIdM{id}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>")
                            .Append($"<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>");
                        y -= before + i.Box.Height + 1;
                        table = false;
                        break;
                    }
                    case FlowRule r:
                    {
                        double before = Give(Math.Max(0, y - r.Box.Top - 2), cell);
                        _out.Append("<w:p><w:pPr>").Append(newPage ? "<w:pageBreakBefore/>" : "").Append("<w:pBdr><w:bottom w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"808080\"/></w:pBdr>").Append(Spacing(before, 2)).Append(Indent(r.Box.Left - left, right - r.Box.Right)).Append("</w:pPr></w:p>");
                        y -= before + 2;
                        table = false;
                        break;
                    }
                    case FlowTable t:
                    {
                        double gap = y - t.Box.Top;
                        if (gap > 1.5 || table) { double given = Give(Math.Max(1, gap), cell); Spacer(given, false); y -= given; y -= _given; _given = 0; }
                        Table(t, left);
                        y = Math.Min(y, t.Box.Bottom);
                        table = true;
                        break;
                    }
                }
                newPage = false;
                // La cuenta sigue por donde iría sin haber cedido nada: si no, el hueco siguiente lo devolvería.
                y -= _given;
                _given = 0;
            }
            // Una celda acaba siempre en un párrafo, y también lo pide Word detrás de una tabla.
            if (cell ? items.Count == 0 || items[^1] is FlowTable : table) Spacer(1, false);
        }

        /// <summary>La misma imagen, repetida en cien páginas, va una sola vez en el fichero.</summary>
        private int Stored(FlowImage i)
        {
            string print = System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(i.Data));
            if (!_media.TryGetValue(print, out int id)) { Media.Add(i); _media[print] = id = Media.Count; }
            return id;
        }

        private void Spacer(double height, bool newPage) => _out.Append("<w:p><w:pPr>").Append(newPage ? "<w:pageBreakBefore/>" : "").Append($"<w:spacing w:before=\"0\" w:after=\"0\" w:line=\"{Math.Max(20, I(height * 20))}\" w:lineRule=\"exact\"/><w:rPr><w:sz w:val=\"2\"/></w:rPr></w:pPr></w:p>");

        private double Before(PdfContentBounds box, double taken, double y, bool cell) => Give(Math.Max(0, y - ((box.Top + box.Bottom) / 2 + taken / 2)), cell);
        /// <summary>El hueco, menos lo que le toque ceder.</summary>
        private double Give(double gap, bool cell)
        {
            if (cell || gap < 14 || _slack <= 0) return gap;
            double given = Math.Min(_slack, gap * 0.35);
            _slack -= given;
            _given += given;
            return gap - given;
        }
        private static string Spacing(double before, double line) => $"<w:spacing w:before=\"{I(before * 20)}\" w:after=\"0\" w:line=\"{Math.Max(20, I(line * 20))}\" w:lineRule=\"exact\"/>";
        private static string Indent(double left, double right, double hanging = 0)
        {
            int l = I(Math.Max(0, left) * 20), r = I(Math.Max(0, right) * 20), h = I(hanging * 20);
            return l == 0 && r == 0 && h == 0 ? "" : $"<w:ind w:left=\"{l}\" w:right=\"{r}\"{(h > 0 ? $" w:hanging=\"{h}\"" : "")}/>";
        }

        private double Text(FlowText t, double left, double right, double y, bool newPage, bool cell = false)
        {
            double line = t.Leading > 0 ? t.Leading : Math.Max(t.Size * 1.17, t.Box.Height / Math.Max(1, t.Lines)), before = Before(t.Box, line * t.Lines, y, cell);
            int level = _styles.Level(t);
            bool bullet = level == 0 && t.Bullet;
            string? back = t.Runs.Select(r => r.Back).Distinct().ToArray() is [{ } one] ? one : null;
            double after = right - t.Box.Right, from = t.Box.Left - left;
            string jc = "", indent;
            if (t.Align == TextAlign.Center)
            {
                double off = (t.Box.Left + t.Box.Right) / 2 - (left + right) / 2;
                (jc, indent) = ("<w:jc w:val=\"center\"/>", Indent(Math.Max(0, off * 2), Math.Max(0, -off * 2)));
            }
            else if (t.Align == TextAlign.Right) (jc, indent) = ("<w:jc w:val=\"right\"/>", Indent(0, after));
            else
            {
                // Una línea sola no necesita tope por la derecha; un párrafo sí, con algo de holgura por si la letra del equipo es más ancha.
                double limit = t.Lines < 2 ? 0 : t.Justified ? after : after - t.Size;
                double hang = t.Hang;
                (jc, indent) = (t.Justified ? "<w:jc w:val=\"both\"/>" : "", Indent(from + hang, limit > 4 ? limit : 0, hang));
            }
            _out.Append("<w:p><w:pPr>").Append(level > 0 ? $"<w:pStyle w:val=\"Ttulo{level}\"/>" : "").Append(newPage ? "<w:pageBreakBefore/>" : "")
                .Append(bullet ? $"<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"{("–—-".Contains(t.Mark![0]) ? 2 : 1)}\"/></w:numPr>" : "").Append(back is null ? "" : $"<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"{back}\"/>").Append(t.Mark is not null && !bullet ? $"<w:tabs><w:tab w:val=\"left\" w:pos=\"{I((t.Box.Left - left + t.Hang) * 20)}\"/></w:tabs>" : "").Append(Spacing(before, line)).Append(indent).Append(jc).Append("</w:pPr>");
            if (t.Mark is not null && !bullet) { Runs([t.Runs[0] with { Text = t.Mark, Back = back is null ? t.Runs[0].Back : null }]); _out.Append("<w:r><w:tab/></w:r>"); }
            Runs(back is null ? t.Runs : [.. t.Runs.Select(r => r with { Back = null })]);
            _out.Append("</w:p>");
            return y - before - line * t.Lines;
        }

        private void Runs(IReadOnlyList<FlowRun> runs)
        {
            foreach (FlowRun r in runs)
            {
                string font = FlowStyles.FontName(r.Family);
                Fonts.Add(font);
                _out.Append("<w:r><w:rPr>").Append(font == _styles.Family ? "" : $"<w:rFonts w:ascii=\"{Esc(font)}\" w:hAnsi=\"{Esc(font)}\" w:cs=\"{Esc(font)}\"/>").Append(r.Bold ? "<w:b/>" : "").Append(r.Italic ? "<w:i/>" : "")
                    .Append(r.Color == "000000" ? "" : $"<w:color w:val=\"{r.Color}\"/>").Append(r.Size == _styles.Body ? "" : $"<w:sz w:val=\"{I(r.Size * 2)}\"/><w:szCs w:val=\"{I(r.Size * 2)}\"/>").Append(r.Back is null ? "" : $"<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"{r.Back}\"/>")
                    .Append("</w:rPr>");
                // En una cabecera o un pie, el número de la página lo pone Word.
                if (_field is { } number && FlowStyles.Digits().Matches(r.Text).FirstOrDefault(m => m.Value == number.ToString()) is { } at)
                {
                    int open = _out.ToString().LastIndexOf("<w:r><w:rPr>", StringComparison.Ordinal);
                    string look = _out.ToString(open, _out.Length - open);
                    _out.Append(T(r.Text[..at.Index])).Append("</w:r><w:fldSimple w:instr=\" PAGE \">").Append(look).Append(T(at.Value)).Append("</w:r></w:fldSimple>").Append(look).Append(T(r.Text[(at.Index + at.Length)..])).Append("</w:r>");
                    _field = null;
                    continue;
                }
                _out.Append(T(r.Text)).Append("</w:r>");
                static string T(string text) => $"<w:t xml:space=\"preserve\">{Esc(text)}</w:t>";
            }
        }

        private void Table(FlowTable t, double left)
        {
            int columns = t.Columns.Count - 1, rows = t.Rows.Count - 1;
            string line = $"w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"{t.Color}\"", none = "w:val=\"nil\"", b = t.Ruled ? line : none, v = t.Lines == TableLines.Grid ? line : none;
            _out.Append($"<w:tbl><w:tblPr><w:tblW w:w=\"{I(t.Box.Width * 20)}\" w:type=\"dxa\"/><w:tblInd w:w=\"{I((t.Box.Left - left) * 20)}\" w:type=\"dxa\"/><w:tblBorders><w:top {b}/><w:left {v}/><w:bottom {b}/><w:right {v}/><w:insideH {b}/><w:insideV {v}/></w:tblBorders>"
                + "<w:tblLayout w:type=\"fixed\"/><w:tblCellMar><w:left w:w=\"0\" w:type=\"dxa\"/><w:right w:w=\"0\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr><w:tblGrid>");
            for (int c = 0; c < columns; c++) _out.Append($"<w:gridCol w:w=\"{Math.Max(1, I((t.Columns[c + 1] - t.Columns[c]) * 20))}\"/>");
            _out.Append("</w:tblGrid>");
            for (int r = 0; r < rows; r++)
            {
                double height = t.Rows[r] - t.Rows[r + 1];
                _out.Append($"<w:tr><w:trPr><w:trHeight w:val=\"{Math.Max(1, I(height * 20))}\" w:hRule=\"atLeast\"/></w:trPr>");
                for (int c = 0; c < columns;)
                {
                    FlowCell? cell = t.Cells.FirstOrDefault(x => r >= x.Row && r < x.Row + x.RowSpan && c >= x.Column && c < x.Column + x.ColumnSpan);
                    int span = cell?.ColumnSpan ?? 1;
                    double x0 = t.Columns[c], x1 = t.Columns[Math.Min(columns, c + span)];
                    _out.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{I((x1 - x0) * 20)}\" w:type=\"dxa\"/>").Append(span > 1 ? $"<w:gridSpan w:val=\"{span}\"/>" : "")
                        .Append(cell is { RowSpan: > 1 } ? cell.Row == r ? "<w:vMerge w:val=\"restart\"/>" : "<w:vMerge/>" : "").Append(cell?.Fill is { } fill ? $"<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"{fill}\"/>" : "").Append("</w:tcPr>");
                    Items(cell is not null && cell.Row == r ? cell.Items : [], x0, x1, t.Rows[r], false, cell: true);
                    _out.Append("</w:tc>");
                    c += span;
                }
                _out.Append("</w:tr>");
            }
            _out.Append("</w:tbl>");
        }
    }

    /// <summary>El texto de un punto de lista, sin su marca: la pone el programa.</summary>
    internal static IReadOnlyList<FlowRun> Unmarked(IReadOnlyList<FlowRun> runs)
    {
        string first = runs[0].Text[1..].TrimStart();
        return first.Length > 0 ? [runs[0] with { Text = first }, .. runs.Skip(1)] : runs.Count > 1 ? [runs[1] with { Text = runs[1].Text.TrimStart() }, .. runs.Skip(2)] : [runs[0] with { Text = "" }];
    }
}

using System.Text;
using CalioPdf.Core.Editing;
using KillerPdf.Engine.Documents;
using static CalioPdf.Core.Conversion.Package;

namespace CalioPdf.Core.Conversion;

/// <summary>PowerPoint: una diapositiva por página, con cada texto, tabla e imagen en su sitio y editable.</summary>
public static class SlideWriter
{
    private const string Ns = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\"";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/", Types = "application/vnd.openxmlformats-officedocument.presentationml.";
    private const string EmptyTree = "<p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"0\" cy=\"0\"/></a:xfrm></p:grpSpPr>";

    public static byte[] Write(IReadOnlyList<FlowPage> pages)
    {
        var zip = new Package();
        double width = pages[0].Width, height = pages[0].Height;
        int media = 0;
        for (int n = 0; n < pages.Count; n++)
        {
            FlowPage page = pages[n];
            double k = Math.Min(width / page.Width, height / page.Height), dx = (width - page.Width * k) / 2, dy = (height - page.Height * k) / 2;
            var shapes = new StringBuilder();
            var rels = new StringBuilder($"<Relationship Id=\"rId1\" Type=\"{Rel}slideLayout\" Target=\"../slideLayouts/slideLayout1.xml\"/>");
            int id = 1;
            string Place(PdfContentBounds b, string tag = "a:xfrm") => $"<{tag}><a:off x=\"{E(dx + b.Left * k)}\" y=\"{E(dy + (page.Height - b.Top) * k)}\"/><a:ext cx=\"{E(Math.Max(1, b.Width * k))}\" cy=\"{E(Math.Max(0, b.Height * k))}\"/></{tag}>";
            Draw(page.Items);
            Draw(page.Dashes);
            zip.Add($"ppt/slides/slide{n + 1}.xml", Xml + $"<p:sld {Ns}><p:cSld><p:spTree>{EmptyTree}{shapes}</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>");
            zip.Add($"ppt/slides/_rels/slide{n + 1}.xml.rels", Xml + $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{rels}</Relationships>");

            void Draw(IEnumerable<FlowItem> items)
            {
                foreach (FlowItem item in items)
                    switch (item)
                    {
                        case FlowText t: Text(t); break;
                        case FlowLine l: foreach (FlowText t in l.Parts) Text(t); break;
                        // Un recuadro: su fondo o su marco, y encima lo que lleve, cada cosa en su sitio.
                        case FlowTable { Cells.Count: 1 } b:
                            shapes.Append($"<p:sp><p:nvSpPr><p:cNvPr id=\"{++id}\" name=\"Recuadro {id}\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr>{Place(b.Box)}<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom>{(b.Cells[0].Fill is { } paper ? $"<a:solidFill><a:srgbClr val=\"{paper}\"/></a:solidFill>" : "<a:noFill/>")}"
                                + $"<a:ln{(b.Ruled ? $" w=\"6350\"><a:solidFill><a:srgbClr val=\"{b.Color}\"/></a:solidFill>" : "><a:noFill/>")}</a:ln></p:spPr><p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:endParaRPr lang=\"{Texts.DocumentLanguage}\"/></a:p></p:txBody></p:sp>");
                            Draw(b.Cells[0].Items);
                            break;
                        case FlowTable { Ruled: false } c: Draw(c.Cells.SelectMany(x => x.Items)); break;
                        case FlowTable t: Table(t); Draw(Photos(t.Cells.SelectMany(c => c.Items))); break;
                        case FlowRule r: shapes.Append($"<p:cxnSp><p:nvCxnSpPr><p:cNvPr id=\"{++id}\" name=\"Línea {id}\"/><p:cNvCxnSpPr/><p:nvPr/></p:nvCxnSpPr><p:spPr>{Place(r.Box with { Bottom = r.Box.Top })}<a:prstGeom prst=\"line\"><a:avLst/></a:prstGeom><a:ln w=\"9525\"><a:solidFill><a:srgbClr val=\"808080\"/></a:solidFill></a:ln></p:spPr></p:cxnSp>"); break;
                        case FlowImage i:
                            string file = $"imagen{++media}.{(i.Jpeg ? "jpg" : "png")}";
                            zip.Add("ppt/media/" + file, i.Data, store: true);
                            rels.Append($"<Relationship Id=\"rIdM{media}\" Type=\"{Rel}image\" Target=\"../media/{file}\"/>");
                            shapes.Append($"<p:pic><p:nvPicPr><p:cNvPr id=\"{++id}\" name=\"Imagen {id}\"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed=\"rIdM{media}\"/><a:stretch><a:fillRect/></a:stretch></p:blipFill><p:spPr>{Place(i.Box)}<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr></p:pic>");
                            break;
                    }
            }
            void Text(FlowText t)
            {
                // Una línea sola no se parte aunque la letra del equipo sea más ancha; un párrafo lleva un poco de holgura.
                PdfContentBounds box = t.Lines > 1 ? new(t.Box.Left, t.Box.Bottom, t.Box.Right + t.Size * 0.5, t.Box.Top) : t.Box;
                shapes.Append($"<p:sp><p:nvSpPr><p:cNvPr id=\"{++id}\" name=\"Texto {id}\"/><p:cNvSpPr txBox=\"1\"/><p:nvPr/></p:nvSpPr><p:spPr>{Place(box)}<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom><a:noFill/></p:spPr>"
                    + $"<p:txBody><a:bodyPr wrap=\"{(t.Lines > 1 ? "square" : "none")}\" lIns=\"0\" tIns=\"0\" rIns=\"0\" bIns=\"0\" anchor=\"ctr\"><a:noAutofit/></a:bodyPr><a:lstStyle/>{Paragraph(t, k)}</p:txBody></p:sp>");
            }
            void Table(FlowTable t)
            {
                shapes.Append($"<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"{++id}\" name=\"Tabla {id}\"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr>{Place(t.Box, "p:xfrm")}<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/table\"><a:tbl><a:tblPr/><a:tblGrid>");
                for (int c = 0; c + 1 < t.Columns.Count; c++) shapes.Append($"<a:gridCol w=\"{E((t.Columns[c + 1] - t.Columns[c]) * k)}\"/>");
                shapes.Append("</a:tblGrid>");
                for (int r = 0; r + 1 < t.Rows.Count; r++)
                {
                    shapes.Append($"<a:tr h=\"{E((t.Rows[r] - t.Rows[r + 1]) * k)}\">");
                    for (int c = 0; c + 1 < t.Columns.Count; c++)
                    {
                        FlowCell? cell = t.Cells.FirstOrDefault(x => r >= x.Row && r < x.Row + x.RowSpan && c >= x.Column && c < x.Column + x.ColumnSpan);
                        bool own = cell is null || cell.Row == r && cell.Column == c;
                        string span = cell is null ? "" : own ? (cell.RowSpan > 1 ? $" rowSpan=\"{cell.RowSpan}\"" : "") + (cell.ColumnSpan > 1 ? $" gridSpan=\"{cell.ColumnSpan}\"" : "") : (cell.Column < c ? " hMerge=\"1\"" : "") + (cell.Row < r ? " vMerge=\"1\"" : "");
                        string text = own && cell is not null ? string.Concat(Lines(cell.Items).Select(x => Paragraph(x, k))) : "";
                        string line = $"w=\"6350\"><a:solidFill><a:srgbClr val=\"{t.Color}\"/></a:solidFill></a:ln", side = t.Lines == TableLines.Grid ? line : "w=\"0\"><a:noFill/></a:ln";
                        shapes.Append($"<a:tc{span}><a:txBody><a:bodyPr/><a:lstStyle/>{(text.Length > 0 ? text : $"<a:p><a:endParaRPr lang=\"{Texts.DocumentLanguage}\" sz=\"600\"/></a:p>")}</a:txBody><a:tcPr marL=\"36000\" marR=\"36000\" marT=\"18000\" marB=\"18000\">"
                            + $"<a:lnL {side}L><a:lnR {side}R><a:lnT {line}T><a:lnB {line}B>{(cell?.Fill is { } fill ? $"<a:solidFill><a:srgbClr val=\"{fill}\"/></a:solidFill>" : "<a:noFill/>")}</a:tcPr></a:tc>");
                    }
                    shapes.Append("</a:tr>");
                }
                shapes.Append("</a:tbl></a:graphicData></a:graphic></p:graphicFrame>");
            }
        }

        zip.Add("[Content_Types].xml", Xml + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Default Extension=\"png\" ContentType=\"image/png\"/><Default Extension=\"jpg\" ContentType=\"image/jpeg\"/>"
            + $"<Override PartName=\"/ppt/presentation.xml\" ContentType=\"{Types}presentation.main+xml\"/><Override PartName=\"/ppt/slideMasters/slideMaster1.xml\" ContentType=\"{Types}slideMaster+xml\"/><Override PartName=\"/ppt/slideLayouts/slideLayout1.xml\" ContentType=\"{Types}slideLayout+xml\"/>"
            + "<Override PartName=\"/ppt/theme/theme1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.theme+xml\"/>" + string.Concat(pages.Select((_, i) => $"<Override PartName=\"/ppt/slides/slide{i + 1}.xml\" ContentType=\"{Types}slide+xml\"/>")) + "</Types>");
        zip.Add("_rels/.rels", Rels($"<Relationship Id=\"rId1\" Type=\"{Rel}officeDocument\" Target=\"ppt/presentation.xml\"/>"));
        zip.Add("ppt/presentation.xml", Xml + $"<p:presentation {Ns}><p:sldMasterIdLst><p:sldMasterId id=\"2147483648\" r:id=\"rId1\"/></p:sldMasterIdLst><p:sldIdLst>{string.Concat(pages.Select((_, i) => $"<p:sldId id=\"{256 + i}\" r:id=\"rId{i + 3}\"/>"))}</p:sldIdLst><p:sldSz cx=\"{E(width)}\" cy=\"{E(height)}\"/><p:notesSz cx=\"6858000\" cy=\"9144000\"/></p:presentation>");
        zip.Add("ppt/_rels/presentation.xml.rels", Rels($"<Relationship Id=\"rId1\" Type=\"{Rel}slideMaster\" Target=\"slideMasters/slideMaster1.xml\"/><Relationship Id=\"rId2\" Type=\"{Rel}theme\" Target=\"theme/theme1.xml\"/>"
            + string.Concat(pages.Select((_, i) => $"<Relationship Id=\"rId{i + 3}\" Type=\"{Rel}slide\" Target=\"slides/slide{i + 1}.xml\"/>"))));
        zip.Add("ppt/slideMasters/slideMaster1.xml", Xml + $"<p:sldMaster {Ns}><p:cSld><p:bg><p:bgPr><a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill><a:effectLst/></p:bgPr></p:bg><p:spTree>{EmptyTree}</p:spTree></p:cSld><p:clrMap bg1=\"lt1\" tx1=\"dk1\" bg2=\"lt2\" tx2=\"dk2\" accent1=\"accent1\" accent2=\"accent2\" accent3=\"accent3\" accent4=\"accent4\" accent5=\"accent5\" accent6=\"accent6\" hlink=\"hlink\" folHlink=\"folHlink\"/>"
            + "<p:sldLayoutIdLst><p:sldLayoutId id=\"2147483649\" r:id=\"rId1\"/></p:sldLayoutIdLst></p:sldMaster>");
        zip.Add("ppt/slideMasters/_rels/slideMaster1.xml.rels", Rels($"<Relationship Id=\"rId1\" Type=\"{Rel}slideLayout\" Target=\"../slideLayouts/slideLayout1.xml\"/><Relationship Id=\"rId2\" Type=\"{Rel}theme\" Target=\"../theme/theme1.xml\"/>"));
        zip.Add("ppt/slideLayouts/slideLayout1.xml", Xml + $"<p:sldLayout {Ns} type=\"blank\"><p:cSld name=\"En blanco\"><p:spTree>{EmptyTree}</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sldLayout>");
        zip.Add("ppt/slideLayouts/_rels/slideLayout1.xml.rels", Rels($"<Relationship Id=\"rId1\" Type=\"{Rel}slideMaster\" Target=\"../slideMasters/slideMaster1.xml\"/>"));
        string color(string tag, string rgb) => $"<a:{tag}><a:srgbClr val=\"{rgb}\"/></a:{tag}>";
        string fill3 = string.Concat(Enumerable.Repeat("<a:solidFill><a:schemeClr val=\"phClr\"/></a:solidFill>", 3)), font = "<a:latin typeface=\"Calibri\"/><a:ea typeface=\"\"/><a:cs typeface=\"\"/>";
        zip.Add("ppt/theme/theme1.xml", Xml + "<a:theme xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" name=\"PDF\"><a:themeElements><a:clrScheme name=\"PDF\">"
            + color("dk1", "000000") + color("lt1", "FFFFFF") + color("dk2", "44546A") + color("lt2", "E7E6E6") + color("accent1", "4472C4") + color("accent2", "ED7D31") + color("accent3", "A5A5A5") + color("accent4", "FFC000") + color("accent5", "5B9BD5") + color("accent6", "70AD47") + color("hlink", "0563C1") + color("folHlink", "954F72")
            + $"</a:clrScheme><a:fontScheme name=\"PDF\"><a:majorFont>{font}</a:majorFont><a:minorFont>{font}</a:minorFont></a:fontScheme><a:fmtScheme name=\"PDF\"><a:fillStyleLst>{fill3}</a:fillStyleLst><a:lnStyleLst>"
            + string.Concat(Enumerable.Repeat("<a:ln w=\"6350\"><a:solidFill><a:schemeClr val=\"phClr\"/></a:solidFill></a:ln>", 3)) + "</a:lnStyleLst><a:effectStyleLst>" + string.Concat(Enumerable.Repeat("<a:effectStyle><a:effectLst/></a:effectStyle>", 3)) + $"</a:effectStyleLst><a:bgFillStyleLst>{fill3}</a:bgFillStyleLst></a:fmtScheme></a:themeElements></a:theme>");
        return zip.Close();

        static string Rels(string all) => Xml + $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{all}</Relationships>";
    }

    private static IEnumerable<FlowItem> Photos(IEnumerable<FlowItem> items) => items.SelectMany(i => i is FlowImage ? [i] : i is FlowTable t ? Photos(t.Cells.SelectMany(c => c.Items)) : []);

    /// <summary>Los párrafos de una celda; los trozos que van en la misma línea, juntos.</summary>
    private static IEnumerable<FlowText> Lines(IEnumerable<FlowItem> items) => items.SelectMany(i => i is FlowLine l
        ? [l.Parts[0] with { Runs = [.. l.Parts.SelectMany((p, n) => n == 0 ? p.Runs : [p.Runs[0] with { Text = "  " + p.Mark + p.Runs[0].Text }, .. p.Runs.Skip(1)])] }] : FlowStyles.Texts([i]));

    private static long E(double points) => (long)Math.Round(points * 12700);

    private static string Paragraph(FlowText t, double k)
    {
        string align = t.Justified ? "just" : t.Align switch { TextAlign.Center => "ctr", TextAlign.Right => "r", _ => "l" };
        string leading = t.Leading > 0 ? $"<a:lnSpc><a:spcPts val=\"{I(t.Leading * k * 100)}\"/></a:lnSpc>" : "";
        return $"<a:p><a:pPr{(t.Mark is null ? "" : $" marL=\"{E(t.Hang * k)}\" indent=\"-{E(t.Hang * k)}\"")} algn=\"{align}\">{leading}</a:pPr>" + string.Concat((t.Mark is null ? t.Runs : [t.Runs[0] with { Text = t.Mark + "\t" }, .. t.Runs]).Select(r => $"<a:r><a:rPr lang=\"{Texts.DocumentLanguage}\" sz=\"{Math.Clamp(I(r.Size * k * 100), 100, 400000)}\"{(r.Bold ? " b=\"1\"" : "")}{(r.Italic ? " i=\"1\"" : "")}><a:solidFill><a:srgbClr val=\"{r.Color}\"/></a:solidFill>{(r.Back is null ? "" : $"<a:highlight><a:srgbClr val=\"{r.Back}\"/></a:highlight>")}"
            + $"<a:latin typeface=\"{Esc(FlowStyles.FontName(r.Family))}\"/><a:cs typeface=\"{Esc(FlowStyles.FontName(r.Family))}\"/></a:rPr><a:t>{Esc(r.Text)}</a:t></a:r>")) + "</a:p>";
    }
}

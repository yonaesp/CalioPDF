using System.Text;
using CalioPdf.Core.Editing;
using KillerPdf.Engine.Documents;
using static CalioPdf.Core.Conversion.Package;

namespace CalioPdf.Core.Conversion;

// «Igual que la página»: cada texto, tabla, imagen y raya en un cuadro con su sitio medido desde la esquina de la hoja.
public static partial class WordWriter
{
    private sealed partial class Builder
    {
        private const string Shape = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape", Photo = "http://schemas.openxmlformats.org/drawingml/2006/picture";
        private double _tall;

        public string Still()
        {
            for (int n = 0; n < pages.Count; n++)
            {
                FlowPage page = pages[n];
                _tall = page.Height;
                // Todo cuelga de un renglón casi sin alto: la página la hacen los cuadros.
                _out.Append("<w:p><w:pPr><w:spacing w:before=\"0\" w:after=\"0\" w:line=\"20\" w:lineRule=\"exact\"/>");
                string section = $"<w:sectPr><w:type w:val=\"nextPage\"/><w:pgSz w:w=\"{I(page.Width * 20)}\" w:h=\"{I(page.Height * 20)}\"{(page.Width > page.Height ? " w:orient=\"landscape\"" : "")}/><w:pgMar w:top=\"360\" w:right=\"360\" w:bottom=\"360\" w:left=\"360\" w:header=\"0\" w:footer=\"0\" w:gutter=\"0\"/></w:sectPr>";
                if (n + 1 < pages.Count) _out.Append(section);
                _out.Append("</w:pPr>");
                Put(page.Items);
                Put(page.Dashes);
                _out.Append("</w:p>");
                if (n + 1 == pages.Count) _out.Append(section);
            }
            return _out.ToString();
        }

        private void Put(IEnumerable<FlowItem> items)
        {
            Limits.Deep();
            foreach (FlowItem item in items)
                switch (item)
                {
                    case FlowText t: Box(t); break;
                    case FlowLine l: foreach (FlowText t in l.Parts) Box(t); break;
                    // Un recuadro: su fondo o su marco, y encima lo que lleve.
                    case FlowTable { Cells.Count: 1 } b:
                        Anchor(b.Box, $"<wps:wsp><wps:cNvSpPr/>{Look(b.Box, b.Cells[0].Fill, b.Ruled ? b.Color : null)}<wps:bodyPr/></wps:wsp>", Shape);
                        Put(b.Cells[0].Items);
                        break;
                    case FlowTable { Ruled: false } c: Put(c.Cells.SelectMany(x => x.Items)); break;
                    case FlowTable t:
                        Anchor(t.Box, Words(t.Box, Inside(() => { Table(t, t.Box.Left); Spacer(1, false); }), lines: 2, middle: false), Shape);
                        break;
                    case FlowRule r:
                        PdfContentBounds line = r.Box with { Bottom = r.Box.Top };
                        Anchor(line, $"<wps:wsp><wps:cNvCnPr/><wps:spPr>{Size(line)}<a:prstGeom prst=\"line\"><a:avLst/></a:prstGeom><a:ln w=\"6350\"><a:solidFill><a:srgbClr val=\"808080\"/></a:solidFill></a:ln></wps:spPr><wps:bodyPr/></wps:wsp>", Shape);
                        break;
                    case FlowImage i:
                        int id = Stored(i);
                        Anchor(i.Box, $"<pic:pic><pic:nvPicPr><pic:cNvPr id=\"{id}\" name=\"Imagen {id}\"/><pic:cNvPicPr/></pic:nvPicPr><pic:blipFill><a:blip r:embed=\"rIdM{id}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>"
                            + $"<pic:spPr>{Size(i.Box)}<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic>", Photo);
                        break;
                }
        }

        private void Box(FlowText t)
        {
            // Si al equipo le falta la letra, la que ponga puede ser más ancha: una línea sola lleva sitio de sobra por el lado que no manda, para que no se parta ni se corte.
            double spare = t.Lines > 1 ? t.Size * 0.5 : t.Box.Width * 0.3 + t.Size;
            PdfContentBounds box = t.Lines > 1 || t.Align is not (TextAlign.Center or TextAlign.Right) ? t.Box with { Right = t.Box.Right + spare }
                : t.Box with { Left = t.Box.Left - spare, Right = t.Box.Right + (t.Align == TextAlign.Center ? spare : 0) };
            // Un cuadro más bajo que sus renglones los corta.
            double lack = t.Lines * Math.Max(t.Leading, t.Leading > 0 ? 0 : t.Size * 1.3) - box.Height;
            if (lack > 0) box = box with { Bottom = box.Bottom - lack / 2, Top = box.Top + lack / 2 };
            Anchor(box, Words(box, Inside(() => Text(t, box.Left, box.Right, box.Bottom - 1000, false, cell: true)), t.Lines, middle: true), Shape);
        }

        /// <summary>Lo que escriba <paramref name="write"/>, aparte.</summary>
        private string Inside(Action write)
        {
            int start = _out.Length;
            write();
            string made = _out.ToString(start, _out.Length - start);
            _out.Length = start;
            return made;
        }

        private static string Words(PdfContentBounds box, string body, int lines, bool middle) =>
            $"<wps:wsp><wps:cNvSpPr txBox=\"1\"/>{Look(box, null, null)}<wps:txbx><w:txbxContent>{body}</w:txbxContent></wps:txbx>"
            + $"<wps:bodyPr wrap=\"{(lines > 1 ? "square" : "none")}\" lIns=\"0\" tIns=\"0\" rIns=\"0\" bIns=\"0\" anchor=\"{(middle ? "ctr" : "t")}\"><a:noAutofit/></wps:bodyPr></wps:wsp>";

        private static string Look(PdfContentBounds box, string? fill, string? edge)
        {
            static string Paint(string? color) => color is null ? "<a:noFill/>" : $"<a:solidFill><a:srgbClr val=\"{color}\"/></a:solidFill>";
            return $"<wps:spPr>{Size(box)}<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom>{Paint(fill)}<a:ln{(edge is null ? "" : " w=\"6350\"")}>{Paint(edge)}</a:ln></wps:spPr>";
        }

        private static long Emu(double points) => (long)Math.Round(points * 12700);
        private static string Extent(PdfContentBounds b) => $"cx=\"{Emu(Math.Max(1, b.Width))}\" cy=\"{Emu(Math.Max(0, b.Height))}\"";
        private static string Size(PdfContentBounds b) => $"<a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext {Extent(b)}/></a:xfrm>";

        private void Anchor(PdfContentBounds b, string what, string kind)
        {
            int id = ++_drawn;
            string drawing = $"<w:drawing><wp:anchor distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\" simplePos=\"0\" relativeHeight=\"{id}\" behindDoc=\"0\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\"><wp:simplePos x=\"0\" y=\"0\"/>"
                + $"<wp:positionH relativeFrom=\"page\"><wp:posOffset>{Emu(b.Left)}</wp:posOffset></wp:positionH><wp:positionV relativeFrom=\"page\"><wp:posOffset>{Emu(_tall - b.Top)}</wp:posOffset></wp:positionV>"
                + $"<wp:extent {Extent(b)}/><wp:effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/><wp:wrapNone/><wp:docPr id=\"{id}\" name=\"Cuadro {id}\"/><wp:cNvGraphicFramePr/>"
                + $"<a:graphic><a:graphicData uri=\"{kind}\">{what}</a:graphicData></a:graphic></wp:anchor></w:drawing>";
            // Los cuadros son de Word 2010: así lo piden él y los demás.
            _out.Append("<w:r>").Append(kind == Shape ? $"<mc:AlternateContent><mc:Choice Requires=\"wps\">{drawing}</mc:Choice></mc:AlternateContent>" : drawing).Append("</w:r>");
        }
    }
}

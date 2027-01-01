using System.IO.Compression;
using System.Text;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Printing;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;

/// <summary>«marcas»: encabezado y pie, marca de agua y Word, con PDF hechos aquí. Se mide lo pintado, no lo que dice la herramienta.</summary>
internal static class MarksTest
{
    private static int _bad, _seen;
    private static void Is(string what, bool good, object? detail = null)
    {
        _seen++;
        if (!good) { _bad++; Console.WriteLine($"FALLO {what} → {detail}"); }
    }

    private const double Mm = 72 / 25.4;

    /// <summary>La caja de lo pintado de un color, en milímetros desde cada lado de la página tal como se ve; null si no hay nada.</summary>
    private static (double Top, double Bottom, double Left, double Right, int Count)? Ink(PageBitmap p, Func<byte, byte, byte, bool> match, double scale = 2)
    {
        int l = int.MaxValue, t = int.MaxValue, r = -1, b = -1, count = 0;
        for (int y = 0; y < p.Height; y++)
            for (int x = 0; x < p.Width; x++)
                if ((y * p.Width + x) * 4 is var at && match(p.Bgra[at + 2], p.Bgra[at + 1], p.Bgra[at])) { (l, t, r, b) = (Math.Min(l, x), Math.Min(t, y), Math.Max(r, x), Math.Max(b, y)); count++; }
        double mm = scale * Mm;
        return count == 0 ? null : (t / mm, (p.Height - 1 - b) / mm, l / mm, (p.Width - 1 - r) / mm, count);
    }
    private static bool Red(byte r, byte g, byte b) => r > 150 && g < 110 && b < 110;
    private static bool Blue(byte r, byte g, byte b) => b > 150 && r < 110 && g < 110;
    private static bool Near(double a, double b, double by = 0.6) => Math.Abs(a - b) <= by;

    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var fonts = new FontResolver(SystemFontIndex.Build());
        ToolResult Do(string id, byte[] bytes, params string[] values)
        {
            DocumentTool tool = ToolCatalog.Find(id)!;
            Dictionary<string, string> asked = tool.Defaults();
            foreach (string v in values) { string[] kv = v.Split('=', 2); if (!asked.ContainsKey(kv[0])) throw new InvalidOperationException($"{id} no tiene «{kv[0]}»"); asked[kv[0]] = kv[1]; }
            return ToolCatalog.Run(tool, new ToolInput(bytes, "informe.pdf", asked, fonts));
        }
        string? Refused(Action act) { try { act(); return null; } catch (ToolError e) { return e.Message; } }
        PageBitmap See(byte[] b, int page) { using PdfiumDocument d = PdfiumDocument.Open(b); return d.Render(page, 2); }
        PageBitmap Print(byte[] b, int page) { using PdfiumDocument d = PdfiumDocument.Open(b); var (w, h) = d.GetGeometry(page).Displayed; return d.RenderForPrint(page, new PrintBox(0, 0, w, h), 2); }
        string Letters(byte[] b, int page) { using PdfiumDocument d = PdfiumDocument.Open(b); return string.Concat(d.GetText(page).Letters.Select(l => l.Text)).Replace(" ", ""); }

        // Seis páginas con un cuadro azul que llega casi a los bordes; la tercera, girada, y la cuarta, apaisada.
        var build = new PdfDocumentBuilder();
        for (int n = 0; n < 6; n++)
        {
            (double w, double h) = n == 3 ? (842.0, 595.0) : (595.0, 842.0);
            build.AddPage(w, h, new PdfContentStreamBuilder().SetFillRgb(0, 0, 1).Rectangle(5, 5, w - 10, 20).Fill().Rectangle(5, h - 25, w - 10, 20).Fill());
        }
        byte[] plain = new PdfIncrementalPageEditor(PdfDocument.Open(build.Build())).SetRotation(2, 90).Build();
        plain = new PdfIncrementalAnnotationEditor(PdfDocument.Open(plain)).AddPageLink(0, 100, 812, 50, 20, 4).Build();
        File.WriteAllBytes(Path.Combine(folder, "base.pdf"), plain);

        // ── Encabezado y pie ──
        byte[] made = Do("encabezado", plain, "ai=ARRIBA", "bd=ABAJO", "color=#FF0000", "arriba=30", "abajo=40", "izquierda=25", "derecha=15").Document!;
        for (int p = 0; p < 4; p++)
            Is($"márgenes en la página {p + 1}", Ink(See(made, p), Red) is { } at && Near(at.Top, 30) && Near(at.Bottom, 40) && Near(at.Left, 25) && Near(at.Right, 15), Ink(See(made, p), Red));
        made = Do("encabezado", plain, "bc={página} de {total}", "primero=10", "páginas=2-").Document!;
        Is("empezar por diez", Letters(made, 1).Contains("10de14") && Letters(made, 5).Contains("14de14") && !Letters(made, 0).Contains("de"), Letters(made, 1) + " " + Letters(made, 5));
        made = Do("encabezado", plain, "bc={página} de {total}").Document!;
        Is("sin decir nada, cada página con su número", Letters(made, 4).Contains("5de6"), Letters(made, 4));
        made = Do("encabezado", plain, "ac={fecha}", "fecha=iso").Document!;
        Is("la fecha, como se pide", Letters(made, 0).Contains(DateTime.Now.ToString("yyyy-MM-dd")), Letters(made, 0));
        byte[] twice = Do("encabezado", made, "bc=SEGUNDO", "añadir=sí").Document!, instead = Do("encabezado", made, "bc=SEGUNDO").Document!;
        Is("añadir sin quitar", Letters(twice, 0).Contains("SEGUNDO") && Letters(twice, 0).Contains(DateTime.Now.Year.ToString()), Letters(twice, 0));
        Is("y si no, lo cambia", Letters(instead, 0).Contains("SEGUNDO") && !Letters(instead, 0).Contains(DateTime.Now.Year.ToString()), Letters(instead, 0));
        Is("quitar los quita todos", PageMarks.Remove(twice).Bytes is var none && !Letters(none, 0).Contains("SEGUNDO") && Letters(none, 0).Length == Letters(plain, 0).Length, null);

        string logo = Path.Combine(folder, "logo.png");
        using (var bitmap = new SkiaSharp.SKBitmap(200, 100)) { bitmap.Erase(new SkiaSharp.SKColor(255, 0, 0)); using var png = File.Create(logo); bitmap.Encode(png, SkiaSharp.SKEncodedImageFormat.Png, 90); }
        foreach (string place in new[] { "ai", "ad", "bi", "bd", "ac" })
        {
            made = Do("encabezado", plain, "logo=" + logo, "logo-sitio=" + place, "logo-alto=15", "izquierda=12", "derecha=12").Document!;
            var at = Ink(See(made, 0), Red);
            Is($"logotipo en {place}", at is { } a && Near(place[0] == 'a' ? a.Top : a.Bottom, 10) && (place[1] == 'c' ? Near(a.Left, a.Right, 1) : Near(place[1] == 'i' ? a.Left : a.Right, 12)) && Near(210 - a.Left - a.Right, 30), at);
        }
        made = Do("encabezado", plain, "logo=" + logo, "logo-sitio=ai", "ai=Empresa", "color=#00AA00").Document!;
        Is("el texto va al lado del logotipo y no encima", Ink(See(made, 0), (r, g, b) => g > 120 && r < 110 && b < 110) is { } beside && beside.Left > 10 + 24, null);

        PdfContentBounds LinkOf(byte[] b) { PdfDocument d = PdfDocument.Open(b); double[] r = PdfAccess.NumberArray(d, PdfAccess.Get(d, (KillerPdf.Engine.Objects.PdfDictionary)PdfAccess.Resolve(d, ((KillerPdf.Engine.Objects.PdfArray)PdfAccess.Get(d, PdfAccess.Pages(d)[0].Dictionary, "Annots")!)[0]), "Rect"))!; return new(r[0], r[1], r[2], r[3]); }
        made = Do("encabezado", plain, "ac=TITULO", "bc=PIE", "color=#FF0000", "encoger=sí").Document!;
        for (int p = 0; p < 4; p++)
            Is($"encoger no tapa nada en la página {p + 1}", Ink(See(made, p), Red) is not null && Ink(See(made, p), Blue) is { } body && body.Top > 14 && body.Bottom > 14 && Near(body.Left, body.Right, 0.8), Ink(See(made, p), Blue));
        using (PdfiumDocument was = PdfiumDocument.Open(plain), now = PdfiumDocument.Open(made))
            Is("el papel sigue igual", Enumerable.Range(0, 6).All(p => Near(was.GetGeometry(p).Displayed.Width, now.GetGeometry(p).Displayed.Width) && Near(was.GetGeometry(p).Displayed.Height, now.GetGeometry(p).Displayed.Height)), null);
        Is("los enlaces van con la página", LinkOf(made) is var link && link.Top < 842 - 14 * Mm && link.Width < 50 && link.Width > 40, LinkOf(made));
        Is("si no cabe, lo dice", Refused(() => Do("encabezado", plain, "ac=A", "encoger=sí", "arriba=199")) is not null);
        Is("sin nada que poner, lo dice", Refused(() => Do("encabezado", plain)) is not null);

        // ── Marca de agua ──
        foreach (var (place, top, left) in new (string, int, int)[] { ("ai", 1, 1), ("ac", 1, 0), ("ad", 1, -1), ("ci", 0, 1), ("cc", 0, 0), ("cd", 0, -1), ("bi", -1, 1), ("bc", -1, 0), ("bd", -1, -1) })
            foreach (int page in new[] { 0, 2 })
            {
                made = Do("marca-de-agua", plain, "texto=COPIA", "color=#FF0000", "opacidad=100", "ancho=30", "ángulo=0", "sitio=" + place, "margen=20").Document!;
                var at = Ink(See(made, page), Red);
                bool tall = at is { } a && (top == 0 ? Near(a.Top, a.Bottom, 1.5) : Near(top > 0 ? a.Top : a.Bottom, 20, 1)), wide = at is { } b && (left == 0 ? Near(b.Left, b.Right, 2) : Near(left > 0 ? b.Left : b.Right, 20, 2));
                Is($"marca en {place}, página {page + 1}", tall && wide, at);
            }
        byte[] stamp = new PdfDocumentBuilder().AddBlankPage(200, 100).AddPage(200, 100, new PdfContentStreamBuilder().SetFillRgb(1, 0, 0).Rectangle(0, 0, 150, 100).Fill().SetFillRgb(1, 0, 0).Rectangle(50, 0, 150, 100).Fill()).Build();
        string other = Path.Combine(folder, "sello.pdf");
        File.WriteAllBytes(other, stamp);
        made = Do("marca-de-agua", plain, "tipo=pdf", "pdf=" + other, "hoja=2", "opacidad=100", "ancho=50", "ángulo=0", "sitio=bd", "margen=15").Document!;
        Is("una página de otro PDF", Ink(See(made, 0), Red) is { } from && Near(from.Right, 15, 1) && Near(from.Bottom, 15, 1) && Near(210 - from.Left - from.Right, 105, 1.5), Ink(See(made, 0), Red));
        made = Do("marca-de-agua", plain, "tipo=pdf", "pdf=" + other, "hoja=2", "opacidad=50", "ancho=50", "ángulo=0").Document!;
        // Donde se pisan los dos rectángulos no puede salir más oscuro: la transparencia es del conjunto.
        PageBitmap half = See(made, 0);
        HashSet<int> tones = [.. Enumerable.Range(0, half.Width).Select(x => (half.Height / 2 * half.Width + x) * 4).Where(k => half.Bgra[k + 2] > 200 && half.Bgra[k + 1] is > 20 and < 250).Select(k => half.Bgra[k + 1] / 8)];
        Is("medio transparente, y como un todo", tones.Count is 1 or 2 && tones.All(t => t is >= 14 and <= 17), string.Join(",", tones));
        Is("una página que no hay, lo dice", Refused(() => Do("marca-de-agua", plain, "tipo=pdf", "pdf=" + other, "hoja=3")) is not null);
        foreach (string kind in new[] { "texto", "pdf" })
            foreach (var (seen, screen, paper) in new[] { ("siempre", true, true), ("papel", false, true), ("pantalla", true, false) })
            {
                made = Do("marca-de-agua", plain, "tipo=" + kind, "texto=COPIA", "pdf=" + other, "hoja=2", "color=#FF0000", "opacidad=90", "ver=" + seen).Document!;
                Is($"{kind}, {seen}: en la pantalla", Ink(See(made, 1), Red) is not null == screen);
                Is($"{kind}, {seen}: en el papel", Ink(Print(made, 1), Red) is not null == paper);
                Is($"{kind}, {seen}: la capa", LayerView.Read(PdfDocument.Open(made)).Count == (seen == "siempre" ? 0 : 1), LayerView.Read(PdfDocument.Open(made)).Count);
                byte[] clean = PageMarks.Remove(made).Bytes;
                Is($"{kind}, {seen}: al quitarla no queda ni la capa", Ink(See(clean, 1), Red) is null && Ink(Print(clean, 1), Red) is null && LayerView.Read(PdfDocument.Open(clean)).Count == 0);
                if (kind == "pdf" && seen == "papel") File.WriteAllBytes(Path.Combine(folder, "solo-papel.pdf"), made);
            }
        Is("pares de un tramo", PageRange.Parse("2-5 pares", 6).SequenceEqual([1, 3]) && PageRange.Parse("3- impares, 2", 6).SequenceEqual([2, 4, 1]), string.Join(",", PageRange.Parse("2-5 pares", 6)));
        Is("y lo de siempre", PageRange.Parse("pares", 6).SequenceEqual([1, 3, 5]) && PageRange.Parse("1-2, última", 6).SequenceEqual([0, 1, 5]));

        // ── Word ──
        string Word(params string[] how) { ToolResult r = Do("a-word", File.ReadAllBytes("/workspace/bench-out/app/pruebas/impreso.pdf"), how); File.WriteAllBytes(Path.Combine(folder, $"word-{string.Join('-', how).Replace("=", "-")}.docx"), r.Files[0].Data); using var zip = new ZipArchive(new MemoryStream(r.Files[0].Data)); using var read = new StreamReader(zip.GetEntry("word/document.xml")!.Open(), Encoding.UTF8); string xml = read.ReadToEnd(); System.Xml.Linq.XDocument.Parse(xml); return xml; }
        string flows = Word("forma=fluye"), same = Word("forma=igual");
        string Said(string xml) => string.Concat(System.Xml.Linq.XDocument.Parse(xml).Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value)).Replace(" ", "");
        Is("igual que la página: en cuadros con su sitio", same.Contains("<wp:anchor") && same.Contains("<w:txbxContent>") && !flows.Contains("<wp:anchor"));
        Is("con las mismas letras en las dos formas", Said(flows).Order().SequenceEqual(Said(same).Order()), $"{Said(flows).Length} y {Said(same).Length}");

        Console.WriteLine(_bad == 0 ? $"bien    marcas: {_seen} comprobaciones" : $"{_bad} de {_seen} mal");
        return _bad == 0 ? 0 : 1;
    }
}

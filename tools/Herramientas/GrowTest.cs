using System.Text;
using System.Text.RegularExpressions;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

/// <summary>crecer: alargar y agrandar un texto que la página encierra (un recorte a su medida, algo dibujado después, una etiqueta) sin romper nada de lo demás.</summary>
internal static class GrowTest
{
    private static int _good, _bad;
    private static readonly TextEditService Service = new(new FontResolver(SystemFontIndex.Build()));

    private static void Check(string what, bool ok, string seen = "")
    {
        if (ok) _good++; else _bad++;
        Console.WriteLine($"{(ok ? "  bien  " : "  FALLO ")}{what}{(ok || seen.Length == 0 ? "" : " · " + seen)}");
    }

    private static byte[] Page(string content, string resources = "", string root = "")
    {
        string[] objects = [$"<</Type/Catalog/Pages 2 0 R{root}>>", "<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 595 842]>>",
            $"<</Type/Page/Parent 2 0 R/Resources<</Font<</F1 5 0 R>>{resources}>>/Contents 4 0 R>>", $"<</Length {content.Length}>>\nstream\n{content}\nendstream",
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>", "<</Type/OCG/Name(Oculta)>>"];
        var made = new StringBuilder("%PDF-1.7\n");
        var at = new List<int>();
        for (int i = 0; i < objects.Length; i++) { at.Add(made.Length); made.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        int table = made.Length;
        made.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int a in at) made.Append($"{a:0000000000} 00000 n \n");
        made.Append($"trailer\n<</Size {objects.Length + 1}/Root 1 0 R>>\nstartxref\n{table}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(made.ToString());
    }

    private static EditableBlock Block(byte[] pdf, string starts) => TextEditService.GetBlocks(TextEditService.OpenDocument(pdf), 0).First(b => b.Text.StartsWith(starts));
    private static string Content(byte[] pdf) => Encoding.Latin1.GetString(KillerPdf.Engine.Parsing.PdfContentStreamWriter.Write([.. new PdfPageContentReader(TextEditService.OpenDocument(pdf)).ReadInstructions(0)]));

    /// <summary>Dónde está lo nuevo en las órdenes de la página: «trimestre», con letras o en hexadecimal.</summary>
    private static int Written(string code) => Math.Max(code.IndexOf("trimestre", StringComparison.Ordinal), code.IndexOf("7472696D6573747265", StringComparison.Ordinal));

    /// <summary>Puntos oscuros dentro de una zona (en puntos del PDF): lo que se ve, no lo que dice el fichero.</summary>
    private static int Ink(byte[] pdf, double left, double bottom, double right, double top)
    {
        using PdfiumDocument d = PdfiumDocument.Open(pdf);
        PageBitmap b = d.Render(0, 2);
        int ink = 0;
        for (int y = (int)((842 - top) * 2); y < (842 - bottom) * 2 && y < b.Height; y++)
            for (int x = (int)(left * 2); x < right * 2 && x < b.Width; x++)
                if (b.Bgra[y * b.Stride + x * 4] + b.Bgra[y * b.Stride + x * 4 + 1] + b.Bgra[y * b.Stride + x * 4 + 2] < 240) ink++;
        return ink;
    }

    private static (byte[]? Made, string Why) Edit(byte[] pdf, string starts, string text, TextFormat? format = null)
    {
        try { return (Service.Apply(pdf, Block(pdf, starts), text, format: format).Document, ""); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return (null, Reason.Of(e)); }
    }

    public static int Run()
    {
        // 1. Cada línea, recortada a su medida (Chrome, informes de bancos).
        byte[] clipped = Page("q 60 695 62 18 re W n BT /F1 14 Tf 60 700 Td (Total neto) Tj ET Q\nBT /F1 14 Tf 60 660 Td (Otra cosa) Tj ET");
        (byte[]? made, string why) = Edit(clipped, "Total", "Total neto del trimestre");
        Check("una línea recortada a su medida se puede alargar", made is not null, why);
        if (made is not null) Check("y lo nuevo se ve", Ink(made, 130, 696, 210, 712) > 100, $"{Ink(made, 130, 696, 210, 712)} puntos");
        if (made is not null) Check("y lo de alrededor sigue", Block(made, "Otra cosa").Text == "Otra cosa");
        (made, why) = Edit(clipped, "Total", "Total neto", new TextFormat { Size = 24 });
        Check("y agrandar", made is not null && Ink(made, 130, 696, 168, 720) > 60, why);

        // 2. Algo que se pinta después, encima del hueco: un recuadro blanco.
        byte[] covered = Page("BT /F1 14 Tf 60 700 Td (Total neto) Tj ET\n1 g 135 690 200 30 re f 0 g");
        (made, why) = Edit(covered, "Total", "Total neto del trimestre");
        Check("con algo que se pinta después, también", made is not null, why);
        if (made is not null) Check("y lo nuevo no queda tapado", Ink(made, 140, 696, 210, 712) > 100, $"{Ink(made, 140, 696, 210, 712)} puntos");

        // 3. Etiquetado: el párrafo se va entero, con su número, que sigue siendo uno solo.
        byte[] tagged = Page("/P <</MCID 0>> BDC BT /F1 14 Tf 60 700 Td (Total neto) Tj ET BT /F1 14 Tf 60 640 Td (Segunda parte) Tj ET EMC\n/P <</MCID 1>> BDC BT /F1 14 Tf 60 600 Td (Aparte) Tj ET EMC\n1 g 135 690 200 30 re f 0 g", root: "/MarkInfo<</Marked true>>");
        (made, why) = Edit(tagged, "Total", "Total neto del trimestre");
        Check("en un PDF etiquetado, también", made is not null && Ink(made, 140, 696, 210, 712) > 100, why);
        if (made is not null)
        {
            string code = Content(made);
            Check("cada número de etiqueta sale una sola vez", Regex.Count(code, @"/MCID 0\b") == 1 && Regex.Count(code, @"/MCID 1\b") == 1, code);
            Match own = Regex.Match(code, @"/MCID 0\b.*?EMC", RegexOptions.Singleline);
            Check("y dentro van las dos líneas del párrafo", own.Value.Contains("Segunda") && Written(own.Value) >= 0, own.Value);
            Check("el resto de la página se lee igual", Block(made, "Segunda").Text == "Segunda parte" && Block(made, "Aparte").Text == "Aparte");
        }

        // 4. Una etiqueta con un dibujo dentro no se parte: o se alarga sin sacarla, o se dice que no.
        byte[] figure = Page("/Figure <</MCID 0>> BDC BT /F1 14 Tf 60 700 Td (Total neto) Tj ET 0.5 g 60 500 40 40 re f 0 g EMC\n1 g 135 690 200 30 re f 0 g");
        (made, why) = Edit(figure, "Total", "Total neto del trimestre");
        Check("si la etiqueta lleva un dibujo, no se parte", made is null && why.Length > 0 || made is not null && Regex.Count(Content(made), "/MCID 0") == 1, why);

        // 5. Una casilla de tabla: no puede salirse de su raya.
        byte[] cell = Page("q 60 695 80 18 re W n BT /F1 14 Tf 62 700 Td (Total neto) Tj ET Q\n0 G 1 w 58 690 90 26 re S\nBT /F1 14 Tf 160 700 Td (Otra casilla) Tj ET");
        (made, why) = Edit(cell, "Total", "Total neto del trimestre");
        Check("en una casilla de tabla no se sale de la raya", made is null && why.Contains("sitio"), made is null ? why : "se ha salido");
        (made, why) = Edit(cell, "Total", "Total netos");
        Check("pero llega hasta ella", made is not null, why);

        // 6. El recorte esconde además otra cosa: no puede aparecer.
        byte[] hidden = Page("q 60 695 75 18 re W n BT /F1 14 Tf 60 700 Td (Total neto) Tj ET 1 0 0 rg 300 600 100 100 re f BT /F1 14 Tf 60 500 Td (Escondido) Tj ET Q");
        (made, why) = Edit(hidden, "Total", "Total neto del trimestre");
        Check("lo que el recorte escondía sigue escondido", made is null || Ink(made, 55, 495, 140, 515) == 0, why);
        if (made is not null) Check("y la línea se alarga", Ink(made, 140, 696, 210, 712) > 100);

        // 7. Una capa: el texto sigue en la suya.
        byte[] layer = Page("/OC /L1 BDC BT /F1 14 Tf 60 700 Td (Total neto) Tj ET EMC\n1 g 135 690 200 30 re f 0 g", "/Properties<</L1 6 0 R>>", "/OCProperties<</OCGs[6 0 R]/D<</Order[6 0 R]>>>>");
        (made, why) = Edit(layer, "Total", "Total neto del trimestre");
        Check("el texto de una capa se alarga", made is not null, why);
        if (made is not null) { string code = Content(made); int at = Written(code), from = code.LastIndexOf("/L1 BDC", at < 0 ? 0 : at, StringComparison.Ordinal); Check("y sigue en su capa", at > 0 && from >= 0 && !code[from..at].Contains("EMC"), code); }

        // 8. Cerca del borde izquierdo y con la letra enorme: antes, el cálculo del margen fallaba.
        byte[] edge = Page("BT /F1 14 Tf 10 700 Td (A B C) Tj ET");
        (made, why) = Edit(edge, "A B C", "A B C", new TextFormat { Size = 90 });
        Check("letra de 90 puntos pegada al borde", made is not null, why);

        // 9. Otra celda de la misma fila lleva la misma palabra (un «EUR» en cada columna): no es lo que se acaba de escribir.
        byte[] row = Page("q 60 695 62 18 re W n BT /F1 14 Tf 60 700 Td (De 5 EUR) Tj ET Q\n0 G 1 w 58 690 142 26 re S 200 690 160 26 re S\nq 205 695 62 18 re W n BT /F1 14 Tf 210 700 Td (9 EUR) Tj ET Q");
        (made, why) = Edit(row, "De 5", "Total de 5000 EUR");
        Check("con la misma palabra en otra celda, también se alarga", made is not null && Ink(made, 130, 696, 190, 712) > 60, why);
        if (made is not null) Check("y la otra celda sigue en su sitio", Math.Abs(TextEditService.GetBlocks(TextEditService.OpenDocument(made), 0).Where(b => b.Text == "9 EUR").Select(b => b.Bounds.Left).DefaultIfEmpty(0).First() - 210) < 2);
        Console.WriteLine($"{(_bad == 0 ? "bien    " : "FALLO   ")}crecer: {_good} bien, {_bad} mal");
        return _bad > 0 ? 1 : 0;
    }
}

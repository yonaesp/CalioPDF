using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CalioPdf.Core.Conversion;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Printing;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Signing;
using CalioPdf.Core.Tools;

namespace CalioPdf.Tools;

/// <summary>Sabotajes que ninguna prueba habría visto (crítico de la 1.6.0, docs/revision-1.6.0.md, «Pruebas»): cada una falla si se rompe justo esa línea. Las de la ventana, en los guiones 176 y 177.</summary>
internal static partial class SafetyTest
{
    private static IEnumerable<(string, Func<string?>)> Seventh()
    {
        yield return ("solo-certificados-vigentes", () =>
        {
            using RSA key = RSA.Create(2048);
            X509Certificate2 Made(string name, int from, int to) => new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.Now.AddDays(from), DateTimeOffset.Now.AddDays(to));
            X509Certificate2[] all = [Made("VIGENTE DE PRUEBA", -10, 10), Made("CADUCADO DE PRUEBA", -20, -10), Made("FUTURO DE PRUEBA", 10, 20)];
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            // Con la clave guardada, como los de verdad.
            foreach (X509Certificate2 c in all) store.Add(X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable));
            try
            {
                string seen = string.Join(", ", SigningService.Installed().Select(c => c.Name).Where(n => n.Contains("DE PRUEBA", StringComparison.Ordinal)));
                return Yes(seen == "VIGENTE DE PRUEBA", $"salen: {seen}");
            }
            finally { foreach (X509Certificate2 c in store.Certificates.Where(c => c.Subject.Contains("DE PRUEBA", StringComparison.Ordinal)).ToList()) store.Remove(c); }
        });
        yield return ("firmado-y-cambiado-por-dentro", () =>
        {
            byte[] signed = new SigningService(new OverlayService(Fonts)).Sign(Page(Say("Importe: 1.500 euros")), SigningService.FromFile("bench-out/firma/pki/firma.p12", "prueba"), new SignRequest("Conforme", "Madrid"), null).Document;
            if (!SigningService.Check(signed)[0].Intact) return "recién firmado ya no está íntegro";
            // Una cifra por otra, sin mover nada de sitio: la firma cubre esos bytes.
            int at = signed.AsSpan().IndexOf("1.500 euros"u8);
            if (at < 0) return "el importe no está a la vista en el fichero: la prueba no prueba nada";
            byte[] forged = [.. signed];
            forged[at] = (byte)'9';
            return Yes(!SigningService.Check(forged)[0].Intact, "dice que está íntegra con el importe cambiado");
        });
        yield return ("dividir-cada-parte-sus-paginas", () =>
        {
            byte[] five = Pdf(["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[4 0 R 6 0 R 8 0 R 10 0 R 12 0 R]/Count 5/MediaBox[0 0 300 400]>>", "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
                .. Enumerable.Range(1, 5).SelectMany(n => new[] { $"<</Type/Page/Parent 2 0 R/Resources<</Font<</F1 3 0 R>>>>/Contents {3 + n * 2} 0 R>>", Stream(Say($"HOJA{n}")) })]);
            var parts = new List<string>();
            foreach (var part in PageOperations.SplitEvery(five, 2))
            {
                using var open = PdfiumDocument.Open(part.Bytes);
                parts.Add(string.Join('+', Enumerable.Range(0, open.PageCount).Select(i => Enumerable.Range(1, 5).Single(n => open.GetText(i).Find($"HOJA{n}").Count > 0))));
            }
            return Yes(string.Join(" ", parts) == "1+2 3+4 5", $"las partes llevan {string.Join(" ", parts)}");
        });
        yield return ("imprimir-sin-comentarios", () =>
        {
            // Un comentario en rojo arriba y un sello en azul abajo: el primero es una nota interna; el segundo, parte del documento.
            static string Look(string color) => $"<</Type/XObject/Subtype/Form/BBox[0 0 100 100]/Length {color.Length + 15}>>\nstream\n{color} 0 0 100 100 re f\nendstream";
            byte[] page = Page("", page: "/Annots[6 0 R 8 0 R]", more: ["<</Type/Annot/Subtype/Square/Rect[50 250 150 350]/F 4/AP<</N 7 0 R>>>>", Look("1 0 0 rg"), "<</Type/Annot/Subtype/Stamp/Rect[50 50 150 150]/F 4/AP<</N 9 0 R>>>>", Look("0 0 1 rg")]);
            using var open = PdfiumDocument.Open(page);
            string Seen(PrintInk ink)
            {
                PageBitmap map = open.RenderForPrint(0, new PrintBox(0, 0, 400, 400), 1, ink);
                bool Inked(int x, int y) { int i = (y * map.Width + x) * 4; return map.Bgra[i] < 200 || map.Bgra[i + 1] < 200 || map.Bgra[i + 2] < 200; }
                return $"{(Inked(100, 100) ? "comentario" : "—")} {(Inked(100, 300) ? "sello" : "—")}";
            }
            return Yes(Seen(PrintInk.All) == "comentario sello", $"todo: {Seen(PrintInk.All)}") ?? Yes(Seen(PrintInk.NoRemarks) == "— sello", $"sin comentarios: {Seen(PrintInk.NoRemarks)}");
        });
        yield return ("doble-cara-por-su-borde", () => Yes((PrintPlan.WindowsSides(PrintSides.One), PrintPlan.WindowsSides(PrintSides.LongEdge), PrintPlan.WindowsSides(PrintSides.ShortEdge)) == (1, 2, 3), "Windows lo daría la vuelta por el otro borde"));
        PrintPaper a4 = new("a4", "A4", 595, 842);
        PrintPage Sheet(int i) => new(i, new PrintBox(0, 0, 595, 842));
        yield return ("varias-por-hoja-en-orden", () =>
        {
            var pieces = PrintPlan.Make([.. Enumerable.Range(0, 4).Select(Sheet)], new PrintSetup { Layout = PrintLayout.Several, PerSheet = 4 }, a4, [a4], a4)[0].Pieces;
            string order = string.Join(" ", pieces.OrderBy(p => Math.Round(p.To.Y)).ThenBy(p => p.To.X).Select(p => p.Page.Index + 1));
            return Yes(order == "1 2 3 4", $"de izquierda a derecha y de arriba abajo salen {order}");
        });
        yield return ("imprimir-al-50", () =>
        {
            PrintPiece piece = PrintPlan.Make([Sheet(0)], new PrintSetup { Size = PrintSize.Custom, Scale = 0.5 }, a4, [a4], a4)[0].Pieces[0];
            return Yes(Math.Abs(piece.To.Width / piece.From.Width - 0.5) < 0.001, $"sale al {piece.To.Width / piece.From.Width:P0}");
        });
        yield return ("imagen-a-300", () =>
        {
            ToolResult made = ToolCatalog.Run(ToolCatalog.Find("a-imágenes")!, new ToolInput(Page(Say("Hola"), box: "/MediaBox[0 0 595 842]"), "hoja.pdf", new Dictionary<string, string> { ["ppp"] = "300", ["formato"] = "png" }, Fonts));
            if (made.Files.Count != 1) return $"salen {made.Files.Count} ficheros";
            byte[] png = made.Files[0].Data;
            if (!png.AsSpan(1, 3).SequenceEqual("PNG"u8)) return $"{made.Files[0].Name} no es un PNG";
            int wide = png[16] << 24 | png[17] << 16 | png[18] << 8 | png[19];
            return Yes(wide is > 2470 and < 2490, $"mide {wide} píxeles de ancho, y no 2479");
        });
        yield return ("numeros-de-excel", () =>
        {
            string Said(string text) => SheetWriter.Number(text) is { } n ? n.Value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) : "texto";
            string all = string.Join(" ", new[] { "21 %", "1.234,56 €", "(50,00)" }.Select(Said));
            return Yes(all == "0.21 1234.56 -50", $"entran como {all}");
        });
    }
}

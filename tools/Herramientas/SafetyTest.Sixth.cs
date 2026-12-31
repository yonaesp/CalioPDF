using CalioPdf.Core;
using CalioPdf.Core.Conversion;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Printing;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Security;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Tools;

/// <summary>Lo que encontró la revisión cruzada de la 1.4.0: fallos que solo se ven juntando dos partes del programa.</summary>
internal static partial class SafetyTest
{
    private static byte[] WithLimits(byte[] pdf, bool copy, bool change, string open = "") => PdfDocumentEncryptionWriter.EncryptWithPasswords(TextEditService.OpenDocument(pdf), new PdfPasswordEncryptionOptions
    {
        UserPassword = open, OwnerPassword = "manda", Algorithm = PdfPasswordEncryptionAlgorithm.Aes256Cbc, AllowLowQualityPrinting = true, AllowHighQualityPrinting = false,
        AllowContentCopying = copy, AllowDocumentModification = change, AllowDocumentAssembly = change, AllowAnnotationModification = change, AllowFormFilling = change
    });

    private static BatchOutcome InBatch(byte[] pdf, params BatchStep[] steps) => Batch.Run([Temp("lote.pdf", pdf)], steps, Directory.CreateTempSubdirectory("seguridad-").FullName, Fonts)[0];

    private static IEnumerable<(string, Func<string?>)> Sixth()
    {
        // ───────────────────────── Lo que sale con lo borrado dentro ─────────────────────────
        // Vaciar un formulario añade la versión nueva detrás de la vieja: sin rehacerlo, lo que se había escrito sigue en el fichero.
        byte[] filled = Page(Say("Visible"), page: "/Annots[6 0 R]", root: "/AcroForm<</Fields[6 0 R]/DR<</Font<</Helv 5 0 R>>>>/DA(/Helv 12 Tf 0 g)>>",
            more: "<</Type/Annot/Subtype/Widget/FT/Tx/T(nombre)/V(SECRETO)/DA(/Helv 12 Tf 0 g)/Rect[50 100 250 120]/P 3 0 R/F 4>>");
        yield return ("lote-no-deja-lo-borrado-dentro", () =>
        {
            BatchOutcome done = InBatch(filled, new BatchStep("vaciar-formulario", []));
            if (!done.Ok || done.Made.Count != 1) return "no lo hace: " + done.Message;
            byte[] made = File.ReadAllBytes(done.Made[0]);
            return Yes(!Inside(made).Contains("SECRETO"), "lo borrado sigue dentro") ?? Yes(Text(made).Contains("Visible"), "se ha perdido lo demás");
        });
        yield return ("lote-con-contraseña-tampoco", () =>
        {
            BatchOutcome done = InBatch(filled, new("vaciar-formulario", []), new("proteger", new() { ["abrir"] = "abre" }));
            if (!done.Ok || done.Made.Count != 1) return "no lo hace: " + done.Message;
            using DocumentSession open = DocumentSession.Open(done.Made[0], "abre");
            return Yes(!Inside(open.Bytes).Contains("SECRETO"), "lo borrado sigue dentro") ?? Yes(open.WasProtected, "ha perdido la contraseña");
        });
        yield return ("lote-no-quita-los-límites-del-autor", () =>
        {
            byte[] shut = WithLimits(Page(Say("Hola")), copy: false, change: false), halfway = WithLimits(Page(Say("Hola")), copy: true, change: true);
            BatchOutcome fix = InBatch(shut, new BatchStep("reparar", [])), turn = InBatch(halfway, new BatchStep("invertir-colores", [])), word = InBatch(shut, new BatchStep("a-word", []));
            BatchOutcome free = InBatch(shut, new("desproteger", new() { ["clave"] = "manda" }), new("invertir-colores", [])), copies = InBatch(halfway, new BatchStep("a-word", []));
            return Yes(!fix.Ok, "«Reparar» se los quita") ?? Yes(!turn.Ok, "«Invertir colores» se los quita") ?? Yes(!word.Ok, "lo pasa a Word aunque no deja copiar")
                ?? Yes(free.Ok, "con su contraseña no deja: " + free.Message) ?? Yes(copies.Ok, "si deja copiar, no lo pasa a Word: " + copies.Message);
        });
        // ───────────────────────── Los límites del autor ─────────────────────────
        yield return ("guardar-conserva-los-límites", () =>
        {
            string path = Temp("limites.pdf", WithLimits(Page(Say("Hola")), copy: false, change: true, "abre"));
            using (DocumentSession one = DocumentSession.Open(path, "abre"))
            {
                if (!one.Limited) return "no se entera de que tiene límites";
                one.KeepLimits();
                one.Save(path);
            }
            using DocumentSession again = DocumentSession.Open(path, "abre");
            return Yes(again.WasProtected && !again.AllAllowed, "los ha perdido") ?? Yes(!again.CanCopy && again.CanModify && again.CanPrint, $"no son los mismos: copiar {again.CanCopy}, cambiar {again.CanModify}, imprimir {again.CanPrint}");
        });
        yield return ("lo-que-sale-de-uno-con-límites-los-hereda", () =>
        {
            using DocumentSession one = DocumentSession.Open(Temp("limites.pdf", WithLimits(Page(Say("Hola")), copy: false, change: true)));
            using DocumentSession made = DocumentSession.Unsaved(one.Bytes, "otro.pdf").From(one);
            if (!made.Limited) return "el nuevo no los lleva";
            made.KeepLimits();
            using DocumentSession again = DocumentSession.FromBytes(made.BytesForSending());
            return Yes(!again.CanCopy, "al mandarlo los pierde");
        });
        // ───────────────────────── «Hecho» con partes sin mirar ─────────────────────────
        yield return ("tachar-con-adjuntos-pide-mirarlo", () =>
        {
            byte[] pdf = Page(Say("Juan 12345678Z"), root: "/Names<</EmbeddedFiles<</Names[(a.txt) 6 0 R]>>>>", more: ["<</Type/Filespec/F(a.txt)/EF<</F 7 0 R>>>>", Stream("12345678Z", "/Type/EmbeddedFile")]);
            ToolResult one = Tool("tachar-datos", pdf, ("texto", "Juan"));
            return Yes(one.Message.Contains("adjuntos"), "no lo dice: " + one.Message) ?? Yes(one.NothingDone, "lo da por bueno") ?? Yes(!Tool("tachar-datos", Page(Say("Juan")), ("texto", "Juan")).NothingDone, "avisa también cuando no hay nada que mirar");
        });
        yield return ("limpiar-con-algo-sin-quitar-pide-mirarlo", () =>
        {
            return Yes(Tool("limpiar", Page(Say("Hola"), page: "/CropBox[100 100 200 200]")).NothingDone, "lo da por bueno") ?? Yes(!Tool("limpiar", Page(Say("Hola"))).NothingDone, "avisa también cuando no queda nada");
        });
        // ───────────────────────── Cuelgues y memoria ─────────────────────────
        yield return ("medidas-de-miles-de-páginas", () =>
        {
            // Todas con el mismo dibujo, que cuesta: abrir cada una solo para saber lo que mide tardaría minutos.
            const int pages = 6000;
            byte[] pdf = Pdf(["<</Type/Catalog/Pages 2 0 R>>", $"<</Type/Pages/Kids[{string.Concat(Enumerable.Range(4, pages).Select(i => $"{i} 0 R "))}]/Count {pages}/MediaBox[0 0 300 400]>>", Stream(Many(20_000, "1 0 0 1 5 5 cm 10 10 m 50 50 l S\n")),
                .. Enumerable.Range(0, pages).Select(i => $"<</Type/Page/Parent 2 0 R/Contents 3 0 R{(i % 3 == 1 ? "/Rotate 90" : "")}>>")]);
            using DocumentSession one = DocumentSession.FromBytes(pdf);
            return Ends(8, () => { one.MeasurePages(); for (int i = 0; i < pages; i++) one.Render.GetGeometry(i); }) ?? Yes(one.Render.GetGeometry(1).Displayed == (400, 300) && one.Render.GetGeometry(3).Displayed == (300, 400), "salen mal");
        });
        yield return ("medidas-iguales-que-las-de-pdfium", () =>
        {
            foreach (string box in new[] { "/MediaBox[0 0 400 500]", "/MediaBox[400 500 0 0]", "/MediaBox[10 20 400 500]/CropBox[0 0 200 200]", "/MediaBox[0 0 400 500]/CropBox[100 100 900 900]", "/MediaBox[0 0 400 500]/CropBox[0 0 0 0]",
                "/MediaBox[0 0 400 500]/Rotate -90", "/MediaBox[0 0 400 500]/Rotate 450", "/MediaBox[0 0 400 500]/Rotate 180/CropBox[5.5 5.5 100.25 90.75]", "/MediaBox[0 0 400 500]/CropBox[900 900 950 950]", "/MediaBox[0 0 0 0]", "/MediaBox[(a) 0 400 500]", "" })
            {
                byte[] pdf = Page(Say("Hola"), box: box);
                using PdfiumDocument slow = PdfiumDocument.Open(pdf), fast = PdfiumDocument.Open(pdf);
                fast.Measure(PageBoxes.Read(TextEditService.OpenDocument(pdf)));
                PageGeometry a = slow.GetGeometry(0), b = fast.GetGeometry(0);
                if (Math.Abs(a.CropLeft - b.CropLeft) + Math.Abs(a.CropBottom - b.CropBottom) + Math.Abs(a.CropRight - b.CropRight) + Math.Abs(a.CropTop - b.CropTop) > 0.01 || a.Rotation != b.Rotation) return $"con «{box}» sale {b} y es {a}";
            }
            return null;
        });
        yield return ("imágenes-giradas-en-el-mismo-sitio", () =>
        {
            byte[] pdf = Page(Many(500, "q 0 380 -380 0 390 10 cm /I Do Q\n"), resources: "/XObject<</I 6 0 R>>", more: [Stream("abcdefghijkl", "/Type/XObject/Subtype/Image/Width 2/Height 2/BitsPerComponent 8/ColorSpace/DeviceRGB")]);
            return Light(15, 700, () => Tool("a-word", pdf));
        });
        yield return ("póster-de-muchas-páginas", () =>
        {
            var paper = new PrintPaper("A4", "A4", 595, 842);
            PrintPage[] pages = [.. Enumerable.Range(0, 5000).Select(i => new PrintPage(i, new(0, 0, 595, 842)))];
            string? said = null;
            string? slow = Light(5, 300, () => { try { PrintPlan.Make(pages, new() { Layout = PrintLayout.Poster, Scale = 15 }, paper, [paper], paper); } catch (NotSupportedException e) { said = e.Message; } });
            return slow ?? Yes(said is not null, "hace un póster de cientos de miles de hojas") ?? Yes(PrintPlan.Make([pages[0]], new() { Layout = PrintLayout.Poster, Scale = 3 }, paper, [paper], paper).Count > 6, "uno normal ya no sale");
        });
        // ───────────────────────── Ficheros de fuera ─────────────────────────
        yield return ("fórmulas-con-signos-de-ancho-completo", () =>
        {
            string Made(string text) => SheetWriter.Cell(text, ';');
            foreach (string bad in new[] { "＝1+1", "＋cmd|'/c calc'!A1", "－cmd(1)", "＠SUM(A1)" }) if (!Made(bad).TrimStart('"').StartsWith('\'')) return $"«{bad}» sale como «{Made(bad)}»";
            return Yes(Made("Hola") == "Hola" && Made("-15") == "-15", "cambia lo normal");
        });
        yield return ("combinar-correspondencia-de-otro-sitio", () =>
        {
            string? given = Given("carta.docx", Zip(Types(("/word/document.xml", WordMain), ("/word/settings.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml")),
                ("word/document.xml", $"<w:document {W}><w:body><w:p><w:r><w:t>Hola</w:t></w:r></w:p></w:body></w:document>"),
                ("word/settings.xml", $"<w:settings {W}><w:mailMerge><w:connectString w:val=\"Provider=x;Data Source=\\\\203.0.113.5\\lista.mdb\"/></w:mailMerge><w:zoom w:percent=\"100\"/></w:settings>")));
            return given is null ? null : Yes(!given.Contains("203.0.113.5"), "sigue pidiendo la lista de fuera") ?? Yes(given.Contains("percent") && given.Contains("Hola"), "se ha perdido lo demás");
        });
        yield return ("página-mht-que-llama-fuera", () =>
        {
            bool Calls(string text) => (bool)Hidden(typeof(Programs), "CallsOthers", Temp("pagina.mht", System.Text.Encoding.UTF8.GetBytes(text)))!;
            const string head = "MIME-Version: 1.0\r\nContent-Type: multipart/related; boundary=\"b\"\r\n\r\n--b\r\nContent-Type: text/html\r\nContent-Transfer-Encoding: ", image = "\r\n--b\r\nContent-Type: image/png\r\nContent-Transfer-Encoding: base64\r\nContent-Location: https://ejemplo.es/a.png\r\n\r\niVBORw0KGgo=\r\n--b--\r\n";
            return Yes(Calls(head + "quoted-printable\r\n\r\n<img src=3D\"fi=\r\nle://203.0.113.5/a.png\">" + image), "no lo ve partido en dos líneas") ?? Yes(Calls(head + "quoted-printable\r\n\r\n<img src=3D\"=5C=5C203.0.113.5=5Ca.png\">" + image), "no lo ve escrito con números")
                ?? Yes(Calls(head + "base64\r\n\r\n" + Convert.ToBase64String("<img src=\"//203.0.113.5/a.png\">"u8) + image), "no lo ve en base64") ?? Yes(!Calls(head + "quoted-printable\r\n\r\n<p>Hola=20</p>" + image), "pregunta también por una normal");
        });
        yield return ("carpeta-de-los-ajustes-solo-del-dueño", () =>
        {
            if (OperatingSystem.IsWindows()) return null;
            Directory.CreateDirectory(Brand.DataFolder);
            File.SetUnixFileMode(Brand.DataFolder, (UnixFileMode)0b111_101_101);
            Brand.CloseDataFolder();
            return Yes(((int)File.GetUnixFileMode(Brand.DataFolder) & 0b111_111) == 0, "la puede mirar cualquiera del equipo");
        });
        yield return ("dividir-parte-a-parte", () =>
        {
            byte[] five = Pdf(["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R 4 0 R 5 0 R 6 0 R 7 0 R]/Count 5/MediaBox[0 0 300 400]>>", .. Enumerable.Repeat("<</Type/Page/Parent 2 0 R>>", 5)]);
            int many = 0;
            foreach (var part in PageOperations.SplitEvery(five, 2)) { many++; if (part.Bytes.Length == 0) return "sale vacía"; }
            return Yes(many == 3, $"salen {many} partes de 3");
        });
        yield return ("cada-zona-del-plano-con-su-escala", () =>
        {
            // La planta a 1:100, un detalle a 1:20 encima y una zona de mapa, que no es una escala.
            static string Zone(string box, string perPoint, string kind = "RL") => $"<</Type/Viewport/BBox[{box}]/Measure<</Type/Measure/Subtype/{kind}/X[<</Type/NumberFormat/U(m)/C {perPoint}>>]/D[<</Type/NumberFormat/U(m)/C 1>>]/A[<</Type/NumberFormat/U(m2)/C 1>>]>>>>";
            byte[] sheet = Page("", page: "/VP[" + Zone("0 0 300 400", "0.0352778") + Zone("200 200 50 50", "0.00705556") + Zone("300 0 400 400", "1", "GEO") + "]");
            var own = CalioPdf.Core.Overlay.PlanScale.Read(TextEditService.OpenDocument(sheet));
            return Yes(own.Different.Count == 2, $"lee {own.Different.Count} escalas de 2") ?? Yes(own.At(0, 20, 20)?.PerPoint is > 0.035 and < 0.036, "la planta no va con la suya")
                ?? Yes(own.At(0, 100, 100)?.PerPoint is > 0.0070 and < 0.0071, "el detalle no va con la suya") ?? Yes(own.At(0, 350, 100) is null, "da una escala donde no la hay") ?? Yes(own.At(1, 20, 20) is null, "se la da a otra página");
        });
    }
}

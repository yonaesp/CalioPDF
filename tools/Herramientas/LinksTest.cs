using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;

/// <summary>Enlaces a otros ficheros y su aspecto: qué se abre, qué no, y que se vean y se vuelvan a leer. Deja bench-out/marcas/enlaces.pdf.</summary>
internal static class LinksTest
{
    public static int Run(string folder)
    {
        int bad = 0, all = 0;
        void Is(string what, object? got, object? want) { all++; if (Equals(got, want)) return; bad++; Console.WriteLine($"FALLO {what}: «{got}» y se esperaba «{want}»"); }
        string Win(string file, string? doc = @"C:\Obra\Planos\general.pdf") { var (path, why) = Links.Locate(file, doc, true); return why == LinkRefusal.None ? path : why.ToString(); }
        string Nix(string file, string? doc = "/home/dev/Obra/general.pdf") { var (path, why) = Links.Locate(file, doc, false); return why == LinkRefusal.None ? path : why.ToString(); }

        Is("al lado", Win("detalle.pdf"), @"C:\Obra\Planos\detalle.pdf");
        Is("subiendo", Win("../Memoria/memoria.docx"), @"C:\Obra\Memoria\memoria.docx");
        Is("con barras de Windows", Win(@"..\Memoria\memoria.docx"), @"C:\Obra\Memoria\memoria.docx");
        Is("más arriba de la raíz", Win("../../../../x.pdf"), @"C:\x.pdf");
        Is("otra unidad", Win("/D/Obra/x.pdf"), @"D:\Obra\x.pdf");
        Is("otra unidad, escrita a lo Windows", Win(@"D:\Obra\x.pdf"), @"D:\Obra\x.pdf");
        Is("otro equipo", Win(@"\\malo\c\x.pdf"), "Network");
        Is("otro equipo, con barras normales", Win("//malo/c/x.pdf"), "Network");
        Is("otro equipo, mezclado", Win(@"/\malo\c\x.pdf"), "Network");
        Is("otro equipo, como unidad", Win("///malo/c/x.pdf"), "Network");
        Is("dispositivo", Win(@"\\?\UNC\malo\c\x.pdf"), "Network");
        Is("dirección", Win("file://malo/c/x.pdf"), "Kind");
        Is("dirección web", Win("http://malo.es/x.pdf"), "Kind");
        Is("flujo escondido", Win("x.exe:y.pdf"), "Kind");
        Is("unidad sin carpeta", Win("C:x.pdf"), "Kind");
        foreach (string run in (string[])["x.exe", "x.bat", "x.lnk", "x.js", "x.ps1", "x.docm", "x.html", "x.url", "x.pdf.exe", "x", "x.exe ", "x.pdf .scr"]) Is("no es un documento: " + run, Win(run), "Kind");
        Is("sin guardar", Win("x.pdf", null), "Nowhere");
        Is("el documento está en un equipo de la red", Win("x.pdf", @"\\nas\obras\a\general.pdf"), @"\\nas\obras\a\x.pdf");
        Is("de ahí no se sale", Win("../../../otro/x.pdf", @"\\nas\obras\a\general.pdf"), @"\\nas\obras\otro\x.pdf");
        Is("en Linux", Nix("../x.pdf"), "/home/dev/x.pdf");
        Is("en Linux, entera", Nix("/media/usb/x.pdf"), "/media/usb/x.pdf");
        Is("en Linux, otro equipo", Nix("//malo/x.pdf"), "Network");
        Is("se guarda desde la carpeta del documento", Links.Relative("/home/dev/Obra/Detalles/d 1.pdf", "/home/dev/Obra/general.pdf"), "Detalles/d 1.pdf");

        byte[] bytes = new PdfDocumentBuilder().AddBlankPage(300, 300).AddBlankPage(300, 300).Build();
        bytes = Links.Add(bytes, 0, new(20, 240, 120, 270), new LinkGoal("https://ejemplo.es/"), new LinkLook(LinkFrame.Box, "#FF0000", 3));
        bytes = Links.Add(bytes, 0, new(20, 180, 120, 210), new LinkGoal(Page: 1), new LinkLook(LinkFrame.Line, "#0000FF", 4));
        bytes = Links.Add(bytes, 0, new(20, 120, 120, 150), new LinkGoal(File: "Detalles/año.pdf", FilePage: 4), new LinkLook());
        bytes = Links.Add(bytes, 0, new(20, 60, 120, 90), new LinkGoal(File: "Memoria.docx"), new LinkLook(LinkFrame.Box, "#00AA00", 2));
        string Seen(int n)
        {
            PdfDocument d = TextEditService.OpenDocument(bytes);
            PdfLinkInfo l = Links.Read(d, new PdfLinkReader(d), 0).OrderByDescending(x => x.Top).ElementAt(n);
            LinkLook k = Links.LookOf(d, 0, l.AnnotationIndex);
            return $"{l.Uri ?? "pág " + (l.DestinationPageIndex + 1)} {k.Frame}{(k.Frame == LinkFrame.None ? "" : $" {k.Color} {k.Width}")}";
        }
        Is("dirección con recuadro", Seen(0), "https://ejemplo.es/ Box #FF0000 3");
        Is("página, subrayado", Seen(1), "pág 2 Line #0000FF 4");
        Is("fichero y página", Seen(2), "fichero:Detalles/año.pdf#page=5 None");
        Is("fichero", Seen(3), "fichero:Memoria.docx Box #00AA00 2");
        Is("se separa", Links.FileOf("fichero:Detalles/año.pdf#page=5"), ("Detalles/año.pdf", (int?)4));
        File.WriteAllBytes(Path.Combine(folder, "enlaces.pdf"), bytes);
        // El marco se ve: el motor de la pantalla solo enseña lo dibujado
        bool Ink(double x, double y, Func<byte, byte, byte, bool> wanted)
        {
            using PdfiumDocument d = PdfiumDocument.Open(bytes);
            PageBitmap map = d.Render(0, 1);
            int at = (300 - (int)y) * map.Stride + (int)x * 4;
            return wanted(map.Bgra[at + 2], map.Bgra[at + 1], map.Bgra[at]);
        }
        Is("se ve el recuadro rojo", Ink(21, 255, (r, g, b) => r > 200 && g < 90 && b < 90), true);
        Is("se ve la raya azul", Ink(70, 182, (r, g, b) => b > 200 && r < 90 && g < 90), true);
        Is("sin marco no se ve nada", Ink(20, 135, (r, g, b) => r > 250 && g > 250 && b > 250), true);
        int first = Links.Read(TextEditService.OpenDocument(bytes), new PdfLinkReader(TextEditService.OpenDocument(bytes)), 0).Single(l => l.Top > 260).AnnotationIndex;
        bytes = Links.Change(bytes, 0, first, new LinkGoal(Page: 1));
        Is("otro destino, el mismo aspecto", Seen(0), "pág 2 Box #FF0000 3");
        bytes = Links.Change(bytes, 0, first, new LinkGoal("https://otro.es/"), new LinkLook());
        Is("sin marco", Seen(0), "https://otro.es/ None");
        Is("ya no se ve", Ink(21, 255, (r, g, b) => r > 250 && g > 250 && b > 250), true);
        Console.WriteLine(bad == 0 ? $"bien    enlaces: {all} comprobaciones" : $"{bad} de {all} mal");
        return bad == 0 ? 0 : 1;
    }
}

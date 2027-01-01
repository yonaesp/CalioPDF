using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;

/// <summary>Viñetas, numeración, superíndices, interlineado y orden de lo que se añade. Deja bench-out/marcas/textos.pdf.</summary>
internal static class TextsTest
{
    public static int Run(string folder)
    {
        byte[] blank = new PdfDocumentBuilder().AddBlankPage(595, 842).Build();
        static IReadOnlyList<OverlayItem> Items(byte[] b) => OverlayService.Read(TextEditService.OpenDocument(b));
        int bad = 0, all = 0;
        void Is(string what, object? got, object? want) { all++; if (Equals(got, want)) return; bad++; Console.WriteLine($"FALLO {what}: «{got}» y se esperaba «{want}»"); }
        static Written At(string marked)
        {
            int from = marked.IndexOf('|'), to = marked.LastIndexOf('|');
            return new(marked.Replace("|", ""), from, to > from ? to - 1 : from);
        }
        static string Seen(Written? w) => w is not { } x ? "nada" : x.From == x.To ? x.Text.Insert(x.From, "|") : x.Text.Insert(x.To, "|").Insert(x.From, "|");

        // Intro en una lista
        Is("viñeta", Seen(TextMarks.Enter(At("• uno|"))), "• uno\n• |");
        Is("viñeta en Windows", Seen(TextMarks.Enter(At("• a\r\n• b\r\n• un|o\r\n• d"))), "• a\n• b\n• un\n• |o\n• d");
        Is("lista en Windows", Seen(TextMarks.Listed(At("a\r\nb\r\nc|\r\nd"), false)), "a\nb\n• c|\nd");
        Is("viñeta a mitad", Seen(TextMarks.Enter(At("• un|o"))), "• un\n• |o");
        Is("viñeta vacía", Seen(TextMarks.Enter(At("• uno\n• |"))), "• uno\n|");
        Is("número", Seen(TextMarks.Enter(At("9. nueve|"))), "9. nueve\n10. |");
        Is("número en medio", Seen(TextMarks.Enter(At("1. a|\n2. b\n3. c\nfin"))), "1. a\n2. |\n3. b\n4. c\nfin");
        Is("numeración con saltos", Seen(TextMarks.Enter(At("1. a|\n5. b"))), "1. a\n2. |\n5. b");
        Is("letra", Seen(TextMarks.Enter(At("  a) uno|"))), "  a) uno\n  b) |");
        Is("sin lista", Seen(TextMarks.Enter(At("hola|"))), "nada");
        Is("un nombre no es una lista", Seen(TextMarks.Enter(At("A. García|"))), "nada");
        Is("un decimal no es una lista", Seen(TextMarks.Enter(At("3.5 m|"))), "nada");
        Is("dentro de la viñeta", Seen(TextMarks.Enter(At("|• uno"))), "nada");
        Is("lo seleccionado se sustituye", Seen(TextMarks.Enter(At("- uno |dos| tres"))), "- uno \n- | tres");
        // Poner y quitar
        Is("poner", Seen(TextMarks.Listed(At("|uno\ndos|"), false)), "|• uno\n• dos|");
        Is("quitar", Seen(TextMarks.Listed(At("|• uno\n• dos|"), false)), "|uno\ndos|");
        Is("de viñetas a números", Seen(TextMarks.Listed(At("|• uno\n\n• dos|"), true)), "|1. uno\n\n2. dos|");
        Is("solo su línea", Seen(TextMarks.Listed(At("uno\nd|os\ntres"), false)), "uno\n• dos|\ntres");
        Is("vacío", Seen(TextMarks.Listed(At("|"), false)), "• |");
        // Superíndices
        Is("subir", Seen(TextMarks.Raised(At("m|2|"), true)), "m|²|");
        Is("bajar", Seen(TextMarks.Raised(At("H|2|O"), false)), "H|₂|O");
        Is("de arriba abajo", Seen(TextMarks.Raised(At("H|²|O"), false)), "H|₂|O");
        Is("volver", Seen(TextMarks.Raised(At("m|²|"), true)), "m|2|");
        Is("sin letra pequeña", Seen(TextMarks.Raised(At("x|Ñ2|"), true)), "x|Ñ²|");
        Is("nada seleccionado", Seen(TextMarks.Raised(At("m2|"), true)), "m2|");

        // Lo que se dibuja
        var service = new OverlayService(new CalioPdf.Core.Fonts.FontResolver(CalioPdf.Core.Fonts.SystemFontIndex.Build()));
        byte[] bytes = blank;
        OverlaySpec plain = new() { Kind = OverlayKind.Text, Family = "Arial", Size = 12, Text = "x" };
        double one = service.Measure(plain with { Text = "a\na\na" }).Height, wide = service.Measure(plain with { Text = "a\na\na", Leading = 2 }).Height;
        Is("el interlineado doble ocupa el doble", Math.Round((wide - 4) / (one - 4), 3), 2.0);
        string list = "• Una línea larga que no cabe en el ancho del cuadro y sigue debajo\n• Otra\n1. Primero, también largo, para ver dónde cae lo que sigue\nSuelto y largo: esto no lleva viñeta y va al borde";
        double y = 800;
        void Put(OverlaySpec spec, double? width)
        {
            var (w, h) = service.Measure(spec, width);
            bytes = service.Add(bytes, 0, 0, new(60, y - h, 60 + w, y), spec, null, "prueba", null);
            y -= h + 14;
        }
        Put(plain with { Text = list, Fill = "#EEF5FF" }, 220);
        Put(plain with { Text = list, Leading = 1.6, Fill = "#FFF6E5" }, 220);
        Put(plain with { Text = "Superficie: 125 m², 10⁻⁴ m³/s, H₂O y CO₂, xⁿ⁺¹", Size = 18 }, null);
        Put(plain with { Text = "Superficie: 125 m², solo con las de siempre", Size = 18 }, null);
        string path = Path.Combine(folder, "textos.pdf");
        File.WriteAllBytes(path, bytes);
        using PdfiumDocument seen = PdfiumDocument.Open(bytes);
        var texts = Items(bytes).Where(i => i.Spec?.Kind == OverlayKind.Text).ToList();
        Is("están los cuatro", texts.Count, 4);
        Is("el texto se guarda con sus superíndices", texts[2].Spec!.Text.Contains("10⁻⁴"), true);

        // El orden: tres cuadros que se pisan; el primero sube un paso, y repetido sobre otra versión hace lo mismo
        byte[] three = blank;
        foreach (string color in (string[])["#FF0000", "#00AA00", "#0000FF"])
            three = service.Add(three, 0, 0, new(100, 100, 200, 200), new OverlaySpec { Kind = OverlayKind.Rectangle, Color = color, Fill = color }, null, "prueba", null);
        string Order(byte[] b) => string.Join("", Items(b).OrderBy(i => i.Index).Select(i => i.Spec!.Color switch { "#FF0000" => "R", "#00AA00" => "V", _ => "A" }));
        var items = Items(three).OrderBy(i => i.Index).ToList();
        Is("de partida", Order(three), "RVA");
        Is("un paso adelante", Order(OverlayService.Reorder(three, [items[0]], true, items[1])), "VRA");
        Is("un paso atrás", Order(OverlayService.Reorder(three, [items[2]], false, items[1])), "RAV");
        Is("dos a la vez", Order(OverlayService.Reorder(three, [items[0], items[1]], true, items[2])), "ARV");
        Console.WriteLine(bad == 0 ? $"bien    textos: {all} comprobaciones" : $"{bad} de {all} mal");
        return bad == 0 ? 0 : 1;
    }
}

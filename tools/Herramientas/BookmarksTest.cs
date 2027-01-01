using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Editing;

/// <summary>Llevar marcadores de un sitio a otro, su aspecto y la página girada solo al pintar. Deja bench-out/marcas/marcadores.pdf.</summary>
internal static class BookmarksTest
{
    public static int Run(string folder)
    {
        int bad = 0, all = 0;
        void Is(string what, object? got, object? want) { all++; if (Equals(got, want)) return; bad++; Console.WriteLine($"FALLO {what}: «{got}» y se esperaba «{want}»"); }
        static List<PdfBookmarkOutlineItem> Of(string list) => [.. list.Split(' ').Select(t => new PdfBookmarkOutlineItem { Title = t.TrimStart('-'), Level = t.Count(c => c == '-'), PageIndex = 0, IsOpen = false })];
        static string Text(IEnumerable<PdfBookmarkOutlineItem> list) => string.Join(' ', list.Select(i => new string('-', i.Level) + i.Title));
        string Move(string list, int from, int to, BookmarkDrop drop, bool open = false)
        {
            var items = Of(list);
            string title = items[from].Title;
            int at = Bookmarks.Move(items, from, to, drop, open);
            if (at < 0) return "igual";
            if (items[at].Title != title) return $"dice {at} y ahí está {items[at].Title}";
            // Ningún marcador puede saltarse un nivel.
            for (int i = 0; i < items.Count; i++) if (items[i].Level > (i == 0 ? 0 : items[i - 1].Level + 1)) return "salta un nivel: " + Text(items);
            return Text(items);
        }

        const string tree = "A -B --C -D E -F G";
        Is("delante", Move(tree, 6, 0, BookmarkDrop.Before), "G A -B --C -D E -F");
        Is("detrás, cerrado", Move(tree, 6, 0, BookmarkDrop.After), "A -B --C -D G E -F");
        Is("detrás, abierto: el primero de dentro", Move(tree, 6, 0, BookmarkDrop.After, true), "A -G -B --C -D E -F");
        Is("detrás de uno sin nada dentro", Move(tree, 0, 6, BookmarkDrop.After, true), "E -F G A -B --C -D");
        Is("dentro", Move(tree, 4, 1, BookmarkDrop.Into), "A -B --C --E ---F -D G");
        Is("dentro del que ya lo tiene, al final", Move(tree, 1, 0, BookmarkDrop.Into), "A -D -B --C E -F G");
        Is("dentro del que ya lo tiene, y ya es el último", Move(tree, 3, 0, BookmarkDrop.Into), "igual");
        Is("fuera, detrás del padre", Move(tree, 1, 4, BookmarkDrop.Before), "A -D B -C E -F G");
        Is("fuera, el último del padre", Move(tree, 3, 0, BookmarkDrop.After), "A -B --C D E -F G");
        Is("sobre sí mismo", Move(tree, 0, 0, BookmarkDrop.Into), "igual");
        Is("dentro de lo que cuelga de él", Move(tree, 0, 2, BookmarkDrop.Into), "igual");
        Is("donde ya está, delante del siguiente", Move(tree, 0, 4, BookmarkDrop.Before), "igual");
        Is("donde ya está, detrás del de antes", Move(tree, 4, 0, BookmarkDrop.After), "igual");
        Is("del final al medio", Move(tree, 5, 2, BookmarkDrop.Before), "A -B --F --C -D E G");
        Is("un puesto que no existe", Move(tree, 0, 9, BookmarkDrop.Before), "igual");

        // Todos los cambios posibles: no se pierde ninguno, ni se salta un nivel, y el que se lleva llega entero.
        foreach (int from in Enumerable.Range(0, 7))
            foreach (int to in Enumerable.Range(0, 7))
                foreach (BookmarkDrop drop in Enum.GetValues<BookmarkDrop>())
                    foreach (bool open in new[] { false, true })
                    {
                        string made = Move(tree, from, to, drop, open);
                        Is($"{from} a {to} {drop} {open}", made == "igual" || !made.Contains(' ', StringComparison.Ordinal) ? "ABCDEFG" : string.Concat(made.Where(char.IsLetter).Order()), "ABCDEFG");
                    }

        // Ida y vuelta por el fichero: letra, color, zoom y lado.
        var build = new PdfDocumentBuilder();
        for (int p = 0; p < 4; p++) build.AddPage(400, 560, new PdfContentStreamBuilder().SetFillRgb(0.2 * p, 0.5, 0.9 - 0.2 * p).Rectangle(20, 500, 200, 40).Fill().SetFillRgb(0, 0, 0).Rectangle(340, 20, 40, 20).Fill());
        byte[] bytes = build.Build();
        List<PdfBookmarkOutlineItem> marks =
        [
            new() { Title = "Uno", PageIndex = 0, Destination = PdfDestination.FitPage(), IsOpen = true },
            new() { Title = "Dos", Level = 1, PageIndex = 1, Destination = PdfDestination.At(null, 300), Style = PdfBookmarkStyle.Bold, Color = new PdfRgbColor(0.8, 0, 0) },
            new() { Title = "Tres", PageIndex = 2, Destination = PdfDestination.At(200, 280, 2), Style = PdfBookmarkStyle.Italic },
            new() { Title = "Cuatro", PageIndex = 3, Destination = PdfDestination.FitRectangle(320, 10, 390, 60) }
        ];
        bytes = InfoTools.SetBookmarks(bytes, marks);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "marcadores.pdf"), bytes);
        var read = InfoTools.ReadBookmarks(TextEditService.OpenDocument(bytes));
        Is("cuántos", read.Count, 4);
        Is("letra", read[1].Style, PdfBookmarkStyle.Bold);
        Is("color", read[1].Color is { } c && Math.Abs(c.Red - 0.8) < 0.01, true);
        Is("zoom", read[2].Destination?.Values.ElementAtOrDefault(2), 2.0);
        Is("lado", read[2].Destination?.Values.ElementAtOrDefault(0), 200.0);

        // Girar solo al pintar: las mismas letras en otra postura, entera y a trozos.
        using PdfiumDocument render = PdfiumDocument.Open(bytes);
        PageBitmap flat = render.Render(1, 1), side = render.Render(1, 1, turn: 1), part = render.RenderPart(1, 1, 500, 20, 50, 100, turn: 1);
        Is("girada, mide", (side.Width, side.Height), (flat.Height, flat.Width));
        int wrong = 0;
        for (int y = 0; y < flat.Height; y++) for (int x = 0; x < flat.Width; x++) if (Math.Abs(flat.Bgra[y * flat.Stride + x * 4] - side.Bgra[x * side.Stride + (flat.Height - 1 - y) * 4]) > 40) wrong++;
        Is("girada a la derecha, los mismos píxeles", wrong < 400, true);
        int cut = 0;
        for (int y = 0; y < 100; y++) for (int x = 0; x < 50; x++) if (part.Bgra[y * part.Stride + x * 4] != side.Bgra[(y + 20) * side.Stride + (x + 500) * 4]) cut++;
        Is("un trozo, igual que entera", cut, 0);
        Is("el documento sigue derecho", render.GetGeometry(1).Rotation, 0);

        Console.WriteLine(bad == 0 ? $"bien    marcadores: {all} comprobaciones" : $"FALLO   marcadores: {bad} de {all}");
        return bad == 0 ? 0 : 1;
    }
}

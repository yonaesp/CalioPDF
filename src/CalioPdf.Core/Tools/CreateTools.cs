using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;

namespace CalioPdf.Core.Tools;

/// <summary>Las que no parten de un PDF: crean uno.</summary>
public static class CreateTools
{
    private static string Group => T("Crear");
    private static readonly (string, string)[] Papers = [("a4", "A4"), ("a3", "A3"), ("a2", "A2"), ("a1", "A1"), ("a0", "A0"), ("a5", "A5"), ("carta", T("Carta")), ("legal", T("Legal"))];

    private static ToolField Paper(params (string, string)[] first) => new("papel", T("Tamaño"), FieldKind.Choice, first.Length > 0 ? first[0].Item1 : "a4") { Choices = [.. first, .. Papers] };
    private static ToolField Turn(bool auto = true) => new("orientación", T("Orientación"), FieldKind.Choice, auto ? "auto" : "vertical") { Choices = auto ? [("auto", T("Automática")), ("vertical", T("Vertical")), ("horizontal", T("Horizontal"))] : [("vertical", T("Vertical")), ("horizontal", T("Horizontal"))] };

    public static IEnumerable<DocumentTool> All() =>
    [
        new("crear-desde-ficheros", Group, T("Crear desde otros ficheros"), "Combine", T("Word, Excel, imágenes, texto, Markdown, EPUB y PDF, juntos en un documento"), FromFiles)
        {
            Creates = true, Accept = T("Crear"), Words = T("convertir a pdf office docx xlsx pptx unir juntar odt html djvu csv"),
            Fields =
            [
                new("ficheros", T("Ficheros, en su orden"), FieldKind.Files) { Extensions = ["pdf", .. Importer.Extensions.Select(e => e[1..])] },
                Paper(), Turn(), .. JoinTools.Front,
            ],
        },
        new("crear-desde-imágenes", Group, T("Crear desde imágenes"), "Image", T("Una página por imagen: JPG, PNG, WebP, TIFF…"), i =>
        {
            string[] files = i.Paths("ficheros");
            if (files.Length == 0) throw new ToolError(T("falta elegir las imágenes."));
            byte[] made = Guard(() => Importer.Pictures(files, Options(i), i.Cancel, i.Progress));
            return new ToolResult(made, files.Length == 1 ? T("PDF creado con la imagen.") : T($"PDF creado con {files.Length} imágenes.")) { Title = Path.GetFileNameWithoutExtension(files[0]) };
        })
        {
            Creates = true, Accept = T("Crear"), Words = T("fotos jpg png tiff escaneadas"),
            Fields =
            [
                new("ficheros", T("Imágenes, en su orden"), FieldKind.Files) { Extensions = [.. PictureReader.Extensions.Select(e => e[1..])] },
                Paper(("a4", "A4"), ("imagen", T("El de cada imagen"))) with { Choices = [("a4", "A4"), ("imagen", T("El de cada imagen")), .. Papers.Skip(1)] },
                Turn() with { When = "papel=a4|a3|a5|carta|legal" },
                new("margen", T("Margen (mm)"), FieldKind.Number, "0") { Max = 60 },
            ],
        },
        new("crear-web", Group, T("Crear desde una página web"), "Globe", T("Guarda una página de internet como PDF"), i =>
        {
            string address = i.Text("dirección").Trim();
            if (address.Length == 0) throw new ToolError(T("falta la dirección de la página."));
            byte[] made = Guard(() => Programs.Page(address, i.Cancel));
            return new ToolResult(made, T("Página guardada como PDF.")) { Title = Uri.TryCreate(address.Contains("://") ? address : "https://" + address, UriKind.Absolute, out Uri? uri) ? uri.Host : T("Página") };
        })
        { Creates = true, Accept = T("Crear"), Words = T("url html internet enlace"), Fields = [new("dirección", T("Dirección"), FieldKind.Text) { Hint = T("https://…") }] },
        new("crear-texto", Group, T("Crear desde texto"), "TextBox", T("Escribe o pega un texto y sale un PDF maquetado"), i =>
        {
            string text = i.Text("texto");
            if (text.Trim().Length == 0) throw new ToolError(T("escribe o pega un texto."));
            byte[] made = Guard(() => Importer.Written(text, i.On("formato"), null, i.Fonts, Options(i), T("Documento"), i.Cancel));
            return new ToolResult(made, T("PDF creado.")) { Title = T("Documento") };
        })
        {
            Creates = true, Accept = T("Crear"), Words = T("markdown escribir pegar nota"),
            Fields =
            [
                new("texto", T("Texto"), FieldKind.Lines) { Hint = T("# Título, **negrita**, - lista…") },
                new("formato", T("Entender el formato Markdown"), FieldKind.Check, "sí") { Hint = T("# para los títulos, ** para la negrita, - para las listas y | para las tablas") },
                Paper(), Turn(false), new("margen", T("Margen (mm)"), FieldKind.Number, "20") { Min = 5, Max = 60 }, new("números", T("Números de página"), FieldKind.Check, "sí"),
            ],
        },
        new("crear-blanco", Group, T("Documento en blanco"), "BlankPage", T("Páginas vacías, rayadas, cuadriculadas o con puntos"), i => new ToolResult(Blank(i), T("Documento creado.")) { Title = T("En blanco") })
        {
            Creates = true, Accept = T("Crear"), Words = T("nuevo vacío cuaderno pauta cuadrícula"),
            Fields =
            [
                new("cuántas", T("Páginas"), FieldKind.Number, "1") { Min = 1, Max = 500 }, Paper(), Turn(false),
                new("fondo", T("Fondo"), FieldKind.Choice, "blanco") { Choices = [("blanco", T("En blanco")), ("rayas", T("Rayas")), ("cuadros", T("Cuadrícula")), ("puntos", T("Puntos"))] },
                new("paso", T("Separación (mm)"), FieldKind.Number, "5") { Min = 2, Max = 30, When = "fondo=rayas|cuadros|puntos" },
            ],
        },
    ];

    private static ImportOptions Options(ToolInput i) => new(i.Text("papel") is { Length: > 0 } p ? p : "a4", i.Text("orientación") is { Length: > 0 } o ? o : "auto", i.Number("margen"), i.Values.ContainsKey("números") ? i.On("números") : true);

    /// <summary>Los motivos de los lectores ya están escritos para el usuario.</summary>
    internal static TMade Guard<TMade>(Func<TMade> make)
    {
        try { return make(); }
        catch (NotSupportedException ex) when (ex is not ToolError) { throw new ToolError(ex.Message); }
        catch (InvalidDataException) { throw new ToolError(T("el fichero está dañado o no es de ese tipo.")); }
        catch (System.Xml.XmlException) { throw new ToolError(T("el fichero está dañado o no es de ese tipo.")); }
    }

    private static ToolResult FromFiles(ToolInput i)
    {
        string[] files = i.Paths("ficheros");
        if (files.Length == 0) throw new ToolError(T("falta elegir los ficheros."));
        var (parts, notes) = Pieces(i, files);
        byte[] all = JoinTools.Together(parts, i);
        return new ToolResult(all, string.Join(" ", [T("PDF creado."), .. notes])) { Title = files.Length == 1 ? parts[0].Name : T("Documento") };
    }

    /// <summary>Cada fichero, ya en PDF y solo con las páginas que se quieran. Detrás de la ruta puede ir un tabulador y las páginas: «informe.pdf⇥1-3».</summary>
    internal static (List<(string Name, byte[] Bytes)> Parts, List<string> Notes) Pieces(ToolInput i, string[] files)
    {
        var parts = new List<(string Name, byte[] Bytes)>();
        var notes = new List<string>();
        for (int n = 0; n < files.Length; n++)
        {
            string[] entry = files[n].Split('\t');
            string file = entry[0], name = Path.GetFileName(file);
            i.Progress?.Invoke(T($"{n + 1} de {files.Length}: {name}"));
            i.Cancel.ThrowIfCancellationRequested();
            try
            {
                byte[] made;
                if (Path.GetExtension(file).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) made = Documents.DocumentSession.Readable(File.ReadAllBytes(file));
                else
                {
                    (made, string? note) = Guard(() => Importer.ToPdf(file, i.Fonts, Options(i), i.Cancel));
                    if (note is not null && !notes.Contains(note)) notes.Add(note);
                }
                if (entry.Length > 1 && entry[1].Trim() is { Length: > 0 } wanted)
                {
                    int count = PdfAccess.Pages(TextEditService.OpenDocument(made)).Count;
                    List<int> pages = [.. PageRange.Parse(wanted, count)];
                    if (pages.Count == 0) throw new ToolError(T("no tiene esas páginas."));
                    if (!pages.SequenceEqual(Enumerable.Range(0, count))) made = PageOperations.Extract(made, pages);
                }
                parts.Add((Path.GetFileNameWithoutExtension(file), made));
            }
            catch (ToolError ex) when (files.Length > 1) { throw new ToolError($"«{name}»: {ex.Message}"); }
        }
        return (parts, notes);
    }

    private static byte[] Blank(ToolInput i)
    {
        (double w, double h) = Sheet.Paper(i.Text("papel"), i.Text("orientación") == "horizontal");
        double step = Math.Max(2, i.Number("paso", 5)) * 72 / 25.4;
        string kind = i.Text("fondo");
        var builder = new PdfDocumentBuilder().SetMetadata(new PdfDocumentMetadata { Producer = Brand.Name, Creator = Brand.Name });
        for (int n = 0; n < Math.Clamp(i.Integer("cuántas", 1), 1, 500); n++)
        {
            var c = new PdfContentStreamBuilder();
            if (kind != "blanco")
            {
                c.BeginArtifact().SetLineWidth(0.4).SetStrokeRgb(0.78, 0.82, 0.88).SetFillRgb(0.68, 0.73, 0.8);
                double mx = (w % step) / 2 + step, my = (h % step) / 2 + step;
                if (kind == "puntos") { for (double y = my; y <= h - step; y += step) for (double x = mx; x <= w - step; x += step) c.Rectangle(x - 0.5, y - 0.5, 1, 1); c.Fill(); }
                else
                {
                    for (double y = my; y <= h - step; y += step) c.MoveTo(mx, y).LineTo(w - mx, y);
                    if (kind == "cuadros") for (double x = mx; x <= w - step + 0.01; x += step) c.MoveTo(x, my).LineTo(x, h - my);
                    c.Stroke();
                }
                c.EndMarkedContent();
            }
            builder.AddPage(w, h, c);
        }
        return builder.Build();
    }
}

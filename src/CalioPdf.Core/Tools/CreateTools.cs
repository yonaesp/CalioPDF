using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;
using KillerPdf.Engine.Authoring;

namespace CalioPdf.Core.Tools;

/// <summary>Las que no parten de un PDF: crean uno.</summary>
public static class CreateTools
{
    private const string Group = "Crear";
    private static readonly (string, string)[] Papers = [("a4", "A4"), ("a3", "A3"), ("a5", "A5"), ("carta", "Carta"), ("legal", "Legal")];

    private static ToolField Paper(params (string, string)[] first) => new("papel", "Tamaño", FieldKind.Choice, first.Length > 0 ? first[0].Item1 : "a4") { Choices = [.. first, .. Papers] };
    private static ToolField Turn(bool auto = true) => new("orientación", "Orientación", FieldKind.Choice, auto ? "auto" : "vertical") { Choices = auto ? [("auto", "Automática"), ("vertical", "Vertical"), ("horizontal", "Horizontal")] : [("vertical", "Vertical"), ("horizontal", "Horizontal")] };

    public static IEnumerable<DocumentTool> All() =>
    [
        new("crear-desde-ficheros", Group, "Crear desde otros ficheros", "Combine", "Word, Excel, imágenes, texto, Markdown, EPUB y PDF, juntos en un documento", FromFiles)
        {
            Creates = true, Accept = "Crear", Words = "convertir a pdf office docx xlsx pptx unir juntar odt html djvu csv",
            Fields =
            [
                new("ficheros", "Ficheros, en su orden", FieldKind.Files) { Extensions = ["pdf", .. Importer.Extensions.Select(e => e[1..])] },
                Paper(), Turn(), .. JoinTools.Front,
            ],
        },
        new("crear-desde-imágenes", Group, "Crear desde imágenes", "Image", "Una página por imagen: JPG, PNG, WebP, TIFF…", i =>
        {
            string[] files = i.Paths("ficheros");
            if (files.Length == 0) throw new ToolError("falta elegir las imágenes.");
            byte[] made = Guard(() => Importer.Pictures(files, Options(i), i.Cancel, i.Progress));
            return new ToolResult(made, files.Length == 1 ? "PDF creado con la imagen." : $"PDF creado con {files.Length} imágenes.") { Title = Path.GetFileNameWithoutExtension(files[0]) };
        })
        {
            Creates = true, Accept = "Crear", Words = "fotos jpg png tiff escaneadas",
            Fields =
            [
                new("ficheros", "Imágenes, en su orden", FieldKind.Files) { Extensions = [.. PictureReader.Extensions.Select(e => e[1..])] },
                Paper(("a4", "A4"), ("imagen", "El de cada imagen")) with { Choices = [("a4", "A4"), ("imagen", "El de cada imagen"), .. Papers.Skip(1)] },
                Turn() with { When = "papel=a4|a3|a5|carta|legal" },
                new("margen", "Margen (mm)", FieldKind.Number, "0") { Max = 60 },
            ],
        },
        new("crear-web", Group, "Crear desde una página web", "Globe", "Guarda una página de internet como PDF", i =>
        {
            string address = i.Text("dirección").Trim();
            if (address.Length == 0) throw new ToolError("falta la dirección de la página.");
            byte[] made = Guard(() => Programs.Page(address, i.Cancel));
            return new ToolResult(made, "Página guardada como PDF.") { Title = Uri.TryCreate(address.Contains("://") ? address : "https://" + address, UriKind.Absolute, out Uri? uri) ? uri.Host : "Página" };
        })
        { Creates = true, Accept = "Crear", Words = "url html internet enlace", Fields = [new("dirección", "Dirección", FieldKind.Text) { Hint = "https://…" }] },
        new("crear-texto", Group, "Crear desde texto", "TextBox", "Escribe o pega un texto y sale un PDF maquetado", i =>
        {
            string text = i.Text("texto");
            if (text.Trim().Length == 0) throw new ToolError("escribe o pega un texto.");
            byte[] made = Guard(() => Importer.Written(text, i.On("formato"), null, i.Fonts, Options(i), "Documento", i.Cancel));
            return new ToolResult(made, "PDF creado.") { Title = "Documento" };
        })
        {
            Creates = true, Accept = "Crear", Words = "markdown escribir pegar nota",
            Fields =
            [
                new("texto", "Texto", FieldKind.Lines) { Hint = "# Título, **negrita**, - lista…" },
                new("formato", "Entender el formato Markdown", FieldKind.Check, "sí") { Hint = "# para los títulos, ** para la negrita, - para las listas y | para las tablas" },
                Paper(), Turn(false), new("margen", "Margen (mm)", FieldKind.Number, "20") { Min = 5, Max = 60 }, new("números", "Números de página", FieldKind.Check, "sí"),
            ],
        },
        new("crear-blanco", Group, "Documento en blanco", "BlankPage", "Páginas vacías, rayadas, cuadriculadas o con puntos", i => new ToolResult(Blank(i), "Documento creado.") { Title = "En blanco" })
        {
            Creates = true, Accept = "Crear", Words = "nuevo vacío cuaderno pauta cuadrícula",
            Fields =
            [
                new("cuántas", "Páginas", FieldKind.Number, "1") { Min = 1, Max = 500 }, Paper(), Turn(false),
                new("fondo", "Fondo", FieldKind.Choice, "blanco") { Choices = [("blanco", "En blanco"), ("rayas", "Rayas"), ("cuadros", "Cuadrícula"), ("puntos", "Puntos")] },
                new("paso", "Separación (mm)", FieldKind.Number, "5") { Min = 2, Max = 30, When = "fondo=rayas|cuadros|puntos" },
            ],
        },
    ];

    private static ImportOptions Options(ToolInput i) => new(i.Text("papel") is { Length: > 0 } p ? p : "a4", i.Text("orientación") is { Length: > 0 } o ? o : "auto", i.Number("margen"), i.Values.ContainsKey("números") ? i.On("números") : true);

    /// <summary>Los motivos de los lectores ya están escritos para el usuario.</summary>
    internal static T Guard<T>(Func<T> make)
    {
        try { return make(); }
        catch (NotSupportedException ex) when (ex is not ToolError) { throw new ToolError(ex.Message); }
        catch (InvalidDataException) { throw new ToolError("el fichero está dañado o no es de ese tipo."); }
        catch (System.Xml.XmlException) { throw new ToolError("el fichero está dañado o no es de ese tipo."); }
    }

    private static ToolResult FromFiles(ToolInput i)
    {
        string[] files = i.Paths("ficheros");
        if (files.Length == 0) throw new ToolError("falta elegir los ficheros.");
        var parts = new List<(string Name, byte[] Bytes)>();
        string Name(string file) => Path.GetFileNameWithoutExtension(file);
        var notes = new List<string>();
        for (int n = 0; n < files.Length; n++)
        {
            i.Progress?.Invoke($"{n + 1} de {files.Length}: {Path.GetFileName(files[n])}");
            i.Cancel.ThrowIfCancellationRequested();
            try
            {
                if (Path.GetExtension(files[n]).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) { parts.Add((Name(files[n]), Documents.DocumentSession.Readable(File.ReadAllBytes(files[n])))); continue; }
                (byte[] made, string? note) = Guard(() => Importer.ToPdf(files[n], i.Fonts, Options(i), i.Cancel));
                parts.Add((Name(files[n]), made));
                if (note is not null && !notes.Contains(note)) notes.Add(note);
            }
            catch (ToolError ex) when (files.Length > 1) { throw new ToolError($"«{Path.GetFileName(files[n])}»: {ex.Message}"); }
        }
        byte[] all = JoinTools.Together(parts, i);
        return new ToolResult(all, string.Join(" ", ["PDF creado.", .. notes])) { Title = files.Length == 1 ? Path.GetFileNameWithoutExtension(files[0]) : "Documento" };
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

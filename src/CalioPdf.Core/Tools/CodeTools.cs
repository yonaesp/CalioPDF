using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;
using KillerPdf.Engine.Authoring;
using ZXing.Common;

namespace CalioPdf.Core.Tools;

/// <summary>Un código QR o de barras en las páginas, dibujado con líneas: nítido a cualquier tamaño.</summary>
public static class CodeTools
{
    private const double Mm = 72 / 25.4;

    public static IEnumerable<DocumentTool> All() =>
    [
        new("código", "Marcas y numeración", "Código QR o de barras", "Qr", "De una web, un texto, un contacto o una Wi-Fi, donde lo quieras de la página", Run)
        {
            Preview = true, Accept = "Poner", Words = "qr barras ean code128 datamatrix pdf417 enlace wifi contacto vcard",
            Fields =
            [
                new("clase", "Clase", FieldKind.Choice, "qr") { Choices = Codes.Kinds },
                new("qué", "Contenido", FieldKind.Choice, "texto") { When = "clase=qr", Choices = [("texto", "Web o texto"), ("contacto", "Un contacto"), ("wifi", "Una red Wi-Fi"), ("correo", "Escribir un correo"), ("teléfono", "Llamar a un teléfono")] },
                new("texto", "Texto, dirección web o número", FieldKind.Text) { Hint = "https://…" },
                new("contraseña", "Contraseña de la Wi-Fi", FieldKind.Password) { When = "qué=wifi" },
                new("teléfono", "Teléfono", FieldKind.Text) { When = "qué=contacto" }, new("correo", "Correo", FieldKind.Text) { When = "qué=contacto" }, new("empresa", "Empresa", FieldKind.Text) { When = "qué=contacto" },
                new("tamaño", "Tamaño (mm)", FieldKind.Number, "25") { Min = 8, Max = 200 },
                new("sitio", "Sitio", FieldKind.Choice, "abajo-derecha") { Choices = [("arriba-izquierda", "Arriba, a la izquierda"), ("arriba-derecha", "Arriba, a la derecha"), ("centro", "En el centro"), ("abajo-izquierda", "Abajo, a la izquierda"), ("abajo-centro", "Abajo, en el centro"), ("abajo-derecha", "Abajo, a la derecha")] },
                new("margen", "Separación del borde (mm)", FieldKind.Number, "12") { Max = 100 }, new("fondo", "Con fondo blanco", FieldKind.Check, "sí"), new("color", "Color", FieldKind.Color, "#000000"),
                new("páginas", "Páginas", FieldKind.Pages, "1")
            ]
        },
    ];

    private static string Content(ToolInput i)
    {
        string text = i.Text("texto").Trim();
        if (text.Length == 0) throw new ToolError("escribe lo que tiene que llevar el código.");
        return i.Text("clase") != "qr" ? text : i.Text("qué") switch
        {
            "contacto" => Codes.Card(text, "", i.Text("empresa").Trim(), i.Text("teléfono").Trim(), i.Text("correo").Trim(), "", ""),
            "wifi" => Codes.Wifi(text, i.Text("contraseña")), "correo" => "mailto:" + text, "teléfono" => "tel:" + text.Replace(" ", ""), _ => text
        };
    }

    private static ToolResult Run(ToolInput i)
    {
        string kind = i.Text("clase"), place = i.Text("sitio");
        BitMatrix code = Codes.Encode(kind, Content(i));
        var sizes = PageMarks.Sizes(Editing.TextEditService.OpenDocument(i.Bytes));
        // El blanco de alrededor lo necesita el lector: cuatro casillas en un QR y diez en uno de barras.
        double w = i.Number("tamaño", 25) * Mm * (Codes.Wide(kind) ? 2 : 1), h = kind == "pdf417" ? w * code.Height / code.Width : Codes.Wide(kind) ? w * 0.38 : w * code.Height / code.Width, margin = i.Number("margen", 12) * Mm;
        double quiet = w / code.Width * (kind is "code128" or "ean13" ? 10 : kind == "qr" ? 4 : 2);
        var drawings = i.Pages(sizes.Count).Select(p =>
        {
            var (pw, ph) = sizes[p];
            double x = place.EndsWith("izquierda") ? margin : place.EndsWith("derecha") ? pw - margin - w : (pw - w) / 2, y = place.StartsWith("arriba") ? ph - margin - h : place.StartsWith("abajo") ? margin : (ph - h) / 2;
            var b = new PdfContentStreamBuilder();
            if (i.On("fondo")) b.SetFillRgb(1, 1, 1).Rectangle(x - quiet, y - quiet, w + 2 * quiet, h + 2 * quiet).Fill();
            Codes.Draw(b, code, x, y, w, h, i.Text("color"));
            return new PageMarks.Drawing(p, pw, ph, b);
        }).ToList();
        return ToolResult.Of(PageMarks.Apply(i.Bytes, "código", drawings, behind: false, replace: false), "Código puesto. Pruébalo con el móvil antes de imprimirlo.");
    }
}

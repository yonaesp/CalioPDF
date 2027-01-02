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
        new("código", T("Marcas y numeración"), T("Código QR o de barras"), "Qr", T("De una web, un texto, un contacto o una Wi-Fi, donde lo quieras de la página"), Run)
        {
            Preview = true, Accept = T("Poner"), Words = T("qr barras ean code128 datamatrix pdf417 enlace wifi contacto vcard"),
            Fields =
            [
                new("clase", T("Clase"), FieldKind.Choice, "qr") { Choices = Codes.Kinds },
                new("qué", T("Contenido"), FieldKind.Choice, "texto") { When = "clase=qr", Choices = [("texto", T("Web o texto")), ("contacto", T("Un contacto")), ("wifi", T("Una red Wi-Fi")), ("correo", T("Escribir un correo")), ("teléfono", T("Llamar a un teléfono"))] },
                new("texto", T("Texto, dirección web o número"), FieldKind.Text) { Hint = T("https://…") },
                new("contraseña", T("Contraseña de la Wi-Fi"), FieldKind.Password) { When = "qué=wifi" },
                new("teléfono", T("Teléfono"), FieldKind.Text) { When = "qué=contacto" }, new("correo", T("Correo"), FieldKind.Text) { When = "qué=contacto" }, new("empresa", T("Empresa"), FieldKind.Text) { When = "qué=contacto" },
                new("tamaño", T("Tamaño (mm)"), FieldKind.Number, "25") { Min = 8, Max = 200 },
                new("sitio", T("Sitio"), FieldKind.Choice, "abajo-derecha") { Choices = [("arriba-izquierda", T("Arriba, a la izquierda")), ("arriba-derecha", T("Arriba, a la derecha")), ("centro", T("En el centro")), ("abajo-izquierda", T("Abajo, a la izquierda")), ("abajo-centro", T("Abajo, en el centro")), ("abajo-derecha", T("Abajo, a la derecha"))] },
                new("margen", T("Separación del borde (mm)"), FieldKind.Number, "12") { Max = 100 }, new("fondo", T("Con fondo blanco"), FieldKind.Check, "sí"), new("color", T("Color"), FieldKind.Color, "#000000"),
                new("páginas", T("Páginas"), FieldKind.Pages, "1")
            ]
        },
    ];

    private static string Content(ToolInput i)
    {
        string text = i.Text("texto").Trim();
        if (text.Length == 0) throw new ToolError(T("escribe lo que tiene que llevar el código."));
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
            double x = place.EndsWith("izquierda", StringComparison.Ordinal) ? margin : place.EndsWith("derecha", StringComparison.Ordinal) ? pw - margin - w : (pw - w) / 2, y = place.StartsWith("arriba", StringComparison.Ordinal) ? ph - margin - h : place.StartsWith("abajo", StringComparison.Ordinal) ? margin : (ph - h) / 2;
            var b = new PdfContentStreamBuilder();
            if (i.On("fondo")) b.SetFillRgb(1, 1, 1).Rectangle(x - quiet, y - quiet, w + 2 * quiet, h + 2 * quiet).Fill();
            Codes.Draw(b, code, x, y, w, h, i.Text("color"));
            return new PageMarks.Drawing(p, pw, ph, b);
        }).ToList();
        return ToolResult.Of(PageMarks.Apply(i.Bytes, "código", drawings, behind: false, replace: false), T("Código puesto. Pruébalo con el móvil antes de imprimirlo."));
    }
}

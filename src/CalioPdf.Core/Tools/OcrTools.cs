using CalioPdf.Core.Editing;
using CalioPdf.Core.Ocr;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using SkiaSharp;

namespace CalioPdf.Core.Tools;

/// <summary>Escaneos: reconocer el texto y mejorar la imagen.</summary>
public static class OcrTools
{
    private static string Group => T("Escaneos y OCR");
    private static readonly ToolField PagesField = new("páginas", T("Páginas"), FieldKind.Pages);

    public static IEnumerable<DocumentTool> All() =>
    [
        new("ocr", Group, T("Reconocer texto (OCR)"), "Ocr", T("Convierte un escaneo o una foto en un PDF en el que se puede buscar, copiar o editar"), Recognize)
        {
            Words = T("ocr escaneo escaneado imagen buscar copiar texto reconocimiento buscable editable valenciano inglés idioma"), Accept = T("Reconocer"),
            Fields =
            [
                new("idioma", T("Idioma del documento"), FieldKind.Choice, OcrLanguages.Usual) { Choices = [.. OcrLanguages.All.Select(l => (l.Code, l.Name))] },
                new("otro", T("Y además"), FieldKind.Choice, "") { Choices = [("", T("Ninguno más")), .. OcrLanguages.All.Select(l => (l.Code, l.Name))] },
                new("resultado", T("Qué se consigue"), FieldKind.Choice, "buscable") { Choices = [("buscable", T("Buscar y copiar: la imagen no cambia")), ("editable", T("Editar: las letras pasan a ser texto"))] },
                PagesField,
                new("enderezar", T("Poner derechas las páginas torcidas o giradas"), FieldKind.Check, "sí"),
                new("todas", T("Repetir también las que ya tienen texto"), FieldKind.Check, "no"),
                new("suelto", T("Es un plano, un cartel o una etiqueta (texto suelto)"), FieldKind.Check, "no"),
            ]
        },
        new("mejorar-escaneo", Group, T("Mejorar un escaneo"), "Magic", T("Endereza las páginas, deja blanco el papel y quita las motas"), Improve)
        {
            Words = T("escaneo limpiar enderezar blanquear fondo sombra manchas motas amarillo contraste"), Accept = T("Mejorar"), Preview = true,
            Fields =
            [
                new("enderezar", T("Enderezar"), FieldKind.Check, "sí"),
                new("blanco", T("Dejar blanco el papel"), FieldKind.Check, "sí"),
                new("motas", T("Quitar motas"), FieldKind.Check, "sí"),
                new("gris", T("En blanco y negro"), FieldKind.Check, "no"),
                PagesField,
            ]
        },
    ];

    private static ToolResult Recognize(ToolInput i)
    {
        string[] languages = [.. new[] { i.Text("idioma"), i.Text("otro") }.Where(l => l.Length > 0).Distinct()];
        if (languages.Length == 0) languages = [OcrLanguages.Usual];
        int count;
        using (PdfiumDocument render = PdfiumDocument.Open(i.Bytes)) count = render.PageCount;
        OcrOutcome o = OcrService.Run(i.Bytes, i.Pages(count), new OcrSettings(languages)
        {
            All = i.On("todas"), Editable = i.Text("resultado") == "editable", Straighten = i.Text("enderezar") != "no", Sparse = i.On("suelto")
        }, i.Fonts, i.Cancel, i.Progress);
        if (o.Pages == 0) return new ToolResult(null, T("Las páginas ya tienen texto: no hay nada que reconocer."));
        if (o.Words == 0) return new ToolResult(null, T("No se ha encontrado texto en las imágenes."));
        string message = T($"Reconocidas {o.Words:N0} palabras en {(o.Pages == 1 ? T("1 página") : T($"{o.Pages} páginas"))}.");
        if (o.Editable > 0) message += $" {(o.Editable == o.Words ? T("Todas se pueden editar.") : T($"{o.Editable:N0} se pueden editar; las demás, buscar y copiar."))}";
        if (o.Turned + o.Straightened is > 0 and var moved) message += moved == 1 ? T(" 1 página puesta derecha.") : T($" {moved} páginas puestas derechas.");
        return ToolResult.Of(o.Document, message) with
        {
            Report = o.Doubtful.Count == 0 ? [] : [(T("Seguridad media"), $"{o.Confidence * 100:0} %"), (T("Palabras dudosas"), T($"{o.Doubtful.Count}: conviene repasarlas")),
                .. o.Doubtful.GroupBy(d => d.Page).Take(40).Select(g => (T($"Página {g.Key + 1}"), string.Join(" · ", g.Take(12).Select(d => d.Text)) + (g.Count() > 12 ? T($" · y {g.Count() - 12} más") : "")))]
        };
    }

    private static ToolResult Improve(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        IReadOnlyList<bool> scans = PdfScanTextAnalyzer.ReadScannedPages(document, i.Cancel);
        int[] pages = [.. i.Pages(render.PageCount).Where(p => scans[p])];
        if (pages.Length == 0) return new ToolResult(i.Preview is null ? null : i.Bytes, T("No hay páginas escaneadas: las demás no se tocan."));
        bool white = i.On("blanco"), specks = i.On("motas"), gray = i.On("gris");
        var straight = new Dictionary<int, PdfPageTransform>();
        var sheets = new List<PdfScanTextPage>();
        PdfScanTextFace face = PdfScanTextWriter.BundledFaces()[0];
        int done = 0, removed = 0;
        foreach (int p in pages)
        {
            i.Cancel.ThrowIfCancellationRequested();
            if (pages.Length > 1) i.Progress?.Invoke(T($"Página {++done} de {pages.Length}"));
            int dpi = i.Preview is null ? 300 : 150;
            using SKBitmap map = ScanImage.Page(render, p, dpi);
            double skew = i.On("enderezar") ? ScanImage.Skew(ScanImage.Gray(map), map.Width, map.Height) : 0;
            // Enderezar solo no toca la imagen: se gira la página, sin perder calidad ni el texto que tuviera.
            if (!white && !specks && !gray) { if (skew != 0) straight[p] = OcrService.Straight(render.GetGeometry(p), 0, skew); continue; }
            using SKBitmap clean = skew == 0 ? map.Copy() : ScanImage.Turn(map, 0, skew);
            if (white) ScanImage.Whiten(clean);
            if (specks) removed += ScanImage.Despeckle(clean, dpi);
            var page = new PageBitmap(clean.Width, clean.Height, clean.Bytes);
            byte[] image = gray || !PageTools.Colored(page) ? Raster.EncodeJpeg(ScanImage.Gray(clean), clean.Width, clean.Height, 1, 80) : Raster.Encode(clean, true, 82);
            sheets.Add(new PdfScanTextPage(p, new PdfScanTextPageAnalysis(clean.Width, clean.Height, false, []), PdfImage.FromJpeg(image), face));
        }
        if (straight.Count == 0 && sheets.Count == 0) return new ToolResult(i.Preview is null ? null : i.Bytes, T("Las páginas ya están derechas."));
        byte[] bytes = straight.Count > 0 ? PdfPageTransformer.Transform(document, straight) : PdfScanTextWriter.Write(document, sheets, _ => null).Document;
        int total = straight.Count + sheets.Count;
        return ToolResult.Of(bytes, (total == 1 ? T("1 página mejorada.") : T($"{total} páginas mejoradas.")) + (sheets.Count > 0 ? T(" Pasa ahora «Reconocer texto (OCR)» para poder buscar en ellas.") : ""));
    }
}

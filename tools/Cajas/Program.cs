// Cajas: compara dónde pone el motor (KillerPdf.Engine) cada línea de texto con dónde la dibuja PDFium.
// Uso: Cajas <pdf-o-carpeta> [salida.json] [máx-páginas-por-pdf]
// CAJAS_FILAS=1 lista también los recuadros. Una línea está «bien» si las letras que PDFium dibuja dentro de su caja son las de la línea. Si no, busca dónde
// dibuja PDFium ese texto y apunta el desfase. Sale con código 1 si alguna línea queda fuera de sitio.
using System.Text;
using System.Text.Json;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

if (Environment.GetEnvironmentVariable("CAJAS_CULTURA") is { Length: > 0 } cultura)
{
    var ci = new System.Globalization.CultureInfo(cultura);
    System.Globalization.CultureInfo.DefaultThreadCurrentCulture = ci;
    System.Globalization.CultureInfo.CurrentCulture = ci;
    Console.WriteLine($"Cultura: {ci.Name}, decimal «{ci.NumberFormat.NumberDecimalSeparator}» · {(1.5).ToString()} · {double.Parse("3,25")}");
}
string target = args.Length > 0 ? args[0] : "/corpus";
string? output = args.Length > 1 ? args[1] : null;
int maxPages = args.Length > 2 ? int.Parse(args[2]) : 3;
bool rowsToo = Environment.GetEnvironmentVariable("CAJAS_FILAS") == "1";
bool verbose = Environment.GetEnvironmentVariable("CAJAS_DETALLE") == "1";
var files = File.Exists(target) ? [target]
    : Directory.EnumerateFiles(target, "*.pdf", SearchOption.AllDirectories).OrderBy(f => f).ToList();

var report = new List<object>();
int totalRows = 0, totalBad = 0, pdfsBad = 0, paragraphsGrow = 0;
foreach (string file in files)
{
    byte[] bytes = File.ReadAllBytes(file);
    PdfDocument doc;
    PdfiumDocument render;
    try { doc = TextEditService.OpenDocument(bytes); render = PdfiumDocument.Open(bytes); }
    catch (Exception e) { report.Add(new { pdf = Path.GetFileName(file), error = e.GetType().Name + ": " + e.Message }); continue; }
    if (doc.IsEncrypted) { render.Dispose(); continue; }
    using var _ = render;
    int rows = 0, bad = 0;
    var details = new List<object>();
    for (int page = 0; page < Math.Min(maxPages, render.PageCount); page++)
    {
        IReadOnlyList<EditableBlock> blocks;
        try { blocks = TextEditService.GetBlocks(doc, page); }
        catch (Exception e) { details.Add(new { page, error = e.GetType().Name + ": " + e.Message }); continue; }
        // CAJAS_FILAS=1 escribe cada recuadro con sus líneas: sirve para comparar dos versiones del agrupado con diff.
        if (rowsToo) foreach (EditableBlock block in blocks)
            Console.WriteLine($"FILA {Path.GetFileName(file)} p{page + 1} {(block.Paragraph is null ? "línea" : "párrafo")} «{block.Text.Replace("\n", " / ")}»");
        // Lo que aún podría ser dos textos en un recuadro: una línea con un hueco grande o con un cambio de letra dentro.
        if (rowsToo) foreach (TextRow row in blocks.SelectMany(b => b.Rows))
            for (int i = 1; i < row.Words.Count; i++)
            {
                WordBox w0 = row.Words[i - 1], w1 = row.Words[i];
                double gap = (w1.Bounds.Left - w0.Bounds.Right) / Math.Max(1, Math.Min(w0.Size, w1.Size));
                bool style = w0.Font != w1.Font || Math.Abs(w0.Size - w1.Size) > 0.1 * w0.Size;
                if (gap > 0.7 || style && gap > 0.4)
                    Console.WriteLine($"DUDA {Path.GetFileName(file)} p{page + 1} hueco={gap:0.00} {(style ? $"letra {w0.Font} {w0.Size:0.#} → {w1.Font} {w1.Size:0.#}" : "")} «{Cut(string.Join(" ", row.Words.Take(i).Select(w => w.Text)))}» | «{Cut(string.Join(" ", row.Words.Skip(i).Select(w => w.Text)))}»");
            }
        PageGeometry g = render.GetGeometry(page);
        IReadOnlyList<PdfiumChar> chars = render.GetChars(page);
        string all = new(chars.Select(c => c.Char).ToArray());
        foreach (EditableBlock block in blocks.Where(b => b.Paragraph is not null))
        {
            PdfContentBounds rowsBox = new(block.Rows.Min(x => x.Bounds.Left), block.Rows.Min(x => x.Bounds.Bottom),
                block.Rows.Max(x => x.Bounds.Right), block.Rows.Max(x => x.Bounds.Top));
            PdfContentBounds src = block.Paragraph!.SourceRegion;
            bool grows = src.Left < rowsBox.Left - 2 || src.Right > rowsBox.Right + 2 || src.Bottom < rowsBox.Bottom - 2 || src.Top > rowsBox.Top + 2;
            if (grows) paragraphsGrow++;
            if (verbose && grows)
                Console.WriteLine($"      párrafo {block.Rows.Count} filas «{Cut(block.Rows[0].Text)}» filas=({Box(rowsBox)}) motor=({Box(src)})");
        }
        foreach (TextRow row in blocks.SelectMany(b => b.Rows))
        {
            string want = Squash(row.Text);
            if (want.Length < 2) continue;
            rows++;
            double l = row.Bounds.Left + g.CropLeft, b = row.Bounds.Bottom + g.CropBottom;
            double r = row.Bounds.Right + g.CropLeft, t = row.Bounds.Top + g.CropBottom;
            string inside = Squash(new string(chars.Where(c => c.CenterX >= l - 1 && c.CenterX <= r + 1 && c.CenterY >= b - 1 && c.CenterY <= t + 1)
                .Select(c => c.Char).ToArray()));
            if (inside.Contains(want) || Similar(inside, want) >= 0.8) continue;
            bad++;
            // Dónde dibuja PDFium ese texto: la primera aparición de la línea, sin espacios.
            string allSquashed = Squash(all);
            int at = allSquashed.IndexOf(want, StringComparison.Ordinal);
            object? real = null;
            if (at >= 0)
            {
                var real0 = chars.Where(c => !char.IsWhiteSpace(c.Char)).Skip(at).Take(want.Length).ToList();
                double rl = real0.Min(c => c.Left), rb = real0.Min(c => c.Bottom), rr = real0.Max(c => c.Right), rt = real0.Max(c => c.Top);
                real = new { l = Math.Round(rl, 1), b = Math.Round(rb, 1), r = Math.Round(rr, 1), t = Math.Round(rt, 1), dx = Math.Round(rl - l, 1), dy = Math.Round(rb - b, 1) };
            }
            details.Add(new
            {
                page, text = row.Text.Length > 60 ? row.Text[..60] : row.Text, font = row.FontName, size = row.FontSize,
                motor = new { l = Math.Round(l, 1), b = Math.Round(b, 1), r = Math.Round(r, 1), t = Math.Round(t, 1) },
                pdfium = real, dentro = inside.Length > 40 ? inside[..40] : inside
            });
        }
    }
    totalRows += rows; totalBad += bad;
    if (bad > 0) pdfsBad++;
    Console.WriteLine($"{(bad == 0 ? "ok " : "MAL")} {bad,4}/{rows,-5} {Path.GetFileName(file)}");
    if (verbose) foreach (var d in details) Console.WriteLine("      " + JsonSerializer.Serialize(d));
    report.Add(new { pdf = Path.GetFileName(file), rows, bad, details });
}
Console.WriteLine($"== {totalBad} de {totalRows} líneas fuera de sitio, en {pdfsBad} de {files.Count} PDF; {paragraphsGrow} párrafos cuya zona sale de sus filas");
if (output is not null)
    File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
return totalBad == 0 ? 0 : 1;

static string Cut(string s) => s.Length > 40 ? s[..40] : s;
static string Box(PdfContentBounds b) => $"{b.Left:0.#} {b.Bottom:0.#} {b.Right:0.#} {b.Top:0.#}";

static string Squash(string s)
{
    var sb = new StringBuilder(s.Length);
    foreach (char c in s.Normalize(NormalizationForm.FormKC)) if (!char.IsWhiteSpace(c) && c != '\u00AD' && c != '\uFFFD') sb.Append(c);
    return sb.ToString();
}

// Proporción de letras de «want» que aparecen en «have» en orden (subsecuencia común más larga / largo).
static double Similar(string have, string want)
{
    if (want.Length == 0) return 1;
    var prev = new int[want.Length + 1];
    var cur = new int[want.Length + 1];
    foreach (char h in have)
    {
        for (int j = 1; j <= want.Length; j++)
            cur[j] = h == want[j - 1] ? prev[j - 1] + 1 : Math.Max(prev[j], cur[j - 1]);
        (prev, cur) = (cur, prev);
    }
    return (double)prev[want.Length] / want.Length;
}

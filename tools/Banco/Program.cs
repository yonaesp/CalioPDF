// Banco de edición de texto: abre cada PDF del corpus, edita unas líneas y mide qué pasa.
// Uso: Banco <carpeta-corpus> <carpeta-salida> [máx-pdfs]
// Por cada línea probada:
//   A «mismas letras»: cambia el orden de las palabras (todas las letras ya están en la fuente) → debería quedar la original.
//   B «letras nuevas»: añade « ñÁ€ 2026» → puede pedir sustituta; se mira cuál elige el buscador de fuentes.
// Comprueba que el texto nuevo se lee en la página y que fuera de la línea no cambia ni un píxel (render con PDFium).
using System.Diagnostics;
using System.Text.Json;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

string corpus = args.Length > 0 ? args[0] : "/corpus";
string output = args.Length > 1 ? args[1] : "/workspace/bench-out";
int maxPdfs = args.Length > 2 ? int.Parse(args[2]) : 200;
Directory.CreateDirectory(output);

var sw = Stopwatch.StartNew();
var index = SystemFontIndex.Build();
Console.WriteLine($"Fuentes del sistema: {index.Faces.Count} caras en {sw.ElapsedMilliseconds} ms");
var service = new TextEditService(new FontResolver(index));
var results = new List<Dictionary<string, object?>>();
var files = Directory.EnumerateFiles(corpus, "*.pdf", SearchOption.AllDirectories).OrderBy(f => f).Take(maxPdfs).ToList();
int fileNo = 0;
foreach (string file in files)
{
    fileNo++;
    byte[] bytes = File.ReadAllBytes(file);
    PdfDocument doc;
    try { doc = TextEditService.OpenDocument(bytes); }
    catch (Exception e) { results.Add(Row(file, -1, "", "abrir", "error", e.GetType().Name + ": " + Short(e.Message))); continue; }
    if (doc.IsEncrypted) { results.Add(Row(file, -1, "", "abrir", "cifrado", "")); continue; }
    PdfiumDocument render0;
    try { render0 = PdfiumDocument.Open(bytes); }
    catch (Exception e) { results.Add(Row(file, -1, "", "abrir", "error-pdfium", e.GetType().Name + ": " + Short(e.Message))); continue; }
    using var _render0 = render0;
    int pages = Math.Min(2, render0.PageCount);
    for (int page = 0; page < pages; page++)
    {
        IReadOnlyList<EditableBlock> blocks;
        var t = Stopwatch.StartNew();
        try { blocks = TextEditService.GetBlocks(doc, page); }
        catch (Exception e) { results.Add(Row(file, page, "", "bloques", "error", e.GetType().Name + ": " + Short(e.Message))); continue; }
        long blocksMs = t.ElapsedMilliseconds;
        int paragraphs = blocks.Count(b => b.Paragraph is not null);
        results.Add(Row(file, page, "", "bloques", "ok", $"{blocks.Count} bloques, {paragraphs} párrafos, {blocksMs} ms"));
        var candidates = blocks.SelectMany(b => b.Rows.Select(r => (Block: b, Row: r)))
            .Where(x => x.Row.Text.Trim().Length >= 12 && x.Row.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3)
            .Take(3).ToList();
        PageBitmap before = render0.Render(page, 1.5);
        foreach (var (block, row) in candidates)
        {
            var words = row.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string swapped = string.Join(" ", words.Skip(1).Append(words[0]));
            foreach ((string mode, string text) in new[] { ("A-mismas", swapped), ("B-nuevas", row.Text.TrimEnd() + " ñÁ€ 2026") })
            {
                var single = new EditableBlock(page, row.Bounds, [row], null);
                t.Restart();
                try
                {
                    EditOutcome outcome = service.Apply(bytes, single, text);
                    long ms = t.ElapsedMilliseconds;
                    var after = PdfDocument.Open(outcome.Document);
                    string pageText = new PdfPageContentReader(after).Read(page).Text;
                    List<string> lines = [];
                    bool found = Squash(pageText).Contains(Squash(text));
                    using PdfiumDocument render1 = PdfiumDocument.Open(outcome.Document);
                    PageBitmap afterBitmap = render1.Render(page, 1.5);
                    var geometry = render1.GetGeometry(page);
                    int outside = DiffOutside(before, afterBitmap, geometry, row.Bounds, 1.5, text.Length > row.Text.Length ? 400 : 4);
                    string tag = $"{fileNo:000}-p{page}-{mode}-{results.Count}";
                    if (results.Count(r => (string?)r["modo"] == mode) < 12)
                    {
                        SavePng(before, Crop(geometry, row.Bounds, 1.5), Path.Combine(output, tag + "-antes.ppm"));
                        SavePng(afterBitmap, Crop(geometry, row.Bounds, 1.5), Path.Combine(output, tag + "-despues.ppm"));
                    }
                    // Al cambiar solo unas palabras, el orden dentro del fichero puede no ser el de lectura: vale si la línea, leída por su sitio en la página, dice lo que debe.
                    if (!found) lines = [.. TextEditService.GetBlocks(after, page).SelectMany(b => b.Rows).Select(x => Squash(x.Text))];
                    bool placed = found || lines.Any(l => l.Contains(Squash(text)));
                    var r = Row(file, page, row.Text, mode, found ? "ok" : placed ? "ok-otro-orden" : "no-se-lee", placed ? outcome.Summary : $"{outcome.Summary} · quería «{text}» · hay «{lines.MaxBy(l => l.Zip(Squash(text)).TakeWhile(c => c.First == c.Second).Count())}»");
                    r["ms"] = ms; r["pixeles_fuera"] = outside; r["fuente"] = outcome.Match.ToString(); r["origen"] = row.FontName;
                    results.Add(r);
                }
                catch (Exception e)
                {
                    var r = Row(file, page, row.Text, mode, "rechazo", e.GetType().Name + ": " + Short(e.Message));
                    r["origen"] = row.FontName;
                    results.Add(r);
                }
            }
        }
        // Párrafo: añadir una frase y reajustar.
        if (blocks.FirstOrDefault(b => b.Paragraph is not null && b.Rows.Count >= 2) is { } para)
        {
            t.Restart();
            try
            {
                EditOutcome outcome = service.Apply(bytes, para, para.Text + " Frase añadida para probar el reajuste.", forceReflow: true);
                var r = Row(file, page, para.Rows[0].Text, "C-parrafo", "ok", outcome.Summary);
                r["ms"] = t.ElapsedMilliseconds; r["fuente"] = outcome.Match.ToString(); r["origen"] = para.FontName;
                results.Add(r);
            }
            catch (Exception e)
            {
                var r = Row(file, page, para.Rows[0].Text, "C-parrafo", "rechazo", e.GetType().Name + ": " + Short(e.Message));
                r["origen"] = para.FontName;
                results.Add(r);
            }
        }
    }
    Console.Write($"\r{fileNo}/{files.Count}");
}
Console.WriteLine();
File.WriteAllText(Path.Combine(output, "resultados.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
foreach (var group in results.GroupBy(r => (string)r["modo"]!))
{
    Console.WriteLine($"== {group.Key}: {group.Count()}");
    foreach (var g in group.GroupBy(r => (string)r["estado"]!)) Console.WriteLine($"   {g.Key}: {g.Count()}");
    foreach (var g in group.Where(r => r.ContainsKey("fuente")).GroupBy(r => (string)r["fuente"]!)) Console.WriteLine($"   fuente {g.Key}: {g.Count()}");
    var dirty = group.Where(r => r.TryGetValue("pixeles_fuera", out var p) && p is int n && n > 0).ToList();
    if (group.Key.StartsWith("A") || group.Key.StartsWith("B")) Console.WriteLine($"   con píxeles cambiados fuera de la línea: {dirty.Count}");
    var ms = group.Where(r => r.ContainsKey("ms")).Select(r => Convert.ToInt64(r["ms"])).OrderBy(x => x).ToList();
    if (ms.Count > 0) Console.WriteLine($"   ms: mediana {ms[ms.Count / 2]}, máx {ms[^1]}");
    foreach (var g in group.Where(r => (string)r["estado"]! is "rechazo" or "error").GroupBy(r => (string)r["detalle"]!).OrderByDescending(g => g.Count()).Take(6))
        Console.WriteLine($"   · {g.Count()}× {g.Key}");
}

static Dictionary<string, object?> Row(string file, int page, string line, string mode, string state, string detail) => new()
{
    ["pdf"] = Path.GetFileName(file), ["pagina"] = page, ["linea"] = line, ["modo"] = mode, ["estado"] = state, ["detalle"] = detail
};

static string Short(string s) => s.Length > 140 ? s[..140] : s;
static string Squash(string s) => new(s.Where(c => !char.IsWhiteSpace(c)).ToArray());

static (int X0, int Y0, int X1, int Y1) Crop(PageGeometry g, PdfContentBounds b, double scale)
{
    var (ax, ay) = g.ToDevice(b.Left + g.CropLeft - 20, b.Top + g.CropBottom + 10, scale);
    var (bx, by) = g.ToDevice(b.Right + g.CropLeft + 120, b.Bottom + g.CropBottom - 10, scale);
    return ((int)Math.Min(ax, bx), (int)Math.Min(ay, by), (int)Math.Max(ax, bx), (int)Math.Max(ay, by));
}

// Píxeles distintos fuera de la franja de la línea (ensanchada a la derecha si el texto crece).
static int DiffOutside(PageBitmap a, PageBitmap b, PageGeometry g, PdfContentBounds row, double scale, double growRight)
{
    if (a.Width != b.Width || a.Height != b.Height) return -1;
    var (x0, y0) = g.ToDevice(row.Left + g.CropLeft - 3, row.Top + g.CropBottom + 3, scale);
    var (x1, y1) = g.ToDevice(row.Right + g.CropLeft + growRight, row.Bottom + g.CropBottom - 3, scale);
    double minX = Math.Min(x0, x1), maxX = Math.Max(x0, x1), minY = Math.Min(y0, y1), maxY = Math.Max(y0, y1);
    int diff = 0;
    for (int y = 0; y < a.Height; y++)
    for (int x = 0; x < a.Width; x++)
    {
        if (x >= minX && x <= maxX && y >= minY && y <= maxY) continue;
        int i = (y * a.Width + x) * 4;
        if (Math.Abs(a.Bgra[i] - b.Bgra[i]) > 8 || Math.Abs(a.Bgra[i + 1] - b.Bgra[i + 1]) > 8 || Math.Abs(a.Bgra[i + 2] - b.Bgra[i + 2]) > 8) diff++;
    }
    return diff;
}

static void SavePng(PageBitmap bmp, (int X0, int Y0, int X1, int Y1) crop, string path)
{
    int x0 = Math.Clamp(crop.X0, 0, bmp.Width - 1), x1 = Math.Clamp(crop.X1, 1, bmp.Width);
    int y0 = Math.Clamp(crop.Y0, 0, bmp.Height - 1), y1 = Math.Clamp(crop.Y1, 1, bmp.Height);
    int w = Math.Max(1, x1 - x0), h = Math.Max(1, y1 - y0);
    using var f = File.Create(path);
    var header = System.Text.Encoding.ASCII.GetBytes($"P6\n{w} {h}\n255\n");
    f.Write(header);
    var rowBytes = new byte[w * 3];
    for (int y = y0; y < y0 + h; y++)
    {
        for (int x = 0; x < w; x++)
        {
            int i = (y * bmp.Width + x0 + x) * 4;
            rowBytes[x * 3] = bmp.Bgra[i + 2]; rowBytes[x * 3 + 1] = bmp.Bgra[i + 1]; rowBytes[x * 3 + 2] = bmp.Bgra[i];
        }
        f.Write(rowBytes);
    }
}

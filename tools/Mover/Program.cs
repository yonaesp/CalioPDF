// Mover: mueve un bloque de texto y una imagen de cada página del corpus con PageSurgeon, que ya comprueba que no cambie nada
// fuera de la zona, y mira además que el texto de la página siga siendo el mismo.
// Uso: Mover <carpeta> [máx-páginas-por-pdf] [parte/partes]   (varias partes a la vez: PDFium no admite hilos, sí procesos)
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

string target = args.Length > 0 ? args[0] : "/corpus";
int maxPages = args.Length > 1 ? int.Parse(args[1]) : 2;
int[] shard = args.Length > 2 ? args[2].Split('/').Select(int.Parse).ToArray() : [1, 1];
var tally = new SortedDictionary<string, int>();
void Count(string key) => tally[key] = tally.GetValueOrDefault(key) + 1;
int n = 0;
foreach (string file in Directory.EnumerateFiles(target, "*.pdf").OrderBy(f => f))
{
    if (n++ % shard[1] != shard[0] - 1) continue;
    string name = Path.GetFileName(file);
    byte[] bytes = File.ReadAllBytes(file);
    bytes = CalioPdf.Core.Documents.DocumentSession.Repair(bytes);
    PdfiumDocument render; PdfDocument doc;
    try { render = PdfiumDocument.Open(bytes); doc = TextEditService.OpenDocument(bytes); }
    catch (Exception e) { Console.WriteLine($"{name}: no se abre ({e.GetType().Name})"); continue; }
    using var _ = render;
    if (doc.IsEncrypted) continue;
    for (int p = 0; p < Math.Min(maxPages, render.PageCount); p++)
    {
        PageObject? image = PageSurgeon.FindImages(render, p).OrderByDescending(o => o.Bounds.Width * o.Bounds.Height).FirstOrDefault();
        if (image is not null)
        {
            var b = image.Bounds;
            Run("imagen", () => PageSurgeon.Transform(bytes, image, new(b.Left + 12, b.Bottom - 9, b.Left + 12 + b.Width * 0.8, b.Bottom - 9 + b.Height * 0.8)));
        }
        IReadOnlyList<EditableBlock> blocks;
        try { blocks = TextEditService.GetBlocks(doc, p); }
        catch (Exception e) { Count("texto ILEGIBLE"); Console.WriteLine($"{name} p{p + 1} bloques: {e.GetType().Name}: {e.Message.Split('\n')[0]}"); continue; }
        if (blocks.Count == 0) continue;
        EditableBlock block = blocks[blocks.Count / 2];
        Run("texto", () => PageSurgeon.MoveText(bytes, p, block.Bounds, 15, -10));

        void Run(string kind, Func<byte[]> move)
        {
            try
            {
                using var after = PdfiumDocument.Open(move());
                string Letters(PdfiumDocument d) => string.Concat(d.GetChars(p).Select(c => c.Char).Where(c => !char.IsWhiteSpace(c)).Order());
                bool same = Letters(render) == Letters(after);
                Count(kind + (same ? " bien" : " CAMBIA EL TEXTO"));
                if (!same) Console.WriteLine($"{name} p{p + 1} {kind}: CAMBIA EL TEXTO");
            }
            catch (Exception e)
            {
                Count(kind + " rechazado" + (TextEditService.IsEngineRefusal(e) ? "" : " POR EXCEPCIÓN"));
                Console.WriteLine($"{name} p{p + 1} {kind}: {e.GetType().Name}: {e.Message.Split('\n')[0]}");
            }
        }
    }
}
Console.WriteLine("RESUMEN " + string.Join(" · ", tally.Select(t => $"{t.Key}={t.Value}")));

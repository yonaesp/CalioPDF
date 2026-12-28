using System.Diagnostics;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Authoring;

namespace CalioPdf.Tools;

/// <summary>Mueve, borra y pinta recuadros de fondo de todo el corpus, sueltos y junto a textos, y mira que no falte ni sobre nada.
/// Herramientas trazos &lt;carpeta&gt; &lt;salida&gt; (PARTE=2/3, solo un tercio).</summary>
internal static class PathTest
{
    public static int Run(string folder, string output)
    {
        Directory.CreateDirectory(output);
        int[] part = [.. (Environment.GetEnvironmentVariable("PARTE") ?? "1/1").Split('/').Select(int.Parse)];
        var files = Directory.EnumerateFiles(folder, "*.pdf", SearchOption.AllDirectories).Order().Where((_, i) => i % part[1] == part[0] - 1).ToList();
        int good = 0, bad = 0, pages = 0;
        var refusals = new Dictionary<string, int>();
        var clock = new Stopwatch();
        foreach (string file in files)
        {
            string name = Path.GetFileNameWithoutExtension(file);
            // Como lo abre la app: arreglado.
            byte[] source = DocumentSession.Readable(File.ReadAllBytes(file));
            try
            {
                using PdfiumDocument render = PdfiumDocument.Open(source);
                int done = 0;
                for (int page = 0; page < Math.Min(render.PageCount, 12) && done < 2; page++)
                {
                    PageGeometry g = render.GetGeometry(page);
                    var paths = PageSurgeon.FindPaths(render, page).Where(p => p.Bounds.Width * p.Bounds.Height < 0.85 * g.Width * g.Height).ToList();
                    if (paths.Count == 0) continue;
                    done++; pages++;
                    var bySize = paths.OrderByDescending(p => p.Bounds.Width * p.Bounds.Height).ToList();
                    PageObject[] some = [.. new[] { bySize[0], bySize[bySize.Count / 2], bySize[^1] }.Distinct()];
                    foreach (PageObject path in some)
                    {
                        PdfContentBounds b = path.Bounds, to = new(b.Left + 5, b.Bottom - 4, b.Right + 5, b.Top - 4);
                        Try($"mover {path.Order}", 0, () => PageSurgeon.MoveAll(source, page, [new Moved(null, path, to)]));
                        Try($"borrar {path.Order}", -1, () => PageSurgeon.Delete(source, path));
                        Try($"pintar {path.Order}", 0, () => PageSurgeon.PaintPath(source, path, new PathLook("#FFEE88", "#CC0000", 1.5)));
                    }
                    IReadOnlyList<EditableBlock> blocks = TextEditService.GetBlocks(TextEditService.OpenDocument(source), page);
                    List<Moved> many = [.. blocks.Take(4).Select(t => new Moved(t, null, Shift(t.Bounds))), .. some.Select(p => new Moved(null, p, Shift(p.Bounds)))];
                    Try("mover varios", 0, () => PageSurgeon.MoveAll(source, page, many));
                    Try("borrar varios", -some.Length, () => PageSurgeon.DeleteAll(source, page, many), textStays: false);

                    void Try(string what, int gone, Func<byte[]> change, bool textStays = true)
                    {
                        try
                        {
                            clock.Start();
                            byte[] result = change();
                            clock.Stop();
                            using PdfiumDocument after = PdfiumDocument.Open(result);
                            var a = render.GetObjects(page); var z = after.GetObjects(page);
                            // «gone» trazos menos; al borrar uno que además recorta, el recorte se queda y el trazo no.
                            string? wrong = z.Count(o => o.Type == 2) != a.Count(o => o.Type == 2) + gone ? $"trazos {a.Count(o => o.Type == 2)} → {z.Count(o => o.Type == 2)}, y tenían que cambiar {gone}"
                                : textStays && Letters(after, page) != Letters(render, page) ? "letras distintas" : null;
                            if (wrong is null) { good++; if (what.StartsWith("mover varios") || what.StartsWith("pintar")) File.WriteAllBytes(Path.Combine(output, $"{name}-{page + 1}-{what.Replace(' ', '-')}.pdf"), result); }
                            else { bad++; Console.WriteLine($"FALLO   {name} pág. {page + 1} · {what}: {wrong}"); }
                        }
                        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { clock.Stop(); string why = Reason.Of(e); refusals[why] = refusals.GetValueOrDefault(why) + 1; }
                        catch (Exception e) { clock.Stop(); bad++; Console.WriteLine($"FALLO   {name} pág. {page + 1} · {what}: {e.GetType().Name} {e.Message}"); }
                    }
                }
            }
            catch (Exception e) when (e is InvalidDataException or UnauthorizedAccessException || TextEditService.IsEngineRefusal(e)) { Console.WriteLine($"        {name}: no se abre"); }
        }
        Console.WriteLine($"{(bad == 0 ? "bien" : "FALLO")}    trazos: {good} bien, {bad} mal, {refusals.Values.Sum()} rechazados en {pages} páginas; {clock.ElapsedMilliseconds / Math.Max(1, good + bad + refusals.Values.Sum())} ms cada uno");
        foreach (var r in refusals.OrderByDescending(r => r.Value)) Console.WriteLine($"        {r.Value,4}  {r.Key}");
        return bad == 0 ? 0 : 1;
    }

    private static PdfContentBounds Shift(PdfContentBounds b) => new(b.Left + 5, b.Bottom - 4, b.Right + 5, b.Top - 4);

    private static string Letters(PdfiumDocument d, int page) => string.Concat(d.GetText(page).Letters.SelectMany(l => l.Text).Where(c => !char.IsWhiteSpace(c)).Order());
}

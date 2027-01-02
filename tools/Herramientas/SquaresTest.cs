using System.Collections.Concurrent;
using System.Diagnostics;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Rendering;

/// <summary>cuadritos &lt;carpeta&gt;: cuántos cuadritos para marcar encuentra en las primeras páginas de cada PDF y lo que tarda. Sirve para ver falsos y que no frene al coger la herramienta.</summary>
internal static class SquaresTest
{
    public static int Run(string folder)
    {
        string[] files = [.. Directory.EnumerateFiles(folder, "*.pdf", SearchOption.AllDirectories).Order()];
        var rows = new ConcurrentBag<(string Name, int Page, int Count, bool Form, double Ms)>();
        int failed = 0;
        foreach (string file in files)
        {
            PdfiumDocument document;
            try { document = PdfiumDocument.Open(File.ReadAllBytes(file)); } catch (Exception e) when (e is not OutOfMemoryException) { continue; }
            using (document)
                for (int p = 0; p < Math.Min(4, document.PageCount); p++)
                {
                    long from = Stopwatch.GetTimestamp();
                    try { TickBoxes t = FormService.Squares(document, p); rows.Add((Path.GetFileName(file), p + 1, t.All.Count, t.IsForm, Stopwatch.GetElapsedTime(from).TotalMilliseconds)); }
                    catch (Exception e) when (e is not OutOfMemoryException) { failed++; Console.WriteLine($"FALLO {Path.GetFileName(file)} · {p + 1}: {e.GetType().Name}: {e.Message}"); }
                }
        }
        double[] times = [.. rows.Select(r => r.Ms).Order()];
        if (times.Length == 0) { Console.WriteLine("FALLO no se ha podido mirar ninguna página"); return 1; }
        Console.WriteLine($"{files.Length} PDF, {rows.Count} páginas · con cuadritos {rows.Count(r => r.Count > 0)}, de marcar {rows.Count(r => r.Form)} · tiempo: mitad {times[times.Length / 2]:0} ms, 95 % {times[times.Length * 95 / 100]:0} ms, peor {times[^1]:0} ms · {failed} fallos");
        foreach (var r in rows.Where(r => r.Count > 0).OrderByDescending(r => r.Count)) Console.WriteLine($"  {r.Count,4} · {r.Name} · página {r.Page}{(r.Form ? " · IMPRESO" : "")} · {r.Ms:0} ms");
        foreach (var r in rows.OrderByDescending(r => r.Ms).Take(5)) Console.WriteLine($"  lento: {r.Ms:0} ms · {r.Name} · página {r.Page}");
        return failed > 0 ? 1 : 0;
    }
}

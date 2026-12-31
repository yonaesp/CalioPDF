using System.Diagnostics;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Rendering;

/// <summary>planos &lt;carpeta&gt; [salida]: pasa a PDF cada DWG y DXF, y dice cuánto tarda, cuántas hojas y qué no se ha sabido dibujar.</summary>
internal static class DrawingTest
{
    public static int Run(string folder, string? output)
    {
        var fonts = new FontResolver(SystemFontIndex.Build());
        int bad = 0;
        foreach (string file in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories).Where(f => Drawings.Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())).Order())
        {
            var watch = Stopwatch.StartNew();
            string name = Path.GetRelativePath(folder, file);
            try
            {
                (byte[] pdf, string? note) = Importer.ToPdf(file, fonts, new ImportOptions());
                using var render = PdfiumDocument.Open(pdf);
                int ink = 0;
                for (int i = 0; i < render.PageCount; i++) ink += render.GetLines(i).Count;
                Console.WriteLine($"{(ink == 0 ? "VACÍO" : "bien")}  {name}: {render.PageCount} hojas, {ink} líneas, {pdf.Length / 1024} KB, {watch.ElapsedMilliseconds} ms. {note}");
                if (ink == 0) bad++;
                if (output is not null) File.WriteAllBytes(Path.Combine(output, name.Replace('/', '_') + ".pdf"), pdf);
            }
            catch (NotSupportedException e) { Console.WriteLine($"no    {name}: {e.Message} [{e.InnerException?.GetType().Name}: {e.InnerException?.Message}]"); }
            catch (Exception e) { bad++; Console.WriteLine($"FALLO {name}: {e}"); }
        }
        return bad == 0 ? 0 : 1;
    }
}

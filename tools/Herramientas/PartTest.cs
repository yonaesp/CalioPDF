using System.Diagnostics;
using CalioPdf.Core.Rendering;

/// <summary>«trozos»: un trozo de página tiene que salir igual que ese trozo de la página entera, y cuánto se tarda en pintar cada cosa.</summary>
internal static class PartTest
{
    public static int Run(string folder)
    {
        int bad = 0, seen = 0;
        var slow = new List<(double Load, double Base, double Whole, double Part, string Name)>();
        var clock = Stopwatch.StartNew();
        foreach (string path in Directory.EnumerateFiles(folder, "*.pdf").Order())
        {
            if (Environment.GetEnvironmentVariable("TROZOS_VER") is { } only && !path.Contains(only, StringComparison.Ordinal)) continue;
            if (clock.Elapsed.TotalSeconds > 60) { Console.WriteLine($"nota: sin tiempo para más, {seen} mirados"); break; }
            PdfiumDocument doc;
            try { doc = PdfiumDocument.Open(File.ReadAllBytes(path)); } catch (Exception e) when (e is not OutOfMemoryException) { continue; }
            using (doc)
            {
                if (doc.PageCount == 0) continue;
                PageGeometry g = doc.GetGeometry(0);
                // Una escala en la que la página entera ronda los 9 Mpx: se puede comparar sin gastar memoria.
                double scale = Math.Min(8, Math.Sqrt(9e6 / Math.Max(1, g.Displayed.Width * g.Displayed.Height)));
                double Time(Action what) { var t = Stopwatch.StartNew(); what(); return t.Elapsed.TotalMilliseconds; }
                PageBitmap whole = null!, part = null!;
                double load = Time(() => doc.RenderPart(0, scale, 0, 0, 1, 1)), small = Time(() => doc.Render(0, scale / 2)), all = Time(() => whole = doc.Render(0, scale));
                int x = whole.Width / 3, y = whole.Height / 3, w = Math.Max(1, whole.Width / 3), h = Math.Max(1, whole.Height / 3);
                double some = Time(() => part = doc.RenderPart(0, scale, x, y, w, h));
                long different = 0;
                // Sin el borde, donde PDFium corre un píxel las letras cortadas (el trozo se pide siempre con margen), y sin el suavizado de una foto.
                for (int r = 60; r < part.Height - 60; r++)
                    for (int c = 60; c < part.Width - 60; c++)
                        if (Math.Abs(part.Bgra[r * part.Stride + c * 4 + 1] - whole.Bgra[(r + y) * whole.Stride + (c + x) * 4 + 1]) > 40) different++;
                seen++;
                double off = 100.0 * different / Math.Max(1, (long)part.Width * part.Height);
                if (off > 1) { bad++; Console.WriteLine($"FALLO {Path.GetFileName(path)}: el trozo difiere en {off:0.000} %"); }
                if (Environment.GetEnvironmentVariable("TROZOS_VER") is { } see && path.Contains(see, StringComparison.Ordinal))
                    foreach (var (name, b, x0, y0) in new[] { ("entera", whole, x, y), ("trozo", part, 0, 0) })
                    {
                        using var ppm = File.Create($"/workspace/bench-out/trozo-{name}.ppm");
                        ppm.Write(System.Text.Encoding.ASCII.GetBytes($"P6 {part.Width} {part.Height} 255\n"));
                        for (int r = 0; r < part.Height; r++) for (int c = 0; c < part.Width; c++) { int at = (r + y0) * b.Stride + (c + x0) * 4; ppm.Write([b.Bgra[at + 2], b.Bgra[at + 1], b.Bgra[at]]); }
                    }
                slow.Add((load, small, all, some, Path.GetFileName(path)));
            }
        }
        Console.WriteLine($"{(bad == 0 && seen > 0 ? "bien" : "FALLO")} trozos: {seen} páginas, {bad} distintas");
        Console.WriteLine("  leer | un cuarto | entera (9 Mpx) | trozo (1 Mpx), en ms");
        foreach (var s in slow.OrderByDescending(s => s.Whole).Take(14)) Console.WriteLine($"  {s.Load,6:0} {s.Base,6:0} {s.Whole,6:0} {s.Part,6:0}  {s.Name}");
        Console.WriteLine($"  suma: leer {slow.Sum(s => s.Load):0}, cuarto {slow.Sum(s => s.Base):0}, entera {slow.Sum(s => s.Whole):0}, trozo {slow.Sum(s => s.Part):0}");
        return bad == 0 && seen > 0 ? 0 : 1;
    }
}

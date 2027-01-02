using System.Diagnostics;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using KillerPdf.Engine.Documents;

/// <summary>grande &lt;pdf&gt;: cuánto tarda cada cosa con un juego de planos de verdad (abrir, ver una hoja, marcar, cambiar un texto, deshacer y guardar) y si cabe en la memoria que se le deje (DOTNET_GCHeapHardLimit). Los ficheros, scripts/datos-grande.sh.</summary>
internal static class LargeTest
{
    public static int Run(string path)
    {
        int bad = 0;
        var fonts = new FontResolver(SystemFontIndex.Build());
        var edits = new TextEditService(fonts);
        var overlays = new OverlayService(fonts);
        T Timed<T>(string what, double most, Func<T> work)
        {
            long from = Stopwatch.GetTimestamp(); TimeSpan cpu = Process.GetCurrentProcess().TotalProcessorTime;
            T made = work();
            double ms = Stopwatch.GetElapsedTime(from).TotalMilliseconds, used = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds;
            bool ok = Math.Min(ms, used) <= most;
            if (!ok) bad++;
            Console.WriteLine($"{(ok ? "  bien  " : "  FALLO ")}{what,-44} {ms,7:0} ms · procesador {used,7:0} ms · tope {most:0} · memoria {Process.GetCurrentProcess().WorkingSet64 / 1048576} MB");
            return made;
        }

        long size = new FileInfo(path).Length;
        double scale = size / 1048576.0;
        Console.WriteLine($"{Path.GetFileName(path)}: {scale:0} MB");
        using DocumentSession session = Timed("abrir y medir las hojas", 2500 + scale * 20, () => { DocumentSession s = DocumentSession.Open(path); s.MeasurePages(); for (int i = 0; i < s.PageCount; i++) s.Render.GetGeometry(i); return s; });
        int last = session.PageCount - 1;
        Timed("ver la primera hoja", 2500, () => session.Render.Render(0, 1.0));
        Timed("ver la última", 2500, () => session.Render.Render(last, 1.0));
        Timed("leer los textos de una", 4000, () => session.GetBlocks(last));
        var spec = new OverlaySpec { Kind = OverlayKind.Rectangle, Color = "#FF0000", Stroke = 2 };
        for (int n = 1; n <= 2; n++)
        {
            byte[] with = Timed($"poner un rectángulo ({n})", 900 + scale * 12, () => overlays.Add(session.Bytes, last, session.Render.GetGeometry(last).Rotation, new PdfContentBounds(50 * n, 50, 50 * n + 40, 90), spec));
            Timed($"y que la ventana lo tenga ({n})", 1500 + scale * 8, () => { session.Push(with, new OtherChange(b => overlays.Add(b, last, 0, new PdfContentBounds(50, 50, 90, 90), spec))); session.MeasurePages(); for (int i = 0; i < session.PageCount; i++) session.Render.GetGeometry(i); return session.Render.Render(last, 1.0); });
        }
        if (session.GetBlocks(last).FirstOrDefault(b => b.Rows.Count == 1 && b.Over.Count == 0 && b.Text.Count(char.IsLetter) >= 5) is { } block)
        {
            byte[]? changed = Timed("cambiar un texto", 6000, () => { try { return edits.Apply(session.Bytes, block, block.Text + "s").Document; } catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { Console.WriteLine("        rechazado: " + Reason.Of(e)); return null; } });
            if (changed is not null) Timed("y que la ventana lo tenga", 2000, () => { session.Push(changed, new OtherChange(b => b)); session.MeasurePages(); return session.Render.Render(last, 1.0); });
        }
        Timed("deshacer", 2000, () => { session.Undo(); session.MeasurePages(); return session.Render.Render(last, 1.0); });
        // El historial guarda solo lo que cambia: veinte marcas más no pueden costar veinte veces el fichero.
        long Kept() { session.Packing.Wait(); GC.Collect(2, GCCollectionMode.Aggressive, true, true); return GC.GetTotalMemory(true) / 1048576; }
        long before = Kept();
        for (int n = 0; n < 20; n++)
        {
            // El cambio guarda cómo repetirse, nunca los bytes: si los guardase, el historial los retendría.
            int turn = session.Render.GetGeometry(last).Rotation, at = n;
            byte[] Put(byte[] b) => overlays.Add(b, last, turn, new PdfContentBounds(20 + 12 * at, 120, 30 + 12 * at, 130), spec);
            session.Push(Put(session.Bytes), new OtherChange(Put));
        }
        long grown = Kept() - before, most = 20 + size / 1048576 / 2;
        if (grown > most) bad++;
        Console.WriteLine($"{(grown <= most ? "  bien  " : "  FALLO ")}veinte cambios más ocupan {grown} MB (tope {most}; en uso, {before} MB)");
        string to = Path.Combine(Path.GetTempPath(), "grande.pdf");
        Timed("guardar, rehecho limpio", 20000, () => session.Save(to));
        using (DocumentSession again = DocumentSession.Open(to))
        {
            bool same = again.PageCount == session.PageCount;
            if (!same) bad++;
            Console.WriteLine($"{(same ? "  bien  " : "  FALLO ")}lo guardado tiene {again.PageCount} hojas y {new FileInfo(to).Length / 1048576} MB{(session.NotCleanBecause is { } why ? " · SIN LIMPIAR: " + why : "")}");
        }
        File.Delete(to);
        // Lo que ocupa de más es basura que .NET recoge cuando hace falta: que quepa se prueba con DOTNET_GCHeapHardLimit, no mirando el máximo.
        Console.WriteLine($"        memoria, como mucho: {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB");
        Console.WriteLine(bad == 0 ? "bien    grande" : $"FALLO   grande: {bad} mal");
        return bad == 0 ? 0 : 1;
    }
}

using System.Security.Cryptography;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Signing;

/// <summary>Los PDF difíciles de otros proyectos (rotos a propósito, rarezas, ataques): se abren, se leen, se les pone una marca y se guardan. Lo guardado tiene que verse y leerse igual que el original.
/// Vale que se rechacen; no, que salte algo que la app no espera, que se cuelguen, que tiren el proceso o que salgan cambiados. Si el proceso se cae o se cuelga, al volver a lanzarlo sigue por el siguiente.</summary>
internal static class HardTest
{
    /// <summary>Uso: Herramientas dificiles &lt;carpeta&gt; &lt;salida&gt;, con PARTE=1/4. Sale con 3 si uno se cuelga: hay que volver a lanzarlo.</summary>
    public static int Run(string folder, string output)
    {
        Directory.CreateDirectory(output);
        string share = Environment.GetEnvironmentVariable("PARTE") ?? "1/1";
        int part = int.Parse(share.Split('/')[0]), of = int.Parse(share.Split('/')[1]);
        string now = Path.Combine(output, $"actual-{part}.txt"), done = Path.Combine(output, $"hechos-{part}.txt");
        void Say(string line) { File.AppendAllText(done, line + "\n"); }
        // El que se estaba pasando cuando se cayó.
        if (File.Exists(now)) { string fell = File.ReadAllText(now); if (!(File.Exists(done) && File.ReadLines(done).Any(l => l.Split('\t')[0] == fell))) Say($"{fell}\tFALLO\tSE CAE EL PROCESO"); File.Delete(now); }
        HashSet<string> seen = File.Exists(done) ? [.. File.ReadLines(done).Select(l => l.Split('\t')[0])] : [];
        var fonts = new FontResolver(SystemFontIndex.Build());
        foreach (string file in Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal).Where((_, n) => n % of == part - 1))
        {
            string name = Path.GetFileName(file);
            if (seen.Contains(name)) continue;
            File.WriteAllText(now, name);
            string step = "abrir";
            var work = Task.Run(() => One(File.ReadAllBytes(file), fonts, s => step = s, s => Say($"{name}#firma\t{s}")));
            try
            {
                if (!work.Wait(TimeSpan.FromSeconds(60))) { Say($"{name}\tFALLO\t{step}\tCOLGADO más de 60 s"); return 3; }
                Say($"{name}\t{work.Result}");
            }
            catch (AggregateException e)
            {
                Exception inner = e.InnerException!;
                Say($"{name}\tFALLO\t{step}\t{inner.GetType().Name}: {inner.Message.Split('\n')[0]}\t{(Environment.GetEnvironmentVariable("DIBUJOS") is null ? "" : inner.StackTrace!.ReplaceLineEndings(" ")[..Math.Min(900, inner.StackTrace!.Length)])}{string.Join(" < ", (inner.StackTrace ?? "").Split('\n').Where(l => l.Contains("CalioPdf")).Take(3).Select(l => l.Trim().Split(" in ")[0][3..].Split('(')[0]))}");
                if (inner is OutOfMemoryException) return 3;
            }
        }
        File.Delete(now);
        string[] all = File.ReadAllLines(done);
        Console.WriteLine($"parte {part}: {all.Count(l => !l.Contains("#firma\t"))} PDF, {all.Count(l => l.Contains("\tbien"))} bien, {all.Count(l => l.Contains("\tno se abre"))} no se abren, {all.Count(l => l.Contains("\tFALLO"))} fallos");
        return 0;
    }

    private static string One(byte[] bytes, FontResolver fonts, Action<string> at, Action<string> sign)
    {
        DocumentSession session;
        try { session = DocumentSession.FromBytes(bytes); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return $"no se abre\t{e.GetType().Name}"; }
        using (session)
        {
            int pages = Math.Min(3, session.PageCount);
            var before = new PageBitmap[pages]; var words = new string[pages];
            for (int p = 0; p < pages; p++)
            {
                // Una página de kilómetros no se pinta a la mitad: a lo que dé un tamaño normal.
                at($"pintar {p + 1}"); before[p] = session.Render.Render(p, Scale(session.Render, p), annotations: false);
                at($"texto {p + 1}"); words[p] = Letters(session.Render, p);
            }
            void Maybe(string what, Action act) { at(what); try { act(); } catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { } }
            for (int p = 0; p < pages; p++) { int page = p; Maybe($"recuadros {p + 1}", () => { session.GetBlocks(page); session.GetImages(page); session.GetPaths(page); }); }
            Maybe("marcas", () => _ = session.Overlays);
            Maybe("casillas", () => _ = session.Fields);
            if (session.IsSigned) Maybe("firmas", () => { foreach (SignatureReport r in SigningService.Check(session.Bytes)) sign($"{(r.Clean ? "LIMPIA" : r.Good ? "buena con pegas" : "MALA")}\t{(r.Intact ? "intacta" : "tocada")}\tcubre todo {r.CoversAll}\tpáginas {string.Join(",", r.LaterPages)}\tsin ver {r.LaterUnseen}\t{r.Error}"); });
            if (!session.CanModify) return "bien, protegido";
            at("poner una marca");
            byte[] marked;
            try
            {
                byte[] Mark(byte[] b) => new OverlayService(fonts).Add(b, 0, 0, new(20, 20, 80, 50), new OverlaySpec { Kind = OverlayKind.Rectangle, Color = "#C00000", Stroke = 2 }, null, "");
                marked = Mark(session.Bytes);
                session.Push(marked, new OtherChange(Mark));
            }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return $"bien, no se deja marcar\t{Reason.Of(e)}"; }
            // Lo que cambia al poner la marca y lo que cambia al guardar limpio son dos fallos distintos.
            for (int p = 0; p < pages; p++)
            {
                at($"marcada {p + 1}");
                double off = Apart(before[p], session.Render.Render(p, Scale(session.Render, p), annotations: false));
                if (off > 0.02 && !Flickers(bytes, session.Bytes, p)) throw new ApplicationException($"con la marca puesta se ve distinto un {off:0.00} %");
                if (Letters(session.Render, p) is var now && now != words[p] && !Flickers(bytes, session.Bytes, p)) throw new ApplicationException($"con la marca puesta el texto es otro: {Change(words[p], now)}");
            }
            at("guardar");
            var (saved, clean) = session.BuildSaveBytes();
            using PdfiumDocument d = PdfiumDocument.Open(saved);
            if (d.PageCount != session.PageCount) throw new ApplicationException($"guardado con {d.PageCount} páginas de {session.PageCount}");
            for (int p = 0; p < pages; p++)
            {
                at($"comparar {p + 1}");
                double off = Apart(before[p], d.Render(p, Scale(d, p), annotations: false));
                if (off > 0.02 && !Flickers(bytes, saved, p)) throw new ApplicationException($"{(clean ? "limpio" : "sin limpiar")}: se ve distinto un {off:0.00} %");
                if (Letters(d, p) is var now && now != words[p] && !Flickers(bytes, saved, p)) throw new ApplicationException($"{(clean ? "limpio" : "sin limpiar")}: el texto es otro: {Change(words[p], now)}");
            }
            at("marca guardada");
            // Como al volver a abrirlo en la app, que arregla lo que haga falta.
            using DocumentSession reopened = DocumentSession.FromBytes(saved);
            if (!reopened.Overlays.Any(o => o.PageIndex == 0 && o.Spec?.Kind == OverlayKind.Rectangle)) throw new ApplicationException("la marca no está en lo guardado");
            return clean ? "bien" : $"bien, sin limpiar\t{session.NotCleanBecause}";
        }
    }

    /// <summary>PDFium no siempre pinta igual dos veces el mismo fichero: la letra que pone en lugar de otra depende de las que ya ha cargado. Abiertos otra vez, uno detrás de otro, ¿son iguales?</summary>
    private static bool Flickers(byte[] original, byte[] made, int p)
    {
        (PageBitmap, string) See(byte[] b) { using PdfiumDocument d = PdfiumDocument.Open(b); return (d.Render(p, Scale(d, p), annotations: false), Letters(d, p)); }
        // Lo que la app arregla al abrir (una tabla de letras con valores imposibles) cambia el texto a propósito: entonces se compara el texto con el del original ya arreglado, y el dibujo, con el de siempre.
        string? mended = null;
        try { using PdfiumDocument d = PdfiumDocument.Open(DocumentSession.Readable(original)); mended = Letters(d, p); } catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is IOException) { }
        for (int n = 0; n < 3; n++)
        {
            var (a, b) = n % 2 == 0 ? (See(original), See(made)) : (See(made), See(original));
            if (Apart(a.Item1, b.Item1) <= 0.02 && (a.Item2 == b.Item2 || b.Item2 == mended)) return true;
            if (n == 2 && Environment.GetEnvironmentVariable("DIBUJOS") is { Length: > 0 } folder)
                foreach (var (name, map) in new[] { ("antes", a.Item1), ("después", b.Item1) })
                {
                    using var bitmap = new SkiaSharp.SKBitmap(map.Width, map.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque);
                    for (int y = 0; y < map.Height; y++) System.Runtime.InteropServices.Marshal.Copy(map.Bgra, y * map.Stride, bitmap.GetPixels() + y * bitmap.RowBytes, Math.Min(map.Stride, bitmap.RowBytes));
                    using var file = File.Create(Path.Combine(folder, $"{original.Length}-{name}.png"));
                    bitmap.Encode(file, SkiaSharp.SKEncodedImageFormat.Png, 90);
                }
        }
        return false;
    }

    private static double Scale(PdfiumDocument d, int p) { var (w, h) = d.GetGeometry(p).Displayed; return Math.Min(0.7, 900 / Math.Max(1, Math.Max(w, h))); }
    private static string Letters(PdfiumDocument d, int p) => string.Concat(d.GetText(p).Letters.Select(l => l.Text));

    private static string Change(string a, string b)
    {
        int at = 0; while (at < a.Length && at < b.Length && a[at] == b[at]) at++;
        static string Near(string t, int at) => t[Math.Max(0, at - 12)..Math.Min(t.Length, at + 16)].ReplaceLineEndings(" ");
        return $"{a.Length} letras «{Near(a, at)}» → {b.Length} «{Near(b, at)}»";
    }

    /// <summary>Qué parte de los puntos cambia a simple vista, en tanto por ciento.</summary>
    private static double Apart(PageBitmap a, PageBitmap b)
    {
        if (a.Width != b.Width || a.Height != b.Height) return 100;
        long wrong = 0;
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
            {
                int i = y * a.Stride + x * 4, j = y * b.Stride + x * 4;
                if (Math.Abs(a.Bgra[i] - b.Bgra[j]) > 24 || Math.Abs(a.Bgra[i + 1] - b.Bgra[j + 1]) > 24 || Math.Abs(a.Bgra[i + 2] - b.Bgra[j + 2]) > 24) wrong++;
            }
        return 100.0 * wrong / Math.Max(1, a.Width * a.Height);
    }
}

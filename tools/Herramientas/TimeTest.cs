using System.Diagnostics;
using CalioPdf.Core.Conversion;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Tools;

/// <summary>tiempos &lt;carpeta&gt; [nombre]: lo que tarda cada cosa que se espera delante de la pantalla, en cada PDF, y al final las más lentas. Con el servidor ocupado no vale.</summary>
internal static class TimeTest
{
    public static int Run(string folder, string? only)
    {
        var service = new TextEditService(new FontResolver(SystemFontIndex.Build()));
        string[] names = ["abrir", "ver", "leer", "objetos", "cambiar", "releer", "guardar", "word", "excel"];
        var all = new Dictionary<string, List<(double Ms, string File)>>();
        foreach (string n in names) all[n] = [];
        // Una vuelta sin contar: la primera paga lo que .NET compila al vuelo.
        for (int lap = 0; lap < 2; lap++)
            foreach (string path in Directory.EnumerateFiles(folder, "*.pdf").Order().Where(p => only is null || Path.GetFileName(p).Contains(only)).Take(lap == 0 ? 3 : int.MaxValue))
            {
                string file = Path.GetFileName(path);
                var line = new List<string>();
                T Clock<T>(string what, Func<T> work)
                {
                    var watch = Stopwatch.StartNew();
                    try { return work(); }
                    finally { double ms = watch.Elapsed.TotalMilliseconds; line.Add($"{what} {ms:0}"); if (lap > 0) all[what].Add((ms, file)); }
                }
                try
                {
                    using DocumentSession session = Clock("abrir", () => DocumentSession.Open(path));
                    Clock("ver", () => session.View.Render(0, 1.5));
                    IReadOnlyList<EditableBlock> blocks = Clock("leer", () => session.GetBlocks(0));
                    Clock("objetos", () => (session.GetImages(0), session.GetPaths(0)));
                    if (session.CanModify)
                    {
                        // La misma palabra, con dos letras cambiadas de sitio: lo que más se hace.
                        foreach (EditableBlock block in blocks.Where(b => b.Text.Length is > 3 and < 400).Take(4))
                        {
                            string text = block.Text, other = text[1..2] + text[..1] + text[2..];
                            if (other == text || other.Contains('\n') && other.IndexOf('\n') < 2) continue;
                            EditOutcome? done = null;
                            try { done = Clock("cambiar", () => service.Apply(session.Bytes, block, other)); }
                            catch (Exception e) when (e is not OutOfMemoryException) { continue; }
                            using DocumentSession after = DocumentSession.FromBytes(done.Document);
                            Clock("releer", () => after.GetBlocks(0));
                            session.Push(done.Document, new OtherChange(b => b));
                            break;
                        }
                    }
                    Clock("guardar", session.BuildSaveBytes);
                    if (session.PageCount <= 30)
                        foreach (string to in (string[])["word", "excel"])
                        {
                            DocumentTool tool = ToolCatalog.All.First(t => t.Id == "a-" + to);
                            Clock(to, () => ToolCatalog.Run(tool, new ToolInput(session.Bytes, file, tool.Defaults(), service.Fonts)));
                        }
                }
                catch (Exception e) when (e is not OutOfMemoryException) { line.Add(e.GetType().Name + " " + e.Message.Split('\n')[0]); }
                if (lap > 0) Console.WriteLine($"{file}: {string.Join(" · ", line)}");
            }
        Console.WriteLine();
        foreach (string n in names)
        {
            List<(double Ms, string File)> times = [.. all[n].OrderBy(t => t.Ms)];
            if (times.Count == 0) continue;
            Console.WriteLine($"{n,-8} mitad {times[times.Count / 2].Ms,6:0} ms · 9 de cada 10 {times[(int)(times.Count * 0.9)].Ms,6:0} · peores: {string.Join(", ", times.AsEnumerable().Reverse().Take(5).Select(t => $"{t.File} {t.Ms:0}"))}");
        }
        return 0;
    }
}

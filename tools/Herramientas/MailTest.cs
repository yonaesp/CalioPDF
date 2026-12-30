using CalioPdf.Core.Creation;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Tools;

/// <summary>Correos a PDF: lo que tiene que salir de cada uno, y los mismos estropeados. Uso: Herramientas correos &lt;carpeta&gt; &lt;salida&gt; [veces]</summary>
internal static class MailTest
{
    public static int Run(string folder, string output, int times)
    {
        Directory.CreateDirectory(output);
        var fonts = new FontResolver(SystemFontIndex.Build());
        var options = new ImportOptions();
        // esperado.txt: fichero | textos que salen, con «;» | textos que NO salen | adjuntos, con «;» | trozo del aviso o del error
        var wanted = File.ReadLines(Path.Combine(Path.GetDirectoryName(folder.TrimEnd('/'))!, "esperado.txt")).Where(l => l.Contains('|') && l[0] != '#').Select(l => l.Split('|').Select(p => p.Trim()).ToArray()).ToDictionary(p => p[0]);
        int bad = 0;
        // PARTE=2/3: solo los estropeados de un tercio. PARTE=0: solo los enteros.
        string[] part = (Environment.GetEnvironmentVariable("PARTE") ?? "").Split('/');
        foreach (string file in Directory.GetFiles(folder).Order().Where(_ => part.Length < 2))
        {
            string name = Path.GetFileName(file), text = "", note = "";
            List<string> files = [];
            try
            {
                (byte[] pdf, string? said) = Importer.ToPdf(file, fonts, options);
                note = said ?? "";
                File.WriteAllBytes(Path.Combine(output, name + ".pdf"), pdf);
                using (PdfiumDocument d = PdfiumDocument.Open(pdf)) for (int i = 0; i < d.PageCount; i++) { PageText t = d.GetText(i); text += t.Letters.Count == 0 ? "" : t.Copy(0, t.Letters.Count - 1) + "\n"; }
                files = [.. PdfAttachmentReader.Read(PdfDocument.Open(pdf)).Select(a => a.FileName)];
            }
            catch (NotSupportedException e) { note = "NO: " + e.Message; }
            catch (Exception e) { note = $"SALTA {e.GetType().Name}: {e.Message} {e.StackTrace?.Split('\n').FirstOrDefault()}"; bad++; Console.WriteLine($"FALLO   {name}: {note}"); continue; }
            var faults = new List<string>();
            string flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (wanted.Remove(name, out string[]? w))
            {
                faults.AddRange(w[1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(t => !flat.Contains(t)).Select(t => $"falta «{t}»"));
                faults.AddRange(w[2].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(t => flat.Contains(t)).Select(t => $"sobra «{t}»"));
                if (!files.Order().SequenceEqual(w[3].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order())) faults.Add($"adjuntos: {string.Join("; ", files)}");
                if (w[4].Length == 0 ? note.Length > 0 : !note.Contains(w[4])) faults.Add($"aviso: «{note}»");
            }
            else faults.Add($"sin esperado. {flat[..Math.Min(500, flat.Length)]} [{string.Join("; ", files)}] «{note}»");
            if (faults.Count > 0) bad++;
            Console.WriteLine($"{(faults.Count > 0 ? "FALLO  " : "bien   ")} {name}{(faults.Count > 0 ? ": " + string.Join(" · ", faults) : "")}");
        }
        foreach (string missing in wanted.Keys.Where(_ => part.Length < 2)) { bad++; Console.WriteLine($"FALLO   no está {missing}"); }

        // Estropeados: o sale algo, o se dice que no se puede. Nada más, y sin quedarse colgado.
        if (part[0] == "0") times = 0;
        var random = new Random(7);
        int whole = 0, refused = 0;
        string broken = Path.Combine(output, "roto" + part[0]);
        foreach (string file in Directory.GetFiles(folder).Where(f => new FileInfo(f).Length < 300_000).Order().Where((_, n) => part.Length < 2 || n % int.Parse(part[1]) == int.Parse(part[0]) - 1))
            for (int n = 0; n < times; n++)
            {
                byte[] data = File.ReadAllBytes(file);
                if (n % 4 == 0) data = data[..random.Next(1, data.Length)];
                // En un .msg, la mitad de las veces se toca la cabecera o el directorio, que es lo que manda.
                else for (int k = random.Next(1, 30); k > 0; k--) data[random.Next(n % 2 == 0 ? Math.Min(data.Length, 4096) : data.Length)] = (byte)(random.Next(3) switch { 0 => 0, 1 => 0xFF, _ => random.Next(256) });
                string path = broken + Path.GetExtension(file);
                File.WriteAllBytes(path, data);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try { Importer.ToPdf(path, fonts, options); whole++; }
                catch (NotSupportedException) { refused++; }
                catch (Exception e) { bad++; File.Copy(path, Path.Combine(output, $"salta-{part[0]}-{bad}{Path.GetExtension(file)}"), true); Console.WriteLine($"FALLO   {Path.GetFileName(file)} estropeado {n}: {e.GetType().Name}: {e.Message} {string.Join(" ", e.StackTrace!.Split('\n').Take(3)).Trim()}"); }
                if (clock.ElapsedMilliseconds > 8000) { bad++; Console.WriteLine($"FALLO   {Path.GetFileName(file)} estropeado {n}: {clock.ElapsedMilliseconds} ms"); }
            }
        Console.WriteLine($"{(bad == 0 ? "bien" : "FALLO")}    correos: {bad} fallos; estropeados, {whole} salen y {refused} se rechazan");
        return bad == 0 ? 0 : 1;
    }
}

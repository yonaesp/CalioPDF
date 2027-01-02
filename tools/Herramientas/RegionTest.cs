using System.Globalization;
using System.IO.Compression;
using System.Text;
using CalioPdf.Core;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Tools;

/// <summary>Con el equipo en otra región, lo que se exporta es lo mismo. En sueco o noruego «-5» se escribe con otro signo, y en tailandés el año es 2570: un Word o un RTF con eso dentro sale estropeado (2-ene-2027).</summary>
internal static class RegionTest
{
    private static readonly string[] Regions = ["sv-SE", "nb-NO", "fi-FI", "th-TH", "ar-SA", "fa-IR", "de-CH", "en-US"];
    private static readonly string[] Formats = ["a-word forma=fluye", "a-word forma=igual", "a-powerpoint", "a-excel", "a-web formato=html", "a-web formato=epub", "a-web formato=rtf", "a-imágenes formato=svg"];

    /// <summary>Uso: Herramientas regiones [carpeta con PDF]. Con CRUDO=1, sin arreglar la región, para ver el fallo.</summary>
    public static int Run(string folder)
    {
        bool raw = Environment.GetEnvironmentVariable("CRUDO") == "1";
        var fonts = new FontResolver(SystemFontIndex.Build());
        int bad = 0, all = 0;
        foreach (string file in Directory.EnumerateFiles(folder, "*.pdf").Order(StringComparer.Ordinal))
            foreach (string format in Formats)
            {
                string[] w = format.Split(' ');
                if (ToolCatalog.Find(w[0]) is not { } tool) { Console.WriteLine($"FALLO no hay herramienta «{w[0]}»"); return 1; }
                string Make(string region)
                {
                    var culture = CultureInfo.GetCultureInfo(region);
                    if (raw) CultureInfo.CurrentCulture = culture; else Texts.UseRegion(culture);
                    Dictionary<string, string> asked = tool.Defaults();
                    foreach (string v in w[1..]) { string[] kv = v.Split('='); asked[kv[0]] = kv[1]; }
                    ToolResult r = ToolCatalog.Run(tool, new ToolInput(File.ReadAllBytes(file), "hoja.pdf", asked, fonts));
                    return string.Concat((r.Document is { } d ? r.Files.Append(("hoja.pdf", d)) : r.Files).Select(f => Inside(f.Item1, f.Item2)));
                }
                string usual;
                try { usual = Make("es-ES"); } catch (Exception e) { Console.WriteLine($"  {Path.GetFileName(file)} {format}: no se convierte ({e.GetType().Name})"); continue; }
                foreach (string region in Regions)
                {
                    all++;
                    string made = Make(region);
                    if (Plain(made) == Plain(usual)) continue;
                    bad++;
                    string a = Plain(usual), b = Plain(made); int at = 0; while (at < a.Length && at < b.Length && a[at] == b[at]) at++;
                    Console.WriteLine($"FALLO {Path.GetFileName(file)} {format} en {region}: «{b[Math.Max(0, at - 30)..Math.Min(b.Length, at + 20)].ReplaceLineEndings(" ")}» y era «{a[Math.Max(0, at - 30)..Math.Min(a.Length, at + 20)].ReplaceLineEndings(" ")}»");
                }
            }
        Console.WriteLine(bad == 0 && all > 0 ? $"bien    regiones: {all}" : $"regiones: {bad} FALLOS de {all}");
        return bad == 0 && all > 0 ? 0 : 1;
    }

    // Las horas y los identificadores cambian de una vez a otra.
    private static string Plain(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\d\d:\d\d(:\d\d)?|D:\d{14}|<[0-9A-Fa-f]{32}>|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f-]{22}|\b\d{6}(?=[+-]\d\d'|Z)|startxref\s+\d+|\b\d{10} 00000", "");

    private static string Inside(string name, byte[] data)
    {
        if (data is not [(byte)'P', (byte)'K', ..]) return Encoding.UTF8.GetString(data);
        using var zip = new ZipArchive(new MemoryStream(data));
        return string.Concat(zip.Entries.Where(e => !e.FullName.EndsWith(".png", StringComparison.Ordinal) && !e.FullName.EndsWith(".jpg", StringComparison.Ordinal)).Select(e => { using var r = new StreamReader(e.Open()); return $"\n== {e.FullName}\n" + r.ReadToEnd(); }));
    }
}

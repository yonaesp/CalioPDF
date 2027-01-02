using System.Diagnostics;
using CalioPdf.Core;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using SkiaSharp;

// Pasa las herramientas del catálogo por una carpeta de PDF y mira que lo que sale se abra, tenga páginas y no quede en blanco.
// Uso: Herramientas <carpeta o pdf> <salida> [herramienta,…] [clave=valor…]. Los PDF que salen quedan en <salida> para pasarles qpdf --check.
if (args[0] == "ver") { Sheet(args[1], args[2], args.Length > 3 ? args[3] : ""); return 0; }
if (args[0] == "crear") return Create(args[1], args[2], args.Length > 3 ? args[3] : "a4");
if (args[0] == "flujo")
{
    // flujo <pdf> <página>: lo que entiende la conversión de esa página, para mirar por qué una tabla sale mal.
    using var seen = CalioPdf.Core.Rendering.PdfiumDocument.Open(File.ReadAllBytes(args[1]));
    void Show(CalioPdf.Core.Conversion.FlowItem item, int deep)
    {
        string box = $"{item.Box.Left:0},{item.Box.Bottom:0} {item.Box.Right:0},{item.Box.Top:0}";
        Console.WriteLine(new string(' ', deep * 2) + item switch
        {
            CalioPdf.Core.Conversion.FlowText t => $"texto [{box}] {t.Lines} «{t.Whole}»",
            CalioPdf.Core.Conversion.FlowLine l => $"línea [{box}] {string.Join(" ¦ ", l.Parts.Select(x => x.Whole))}",
            CalioPdf.Core.Conversion.FlowTable t => $"tabla {t.Lines} [{box}] {t.Rows.Count - 1}×{t.Columns.Count - 1}",
            _ => $"{item.GetType().Name} [{box}]"
        });
        if (item is CalioPdf.Core.Conversion.FlowTable table) foreach (var cell in table.Cells) { Console.WriteLine(new string(' ', deep * 2 + 1) + $"celda {cell.Row},{cell.Column}"); foreach (var inside in cell.Items) Show(inside, deep + 2); }
    }
    foreach (var item in CalioPdf.Core.Conversion.PageLayout.Read(CalioPdf.Core.Editing.TextEditService.OpenDocument(File.ReadAllBytes(args[1])), seen, int.Parse(args[2]) - 1).Items) Show(item, 0);
    return 0;
}
if (args[0] == "flujos")
{
    // flujos <carpeta> <parte> <de cuántas>: por página, qué tablas ve la conversión y cuántas letras lleva. Para comparar dos versiones con diff.
    int number = 0;
    foreach (string path in Directory.EnumerateFiles(args[1], "*.pdf").Order())
    {
        if (number++ % int.Parse(args[3]) != int.Parse(args[2])) continue;
        try
        {
            using var doc = CalioPdf.Core.Rendering.PdfiumDocument.Open(File.ReadAllBytes(path));
            var engine = CalioPdf.Core.Editing.TextEditService.OpenDocument(File.ReadAllBytes(path));
            for (int n = 0; n < Math.Min(doc.PageCount, 12); n++)
            {
                var items = CalioPdf.Core.Conversion.PageLayout.Read(engine, doc, n).Items;
                int Letters(CalioPdf.Core.Conversion.FlowItem i) => CalioPdf.Core.Conversion.SheetWriter.Plain(i).Count(c => !char.IsWhiteSpace(c));
                IEnumerable<CalioPdf.Core.Conversion.FlowTable> Tables(IEnumerable<CalioPdf.Core.Conversion.FlowItem> all) => all.OfType<CalioPdf.Core.Conversion.FlowTable>().SelectMany(t => Tables(t.Cells.SelectMany(c => c.Items)).Prepend(t));
                // Con FLUJOS_HUELLA, además, una huella de todo: textos, letra, color, cajas e imágenes. Vale para un cambio que no tiene que cambiar nada.
                if (Environment.GetEnvironmentVariable("FLUJOS_HUELLA") is not null)
                {
                    using var print = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                    void Say(string t) => print.AppendData(System.Text.Encoding.UTF8.GetBytes(t));
                    void One(CalioPdf.Core.Conversion.FlowItem i)
                    {
                        Say($"{i.GetType().Name} {i.Box.Left:0.00} {i.Box.Bottom:0.00} {i.Box.Right:0.00} {i.Box.Top:0.00}|");
                        if (i is CalioPdf.Core.Conversion.FlowText t) { Say($"{t.Align} {t.Justified} {t.Lines} {t.Leading:0.00} {t.Mark} {t.Hang:0.00} {t.Size}|"); foreach (var r in t.Runs) Say($"{r.Text}|{r.Family}|{r.Size}|{r.Bold}|{r.Italic}|{r.Color}|{r.Back}|"); }
                        else if (i is CalioPdf.Core.Conversion.FlowImage m) { Say(m.Jpeg.ToString()); if (m.Jpeg) print.AppendData(m.Data); else { using var b = SkiaSharp.SKBitmap.Decode(m.Data); Say($"{b.Width}x{b.Height}"); print.AppendData(b.Bytes); } }
                        else if (i is CalioPdf.Core.Conversion.FlowLine l) foreach (var x in l.Parts) One(x);
                        else if (i is CalioPdf.Core.Conversion.FlowTable b) { Say($"{b.Lines} {b.Color} {string.Join(",", b.Columns.Select(c => c.ToString("0.00")))} {string.Join(",", b.Rows.Select(c => c.ToString("0.00")))}|"); foreach (var c in b.Cells) { Say($"{c.Row} {c.Column} {c.RowSpan} {c.ColumnSpan} {c.Fill}|"); foreach (var x in c.Items) One(x); } }
                    }
                    foreach (var i in items) One(i);
                    Console.WriteLine($"{Path.GetFileName(path)} p{n + 1} huella {Convert.ToHexString(print.GetHashAndReset())[..20]}");
                }
                Console.WriteLine($"{Path.GetFileName(path)} p{n + 1} letras {items.Sum(Letters)} tablas {string.Join(" ", Tables(items).Select(t => $"{t.Lines}{t.Rows.Count - 1}x{t.Columns.Count - 1}").GroupBy(x => x).Order(Comparer<IGrouping<string, string>>.Create((a, b) => string.CompareOrdinal(a.Key, b.Key))).Select(x => $"{x.Key}·{x.Count()}"))}");
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Console.WriteLine($"{Path.GetFileName(path)} {e.GetType().Name}"); }
    }
    return 0;
}
if (args[0] == "tiempos") return TimeTest.Run(args[1], args.Length > 2 ? args[2] : null);
if (args[0] == "planos") return DrawingTest.Run(args[1], args.Length > 2 ? args[2] : null);
if (args[0] == "trozos") return PartTest.Run(args[1]);
if (args[0] == "textos") return TextsTest.Run(args.Length > 1 ? args[1] : "/workspace/bench-out/marcas");
if (args[0] == "enlaces") return LinksTest.Run(args.Length > 1 ? args[1] : "/workspace/bench-out/marcas");
if (args[0] == "pagina")
    try { Console.WriteLine($"hecha: {CalioPdf.Core.Creation.Programs.Page(args[1], CancellationToken.None).Length} bytes"); return 0; }
    catch (NotSupportedException e) { Console.WriteLine($"no: {e.Message}"); return 1; }
if (args[0] == "revision") return ReviewTest.Run(args.Length > 1 ? args[1] : "/workspace/bench-out/revision", args.Length > 2 ? args[2] : null);
if (args[0] == "repetir") return RepeatTest.Run(args.Length > 1 ? args[1] : "/workspace/bench-out/marcas");
if (args[0] == "marcadores") return BookmarksTest.Run(args.Length > 1 ? args[1] : "/workspace/bench-out/marcas");
if (args[0] == "marcas") return MarksTest.Run(args.Length > 1 ? args[1] : "/workspace/bench-out/marcas");
if (args[0] == "obra") return TakeoffTest.Run();
if (args[0] == "dificiles") return HardTest.Run(args[1], args[2]);
if (args[0] == "regiones") return RegionTest.Run(args.Length > 1 ? args[1] : "/workspace/bench-out/regiones");
if (args[0] == "verdades") return TruthTest.Run();
if (args[0] == "cuadritos") return SquaresTest.Run(args[1]);
if (args[0] == "nubes") return CloudTest.Run();
if (args[0] == "crecer") return GrowTest.Run();
if (args[0] == "grande") return LargeTest.Run(args[1]);
if (args[0] == "juego") return SheetSetTest.Run(args.Length > 1 ? args[1] : "/workspace/bench-out/juegos");
if (args[0] == "juego-corpus") return SheetSetTest.Corpus(args[1], args.Length > 2 ? int.Parse(args[2]) - 1 : 0, args.Length > 3 ? int.Parse(args[3]) : 1);
if (args[0] == "imprimir") return PrintTest.Run(args.Length > 1 ? args[1] : null);
if (args[0] == "juntar") return Join(args[1], args[2]);
if (args[0] == "pdfa") return Archive(args[1], args[2]);
if (args[0] == "leer") return ReadCodes(args[1..]);
if (args[0] == "firmar") return Signatures(args[1], args[2], args[3], args.Length > 4 ? args[4] : args[1]);
if (args[0] == "accesible") return Accessible(args[1], args[2]);
if (args[0] == "romper") return Break(args[1], args[2], int.Parse(args[3]));
if (args[0] == "sesion") return LongSession(args[1], int.Parse(args[2]));
if (args[0] == "comparar") return CompareAll(args[1], args[2]);
if (args[0] == "motivos") return Reasons(args[1]);
if (args[0] == "versiones") return Versions(args.Length > 1);
if (args[0] == "informe") return ReportTest();
if (args[0] == "trazos") return CalioPdf.Tools.PathTest.Run(args[1], args[2]);
if (args[0] == "anotaciones") return BadNotes(args[1], args[2]);
if (args[0] == "correos") return CalioPdf.Tools.MailTest.Run(args[1], args[2], args.Length > 3 ? int.Parse(args[3]) : 12);
if (args[0] == "seguridad") return CalioPdf.Tools.SafetyTest.Run(args[1..]);
if (args[0] == "medidas") return CalioPdf.Tools.Sizes.Run(args[1]);
string input = args[0], output = args[1];
string[] only = args.Length > 2 && !args[2].Contains('=') && args[2] != "todas" ? args[2].Split(',') : [];
var set = args.Skip(2).Where(a => a.Contains('=')).Select(a => a.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
Directory.CreateDirectory(output);
var fonts = new FontResolver(SystemFontIndex.Build());
string[] files = Directory.Exists(input) ? [.. Directory.EnumerateFiles(input, "*.pdf", SearchOption.AllDirectories).Order()] : [input];
// PARTE=2/3 pasa solo un tercio de los ficheros, para lanzar varias a la vez.
if (Environment.GetEnvironmentVariable("PARTE")?.Split('/') is [var part, var of]) files = [.. files.Where((_, n) => n % int.Parse(of) == int.Parse(part) - 1)];
string picture = Path.Combine(output, $"imagen-{Environment.GetEnvironmentVariable("PARTE")?.Replace('/', '-')}.png");
using (var bitmap = new SKBitmap(300, 120)) { using (var canvas = new SKCanvas(bitmap)) { canvas.Clear(new SKColor(200, 40, 40, 120)); canvas.DrawCircle(150, 60, 50, new SKPaint { Color = SKColors.Navy }); } File.WriteAllBytes(picture, Raster.Encode(bitmap, false, 100)); }
int good = 0, bad = 0, refused = 0;
foreach (string file in files)
{
    byte[] bytes = File.ReadAllBytes(file);
    int pages;
    try { using PdfiumDocument d = PdfiumDocument.Open(bytes); pages = d.PageCount; } catch { continue; }
    if (pages > 60) continue;
    foreach (DocumentTool tool in ToolCatalog.All)
    {
        if (only.Length > 0 && !only.Contains(tool.Id)) continue;
        var values = tool.Defaults();
        foreach (ToolField f in tool.Fields) if (f.Kind == FieldKind.File) values[f.Key] = f.Extensions.Contains("pdf") ? file : picture;
        // Lo que sin datos no haría nada.
        if (tool.Id == "proteger") values["abrir"] = "prueba";
        if (tool.Id == "tachar-datos") foreach (string k in new[] { "dni", "iban", "tarjeta", "teléfono", "correo" }) values[k] = "sí";
        if (tool.Id == "encabezado") { values["ac"] = "{archivo}"; values["bd"] = "{página} de {total}"; }
        if (tool.Id == "tachar-datos") values["texto"] = "the\nde";
        foreach (var (k, v) in set) if (values.ContainsKey(k)) values[k] = v;
        var clock = Stopwatch.StartNew();
        string name = Path.GetFileNameWithoutExtension(file), line;
        try
        {
            ToolResult r = ToolCatalog.Run(tool, new ToolInput(bytes, Path.GetFileName(file), values, fonts));
            line = r.Message;
            if (r.Document is { } done)
            {
                File.WriteAllBytes(Path.Combine(output, $"{name}--{tool.Id}.pdf"), done);
                using PdfiumDocument d = PdfiumDocument.Open(done, tool.Id == "proteger" ? "prueba" : null);
                if (d.PageCount == 0) throw new InvalidOperationException("SIN PÁGINAS");
                using PdfiumDocument before = PdfiumDocument.Open(bytes);
                bool ink = Raster.Ink(before.Render(0, 0.5)) is not null, now = Raster.Ink(d.Render(0, 0.5)) is not null;
                if (ink && !now && tool.Id != "crear-blanco") throw new InvalidOperationException("LA PRIMERA PÁGINA SALE EN BLANCO");
                if (tool.Id is "grises") for (int p = 0; p < d.PageCount; p++) if (PageTools.Colored(d.Render(p, 0.5))) throw new InvalidOperationException($"COLOR EN LA PÁGINA {p + 1}");
                if (tool.Id is "marca-de-agua" or "encabezado" or "números" or "bates" or "fondo" or "invertir-colores")
                {
                    // Quitarla tiene que dejar la página como estaba.
                    var (clean, _) = PageMarks.Remove(done);
                    using PdfiumDocument c = PdfiumDocument.Open(clean);
                    if (!Same(before.Render(0, 1), c.Render(0, 1))) throw new InvalidOperationException("AL QUITARLA NO QUEDA COMO ESTABA");
                }
            }
            // Lo convertido se guarda para abrirlo con otro programa.
            if (tool.Group == "Convertir" && r.Files.Count > 0)
            {
                foreach (var (n, data) in r.Files) { if (data.Length == 0) throw new InvalidOperationException($"VACÍO {n}"); File.WriteAllBytes(Path.Combine(output, n), data); }
            }
            foreach (var (n, data) in r.Files.Where(f => f.Name.EndsWith(".pdf")).Take(3)) { using PdfiumDocument d = PdfiumDocument.Open(data); if (d.PageCount == 0) throw new InvalidOperationException("SIN PÁGINAS"); }
            good++;
            if (only.Length > 0 || clock.ElapsedMilliseconds > 15000) Console.WriteLine($"  bien  {name} · {tool.Id} · {clock.ElapsedMilliseconds} ms · {line}");
        }
        catch (ToolError e) when (!e.Message.StartsWith("este PDF no se deja")) { refused++; Console.WriteLine($"  no    {name} · {tool.Id} · {e.Message}"); }
        catch (Exception e) { bad++; Console.WriteLine($"  FALLO {name} · {tool.Id} · {e.GetType().Name}: {e.Message.Split('\n')[0]}{(only.Length > 0 ? "\n" + e.StackTrace : "")}"); }
    }
}
Console.WriteLine($"{good} bien, {refused} rechazos, {bad} fallos");
return bad == 0 ? 0 : 1;

// Provoca errores de verdad y mira que el motivo salga en castellano: lo inglés solo puede ir como detalle, entre paréntesis.
// Uso: Herramientas motivos <carpeta con PDF>
// El informe de fallo: nada del documento ni del equipo, y que quepa en una dirección.
static int ReportTest()
{
    int bad = 0;
    void Check(string what, bool good) { if (!good) bad++; Console.WriteLine($"{(good ? "bien   " : "FALLO  ")} {what}"); }
    DateTime now = new(2026, 12, 28, 12, 0, 0);
    string[] secret = ["Zutana", "Nómina", "12345678Z", "Users", "servidor", "secreto", ".pdf", ".cs", "Program Files"];
    static Exception Real(Exception inner) { try { try { throw inner; } catch (Exception e) { throw new InvalidOperationException("No se abre «Nómina de Zutana.pdf»\n   en C:\\Users\\Zutana (secreto)\nSystem.secreto: 12345678Z", e); } } catch (Exception e) { return e; } }
    string Entry(string when, string text) => $"[{when}] {text}\n\n";
    string real = Real(new IOException(@"The process cannot access the file 'C:\Users\Zutana\Nómina 12345678Z.pdf'")).ToString();
    foreach (var (what, text) in ((string, string)[])[("de verdad", real),
        ("con ficheros y líneas", "System.IO.IOException: \\\\servidor\\Zutana\\Nómina.pdf\n   at CalioPdf.App.Views.MainWindow.<>c__DisplayClass3_0.<<SaveAsync>b__0>d.MoveNext() in C:\\Users\\Zutana\\x.cs:line 4\n--- End of stack trace from previous location ---\n   at System.IO.File.Open(String path)"),
        ("en español", "System.IO.FileNotFoundException: No se encuentra «C:\\Program Files\\Nómina.pdf»\n   en System.IO.File.Open(String path) en C:\\Users\\Zutana\\y.cs:línea 5"),
        ("un mensaje que imita una función", "System.Exception: x\n   at C:\\Users\\Zutana(secreto)\n   at Zutana's file(12345678Z.pdf)\n   at A.B()")])
    {
        string said = Report.LastFailure(Entry("2026-12-20 10:00:00", "System.Exception: viejo Zutana") + Entry("2026-12-28 10:00:00", text), now), sent = Report.Details(new Version(1, 0, 3), said);
        string mail = Uri.UnescapeDataString(Report.Mail(sent)), issue = Uri.UnescapeDataString(Report.Issue(sent));
        Check($"{what}: dice el error y dónde", said.Contains("Exception") && said.Split('\n').Any(l => l.StartsWith("  ", StringComparison.Ordinal) && l.EndsWith(')')));
        string? leak = secret.FirstOrDefault(s => (sent + issue + mail).Contains(s, StringComparison.OrdinalIgnoreCase));
        Check($"{what}: no se escapa nada" + (leak is null ? "" : $" («{leak}» en {said})"), leak is null);
    }
    Check("con dos fallos anidados, los dos tipos", Report.LastFailure(Entry("2026-12-28 10:00:00", real), now) is var two && two.Contains("InvalidOperationException") && two.Contains("IOException"));
    Check("uno de hace un mes no se manda", Report.LastFailure(Entry("2026-11-20 10:00:00", real), now) == "");
    foreach (string odd in (string[])["", "basura", "[2026-99-99 10:00:00] x", "[2026-12-28 10:00:00] ", "[2026-12-28 10:00:00] sin tipo\n   at"]) Check($"registro raro: «{odd.Split('\n')[0]}»", Report.LastFailure(odd, now) == "");
    string huge = Report.LastFailure(Entry("2026-12-28 10:00:00", "System.Exception: x\n" + string.Concat(Enumerable.Range(0, 400).Select(i => $"   at CalioPdf.App.Views.MainWindow.<>c__DisplayClass{i}_0.<<UnaFunciónConUnNombreLarguísimo{i}Async>b__0>d.MoveNext()\n"))), now);
    foreach (string address in (string[])[Report.Mail(Report.Details(new Version(1, 0, 3), huge)), Report.Issue(Report.Details(new Version(1, 0, 3), huge))])
        Check($"uno enorme cabe: {address.Length} letras", address.Length is <= Report.Longest and > 1000 && Uri.TryCreate(address, UriKind.Absolute, out _) && address.Contains("1.0.3"));
    Console.WriteLine(bad == 0 ? "bien    informe" : $"informe: {bad} fallos");
    return bad == 0 ? 0 : 1;
}

// La versión nueva: qué se acepta de lo que contesta GitHub. Con «red» pregunta y descarga de verdad (servicio «build», que tiene red).
static int Versions(bool online)
{
    int bad = 0;
    if (online)
    {
        Update real = Updates.CheckAsync(new Version(0, 9, 0)).GetAwaiter().GetResult()!;
        Console.WriteLine($"en GitHub: {real.Name}, {real.Size} bytes, {real.Installer}");
        string at = Updates.DownloadAsync(real, null, default).GetAwaiter().GetResult();
        Console.WriteLine($"bien    descargada y comprobada: {new FileInfo(at).Length} bytes"); Directory.Delete(Path.GetDirectoryName(at)!, true);
    }
    void Check(string what, bool good) { if (!good) bad++; Console.WriteLine($"{(good ? "bien   " : "FALLO  ")} {what}"); }
    const string Hash = "ce6a9a9f46b4309734df58e3002d9afc91ad186daebb3da5cfa81a68794336d5";
    static string Json(string v, string? url = null, string? digest = "sha256:" + Hash, long size = 5, string? name = null)
    {
        name ??= $"CalioPDF-{v}-instalador.exe";
        return System.Text.Json.JsonSerializer.Serialize(new { tag_name = "v" + v, assets = new[] { new { name, size, digest, browser_download_url = url ?? $"https://github.com/yonaesp/CalioPDF/releases/download/v{v}/{name}" } } });
    }
    Update? At(string json, string mine = "1.0.1.0") => Updates.Parse(json, Version.Parse(mine));
    Check("la misma", At(Json("1.0.1")) is null);
    Check("una más vieja", At(Json("1.0.0")) is null);
    Check("1.0.10 es más nueva que 1.0.9", At(Json("1.0.10"), "1.0.9.0") is { Name: "1.0.10", Installer: not null });
    Check("la nueva trae instalador, tamaño y huella", At(Json("1.1.0")) is { Installer: not null, Size: 5, Hash: Hash });
    Check("de otro repositorio, no se instala", At(Json("1.1.0", "https://github.com/otro/CalioPDF/releases/download/v1.1.0/CalioPDF-1.1.0-instalador.exe")) is { Installer: null });
    Check("sin cifrar, no se instala", At(Json("1.1.0", "http://github.com/yonaesp/CalioPDF/releases/download/v1.1.0/CalioPDF-1.1.0-instalador.exe")) is { Installer: null });
    Check("sin huella, no se instala", At(Json("1.1.0", digest: null)) is { Installer: null } && At(Json("1.1.0", digest: "sha256:abc")) is { Installer: null });
    Check("con otro nombre, no se instala", At(Json("1.1.0", name: "virus.exe")) is { Installer: null });
    Check("enorme o vacía, no se instala", At(Json("1.1.0", size: 900_000_000)) is { Installer: null } && At(Json("1.1.0", size: 0)) is { Installer: null });
    foreach (string odd in (string[])["{}", "<html>", "[]", "{\"tag_name\":null}", "{\"tag_name\":\"beta\"}", "{\"tag_name\":\"v2\"}", "{\"tag_name\":\"v9.0.0\"}", "{\"tag_name\":\"v9.0.0\",\"assets\":{}}"])
    {
        Updates.Source = (_, _) => Task.FromResult<Stream>(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(odd)));
        try { Updates.CheckAsync(new Version(1, 0, 1)).GetAwaiter().GetResult(); Check($"respuesta rara: {odd}", false); }
        catch (Exception e) { Check($"respuesta rara, dice que no lo sabe: {odd}", e is ToolError); }
    }
    byte[] file = new byte[300_000]; new Random(1).NextBytes(file);
    var update = new Update(new Version(1, 1, 0), "", "x", file.Length, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file)));
    foreach (var (what, sent, good) in ((string, byte[], bool)[])[("entero", file, true), ("cortado", file[..^1], false), ("con algo de más", [.. file, 1], false), ("cambiado", [.. file[..^1], (byte)(file[^1] ^ 1)], false)])
    {
        Updates.Source = (_, _) => Task.FromResult<Stream>(new MemoryStream(sent));
        int before = Directory.Exists(Brand.TempFolder) ? Directory.GetDirectories(Brand.TempFolder).Length : 0;
        try { string at = Updates.DownloadAsync(update, null, default).GetAwaiter().GetResult(); Check($"instalador {what}", good && File.ReadAllBytes(at).AsSpan().SequenceEqual(file)); Directory.Delete(Path.GetDirectoryName(at)!, true); }
        catch (ToolError) { Check($"instalador {what}: se rechaza y no queda", !good && Directory.GetDirectories(Brand.TempFolder).Length == before); }
    }
    Console.WriteLine(bad == 0 ? "bien    versiones" : $"versiones: {bad} fallos");
    return bad == 0 ? 0 : 1;
}

int Reasons(string folder)
{
    int bad = 0;
    void Try(string what, Action work, string expected, bool ours = false)
    {
        try { work(); bad++; Console.WriteLine($"  FALLO {what}: no ha dado error"); }
        catch (Exception e)
        {
            string text = CalioPdf.Core.Documents.Reason.Of(e);
            bool good = text.Contains(expected, StringComparison.Ordinal) && !System.Text.RegularExpressions.Regex.IsMatch(text.Split("(detalle:")[0], @"\b(the|is|not|was|does|cannot|could)\b")
                && (!ours || CalioPdf.Core.Documents.Reason.IsOurs(e) && !text.Contains("detalle:"));
            if (!good) bad++;
            Console.WriteLine($"  {(good ? "bien " : "FALLO")} {what} · {e.GetType().Name} · {e.Source} · {text}");
        }
    }
    string sample = Directory.EnumerateFiles(folder, "*.pdf").Order().First();
    // El primero que sea PDF/A-4, que no admite adjuntos: adjuntarle un fichero tiene que rechazarse.
    string? archived = Directory.EnumerateFiles(folder, "*.pdf").Order().FirstOrDefault(f => System.Text.RegularExpressions.Regex.IsMatch(System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(f)), @"pdfaid:part[^0-9]{1,6}4"));
    Try("no está", () => File.ReadAllBytes("/tmp/no-esta.pdf"), "ya no está ahí");
    Try("carpeta que no existe", () => File.WriteAllBytes("/tmp/no-hay/x.pdf", [1]), "carpeta no existe");
    Try("sin permiso", () => throw Windows(new UnauthorizedAccessException("Access to the path is denied.")), "no da permiso");
    Try("en uso", () => throw Windows(new IOException("The process cannot access the file.", unchecked((int)0x80070020))), "otro programa");
    Try("disco lleno", () => throw Windows(new IOException("There is not enough space on the disk.", unchecked((int)0x80070070))), "no queda sitio");
    Try("otro de disco", () => throw Windows(new IOException("The parameter is incorrect.", unchecked((int)0x80070057))), "detalle:");
    Try("dentro de otra", () => Task.Run(() => File.ReadAllBytes("/tmp/no-esta.pdf")).Wait(), "ya no está ahí");
    Try("índice", () => _ = new List<int>()[3], "por dentro");
    Try("no es un PDF", () => KillerPdf.Engine.Documents.PdfDocument.Open("hola, esto no es un PDF"u8.ToArray()), "el fichero");
    Try("nuestro", () => PdfiumDocument.Open("hola"u8.ToArray()), "está dañado o no es un PDF", ours: true);
    Try("xfdf", () => CalioPdf.Core.Overlay.CommentExchange.Import("<xfdf><a></xfdf>"u8.ToArray()), "XFDF", ours: true);
    Try("json", () => System.Text.Json.JsonDocument.Parse("{\n\"a\": ]"), "en la línea 2");
    if (archived is null) { bad++; Console.WriteLine("  FALLO herramienta: en la carpeta no hay ningún PDF/A-4 con el que probarlo"); }
    else Try("herramienta", () => ToolCatalog.Run(ToolCatalog.Find("adjuntar")!, new ToolInput(File.ReadAllBytes(archived), "f.pdf", new Dictionary<string, string> { ["fichero"] = sample }, null!)), "PDF/A-4");
    Console.WriteLine(bad == 0 ? "motivos: bien" : $"motivos: {bad} fallos");
    return bad == 0 ? 0 : 1;

    // Como los que da .NET: «Source» es la biblioteca, no este programa.
    static Exception Windows(Exception e) { e.Source = "System.Private.CoreLib"; return e; }
}

// Pone en la primera página anotaciones mal escritas, cada vez con un fallo distinto, y mira que se pueda añadir un objeto y un enlace, y quitarlo, sin tocar las de antes ni lo que se ve.
// Uso: Herramientas anotaciones <pdf> <salida>. Los PDF que salen quedan en <salida> para pasarles qpdf --check.
static int BadNotes(string file, string output)
{
    Directory.CreateDirectory(output);
    byte[] source = File.ReadAllBytes(file);
    var overlays = new CalioPdf.Core.Overlay.OverlayService(new FontResolver(SystemFontIndex.Build()));
    var box = new KillerPdf.Engine.Documents.PdfContentBounds(60, 60, 160, 110);
    string Note(string extra, string rect = "/Rect [300 300 330 330]") => $"<< /Type /Annot /Subtype /Square {rect} /C [1 0 0] {extra} >>";
    (string Name, string[] Notes)[] cases =
    [
        ("tal cual", ["tal cual"]), ("sana", [Note("")]), ("sin sitio", [Note("", "")]), ("sitio con tres números", [Note("", "/Rect [1 2 3]")]), ("fecha", [Note("/M (D:20220110160259+00'112')")]), ("fecha con letras", [Note("/CreationDate (ayer)")]),
        ("de otra página", [Note("/P 1 0 R")]), ("nombre repetido", [Note("/NM (a)"), Note("/NM (a)")]), ("sin tipo", ["<< /Type /Annot /Rect [300 300 330 330] >>"]), ("tipo raro", [Note("").Replace("/Type /Annot", "/Type /Otro")]),
        ("ventana suelta", ["<< /Type /Annot /Subtype /Popup /Rect [300 300 330 330] >>"]), ("ventana que no está", [Note("/Popup 1 0 R")]), ("respuesta a nada", [Note("/IRT 1 0 R /RT /R")]), ("estado raro", [Note("/State (Hecho) /StateModel (Otro)")]),
        ("opacidad", [Note("/CA 7")]), ("color", [Note("").Replace("[1 0 0]", "[255 0 0]")]), ("borde", [Note("/Border [0 0 -1]")]), ("estilo", [Note("/BS << /W 1 /S /Raro >>")]), ("marcas", [Note("/QuadPoints [1 2 3]")]),
        ("sin dibujo", [Note("/AP << >>")]), ("no es nada", ["null"]), ("dentro de la lista", ["en línea"]), ("repetida", ["dos veces"]), ("la lista no es una lista", ["sin lista"]),
    ];
    int bad = 0, helped = 0;
    foreach (var (name, notes) in cases)
        try
        {
            byte[] broken = notes[0] == "tal cual" ? source : Broken(source, notes);
            string[] old = Annots(broken);
            bool refuses = false;
            try { new KillerPdf.Engine.Editing.PdfIncrementalAnnotationEditor(KillerPdf.Engine.Documents.PdfDocument.Open(broken)).AddUriLink(0, 60, 60, 100, 50, "https://a.es", contents: "a").Build(); } catch (Exception) { refuses = true; }
            if (refuses) helped++;
            byte[] added = overlays.Add(broken, 0, 0, box, new CalioPdf.Core.Overlay.OverlaySpec { Kind = CalioPdf.Core.Overlay.OverlayKind.Rectangle });
            Same("al añadir", old, Annots(added), 1);
            if (Difference(broken, added, box) is > 0 and var d) throw new InvalidOperationException($"cambian {d} puntos fuera del objeto");
            if (!CalioPdf.Core.Overlay.OverlayService.Read(KillerPdf.Engine.Documents.PdfDocument.Open(added)).Any(i => i.Subtype == "Square" && i.Spec is not null && !i.Foreign)) throw new InvalidOperationException("el objeto no se lee");
            byte[] linked = InfoTools.AddLink(added, 0, new(200, 60, 260, 80), "https://ejemplo.es/", null);
            Same("al enlazar", old, Annots(linked), 2);
            byte[] gone = InfoTools.RemoveLink(linked, 0, Annots(linked).Length - 1);
            Same("al quitar el enlace", old, Annots(gone), 1);
            File.WriteAllBytes(Path.Combine(output, name.Replace(' ', '-') + ".pdf"), gone);
            Console.WriteLine($"  bien  {name}{(refuses ? " · el motor solo no podía" : "")}");
        }
        catch (Exception e) { bad++; Console.WriteLine($"  FALLO {name} · {e.GetType().Name}: {e.Message}"); }
    // Lo que no es culpa de las anotaciones se sigue rechazando.
    try { InfoTools.AddLink(source, 0, new(1, 1, 9, 9), "esto no es una dirección", null); bad++; Console.WriteLine("  FALLO dirección mala: no ha dado error"); }
    catch (Exception e) when (CalioPdf.Core.Editing.TextEditService.IsEngineRefusal(e)) { Console.WriteLine("  bien  dirección mala, rechazada"); }
    // Un documento certificado que no admite cambios los sigue rechazando, aunque además tenga una anotación mal escrita.
    foreach (string closed in new[] { "bench-out/firma/out/cerrado.pdf", "bench-out/firma/out/rellenar.pdf" })
    {
        byte[] certified = Broken(File.ReadAllBytes(closed), [Note("", "")]);
        foreach (var (what, work) in new (string, Func<byte[]>)[] { ("enlazar", () => InfoTools.AddLink(certified, 0, new(1, 1, 9, 9), "https://a.es/", null)), ("quitar", () => InfoTools.RemoveLink(certified, 0, 0)),
            ("añadir", () => overlays.Add(certified, 0, 0, box, new CalioPdf.Core.Overlay.OverlaySpec { Kind = CalioPdf.Core.Overlay.OverlayKind.Rectangle })) })
            try { work(); bad++; Console.WriteLine($"  FALLO {Path.GetFileName(closed)} · {what}: lo prohíbe su certificado y se ha hecho"); }
            catch (Exception e) when (e.Message.Contains("certification")) { Console.WriteLine($"  bien  {Path.GetFileName(closed)} · {what}, rechazado por su certificado"); }
    }
    if (helped < 10) { bad++; Console.WriteLine($"  FALLO el motor solo ha rechazado {helped}: la prueba ya no prueba nada"); }
    Console.WriteLine(bad == 0 ? $"anotaciones: bien ({helped} que el motor rechaza)" : $"anotaciones: {bad} fallos");
    return bad == 0 ? 0 : 1;

    static void Same(string when, string[] old, string[] now, int more)
    {
        if (now.Length != old.Length + more || !now.Take(old.Length).SequenceEqual(old)) throw new InvalidOperationException($"{when} había {old.Length} y hay {now.Length}: {string.Join(' ', now)}");
    }
    // Cada anotación de la primera página: su número, o lo que lleva si está escrita en la propia lista.
    static string[] Annots(byte[] bytes)
    {
        var d = KillerPdf.Engine.Documents.PdfDocument.Open(bytes);
        return CalioPdf.Core.Pdf.PdfAccess.Get(d, CalioPdf.Core.Pdf.PdfAccess.Pages(d)[0].Dictionary, "Annots") is KillerPdf.Engine.Objects.PdfArray list
            ? [.. list.Select(a => a is KillerPdf.Engine.Objects.PdfIndirectReference r ? $"{r.ObjectNumber}R" : a.GetType().Name)] : [];
    }
    static byte[] Broken(byte[] source, string[] notes)
    {
        var d = KillerPdf.Engine.Documents.PdfDocument.Open(source);
        var page = CalioPdf.Core.Pdf.PdfAccess.Pages(d)[0];
        var update = new KillerPdf.Engine.Writing.PdfIncrementalUpdateBuilder(d);
        string text = notes[0] switch { "en línea" or "dos veces" or "sin lista" => "<< /Type /Annot /Subtype /Square /Rect [300 300 330 330] /C [1 0 0] >>", _ => "" };
        KillerPdf.Engine.Objects.PdfObject list = text.Length == 0 ? new KillerPdf.Engine.Objects.PdfArray(notes.Select(n => (KillerPdf.Engine.Objects.PdfObject)update.AddObject(Parse(n))))
            : notes[0] == "en línea" ? new KillerPdf.Engine.Objects.PdfArray([Parse(text)]) : notes[0] == "sin lista" ? new KillerPdf.Engine.Objects.PdfInteger(7)
            : update.AddObject(Parse(text)) is var one ? new KillerPdf.Engine.Objects.PdfArray([one, one]) : null!;
        update.ReplaceObject(page.Reference.ObjectNumber, CalioPdf.Core.Pdf.PdfAccess.With(page.Dictionary, ("Annots", list)));
        return update.Build();
    }
    // Lee un objeto escrito a mano metiéndolo en un PDF mínimo.
    static KillerPdf.Engine.Objects.PdfObject Parse(string text)
    {
        var made = new System.Text.StringBuilder("%PDF-1.7\n");
        var at = new List<int>();
        foreach (string o in new[] { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [] /Count 0 >>", text }) { at.Add(made.Length); made.Append($"{at.Count} 0 obj\n{o}\nendobj\n"); }
        int xref = made.Length;
        made.Append("xref\n0 4\n0000000000 65535 f \n" + string.Concat(at.Select(a => $"{a:D10} 00000 n \n")) + $"trailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return KillerPdf.Engine.Documents.PdfDocument.Open(System.Text.Encoding.Latin1.GetBytes(made.ToString())).Resolve(3);
    }
    // Puntos distintos fuera de la caja (espacio de la página, 2 puntos de margen).
    static int Difference(byte[] a, byte[] b, KillerPdf.Engine.Documents.PdfContentBounds box)
    {
        using PdfiumDocument one = PdfiumDocument.Open(a), two = PdfiumDocument.Open(b);
        PageBitmap x = one.Render(0, 1), y = two.Render(0, 1);
        int count = 0;
        for (int v = 0; v < x.Height; v++) for (int h = 0; h < x.Width; h++)
            if ((h < box.Left - 2 || h > box.Right + 2 || x.Height - v < box.Bottom - 2 || x.Height - v > box.Top + 2) && !x.Bgra.AsSpan(v * x.Stride + h * 4, 4).SequenceEqual(y.Bgra.AsSpan(v * y.Stride + h * 4, 4))) count++;
        return count;
    }
}

// Combina e inserta cada PDF de una carpeta con otro, en los dos sentidos, y mira que cada página se vea igual que en su original.
// Uso: Herramientas juntar <carpeta> <otro.pdf>, con PARTE=1/2 si se quiere.
static int Join(string folder, string with)
{
    byte[] sample = File.ReadAllBytes(with);
    var joinFonts = new FontResolver(SystemFontIndex.Build());
    string[] all = [.. Directory.EnumerateFiles(folder, "*.pdf", SearchOption.AllDirectories).Order()];
    if (Environment.GetEnvironmentVariable("PARTE")?.Split('/') is [var part, var of]) all = [.. all.Where((_, n) => n % int.Parse(of) == int.Parse(part) - 1)];
    int good = 0, bad = 0;
    foreach (string file in all)
    {
        byte[] one = CalioPdf.Core.Documents.DocumentSession.Readable(File.ReadAllBytes(file)); // como lo abre la app
        List<byte[]> mine = [];
        byte[] other;
        int count;
        try
        {
            using PdfiumDocument d = PdfiumDocument.Open(one);
            if ((count = d.PageCount) is 0 or > 60) continue;
            for (int p = 0; p < count; p++) mine.Add(Pixels(d.Render(p, 0.5)));
            using PdfiumDocument o = PdfiumDocument.Open(sample);
            other = Pixels(o.Render(0, 0.5));
        }
        catch (Exception) { continue; }
        void Try(string what, Func<byte[]> work, IEnumerable<byte[]> expected)
        {
            try
            {
                using PdfiumDocument d = PdfiumDocument.Open(work());
                List<byte[]> want = [.. expected];
                if (d.PageCount != want.Count) throw new InvalidOperationException($"{d.PageCount} PÁGINAS Y NO {want.Count}");
                for (int p = 0; p < want.Count; p++)
                {
                    byte[] now = Pixels(d.Render(p, 0.5));
                    int off = now.Length == want[p].Length ? now.Zip(want[p]).Count(z => Math.Abs(z.First - z.Second) > 40) : int.MaxValue;
                    if (off > now.Length / 500) throw new InvalidOperationException($"LA PÁGINA {p + 1} NO SE VE IGUAL ({(off == int.MaxValue ? "otro tamaño" : off)})");
                }
                good++;
            }
            catch (Exception e) { bad++; Console.WriteLine($"  FALLO {Path.GetFileNameWithoutExtension(file)} · {what} · {e.GetType().Name}: {e.Message.Split('\n')[0]}"); }
        }
        Try("detrás", () => CalioPdf.Core.Documents.PageOperations.Combine([sample, one]), [other, .. mine]);
        Try("delante", () => CalioPdf.Core.Documents.PageOperations.Combine([one, sample]), [.. mine, other]);
        // Con índice: detrás de él, las mismas páginas, un enlace por fila y todo en su sitio.
        Try("con índice", () =>
        {
            ToolResult r = ToolCatalog.Find("combinar")!.Run(new ToolInput([], "", new Dictionary<string, string> { ["ficheros"] = file + "\n" + with, ["índice"] = "sí", ["marcadores"] = "sí" }, joinFonts));
            using PdfiumDocument d = PdfiumDocument.Open(r.Document!);
            int front = d.PageCount - count - 1;
            if (front < 1) throw new InvalidOperationException("SIN ÍNDICE");
            var document = CalioPdf.Core.Editing.TextEditService.OpenDocument(r.Document!);
            var links = Enumerable.Range(0, front).SelectMany(new KillerPdf.Engine.Documents.PdfLinkReader(document).ReadPage).ToList();
            if (links.Count == 0 || links[^1].DestinationPageIndex != d.PageCount - 1) throw new InvalidOperationException($"EL ÚLTIMO ENLACE NO LLEVA A SU PÁGINA ({links.Count} enlaces)");
            if (InfoTools.ReadBookmarks(document) is not { Count: >= 3 } marks || marks.Last(m => m.Level == 0).PageIndex != d.PageCount - 1) throw new InvalidOperationException("MARCADORES MAL");
            return CalioPdf.Core.Documents.PageOperations.Delete(r.Document!, [.. Enumerable.Range(0, front)]);
        }, [.. mine, other]);
        Try("en medio", () => CalioPdf.Core.Documents.PageOperations.InsertDocument(one, 1, sample), [mine[0], other, .. mine.Skip(1)]);
        ToolResult Use(string id, params (string, string)[] values)
        {
            DocumentTool tool = ToolCatalog.Find(id)!;
            var v = tool.Defaults();
            foreach (var (k, x) in values) v[k] = x;
            return ToolCatalog.Run(tool, new ToolInput(one, Path.GetFileName(file), v, null!));
        }
        if (count > 2) Try("reemplazar", () => Use("reemplazar", ("páginas", "2"), ("pdf", file), ("otras", "3,1")).Document!, [mine[0], mine[2], mine[0], .. mine.Skip(2)]);
        Try("intercalar", () => Use("intercalar", ("pdf", file), ("revés", "sí")).Document!, mine.Zip(Enumerable.Reverse(mine)).SelectMany(z => new[] { z.First, z.Second }));
    }
    Console.WriteLine($"{good} bien, {bad} fallos");
    return bad == 0 ? 0 : 1;
}

static byte[] Pixels(PageBitmap image) => image.Bgra;

static bool Same(PageBitmap a, PageBitmap b)
{
    if (a.Width != b.Width || a.Height != b.Height) return false;
    int different = 0;
    for (int k = 0; k < a.Bgra.Length; k += 4) if (Math.Abs(a.Bgra[k] - b.Bgra[k]) + Math.Abs(a.Bgra[k + 1] - b.Bgra[k + 1]) + Math.Abs(a.Bgra[k + 2] - b.Bgra[k + 2]) > 60) different++;
    return different < 20;
}

// Pasa a PDF todo lo que haya en una carpeta: crear <carpeta> <salida> [papel].
static int Create(string folder, string output, string paper)
{
    Directory.CreateDirectory(output);
    var fonts = new FontResolver(SystemFontIndex.Build());
    int bad = 0, good = 0;
    foreach (string file in Directory.EnumerateFiles(folder).Where(CalioPdf.Core.Creation.Importer.Knows).Order())
    {
        var clock = Stopwatch.StartNew();
        try
        {
            var (pdf, note) = CalioPdf.Core.Creation.Importer.ToPdf(file, fonts, new CalioPdf.Core.Creation.ImportOptions(paper));
            long ms = clock.ElapsedMilliseconds;
            File.WriteAllBytes(Path.Combine(output, Path.GetFileName(file) + ".pdf"), pdf);
            using PdfiumDocument d = PdfiumDocument.Open(pdf);
            if (d.PageCount == 0) throw new InvalidOperationException("SIN PÁGINAS");
            if (Raster.Ink(d.Render(0, 0.5)) is null) throw new InvalidOperationException("LA PRIMERA PÁGINA SALE EN BLANCO");
            good++;
            Console.WriteLine($"  bien  {Path.GetFileName(file)} · {d.PageCount} pág. · {pdf.Length / 1024} KB · {ms} ms{(note is null ? "" : " · " + note)}");
        }
        catch (Exception e) { bad++; Console.WriteLine($"  FALLO {Path.GetFileName(file)} · {e.GetType().Name}: {e.Message.Split('\n')[0]}\n{e.StackTrace}"); }
    }
    Console.WriteLine($"{good} bien, {bad} fallos");
    return bad == 0 ? 0 : 1;
}

// Hoja de contactos: ver <carpeta> <salida.png> [<que contenga>]. Dos páginas de cada PDF, con su nombre debajo.
static void Sheet(string folder, string output, string filter)
{
    string[] files = [.. Directory.EnumerateFiles(folder, "*.pdf").Where(f => f.Contains(filter)).Order()];
    const int W = 230, H = 330;
    int columns = 7, rows = (files.Length + columns - 1) / columns;
    using var sheet = new SKBitmap(columns * (W + 12), rows * (H + 34));
    using var canvas = new SKCanvas(sheet);
    canvas.Clear(new SKColor(120, 125, 135));
    using var font = new SKFont(SKTypeface.FromFamilyName("Liberation Sans"), 13);
    using var ink = new SKPaint { Color = SKColors.White, IsAntialias = true };
    for (int n = 0; n < files.Length; n++)
    {
        float x = n % columns * (W + 12) + 6, y = n / columns * (H + 34) + 4;
        canvas.DrawText(Path.GetFileNameWithoutExtension(files[n]).Split("--")[^1], x, y + H + 18, font, ink);
        try
        {
            using PdfiumDocument d = PdfiumDocument.Open(File.ReadAllBytes(files[n]), files[n].Contains("proteger") ? "prueba" : null);
            var (w, h) = d.GetGeometry(0).Displayed;
            double s = Math.Min(W / w, H / h);
            using SKBitmap page = Raster.ToBitmap(d.Render(0, s * 2));
            using SKImage image = SKImage.FromBitmap(page);
            canvas.DrawImage(image, new SKRect(x, y, x + (float)(w * s), y + (float)(h * s)), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            canvas.DrawText(d.PageCount.ToString(), x + W - 22, y + H + 18, font, ink);
        }
        catch (Exception e) { canvas.DrawText(e.Message, x, y + 20, font, ink); }
    }
    File.WriteAllBytes(output, Raster.Encode(sheet, false, 100));
}

// Cada PDF contra sí mismo guardado de nuevo tiene que salir igual; y contra una copia cambiada a mano, con los cambios que se le han hecho: comparar <carpeta> <salida>.
static int CompareAll(string folder, string output)
{
    Directory.CreateDirectory(output);
    var fonts = new FontResolver(SystemFontIndex.Build());
    DocumentTool tool = ToolCatalog.Find("comparar")!;
    int bad = 0, good = 0;
    string[] files = [.. Directory.EnumerateFiles(folder, "*.*").Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).Order()];
    if (Environment.GetEnvironmentVariable("PARTE")?.Split('/') is [var part, var of]) files = [.. files.Where((_, n) => n % int.Parse(of) == int.Parse(part) - 1)];
    foreach (string file in files)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        byte[] bytes = CalioPdf.Core.Documents.DocumentSession.Readable(File.ReadAllBytes(file));
        try
        {
            int pages; using (PdfiumDocument d = PdfiumDocument.Open(bytes)) pages = d.PageCount;
            if (pages > 60) continue;
            ToolResult Run(byte[] now, params string[] set)
            {
                var values = tool.Defaults(); values["otro"] = file;
                foreach (string v in set) values[v.Split('=')[0]] = v.Split('=')[1];
                return ToolCatalog.Run(tool, new ToolInput(now, "ahora.pdf", values, fonts));
            }
            var clock = Stopwatch.StartNew();
            byte[] saved = CalioPdf.Core.Documents.PageOperations.Rotate(CalioPdf.Core.Documents.PageOperations.Rotate(bytes, [0], true), [0], false);
            ToolResult same = Run(saved);
            if (same.Document is not null) { bad++; File.WriteAllBytes(Path.Combine(output, name + "--igual.pdf"), same.Document); Console.WriteLine($"  FALLO {name}: consigo mismo da «{same.Message}»"); }
            else good++;
            string line = $"igual en {clock.ElapsedMilliseconds} ms";
            if (pages >= 3)
            {
                byte[] changed = CalioPdf.Core.Documents.PageOperations.Delete(CalioPdf.Core.Documents.PageOperations.InsertBlank(bytes, pages, 0), [1]);
                clock.Restart();
                ToolResult r = Run(changed);
                bool blank; using (PdfiumDocument d = PdfiumDocument.Open(bytes)) blank = Enumerable.Range(0, pages).All(p => d.GetObjects(p).Count == 0);
                if (blank) { } // quitar una página en blanco y poner otra da lo mismo
                else if (r.Document is null || !r.Message.Contains("1 página nueva") || !r.Message.Contains("1 página quitada")) { bad++; Console.WriteLine($"  FALLO {name}: sin la página 2 y con una en blanco da «{r.Message}»"); }
                else good++;
                if (r.Document is { } report) { File.WriteAllBytes(Path.Combine(output, name + "--informe.pdf"), report); using PdfiumDocument d = PdfiumDocument.Open(report); line += $" · informe de {d.PageCount} páginas, {report.Length / 1000} KB, {clock.ElapsedMilliseconds} ms · {r.Message}"; }
            }
            Console.WriteLine($"  {name}: {line}");
        }
        catch (ToolError e) { Console.WriteLine($"  no    {name}: {e.Message}"); }
        catch (Exception e) { bad++; Console.WriteLine($"  FALLO {name}: {e.GetType().Name}: {e.Message.Split('\n')[0]}\n{e.StackTrace}"); }
    }
    Console.WriteLine($"{good} bien, {bad} fallos");
    return bad == 0 ? 0 : 1;
}

// Etiqueta cada PDF y comprueba que se pinta exactamente igual, que conserva el texto y qué reglas de PDF/UA sigue sin cumplir: accesible <carpeta> <salida>.
static int Accessible(string folder, string output)
{
    Directory.CreateDirectory(output);
    var fonts = new FontResolver(SystemFontIndex.Build());
    DocumentTool tool = ToolCatalog.Find("hacer-accesible")!, check = ToolCatalog.Find("accesibilidad")!;
    int bad = 0, good = 0;
    var rules = new SortedDictionary<string, (int Documents, int Times, string Example)>();
    string[] files = [.. Directory.EnumerateFiles(folder, "*.*").Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).Order()];
    if (Environment.GetEnvironmentVariable("PARTE")?.Split('/') is [var part, var of]) files = [.. files.Where((_, n) => n % int.Parse(of) == int.Parse(part) - 1)];
    foreach (string file in files)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        try
        {
            byte[] bytes = CalioPdf.Core.Documents.DocumentSession.Readable(File.ReadAllBytes(file));
            using PdfiumDocument before = PdfiumDocument.Open(bytes);
            if (before.PageCount > 60) continue;
            var values = tool.Defaults(); values["rehacer"] = "sí";
            var clock = Stopwatch.StartNew();
            ToolResult made = ToolCatalog.Run(tool, new ToolInput(bytes, name + ".pdf", values, fonts));
            long time = clock.ElapsedMilliseconds;
            File.WriteAllBytes(Path.Combine(output, name + ".pdf"), made.Document!);
            using PdfiumDocument after = PdfiumDocument.Open(made.Document!);
            string wrong = "";
            for (int p = 0; p < before.PageCount; p++)
            {
                double scale = Math.Min(1.5, 1400 / Math.Max(before.GetGeometry(p).Width, before.GetGeometry(p).Height));
                byte[] x = before.Render(p, scale).Bgra, y = after.Render(p, scale).Bgra;
                if (x.Length != y.Length || Enumerable.Range(0, x.Length).Count(n => Math.Abs(x[n] - y[n]) > 40) > 12) wrong += $" página {p + 1} se ve distinta;";
                string a = string.Concat(before.GetText(p).Letters.Where(l => l.HasBox && l.Text.Any(char.IsLetterOrDigit)).Select(l => l.Text)), b = string.Concat(after.GetText(p).Letters.Where(l => l.HasBox && l.Text.Any(char.IsLetterOrDigit)).Select(l => l.Text));
                if (a != b) wrong += $" página {p + 1}, texto distinto ({a.Length} → {b.Length});";
            }
            foreach (var g in KillerPdf.Engine.Diagnostics.PdfUaValidator.Validate(KillerPdf.Engine.Documents.PdfDocument.Open(made.Document!)).Failures.GroupBy(f => f.Condition))
                rules[g.Key] = rules.GetValueOrDefault(g.Key) is var r ? (r.Documents + 1, r.Times + g.Count(), r.Example ?? $"{name}: {g.First().Message}") : default;
            ToolResult seen = ToolCatalog.Run(check, new ToolInput(made.Document!, name + ".pdf", check.Defaults(), fonts));
            if (wrong.Length > 0) { bad++; Console.WriteLine($"  FALLO {name}:{(wrong.Length > 300 ? wrong[..300] : wrong)}"); } else good++;
            Console.WriteLine($"  {name}: {made.Message} {time} ms · {bytes.Length / 1000} → {made.Document!.Length / 1000} KB · {seen.Message} {string.Join(" / ", seen.Report.TakeWhile(r => r.Name != "Bien").Select(r => $"{r.Name}: {r.Value}"))}");
        }
        catch (ToolError e) { Console.WriteLine($"  no    {name}: {e.Message}"); }
        catch (Exception e) { bad++; Console.WriteLine($"  FALLO {name}: {e.GetType().Name}: {e.Message.Split('\n')[0]}\n{e.StackTrace}"); }
    }
    foreach (var (rule, r) in rules) Console.WriteLine($"  regla {rule}: {r.Documents} documentos, {r.Times} veces · {r.Example}");
    Console.WriteLine($"{good} bien, {bad} fallos");
    return bad == 0 ? 0 : 1;
}

// Convierte cada PDF a PDF/A y mide cuánto cambia lo que se ve: pdfa <carpeta> <salida>. Que cumpla la norma lo dice bench-out/vera.sh <salida>.
static int Archive(string folder, string output)
{
    Directory.CreateDirectory(output);
    var fonts = new FontResolver(SystemFontIndex.Build());
    DocumentTool tool = ToolCatalog.Find("pdfa")!;
    int bad = 0, good = 0;
    string[] files = [.. Directory.EnumerateFiles(folder, "*.*").Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).Order()];
    if (Environment.GetEnvironmentVariable("PARTE")?.Split('/') is [var part, var of]) files = [.. files.Where((_, n) => n % int.Parse(of) == int.Parse(part) - 1)];
    foreach (string file in files)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        try
        {
            byte[] bytes = CalioPdf.Core.Documents.DocumentSession.Readable(File.ReadAllBytes(file));
            var clock = Stopwatch.StartNew();
            ToolResult made = ToolCatalog.Run(tool, new ToolInput(bytes, name + ".pdf", tool.Defaults(), fonts));
            long time = clock.ElapsedMilliseconds;
            byte[] result = made.Files[0].Data;
            File.WriteAllBytes(Path.Combine(output, name + ".pdf"), result);
            using PdfiumDocument before = PdfiumDocument.Open(bytes), after = PdfiumDocument.Open(result);
            string changes = before.PageCount == after.PageCount ? "" : $" páginas {before.PageCount} → {after.PageCount};";
            for (int p = 0; p < Math.Min(before.PageCount, 60) && changes.Length < 300; p++)
            {
                double scale = Math.Min(1, 1200 / Math.Max(before.GetGeometry(p).Width, before.GetGeometry(p).Height));
                byte[] x = before.Render(p, scale).Bgra, y = after.Render(p, scale).Bgra;
                int far = x.Length != y.Length ? -1 : Enumerable.Range(0, x.Length).Count(n => Math.Abs(x[n] - y[n]) > 60);
                if (far < 0 || far > x.Length / 4 * 0.002) changes += $" pág. {p + 1}: {(far < 0 ? "otro tamaño" : $"{far * 100.0 / (x.Length / 4):0.0} %")};";
                string a = string.Concat(before.GetText(p).Letters.Where(l => l.HasBox && l.Text.Any(char.IsLetterOrDigit)).Select(l => l.Text)), b = string.Concat(after.GetText(p).Letters.Where(l => l.HasBox && l.Text.Any(char.IsLetterOrDigit)).Select(l => l.Text));
                if (a != b) changes += $" pág. {p + 1}, texto {a.Length} → {b.Length};";
            }
            good++;
            Console.WriteLine($"  bien  {name}: {made.Message} {time} ms · {bytes.Length / 1000} → {result.Length / 1000} KB{(changes.Length > 0 ? " · CAMBIA" + changes : "")}");
        }
        catch (ToolError e) { Console.WriteLine($"  no    {name}: {e.Message}"); }
        catch (Exception e) { bad++; Console.WriteLine($"  FALLO {name}: {e.GetType().Name}: {e.Message.Split('\n')[0]}\n{e.StackTrace}"); }
    }
    Console.WriteLine($"{good} bien, {bad} fallos");
    return bad == 0 ? 0 : 1;
}

// Firmar de todas las maneras con la autoridad de mentira de bench-out/firma/pki.sh.
static int Signatures(string pdf, string pki, string output, string other)
{
    Directory.CreateDirectory(output);
    byte[] source = CalioPdf.Core.Documents.DocumentSession.Readable(File.ReadAllBytes(pdf));
    var fonts = new FontResolver(SystemFontIndex.Build());
    var service = new CalioPdf.Core.Signing.SigningService(new CalioPdf.Core.Overlay.OverlayService(fonts));
    var good = CalioPdf.Core.Signing.SigningService.FromFile(Path.Combine(pki, "firma.p12"), "prueba");
    var box = new CalioPdf.Core.Forms.FormField { Page = 0, Name = "Firma del cliente", Kind = CalioPdf.Core.Forms.FormKind.Signature, Bounds = new(320, 60, 520, 120) };
    byte[] form = CalioPdf.Core.Forms.FormService.Add(source, box);
    var field = CalioPdf.Core.Forms.FormService.Read(form).First(f => f.Name == box.Name);
    byte[] Clock(ReadOnlyMemory<byte> request)
    {
        string q = Path.GetTempFileName(), r = Path.GetTempFileName();
        File.WriteAllBytes(q, request.ToArray());
        using var p = Process.Start(new ProcessStartInfo("openssl", ["ts", "-reply", "-config", "ca.cnf", "-section", "t", "-queryfile", q, "-out", r]) { WorkingDirectory = pki, RedirectStandardError = true })!;
        p.WaitForExit();
        return File.ReadAllBytes(r);
    }
    byte[]? Fetch(Uri place) => place.Host == "pruebas.invalid" ? File.ReadAllBytes(Path.Combine(pki, "raiz.crl")) : null;
    var plain = new CalioPdf.Core.Signing.SignRequest("Conforme", "Madrid") { TimeTransport = Clock, Fetch = Fetch };
    var seal = new CalioPdf.Core.Signing.SealOptions(0, 0, new(60, 60, 260, 120));
    int bad = 0;
    byte[]? Try(string name, byte[] from, CalioPdf.Core.Signing.SignRequest how, CalioPdf.Core.Signing.SealOptions? where)
    {
        try
        {
            var (made, warning) = service.Sign(from, good, how, where);
            File.WriteAllBytes(Path.Combine(output, name + ".pdf"), made);
            Console.WriteLine($"== {name} · {made.Length - from.Length} bytes más{(warning is null ? "" : " · AVISO " + warning)}");
            foreach (var r in CalioPdf.Core.Signing.SigningService.Check(made)) { if (!r.Intact) bad++; Console.WriteLine($"   {r.Field} · {r.Name}"); foreach (var (n, v) in r.Details) Console.WriteLine($"     {n}: {v}"); }
            return made;
        }
        catch (Exception e) { Console.WriteLine($"== {name} · {e.GetType().Name}: {e.Message}"); return null; }
    }
    Try("normal", source, plain, seal);
    Try("casilla", form, plain with { Field = field }, seal with { Box = field.Bounds });
    Try("casilla-sin-sello", form, plain with { Field = field }, null);
    Try("hora", source, plain with { TimeServer = "auto" }, seal);
    byte[]? longer = Try("largo", source, plain with { TimeServer = "auto", LongTerm = true }, seal);
    if (longer is not null) Try("largo-y-otra", longer, plain with { LongTerm = true }, seal with { Box = new(60, 140, 260, 200) });
    source = CalioPdf.Core.Documents.DocumentSession.Readable(File.ReadAllBytes(other));
    byte[]? closed = Try("cerrado", source, plain with { After = CalioPdf.Core.Signing.AfterSigning.Nothing, LongTerm = true }, seal);
    if (closed is not null) Try("cerrado-y-otra", closed, plain, seal with { Box = new(60, 140, 260, 200) });
    byte[]? open = Try("rellenar", source, plain with { After = CalioPdf.Core.Signing.AfterSigning.FillAndSign }, seal);
    if (open is not null) Try("rellenar-y-otra", open, plain, seal with { Box = new(60, 140, 260, 200) });
    if (Try("cambiado", source, plain, seal) is { } signed)
    {
        byte[] changed = new CalioPdf.Core.Overlay.OverlayService(fonts).Add(signed, 1, 0, new(100, 400, 300, 440), new CalioPdf.Core.Overlay.OverlaySpec { Kind = CalioPdf.Core.Overlay.OverlayKind.Rectangle, Stroke = 3 });
        foreach (var r in CalioPdf.Core.Signing.SigningService.Check(changed)) Console.WriteLine($"   y con un recuadro añadido: {r.Summary}");
    }
    try { service.Sign(source, good, plain with { TimeServer = "auto", TimeTransport = null }, seal); } catch (Exception e) { Console.WriteLine($"== sin red · {e.GetType().Name}: {e.Message}"); }
    return bad == 0 ? 0 : 1;
}

// Lee los códigos QR y de barras de la primera página de cada PDF.
static int ReadCodes(string[] files)
{
    foreach (string file in files)
    {
        using PdfiumDocument render = PdfiumDocument.Open(File.ReadAllBytes(file));
        PageBitmap page = render.Render(0, 3);
        var light = new ZXing.RGBLuminanceSource(page.Bgra, page.Width, page.Height, ZXing.RGBLuminanceSource.BitmapFormat.BGRA32);
        var reader = new ZXing.BarcodeReaderGeneric { AutoRotate = false, Options = { TryHarder = true, PossibleFormats = [ZXing.BarcodeFormat.QR_CODE, ZXing.BarcodeFormat.EAN_13] } };
        foreach (ZXing.Result r in reader.DecodeMultiple(light) ?? []) Console.WriteLine($"{Path.GetFileName(file)}: {r.BarcodeFormat} «{r.Text.Replace("\n", " / ")}»");
    }
    return 0;
}

// Estropea cada PDF de varias maneras (cortado, con bytes cambiados, con trozos a cero o repetidos) y lo abre, lo pinta, lo edita y lo guarda. Vale que se rechace; no, que salte algo
// que la app no espera, que se quede colgado o que se caiga el proceso: por eso el que se está probando queda en <salida>/actual-*.pdf.
// Uso: Herramientas romper <carpeta> <salida> <veces por PDF>, con PARTE=1/2 si se quiere.
static int Break(string folder, string output, int times)
{
    Directory.CreateDirectory(output);
    string share = Environment.GetEnvironmentVariable("PARTE") ?? "1/1";
    int part = int.Parse(share.Split('/')[0]), of = int.Parse(share.Split('/')[1]);
    string[] all = [.. Directory.EnumerateFiles(folder, "*.pdf", SearchOption.AllDirectories).Order().Where((_, n) => n % of == part - 1).Where(f => new FileInfo(f).Length < 1_500_000)];
    int opened = 0, refused = 0, bad = 0;
    foreach (string file in all)
    {
        byte[] good = File.ReadAllBytes(file);
        for (int n = 0; n < times; n++)
        {
            var random = new Random(n * 7919 + good.Length);
            byte[] broken = Damage(good, random, n);
            string now = Path.Combine(output, $"actual-{part}.pdf");
            File.WriteAllBytes(now, broken);
            string step = "abrir";
            var work = Task.Run(() =>
            {
                CalioPdf.Core.Documents.DocumentSession session;
                try { session = CalioPdf.Core.Documents.DocumentSession.FromBytes(broken); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
                using (session)
                {
                    for (int p = 0; p < Math.Min(3, session.PageCount); p++)
                    {
                        step = $"pintar {p + 1}"; session.Render.Render(p, 0.5);
                        step = $"texto {p + 1}"; session.TextIfLoaded(p);
                    }
                    // Desde aquí el motor de edición puede decir que no: la app lo enseña como «no se deja».
                    foreach (var (name, action) in new (string, Action)[]
                    {
                        ("textos", () => session.GetBlocks(0)), ("imágenes", () => session.GetImages(0)), ("anotaciones", () => _ = session.Overlays), ("casillas", () => _ = session.Fields),
                        ("girar", () => { byte[] turned = CalioPdf.Core.Documents.PageOperations.Rotate(session.Bytes, [0], true); session.Push(turned, new CalioPdf.Core.Documents.OtherChange(b => CalioPdf.Core.Documents.PageOperations.Rotate(b, [0], true))); }),
                        ("guardar", () => { var (saved, _) = session.BuildSaveBytes(); using PdfiumDocument d = PdfiumDocument.Open(saved); if (d.PageCount != session.PageCount) throw new ApplicationException($"guardado con {d.PageCount} páginas de {session.PageCount}"); })
                    })
                    {
                        step = name;
                        try { action(); }
                        catch (Exception e) when (CalioPdf.Core.Editing.TextEditService.IsEngineRefusal(e)) { }
                    }
                }
                return true;
            });
            string? problem = null;
            try { if (!work.Wait(TimeSpan.FromSeconds(30))) problem = "COLGADO más de 30 s"; else if (work.Result) opened++; else refused++; }
            catch (AggregateException e) { problem = $"{e.InnerException!.GetType().Name}: {e.InnerException.Message.Split('\n')[0]}\n      {e.InnerException.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("CalioPdf"))?.Trim()}"; }
            if (problem is null) continue;
            bad++;
            string kept = Path.Combine(output, $"{Path.GetFileNameWithoutExtension(file)}-{n}.pdf");
            File.Copy(now, kept, true);
            Console.WriteLine($"  FALLO {Path.GetFileName(kept)} · {step} · {problem}");
        }
    }
    Console.WriteLine($"{all.Length} PDF × {times}: {opened} se abren, {refused} se rechazan, {bad} fallos");
    return bad == 0 ? 0 : 1;
}

static byte[] Damage(byte[] good, Random random, int kind)
{
    byte[] b = (byte[])good.Clone();
    switch (kind % 6)
    {
        case 0: return b[..random.Next(b.Length / 4, b.Length)];
        case 1: for (int i = 0; i < 40; i++) b[random.Next(b.Length)] = (byte)random.Next(256); return b;
        case 2: { int at = random.Next(b.Length), size = Math.Min(b.Length - at, random.Next(100, 5000)); Array.Clear(b, at, size); return b; }
        case 3: { int at = random.Next(b.Length), size = random.Next(10, 3000); return [.. b[..at], .. b[Math.Min(b.Length, at + size)..]]; }
        case 4: { int at = random.Next(b.Length), size = Math.Min(b.Length - at, random.Next(10, 3000)); return [.. b[..(at + size)], .. b[at..]]; }
        default: // Cambia cifras: tamaños, posiciones y referencias que dejan de cuadrar.
            for (int i = 0, left = 25; i < 20000 && left > 0; i++) { int at = random.Next(b.Length); if (b[at] is >= (byte)'0' and <= (byte)'9') { b[at] = (byte)('0' + random.Next(10)); left--; } }
            return b;
    }
}

// Una sesión larga: muchos cambios seguidos en el mismo PDF, y la memoria que cuesta guardarlos para deshacer. Al final se deshacen todos y tiene que quedar el original, byte a byte.
static int LongSession(string file, int changes)
{
    byte[] original = File.ReadAllBytes(file);
    using var session = CalioPdf.Core.Documents.DocumentSession.FromBytes(original);
    _ = session.Engine; // arregla lo que haga falta, como al abrirlo en la app
    byte[] first = session.Bytes;
    long Used() { session.Packing.Wait(); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); return GC.GetTotalMemory(true) / 1048576; }
    long before = Used();
    List<byte[]> hashes = [];
    var clock = Stopwatch.StartNew();
    for (int n = 0; n < changes; n++)
    {
        int page = n % session.PageCount;
        hashes.Add(System.Security.Cryptography.SHA256.HashData(session.Bytes));
        session.Push(CalioPdf.Core.Documents.PageOperations.Rotate(session.Bytes, [page], true), new CalioPdf.Core.Documents.OtherChange(b => CalioPdf.Core.Documents.PageOperations.Rotate(b, [page], true)));
    }
    long after = Used();
    long took = clock.ElapsedMilliseconds;
    bool same = true;
    while (session.Undo()) { same &= System.Security.Cryptography.SHA256.HashData(session.Bytes).AsSpan().SequenceEqual(hashes[^1]); hashes.RemoveAt(hashes.Count - 1); }
    Console.WriteLine($"{(same && hashes.Count == 0 ? "bien " : "FALLO")} {Path.GetFileName(file)} de {original.Length / 1048576.0:0.0} MB: {changes} cambios en {took / 1000.0:0.0} s, {before} → {after} MB de .NET (sin compartir serían {(long)changes * first.Length / 1048576} más)");
    return same ? 0 : 1;
}

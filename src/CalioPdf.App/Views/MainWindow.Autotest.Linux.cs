using Avalonia;
using CalioPdf.App.Linux;
using CalioPdf.App.Windows;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Rendering;

namespace CalioPdf.App.Views;

public partial class MainWindow
{
    /// <summary>Lo que solo hay en Linux: se prueba con los programas de verdad en GitHub (packaging/linux/probar.sh) y con unos de mentira en el servidor.</summary>
    private async Task RunLinuxCommandAsync(string arg, Action<string> log)
    {
        string[] words = arg.Split(' ', 2);
        string rest = words.Length > 1 ? words[1] : "";
        void Say(bool good, string what) => log((good ? "  bien " : "  FALLO ") + what);
        switch (words[0])
        {
            case "print":
            {
                // linux print [gris] [real] [x,y,ancho,alto]: todo el documento a la impresora que esté puesta; con zona, solo la primera página.
                string[] w = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                IReadOnlyList<string> printers = await Task.Run(Printing.Printers);
                string? chosen = await Task.Run(Printing.DefaultPrinter);
                Say(chosen is not null && printers.Contains(chosen), $"impresoras: {string.Join(", ", printers)}; la de siempre: {chosen ?? "ninguna"}");
                if (chosen is null || _session is not { } session) break;
                double[]? v = w.FirstOrDefault(p => p.Contains(','))?.Split(',').Select(n => double.Parse(n, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                PrinterFacts facts = await Task.Run(() => Printing.Facts(chosen));
                Say(facts.Papers.Count > 0 && facts.Usual.Width > 100, $"papeles: {string.Join(", ", facts.Papers.Take(8).Select(p => p.Name))}; puesto: {facts.Usual.Name}");
                Core.Printing.PrintPage Page(int p) => new(p, v is { Length: 4 } ? new(v[0], v[1], v[2], v[3]) : new(0, 0, session.Render.GetGeometry(p).Displayed.Width, session.Render.GetGeometry(p).Displayed.Height));
                var setup = new Core.Printing.PrintSetup { Size = w.Contains("real") ? Core.Printing.PrintSize.Actual : Core.Printing.PrintSize.Fit, Layout = w.Contains("folleto") ? Core.Printing.PrintLayout.Booklet : Core.Printing.PrintLayout.Single };
                var job = new PrintJob(chosen, 1, Core.Printing.PrintPlan.Make([.. (v is null ? Enumerable.Range(0, session.PageCount) : [0]).Select(Page)], setup, null, facts.Papers, facts.Usual), 150, Core.Printing.PrintSides.One, w.Contains("gris"), Core.Printing.PrintInk.All);
                try { using var copy = Core.Rendering.PdfiumDocument.Open(session.Bytes); await Task.Run(() => Printing.Print(copy, job, session.DisplayName, _ => { })); Say(true, $"enviado a {chosen}: {job.Sheets.Count} hojas"); }
                catch (NotSupportedException e) { Say(false, e.Message); }
                break;
            }
            case "appimage":
            {
                // linux appimage <carpeta>: un AppImage suelto, en una ruta con signos raros, se apunta solo en la carpeta de la persona
                string image = Path.Combine(rest, "Mis \"cosas\" a $5 y 100%", "Calio.AppImage"), home = Path.Combine(rest, "casa");
                Directory.CreateDirectory(Path.GetDirectoryName(image)!);
                File.WriteAllText(image, "");
                string? before = Environment.GetEnvironmentVariable("APPIMAGE"), data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
                Environment.SetEnvironmentVariable("APPIMAGE", null); Environment.SetEnvironmentVariable("XDG_DATA_HOME", null);
                Say(!LinuxServices.Register(home), "sin ser un AppImage no apunta nada");
                Environment.SetEnvironmentVariable("APPIMAGE", image);
                bool done = LinuxServices.Register(home);
                Environment.SetEnvironmentVariable("APPIMAGE", before); Environment.SetEnvironmentVariable("XDG_DATA_HOME", data);
                string made = Path.Combine(home, ".local", "share", "applications", "com.caliopdf." + Brand.Id + ".desktop");
                string exec = File.Exists(made) ? File.ReadAllLines(made).First(l => l.StartsWith("Exec=", StringComparison.Ordinal)) : "no hay ficha";
                Say(done && exec == "Exec=\"" + rest + "/Mis \\\\\"cosas\\\\\" a \\\\$5 y 100%%/Calio.AppImage\" %f", exec);
                break;
            }
            case "scan":
                // linux scan <carpeta>: del primer escáner, una hoja del cristal y lo que haya en el alimentador.
                try
                {
                    var scanner = new LinuxServices.SaneScanner();
                    IReadOnlyList<ScanDevice> found = await Task.Run(scanner.Devices);
                    Say(found.Count > 0, $"escáneres: {string.Join(", ", found.Select(d => $"{d.Name} [{d.Id}]{(d.HasGlass ? " cristal" : "")}{(d.HasFeeder ? " alimentador" : "")}{(d.HasDuplex ? " dos caras" : "")}"))}");
                    if (found.Count == 0) break;
                    Directory.CreateDirectory(rest);
                    var glass = await Task.Run(() => scanner.Scan(new(found[0], ScanSource.Glass, ScanColor.Gray, 150, 3, 3), rest, _ => { }, default));
                    using (var picture = SkiaSharp.SKBitmap.Decode(glass[0])) Say(picture is { Width: > 100, Height: > 100 }, $"una hoja del cristal: {picture?.Width}×{picture?.Height}");
                    if (!found[0].HasFeeder) break;
                    var feeder = await Task.Run(() => scanner.Scan(new(found[0], ScanSource.Feeder, ScanColor.Color, 75, 3, 3), rest, _ => { }, default));
                    Say(feeder.Count > 1, $"del alimentador: {feeder.Count} hojas");
                }
                catch (ScanException e) { Say(false, e.Message); }
                break;
            case "voice":
                string? voice = LinuxServices.Voice();
                Say(voice is not null, $"voz: {voice ?? "ninguna"}");
                if (voice is null) break;
                try { await Task.Run(() => LinuxServices.Speak(voice, "Hola, esto es una prueba.", 2, default)); Say(true, "ha leído la frase"); }
                catch (NotSupportedException e) { Say(rest == "muda", e.Message); }
                using (var stop = new CancellationTokenSource(400))
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    try { await Task.Run(() => LinuxServices.Speak(voice, string.Join(' ', Enumerable.Repeat("una frase larga que se corta", 20)), 0, stop.Token)); } catch (NotSupportedException) { }
                    Say(watch.Elapsed.TotalSeconds < 5, $"se calla al pedírselo ({watch.ElapsedMilliseconds} ms)");
                }
                break;
            case "heic":
                try { using var photo = PhonePhoto.Read(File.ReadAllBytes(rest)); Say(photo.Width > 10, $"foto HEIC: {photo.Width}×{photo.Height}"); }
                catch (NotSupportedException e) { Say(e.Message.Contains("libheif"), e.Message); }
                break;
            case "rules":
                // Lo que se decide leyendo lo que contestan otros programas.
                Say(LinuxServices.Attaches("thunderbird.desktop") && LinuxServices.Attaches("org.gnome.Evolution.desktop") && !LinuxServices.Attaches("firefox.desktop") && !LinuxServices.Attaches("thunderbird_thunderbird.desktop") && !LinuxServices.Attaches(""), "qué correo admite adjuntos");
                foreach (var (said, name, width) in new[] { ("PageSize/Media Size: Letter *A4 Legal", "A4", 595), ("PageSize/Media Size: *Letter.Borderless A4", "Letter.Borderless", 612), ("ColorModel/x: *Gray\nPageSize/Media Size: A4 *iso_a5_148x210mm", "iso_a5_148x210mm", 420), ("PageSize/Media Size: *na_legal_8.5x14in", "na_legal_8.5x14in", 612) })
                    Say(LinuxServices.Read(said).Usual is var paper && paper.Id == name && Math.Abs(paper.Width - width) < 1, $"papel {paper.Id}: {paper.Width:0}×{paper.Height:0}");
                Say(LinuxServices.Read("").Usual.Id == "" && LinuxServices.Read("PageSize/Media Size: *A4 A3 iso_a2_420x594mm raro") is { Papers.Count: 3 } many && Math.Abs(many.Papers[2].Width - 1190.55) < 1, "sin saber el papel, el del país; y se leen todos");
                var (sources, modes, sized) = LinuxServices.SaneScanner.Read("""
                      Scan mode:
                        --mode 24bit Color[Fast]|Black & White|True Gray [24bit Color[Fast]]
                            Select the scan mode
                        --source FlatBed|Automatic Document Feeder(left aligned)|Automatic Document Feeder(left aligned,Duplex) [FlatBed]
                      Geometry:
                        -l 0..211.9mm [0]
                        -x 0..211.9mm [211.881]
                        -y 0..355.6mm [355.567]
                    """);
                Say(sources is ["FlatBed", _, _] && modes.Length == 3 && modes[2] == "True Gray" && sized, $"escáner Brother: {string.Join(" / ", sources)} · {string.Join(" / ", modes)}");
                Say(LinuxServices.SaneScanner.Read("    --source Flatbed|ADF [inactive]\n    --mode Lineart|Gray|Color [Gray]") is ({ Length: 2 }, ["Lineart", "Gray", "Color"], false), "un escáner sin medidas");
                break;
            case "trust":
                string old = Path.Combine(Brand.NewTempFolder(), "viejo.doc");
                File.WriteAllText(old, "hola");
                Say(Programs.NeedsTrust(old), "un .doc de antes pide confianza siempre");
                Say((File.GetUnixFileMode(Path.GetDirectoryName(old)!) & (UnixFileMode.GroupRead | UnixFileMode.OtherRead | UnixFileMode.OtherExecute)) == 0, $"la carpeta de paso es solo del usuario: {Path.GetDirectoryName(old)}");
                break;
            default: log($"  FALLO no conozco «linux {words[0]}»"); break;
        }
    }
}

using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using CalioPdf.App.Views;
using CalioPdf.App.Windows;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Printing;
using PrintJob = CalioPdf.App.Views.PrintJob;

namespace CalioPdf.App.Linux;

/// <summary>Lo que en Windows hacen GDI, SAPI, WIA, MAPI y el Explorador, con los programas que trae casi cualquier escritorio de Linux:
/// CUPS (lp), speech-dispatcher (spd-say), SANE (scanimage) y xdg-utils. Si falta uno, se dice cuál.</summary>
internal static partial class LinuxServices
{
    /// <summary>El programa, con su ruta entera. Solo se mira en carpetas absolutas del PATH: una relativa podría ser la del PDF.</summary>
    public static string? Find(params string[] names) => names.SelectMany(name => (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':').Where(d => d.StartsWith('/')).Select(d => Path.Combine(d, name))).FirstOrDefault(File.Exists);

    /// <summary>El idioma del equipo cuando .NET no lo sabe, porque falta ICU: el de las variables de siempre («es_ES.UTF-8»).</summary>
    public static string Language() => new[] { "LC_ALL", "LC_MESSAGES", "LANG" }.Select(Environment.GetEnvironmentVariable).FirstOrDefault(v => !string.IsNullOrEmpty(v))?.Split('.', '@')[0] ?? "";

    /// <summary>Lo que contesta, en inglés para poder leerlo. Código −1: no está, no arranca o tarda demasiado.</summary>
    private static (int Code, string Said, string Complaint) Ask(string? program, IEnumerable<string> args, int seconds = 20, CancellationToken cancel = default)
    {
        if (program is null) return (-1, "", "");
        var info = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in args) info.ArgumentList.Add(a);
        info.Environment["LC_ALL"] = "C";
        try
        {
            using Process? run = Process.Start(info);
            if (run is null) return (-1, "", "");
            // Los dos a la vez: con uno lleno, el programa se quedaría parado.
            Task<string> said = run.StandardOutput.ReadToEndAsync(CancellationToken.None), complaint = run.StandardError.ReadToEndAsync(CancellationToken.None);
            for (int i = 0; !run.WaitForExit(100); i++)
                if (cancel.IsCancellationRequested || i > seconds * 10) { try { run.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } return (-1, "", ""); }
            // Un hijo suyo que siga vivo puede tener cogida la salida.
            return Task.WhenAll(said, complaint).Wait(3000) ? (run.ExitCode, said.Result, complaint.Result) : (run.ExitCode, "", "");
        }
        catch (System.ComponentModel.Win32Exception) { return (-1, "", ""); }
    }

    // ───────────────────────── Carpetas y correo ─────────────────────────

    /// <summary>El nombre con el que el sistema conoce el programa, el mismo de packaging/linux/empaquetar.sh.</summary>
    private const string Launcher = "com.caliopdf." + Brand.Id + ".desktop";

    public static bool? OpensPdf() => Ask(Find("xdg-mime"), ["query", "default", "application/pdf"], 5) is { Code: 0 } said ? said.Said.Trim() == Launcher : null;

    /// <summary>Que los PDF se abran con este programa. Un AppImage suelto no está apuntado en el sistema: se apunta ahora, en la carpeta de la persona. False: no ha hecho caso.</summary>
    public static bool OpenPdfHere()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string dirs = (Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } set ? set : "/usr/local/share:/usr/share") + ":" + (Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } own ? own : Path.Combine(home, ".local/share"));
        if (!dirs.Split(':').Any(d => d.StartsWith('/') && File.Exists(Path.Combine(d, "applications", Launcher))) && !Register(home)) return false;
        return Ask(Find("xdg-mime"), ["default", Launcher, "application/pdf"], 10).Code == 0 && OpensPdf() == true;
    }

    internal static bool Register(string home)
    {
        if (Environment.GetEnvironmentVariable("APPIMAGE") is not { Length: > 0 } image || !File.Exists(image)) return false;
        try
        {
            string folder = Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } own ? own : Path.Combine(home, ".local", "share"), "applications");
            Directory.CreateDirectory(folder);
            SafeFile.Write(Path.Combine(folder, Launcher), System.Text.Encoding.UTF8.GetBytes(Entry(image)));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>La ficha del programa. En «Exec», la ruta va entre comillas y con sus signos especiales escapados dos veces: una por las comillas y otra por ser un texto de la ficha; el «%», doblado.</summary>
    internal static string Entry(string image)
    {
        string quoted = image.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$").Replace("\\", "\\\\").Replace("%", "%%");
        return $"[Desktop Entry]\nType=Application\nName={Brand.Name}\nExec=\"{quoted}\" %f\nMimeType=application/pdf;\nCategories=Office;\nTerminal=false\n";
    }

    public static void OpenFolder(string folder) => Ask(Find("xdg-open"), [folder], 5);

    /// <summary>La carpeta del fichero, con él ya marcado si el gestor de archivos sabe.</summary>
    public static void Show(string file)
    {
        if (Ask(Find("dbus-send"), ["--session", "--print-reply", "--dest=org.freedesktop.FileManager1", "/org/freedesktop/FileManager1", "org.freedesktop.FileManager1.ShowItems", $"array:string:{new Uri(file).AbsoluteUri}", "string:"], 5).Code != 0)
            OpenFolder(Path.GetDirectoryName(file)!);
    }

    /// <summary>Un mensaje nuevo con el fichero adjunto. False: su correo no lo admite, y no se puede saber después, porque xdg-email dice que ha ido bien.</summary>
    public static bool Mail(string path, string subject)
    {
        string handler = Ask(Find("xdg-mime"), ["query", "default", "x-scheme-handler/mailto"], 5).Said.Trim();
        if (!Attaches(handler)) return false;
        return Ask(Find("xdg-email"), ["--utf8", "--subject", string.Concat(subject.Where(c => !char.IsControl(c))), "--attach", path], 15).Code == 0;
    }

    /// <summary>Un navegador (Gmail) pierde el adjunto. Uno de Snap o de Flatpak no puede leer fuera de su caja.</summary>
    internal static bool Attaches(string desktop) => MailPrograms().IsMatch(desktop) && !desktop.Contains('_')
        && !new[] { "/var/lib/flatpak", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/flatpak") }.Any(f => File.Exists(Path.Combine(f, "exports/share/applications", desktop)));

    [GeneratedRegex("thunderbird|evolution|kmail|geary|claws|sylpheed|betterbird", RegexOptions.IgnoreCase)]
    private static partial Regex MailPrograms();

    // ───────────────────────── Voz ─────────────────────────

    public static string? Voice() => Find("spd-say", "espeak-ng", "espeak");

    /// <param name="rate">De −10 (lenta) a 10 (rápida), como en Windows.</param>
    public static void Speak(string program, string text, int rate, CancellationToken cancel)
    {
        bool shared = program.EndsWith("spd-say", StringComparison.Ordinal);
        string language = Texts.Language == "pt" && !shared ? "pt-br" : Texts.Language;
        string[] args = shared ? ["-w", "-l", language, "-r", $"{Math.Clamp(rate * 8, -100, 100)}", "--", text] : ["-v", language, "-s", $"{Math.Clamp(165 + rate * 12, 80, 320)}", "--", text];
        // spd-say espera a que se acabe de oír: sin sonido en el equipo, para siempre. La voz más lenta dice unas seis letras por segundo.
        int code = Ask(program, args, 15 + text.Length / 4, cancel).Code;
        // Al cortar el programa, quien habla de verdad sigue con la frase.
        if (shared && code != 0) Ask(program, ["-C"], 3);
        if (code != 0 && !cancel.IsCancellationRequested) throw new NotSupportedException(T("la voz del sistema no responde."));
    }

    // ───────────────────────── Imprimir ─────────────────────────

    public static IReadOnlyList<string> Printers() => Lines(Ask(Find("lpstat"), ["-e"])) is { Count: > 0 } all ? all : [.. Lines(Ask(Find("lpstat"), ["-a"])).Select(l => l.Split(' ')[0]).Distinct()];

    public static string? DefaultPrinter() => Ask(Find("lpstat"), ["-d"]).Said is { } said && said.IndexOf(": ", StringComparison.Ordinal) is > 0 and var at ? said[(at + 2)..].Trim() : null;

    private static List<string> Lines((int Code, string Said, string Complaint) answer) => answer.Code != 0 ? [] : [.. answer.Said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>Los papeles, las bandejas y las caras que dice la impresora: una línea por opción, con un asterisco en lo que tiene puesto.</summary>
    public static PrinterFacts Facts(string printer) => Read(Ask(Find("lpoptions"), ["-p", printer, "-l"]).Said);

    internal static PrinterFacts Read(string options)
    {
        (List<string> All, string? Put) Of(params string[] names)
        {
            string? line = options.Split('\n').FirstOrDefault(l => names.Any(n => l.StartsWith(n + "/", StringComparison.Ordinal)));
            if (line is null) return ([], null);
            string[] words = line[(line.IndexOf(':') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return ([.. words.Select(w => w.TrimStart('*'))], words.FirstOrDefault(w => w.StartsWith('*'))?[1..]);
        }
        var (sizes, put) = Of("PageSize", "media");
        List<PrintPaper> papers = [.. sizes.Select(PaperOf).OfType<PrintPaper>().DistinctBy(p => p.Id)];
        // Sin saberlo, el de su país.
        PrintPaper usual = (put is null ? null : papers.FirstOrDefault(p => p.Id == put)) ?? PrinterFacts.OfCountry with { Id = "" };
        var (trays, _) = Of("InputSlot", "media-source");
        var (sides, side) = Of("Duplex", "sides", "EFDuplex", "KD03Duplex");
        var (inks, ink) = Of("ColorModel", "print-color-mode");
        return new PrinterFacts(papers.Count > 0 ? papers : [usual], usual)
        {
            Trays = [.. trays.Select(t => (t, t))], Duplex = sides.Count != 1, Color = inks.Count != 1,
            Sides = side is "DuplexNoTumble" or "two-sided-long-edge" ? PrintSides.LongEdge : side is "DuplexTumble" or "two-sided-short-edge" ? PrintSides.ShortEdge : PrintSides.One, Gray = inks.Count > 1 && ink is "Gray" or "monochrome"
        };
    }

    /// <summary>Un papel por su nombre de CUPS: «A3», «A4.Borderless», «iso_a3_297x420mm».</summary>
    private static PrintPaper? PaperOf(string name)
    {
        string bare = name.Split('.')[0];
        if (Sizes.FirstOrDefault(s => s.Name.Equals(bare, StringComparison.OrdinalIgnoreCase)) is { Name: not null } known) return new(name, name.Replace('.', ' '), known.W, known.H);
        if (Measured().Match(name) is not { Success: true } m) return null;
        double unit = m.Groups[3].Value == "in" ? 72 : 72 / 25.4;
        string short_ = name[..m.Index].Split('_')[^1];
        return new(name, short_.Length > 0 ? short_.ToUpperInvariant() : name, double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * unit, double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * unit);
    }

    private static readonly (string Name, double W, double H)[] Sizes =
    [
        ("A3", 841.89, 1190.55), ("A4", 595.28, 841.89), ("A5", 419.53, 595.28), ("A6", 297.64, 419.53), ("B5", 498.9, 708.66), ("ISOB5", 498.9, 708.66), ("Letter", 612, 792), ("Legal", 612, 1008), ("Executive", 522, 756),
        ("Tabloid", 792, 1224), ("Ledger", 1224, 792), ("FanFoldGermanLegal", 612, 936), ("Folio", 595, 935)
    ];

    [GeneratedRegex(@"_(\d+(?:\.\d+)?)x(\d+(?:\.\d+)?)(mm|in)")]
    private static partial Regex Measured();

    /// <summary>Cada hoja va ya compuesta, con las páginas como imagen: sale igual que en pantalla con cualquier impresora. Las de otro papel, en otro trabajo, porque a CUPS se le pide uno por trabajo.</summary>
    public static void Print(PdfiumDocument document, PrintJob job, string name, Action<int> progress)
    {
        string lp = Find("lp") ?? throw new NotSupportedException(T("falta el programa que imprime. Instala «cups-client» (en Fedora y Arch, «cups»)."));
        string folder = Brand.NewTempFolder(), file = Path.Combine(folder, "imprimir.pdf");
        try
        {
            for (int first = 0, next; first < job.Sheets.Count; first = next)
            {
                PrintPaper paper = job.Sheets[first].Paper;
                next = first;
                using (var sheets = new SheetFile(file, new Size(paper.Width, paper.Height)))
                    for (; next < job.Sheets.Count && job.Sheets[next].Paper.Id == paper.Id; next++)
                    {
                        progress(next + 1);
                        sheets.Add(job.Sheets[next], piece => job.Paint(document, piece, job.Dpi), job.Gray);
                    }
                List<string> args = ["-d", job.Printer, "-n", $"{job.Copies}", "-t", name, "-o", "print-scaling=none", "-o", "collate=" + (job.Collate ? "true" : "false"),
                    "-o", "sides=" + job.Sides switch { PrintSides.LongEdge => "two-sided-long-edge", PrintSides.ShortEdge => "two-sided-short-edge", _ => "one-sided" }];
                if (paper.Id.Length > 0) args.AddRange(["-o", "media=" + paper.Id]);
                if (job.Tray.Length > 0) args.AddRange(["-o", "InputSlot=" + job.Tray]);
                if (job.Gray) args.AddRange(["-o", "print-color-mode=monochrome"]);
                var (code, _, complaint) = Ask(lp, [.. args, "--", file], 120);
                if (code == 0) continue;
                CrashLog.Write(new InvalidOperationException($"lp {code}: {complaint.Trim()}"));
                throw new NotSupportedException(T($"la impresora «{job.Printer}» no responde."));
            }
        }
        finally { try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>Un PDF con las hojas ya compuestas, escrito según se pinta: con cien páginas a 600 ppp no cabrían todas en memoria. Las hojas van siempre en vertical, y lo apaisado, girado dentro: si no, cada
    /// impresora lo gira a su manera.</summary>
    internal sealed class SheetFile : IDisposable
    {
        private readonly FileStream _to;
        private readonly List<long> _at = [0, 0];
        private readonly List<int> _pages = [];
        private readonly Size _paper;

        public SheetFile(string path, Size paper) { _to = File.Create(path); _paper = paper; Write("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n"); }

        private void Write(string text) => _to.Write(Encoding.Latin1.GetBytes(text));
        private int Begin() { _at.Add(_to.Position); Write($"{_at.Count} 0 obj\n"); return _at.Count; }
        private static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        private int Picture(PageBitmap bitmap, bool gray)
        {
            int image = Begin();
            Write($"<</Type/XObject/Subtype/Image/Width {bitmap.Width}/Height {bitmap.Height}/BitsPerComponent 8/ColorSpace/{(gray ? "DeviceGray" : "DeviceRGB")}/Filter/FlateDecode/Length {image + 1} 0 R>>stream\n");
            long start = _to.Position;
            using (var packed = new ZLibStream(_to, CompressionLevel.Fastest, leaveOpen: true))
            {
                var row = new byte[bitmap.Width * (gray ? 1 : 3)];
                byte[] from = bitmap.Bgra;
                for (int y = 0; y < bitmap.Height; y++)
                {
                    int p = y * bitmap.Stride;
                    if (gray) for (int x = 0; x < bitmap.Width; x++, p += 4) row[x] = (byte)((from[p] * 29 + from[p + 1] * 150 + from[p + 2] * 77) >> 8);
                    else for (int x = 0, r = 0; x < bitmap.Width; x++, p += 4) { row[r++] = from[p + 2]; row[r++] = from[p + 1]; row[r++] = from[p]; }
                    packed.Write(row);
                }
            }
            long length = _to.Position - start;
            Write("\nendstream\nendobj\n");
            Begin();
            Write($"{length}\nendobj\n");
            return image;
        }

        public void Add(PrintSheet sheet, Func<PrintPiece, PageBitmap> paint, bool gray)
        {
            List<int> images = [.. sheet.Pieces.Select(p => Picture(paint(p), gray))];
            // Se dibuja con la hoja como se ve, y si va apaisada se gira entera. La y del PDF va hacia arriba.
            var draw = new StringBuilder(sheet.Landscape ? $"0 1 -1 0 {N(_paper.Width)} 0 cm\n" : "");
            for (int i = 0; i < images.Count; i++)
                if (sheet.Pieces[i].To is var to) draw.Append($"q {N(to.Width)} 0 0 {N(to.Height)} {N(to.X)} {N(sheet.Height - to.Bottom)} cm /I{i} Do Q\n");
            if (sheet.Lines.Count > 0) draw.Append("0.5 w\n");
            foreach (var (x1, y1, x2, y2) in sheet.Lines) draw.Append($"{N(x1)} {N(sheet.Height - y1)} m {N(x2)} {N(sheet.Height - y2)} l S\n");
            if (sheet.Label is { } label)
                draw.Append($"BT /F {N(Printing.LabelSize)} Tf {N(sheet.Printable.X + Printing.LabelAt)} {N(sheet.Height - sheet.Printable.Bottom + 3)} Td ({label.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)")}) Tj ET\n");
            int content = Begin();
            Write($"<</Length {draw.Length}>>stream\n{draw}endstream\nendobj\n");
            _pages.Add(Begin());
            Write($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 {N(_paper.Width)} {N(_paper.Height)}]/Resources<</XObject<<{string.Concat(images.Select((n, i) => $"/I{i} {n} 0 R"))}>>/Font<</F<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>>>>>/Contents {content} 0 R>>\nendobj\n");
        }

        public void Dispose()
        {
            _at[0] = _to.Position;
            Write("1 0 obj\n<</Type/Catalog/Pages 2 0 R>>\nendobj\n");
            _at[1] = _to.Position;
            Write($"2 0 obj\n<</Type/Pages/Count {_pages.Count}/Kids[{string.Join(' ', _pages.Select(p => $"{p} 0 R"))}]>>\nendobj\n");
            long xref = _to.Position;
            Write($"xref\n0 {_at.Count + 1}\n0000000000 65535 f \n{string.Concat(_at.Select(a => $"{a:0000000000} 00000 n \n"))}trailer\n<</Size {_at.Count + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
            _to.Dispose();
        }
    }

    // ───────────────────────── Escáner ─────────────────────────

    /// <summary>El escáner por SANE, con su programa «scanimage»: así no hay que enlazar su biblioteca, que cambia de una distribución a otra.</summary>
    public sealed class SaneScanner : IScanner
    {
        private static string Program => Find("scanimage") ?? throw new ScanException(T("falta el programa que escanea. Instala «sane-utils» (en Fedora, «sane-backends»)."));

        public IReadOnlyList<ScanDevice> Devices()
        {
            var found = new List<ScanDevice>();
            // Una línea por escáner. Las cámaras también salen, y no valen.
            foreach (string line in Lines(Ask(Program, ["-f", "%d|%v %m|%t%n"], 60)).Where(l => l.Count(c => c == '|') >= 2))
            {
                string[] part = line.Split('|');
                if (part[0].StartsWith("v4l", StringComparison.Ordinal)) continue;
                string[] sources = Options(part[0]).Sources;
                found.Add(new ScanDevice(part[0], part[1].Replace('_', ' ').Trim(), sources.Any(IsFeeder), sources.Any(IsDuplex), sources.Length == 0 || sources.Any(s => !IsFeeder(s))));
            }
            return found;
        }

        private static bool IsFeeder(string source) => source.Contains("ADF", StringComparison.OrdinalIgnoreCase) || source.Contains("Feeder", StringComparison.OrdinalIgnoreCase) || IsDuplex(source);
        private static bool IsDuplex(string source) => source.Contains("Duplex", StringComparison.OrdinalIgnoreCase);

        /// <summary>Cada controlador llama a lo suyo como quiere: se pregunta.</summary>
        private static (string[] Sources, string[] Modes, bool Sized) Options(string device) => Read(Ask(Program, ["-d", device, "-A"], 60).Said);

        internal static (string[] Sources, string[] Modes, bool Sized) Read(string options)
        {
            string[] Of(string name) => options.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith($"--{name} ", StringComparison.Ordinal)) is { } line
                ? [.. Regex.Replace(line[(name.Length + 3)..], @"\s+\[.*$", "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] : [];
            return (Of("source"), Of("mode"), Regex.IsMatch(options, @"^\s*-x ", RegexOptions.Multiline) && Regex.IsMatch(options, @"^\s*-y ", RegexOptions.Multiline));
        }

        public IReadOnlyList<string> Scan(ScanRequest request, string folder, Action<int> page, CancellationToken cancel)
        {
            var (sources, modes, sized) = Options(request.Device.Id);
            bool feeds = request.Source != ScanSource.Glass;
            string? source = request.Source switch
            {
                ScanSource.Glass => sources.FirstOrDefault(s => !IsFeeder(s)),
                ScanSource.Feeder => sources.FirstOrDefault(s => IsFeeder(s) && !IsDuplex(s)) ?? sources.FirstOrDefault(IsFeeder),
                _ => sources.FirstOrDefault(IsDuplex)
            };
            string[] wanted = request.Color switch { ScanColor.Color => ["Color"], ScanColor.Gray => ["Gray", "Grey"], _ => ["Lineart", "Black & White", "Binary", "Gray"] };
            string? mode = wanted.Select(w => modes.FirstOrDefault(m => m.Contains(w, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(m => m is not null);
            List<string> args = ["-d", request.Device.Id, "--format=png", "--resolution", $"{request.Dpi}"];
            if (source is not null) args.AddRange(["--source", source]);
            if (mode is not null) args.AddRange(["--mode", mode]);
            if (request.Width > 0 && sized) args.AddRange(["-x", $"{Math.Round(request.Width * 25.4)}", "-y", $"{Math.Round(request.Height * 25.4)}"]);
            string mark = $"{DateTime.Now:HHmmssfff}-";
            page(1);
            var (code, _, complaint) = Ask(Program, [.. args, feeds ? $"--batch={Path.Combine(folder, mark)}%03d.png" : $"--output-file={Path.Combine(folder, mark)}001.png"], feeds ? 1800 : 300, cancel);
            string[] made = [.. Directory.GetFiles(folder, mark + "*.png").Where(f => new FileInfo(f).Length > 0).Order()];
            // Con el alimentador acaba siempre en «no hay más papel»: si han salido hojas, ha ido bien.
            if (made.Length > 0 && (code == 0 || feeds)) return made;
            cancel.ThrowIfCancellationRequested();
            CrashLog.Write(new InvalidOperationException($"scanimage {code}: {complaint.Trim()}"));
            throw new ScanException(Explain(complaint));
        }

        /// <summary>Los mensajes de SANE (sane_strstatus).</summary>
        private static string Explain(string said) =>
            said.Contains("jammed", StringComparison.OrdinalIgnoreCase) ? T("hay un atasco de papel en el alimentador.")
            : said.Contains("out of documents", StringComparison.OrdinalIgnoreCase) ? T("no hay papel en el alimentador.")
            : said.Contains("cover is open", StringComparison.OrdinalIgnoreCase) ? T("la tapa del escáner está abierta.")
            : said.Contains("busy", StringComparison.OrdinalIgnoreCase) ? T("el escáner está ocupado. Prueba dentro de un momento.")
            : said.Contains("denied", StringComparison.OrdinalIgnoreCase) ? T("tu usuario no tiene permiso para usar el escáner. Añádelo al grupo «scanner».")
            : said.Contains("I/O", StringComparison.OrdinalIgnoreCase) ? T("se ha perdido la conexión con el escáner.")
            : T("el escáner no responde. Mira que esté encendido.");
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CalioPdf.App.Windows;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Tools;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Correo, escáner e impresora virtual.</summary>
public sealed partial class MainWindow
{
    /// <summary>True si se pulsa el primer botón.</summary>
    private async Task<bool> YesAsync(string title, string text, string yes, string no) => await Dialogs.AskAsync(this, title, text, yes, no) == yes;

    // ───────────────────────── Correo ─────────────────────────

    private async Task SendByMailAsync()
    {
        if (_session is not { } session) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!await CommitAllAsync()) return;
        if (!await UnprotectedOutAsync(session, T("la copia que se envía"))) return;
        string path;
        try
        {
            // Va una copia tal como está ahora, aunque falte guardarla.
            string folder = Brand.NewTempFolder();
            path = Path.Combine(folder, Path.GetFileNameWithoutExtension(session.DisplayName) + ".pdf");
            byte[] data = await Task.Run(() => session.BytesForSending());
            if (!await StillInsideAsync(session, T("Enviar así"))) return;
            if (data.Length > 20 * 1024 * 1024 && !_testing)
            {
                string answer = T($"Este PDF ocupa {data.Length / 1048576.0:0} MB, y muchos correos no admiten más de 20 o 25. Puedes comprimirlo antes, con Herramientas › Optimizar › Comprimir.");
                if (!await YesAsync( T("Enviar por correo"), answer, T("Enviar así"), T("Cancelar"))) return;
            }
            await File.WriteAllBytesAsync(path, data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se ha podido preparar: {Reason.Of(e)}"), Paleta.Bad); return; }
        if (OperatingSystem.IsMacOS() && !_testing)
        {
            if (Mac.MacServices.Mail(path, Path.GetFileNameWithoutExtension(path))) SetStatus(T("Abriendo el correo…"));
            else if (await YesAsync(T("Enviar por correo"), T("Tu programa de correo no deja que otro le adjunte ficheros. Se abre la carpeta con el PDF ya marcado: arrástralo al mensaje."), T("Abrir la carpeta"), T("Cancelar"))) Mac.MacServices.Show(path);
            return;
        }
        if (Brand.Linux && !_testing)
        {
            SetStatus(T("Abriendo el correo…"));
            if (await Task.Run(() => Linux.LinuxServices.Mail(path, Path.GetFileNameWithoutExtension(path)))) return;
            SetStatus("");
            if (await YesAsync(T("Enviar por correo"), T("Tu programa de correo no deja que otro le adjunte ficheros. Se abre la carpeta con el PDF ya marcado: arrástralo al mensaje."), T("Abrir la carpeta"), T("Cancelar"))) await Task.Run(() => Linux.LinuxServices.Show(path));
            return;
        }
        if (!OperatingSystem.IsWindows()) { SetStatus(T($"Preparado {Path.GetFileName(path)} para el correo.")); return; }
        SetStatus(T("Abriendo el correo…"));
        if (await Mail.SendAsync(path, Path.GetFileNameWithoutExtension(path))) { SetStatus(""); return; }
        SetStatus("");
        if (await YesAsync( T("Enviar por correo"), T("Tu correo no deja que otro programa adjunte ficheros (pasa con Gmail en el navegador y con el Outlook nuevo). Se abre la carpeta con el PDF ya marcado: arrástralo al mensaje."), T("Abrir la carpeta"), T("Cancelar")))
            Explorer.Select(path);
    }

    // ───────────────────────── Escáner ─────────────────────────

    private IScanner? _scanner;
    private IScanner? Scanner => _scanner ??= OperatingSystem.IsWindows() ? new WiaScanner() : Brand.Linux ? new Linux.LinuxServices.SaneScanner() : null;

    private async Task ScanAsync()
    {
        if (OperatingSystem.IsMacOS() && !_testing)
        {
            if (await YesAsync(T("Escanear"), T("En Mac se escanea con «Captura de Imagen», que ya viene instalada. Elige allí el formato PDF, y abre aquí el fichero que salga."), T("Abrir Captura de Imagen"), T("Cancelar")) && !Mac.MacServices.OpenScanner()) SetStatus(T("El Mac no ha podido abrir Captura de Imagen."), Paleta.Bad);
            return;
        }
        if (Scanner is not { } scanner) { SetStatus(T("El escáner solo se puede usar en Windows.")); return; }
        if (!await CommitAllAsync()) return;
        SetStatus(T("Buscando escáneres…"));
        IReadOnlyList<ScanDevice> devices;
        try { devices = await Task.Run(scanner.Devices); }
        catch (ScanException e) { SetStatus(T($"No se puede escanear: {e.Message}"), Paleta.Bad); return; }
        SetStatus("");
        if (devices.Count == 0)
        {
            await Dialogs.AskAsync(this, T("Escanear"), Brand.Linux ? T("No se ha encontrado ningún escáner. Mira que esté encendido y conectado. Si es de red, instala «sane-airscan»; si aun así no sale, puede hacer falta el programa de su fabricante.")
                : T("No se ha encontrado ningún escáner. Mira que esté encendido y que salga en Configuración, «Impresoras y escáneres». Si es de red, puede hacer falta instalar el programa de su fabricante."), T("Cerrar"));
            return;
        }
        Dictionary<string, string> last = _prefs.Tools.GetValueOrDefault("escanear") ?? [];
        static ComboBox Combo(IEnumerable<string> items, int select) { var c = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = items.ToList() }; c.SelectedIndex = Math.Max(0, select); return c; }
        int Last(string key, int fallback) => int.TryParse(last.GetValueOrDefault(key), out int v) ? v : fallback;
        var device = Combo(devices.Select(d => d.Name), devices.ToList().FindIndex(d => d.Name == last.GetValueOrDefault("escáner")));
        List<ScanSource> sources = [];
        var source = Combo([], 0);
        void Sources()
        {
            ScanDevice d = devices[Math.Max(0, device.SelectedIndex)];
            sources = [.. d.HasGlass ? new[] { ScanSource.Glass } : [], .. d.HasFeeder ? new[] { ScanSource.Feeder } : [], .. d.HasDuplex ? new[] { ScanSource.FeederBothSides } : []];
            source.ItemsSource = sources.Select(s => s switch { ScanSource.Glass => T("Cristal"), ScanSource.Feeder => T("Alimentador, una cara"), _ => T("Alimentador, las dos caras") }).ToList();
            source.SelectedIndex = Math.Clamp(sources.IndexOf((ScanSource)Last("origen", 0)), 0, sources.Count - 1);
        }
        device.SelectionChanged += (_, _) => Sources();
        Sources();
        (string Name, double W, double H)[] papers = [("A4", 8.27, 11.69), ("A5", 5.83, 8.27), (T("Carta"), 8.5, 11), (T("Legal"), 8.5, 14), (T("Todo el cristal"), 0, 0)];
        ScanColor[] colors = [ScanColor.Color, ScanColor.Gray, ScanColor.Text];
        int[] dpis = [150, 200, 300, 600];
        var color = Combo([T("Color"), T("Grises"), T("Blanco y negro")], Last("color", 0));
        var dpi = Combo([T("150: ocupa poco"), T("200: normal"), T("300: para reconocer texto"), T("600: fotos y detalle")], Last("ppp", 2));
        var paper = Combo(papers.Select(p => p.Name), Last("papel", 0));
        var clean = new CheckBox { Content = T("Enderezar y limpiar el papel"), IsChecked = last.GetValueOrDefault("limpiar") == "sí" };
        var read = new CheckBox { Content = T("Reconocer el texto, para poder buscar y copiar"), IsChecked = last.GetValueOrDefault("leer") != "no" };
        var append = new CheckBox { Content = T("Añadir las hojas al final de este documento"), IsVisible = _session is { CanModify: true } };
        var body = new StackPanel
        {
            Spacing = 10,
            Children = { FormatControls.Row(T("Escáner"), device), FormatControls.Row(T("Desde"), source), FormatControls.Row(T("Color"), color), FormatControls.Row(T("Puntos por pulgada"), dpi), FormatControls.Row(T("Papel"), paper), clean, read, append }
        };
        if (!await Dialogs.FormAsync(this, T("Escanear"), 460, body, T("Escanear"))) return;
        _prefs.Tools["escanear"] = new()
        {
            ["escáner"] = devices[device.SelectedIndex].Name, ["origen"] = ((int)sources[source.SelectedIndex]).ToString(), ["color"] = color.SelectedIndex.ToString(), ["ppp"] = dpi.SelectedIndex.ToString(),
            ["papel"] = paper.SelectedIndex.ToString(), ["limpiar"] = clean.IsChecked == true ? "sí" : "no", ["leer"] = read.IsChecked == true ? "sí" : "no"
        };
        _prefs.Save();
        var size = papers[paper.SelectedIndex];
        var request = new ScanRequest(devices[device.SelectedIndex], sources[source.SelectedIndex], colors[color.SelectedIndex], dpis[dpi.SelectedIndex], size.W, size.H);
        await ScanPagesAsync(scanner, request, clean.IsChecked == true, read.IsChecked == true, append.IsChecked == true);
    }

    private async Task ScanPagesAsync(IScanner scanner, ScanRequest request, bool clean, bool read, bool append)
    {
        string folder = Brand.NewTempFolder();
        var sheets = new List<string>();
        // Las hojas van al documento que había al empezar, aunque entretanto se pase a otro.
        DocTab? target = append ? _tab : null;
        try
        {
            while (true)
            {
                try
                {
                    sheets.AddRange(await Task.Run(() => scanner.Scan(request, folder, n => Dispatcher.UIThread.Post(() => SetStatus(T($"Escaneando la hoja {sheets.Count + n}…"))), CancellationToken.None)));
                }
                catch (ScanException e)
                {
                    // Lo ya escaneado no se pierde por un atasco.
                    if (!await YesAsync( T("Escanear"), char.ToUpper(e.Message[0]) + e.Message[1..] + (sheets.Count > 0 ? T($" Llevas {Plural(sheets.Count, T("hoja"), T("hojas"))}.") : ""), T("Probar otra vez"), sheets.Count > 0 ? T("Terminar") : T("Cancelar"))) break;
                    continue;
                }
                SetStatus($"{Plural(sheets.Count, T("hoja escaneada"), T("hojas escaneadas"))}.");
                string more = request.Source == ScanSource.Glass ? T("Pon la siguiente en el cristal, o termina.") : T("Pon más hojas en el alimentador, o termina.");
                if (!await YesAsync( $"{Plural(sheets.Count, T("hoja escaneada"), T("hojas escaneadas"))}", more, T("Escanear más"), T("Terminar"))) break;
            }
            if (sheets.Count == 0) { SetStatus(T("No se ha escaneado nada.")); return; }
            var fonts = (await _editorReady).Fonts;
            var (made, note) = await Task.Run(() =>
            {
                byte[] pdf = Importer.Pictures(sheets, new ImportOptions(request.Width > 0 ? request.Width switch { 8.27 => "a4", 5.83 => "a5", _ => request.Height > 12 ? "legal" : "carta" } : "imagen", "auto"));
                string? problem = null;
                foreach (string step in new[] { clean ? "mejorar-escaneo" : "", read ? "ocr" : "" }.Where(s => s.Length > 0))
                {
                    DocumentTool tool = ToolCatalog.Find(step)!;
                    try { pdf = ToolCatalog.Run(tool, new ToolInput(pdf, T("Escaneo.pdf"), tool.Defaults(), fonts) { Progress = text => Dispatcher.UIThread.Post(() => SetStatus(text)) }).Document ?? pdf; }
                    catch (Exception e) when (e is ToolError or IOException || TextEditService.IsEngineRefusal(e)) { problem = Reason.Of(e); }
                }
                return (pdf, problem);
            });
            if (target is not null && _tabs.Contains(target) && target != _tab) await SwitchTabAsync(target);
            if (target is not null && target == _tab && _session is { } session)
            {
                int at = session.PageCount;
                if (!await RunPageOperationAsync(bytes => PageOperations.Combine([bytes, made]), "")) { await ShowNewAsync(DocumentSession.Unsaved(made, T($"Escaneo {DateTime.Now:dd-MM-yyyy HH.mm}.pdf"))); return; }
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                GoToPage(at);
            }
            else await ShowNewAsync(DocumentSession.Unsaved(made, T($"Escaneo {DateTime.Now:dd-MM-yyyy HH.mm}.pdf")));
            SetStatus(T($"{Plural(sheets.Count, T("hoja escaneada"), T("hojas escaneadas"))}. Guárdalo con Ctrl+S.") + (note is null ? "" : T($" Un paso no se ha podido hacer: {note}")), note is null ? Paleta.Good : Paleta.Warn);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException || TextEditService.IsEngineRefusal(e)) { SetStatus(T($"No se pudo hacer el PDF: {Reason.Of(e)}"), Paleta.Bad); }
        finally { foreach (string sheet in sheets) try { File.Delete(sheet); } catch (IOException) { } }
    }

    // ───────────────────────── Impresora virtual ─────────────────────────

    private DispatcherTimer? _tray;

    /// <summary>Recoge lo que se imprima en nuestra impresora: mientras la app está abierta y también al abrirla.</summary>
    private void WatchTray()
    {
        if (_tray is not null || !VirtualPrinter.Available || !VirtualPrinter.Attended) return;
        bool taking = false;
        // Tres veces por segundo: el siguiente que se imprima va al mismo fichero.
        _tray = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, async (_, _) =>
        {
            // Con un diálogo abierto o algo a medio escribir, lo impreso espera en la bandeja. Guardarlo solo no molesta.
            bool Occupied() => Busy || WritingOnPage || CountPending || _filling is not null || _drag is not null;
            if (taking || !_prefs.Printed.On && Occupied() || !VirtualPrinter.Waiting) return;
            taking = true;
            try
            {
                if (await Task.Run(VirtualPrinter.NextAsync) is not { } job) return;
                if (job.Data is not { } printed) { SetStatus(T($"No se ha podido recoger «{job.Document}» de la impresora. Sigue en la cola de Windows: vuelve a imprimirlo."), Paleta.Bad); return; }
                string name = await Task.Run(() => TitleOf(printed, job.Document));
                if (await SavePrintedAsync(printed, name)) { job.Finish(); return; }
                while (Occupied()) await Task.Delay(300);
                await ShowNewAsync(DocumentSession.Unsaved(printed, (name.Length > 0 ? name : T($"Impreso {DateTime.Now:dd-MM-yyyy HH.mm}")) + ".pdf"));
                job.Finish();
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                if (!_prefs.Printed.On) SetStatus(T($"Recibido de la impresora «{Brand.Name}». Guárdalo con Ctrl+S."), Paleta.Good);
            }
            finally { taking = false; }
        });
        _tray.Start();
    }

    /// <summary>Cómo se llama lo impreso: «Microsoft Word - Carta.docx» → «Carta».</summary>
    /// <param name="document">Cómo lo llama la cola de Windows, por si el PDF no lo dice.</param>
    private static string TitleOf(byte[] printed, string document)
    {
        try
        {
            string title = InfoTools.Current(TextEditService.OpenDocument(printed)).GetValueOrDefault("título") is { Length: > 0 } own ? own : document;
            title = System.Text.RegularExpressions.Regex.Replace(title, @"^Microsoft (Word|Excel|PowerPoint) - ", "");
            title = string.Concat(title.Split(Path.GetInvalidFileNameChars())).Trim();
            return Path.GetExtension(title).Length is > 1 and < 7 ? Path.GetFileNameWithoutExtension(title) : title;
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return ""; }
    }

    private async Task SetPrinterAsync()
    {
        bool there = VirtualPrinter.Installed;
        if (VirtualPrinter.Attended && !await PrinterFormAsync())
        {
            // La que puso una versión anterior: dos documentos muy seguidos se pisan.
            if (!there || VirtualPrinter.KeepsJobs || !await YesAsync(T($"Impresora «{Brand.Name}»"), T("Esta impresora la puso una versión anterior: si imprimes varios documentos muy seguidos, solo llega el último. Se puede poner al día. Windows pedirá permiso de administrador una vez."), T("Ponerla al día"), T("Ahora no"))) return;
            SetStatus(await VirtualPrinter.ChangeAsync(true) ?? (VirtualPrinter.KeepsJobs ? T("Impresora al día.") : T("Windows no ha podido ponerla al día.")), VirtualPrinter.KeepsJobs ? Paleta.Good : Paleta.Bad);
            return;
        }
        if (!there && !await YesAsync(T($"Impresora «{Brand.Name}»"), T($"Pone en Windows una impresora llamada «{Brand.Name}». Al imprimir en ella desde cualquier programa, el documento se abre aquí como PDF. Si esta ventana está cerrada, lo encontrarás al abrirla.\n\nWindows pedirá permiso de administrador una vez."), T("Ponerla"), T("Cancelar"))) return;
        if (!OperatingSystem.IsWindows()) return;
        SetStatus(there ? T("Quitando la impresora…") : T("Poniendo la impresora…"));
        string? problem = await VirtualPrinter.ChangeAsync(!there);
        if (problem is not null) { SetStatus(problem, Paleta.Bad); return; }
        if (there) { _tray?.Stop(); _tray = null; } else WatchTray();
        SetStatus(there ? T("Impresora quitada.") : T($"Impresora «{Brand.Name}» puesta. Ya sale en la lista de cualquier programa."), Paleta.Good);
    }
}

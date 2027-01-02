using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;

namespace CalioPdf.App.Views;

/// <summary>Pruebas guiadas por guion (variable CALIOPDF_PRUEBA=ruta). Solo para probar la app en el servidor con Xvfb:
/// abre, hace clic en un texto, lo cambia, aplica, guarda y saca capturas.</summary>
public sealed partial class MainWindow
{
    public void RunAutotestOnStart(string scriptPath) =>
        Opened += async (_, _) => await RunAutotestAsync(scriptPath);

    private async Task RunAutotestAsync(string scriptPath)
    {
        string log = Path.ChangeExtension(scriptPath, ".log");
        void Log(string line)
        {
            File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} {line}\n");
            Console.WriteLine(line);
        }
        if (!FixedPauses && Timers is null) Log("  FALLO no se ven los temporizadores de Avalonia: las pausas van enteras");
        Log($"arranque: cultura {System.Globalization.CultureInfo.CurrentCulture.Name}, {1.5}, idioma {Texts.Language}");
        Log($"arranque: ventana abierta a los {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:0} ms");
        _testing = true;
        try
        {
            await Task.Delay(600);
            await _editorReady;
            Log($"arranque: fuentes indexadas a los {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:0} ms" +
                $" ({_editorReady.Result.Fonts.Fonts.Faces.Count} caras)");
            foreach (string raw in File.ReadAllLines(scriptPath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                int space = line.IndexOf(' ');
                string command = space < 0 ? line : line[..space];
                string arg = space < 0 ? "" : line[(space + 1)..].Replace("\\n", "\n");
                Log($"> {line}");
                switch (command)
                {
                    case "open":
                        LoadFile(arg);
                        await Settle(1500);
                        break;
                    case "tool":
                        SetTool(arg switch { "hand" => Tool.Hand, "select" => Tool.Select, "organize" => Tool.Organize, _ => Tool.EditText });
                        await Settle(800);
                        break;
                    case "zoom":
                        if (arg == "fit") ApplyZoom(FitWidthZoom(), keepFit: true);
                        else ApplyZoom(double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture) / 100);
                        await Settle(1200);
                        break;
                    case "page":
                        GoToPage(int.Parse(arg) - 1);
                        await Settle(1200);
                        break;
                    case "clicktext":
                    {
                        // clicktext <página> <trozo de texto>
                        int cut = arg.IndexOf(' ');
                        int pageNo = int.Parse(arg[..cut]) - 1;
                        string needle = arg[(cut + 1)..];
                        PageView page = _pages[pageNo];
                        GoToPage(pageNo);
                        await Settle(1000);
                        page.Blocks ??= await Task.Run(() => _session!.GetBlocks(pageNo));
                        var block = page.Blocks.FirstOrDefault(b => b.Text.Contains(needle, StringComparison.Ordinal));
                        if (block is null) { Log($"  no hay bloque con «{needle}» en la página {pageNo + 1}"); break; }
                        Rect rect = page.ToRect(block.Bounds);
                        _scroll.Offset = new Vector(_scroll.Offset.X, Math.Max(0, page.Bounds.Top + _pagesPanel.Margin.Top + rect.Top - 200));
                        await Settle(600);
                        OpenEditor(page, block);
                        await Settle(500);
                        Log($"  bloque: {block.Rows.Count} línea(s), párrafo={block.Paragraph is not null}, alineado={block.Align}, fuente={_editorStyle?.PdfFontName} ({_editorStyle?.DisplayFamily}) · programa: {(_editorStyle?.Program is { } pr ? pr.Length + " bytes" : "no")} · cuadro: {_editorBox?.FontFamily}");
                        foreach (var r in block.Rows) Log("    palabras: " + string.Join(" | ", r.Words.Select(w => $"{w.Text}@{w.Bounds.Left:0}-{w.Bounds.Right:0}")));
                        break;
                    }
                    case "replace":
                    {
                        string[] parts = arg.Split(" => ", 2);
                        if (_editorBox is null) { Log("  no hay cuadro de edición"); break; }
                        string before = _editorBox.Text ?? "";
                        _editorBox.Text = before.Replace(parts[0], parts[1]);
                        Log(before == _editorBox.Text ? "  (el texto no cambió)" : "  texto cambiado");
                        await Settle(300);
                        break;
                    }
                    case "settext":
                        if (_editorBox is not null) _editorBox.Text = arg;
                        await Settle(300);
                        break;
                    case "format":
                    {
                        // format familia=Arial;tamaño=14;color=#C00000;negrita;cursiva;subrayado;tachado;alinear=Right;espacio=1;interlineado=1.5
                        TextFormat f = TextFormat.None;
                        foreach (string part in arg.Split(';', StringSplitOptions.RemoveEmptyEntries))
                        {
                            string[] kv = part.Split('=', 2);
                            double Num() => double.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture);
                            f = kv[0].Trim() switch
                            {
                                "familia" => f with { Family = kv[1] },
                                "tamaño" => f with { Size = Num() },
                                "color" => f with { Color = CalioPdf.Core.Overlay.OverlayService.Rgb(kv[1]) },
                                "negrita" => f with { Bold = kv.Length < 2 || kv[1] == "sí" },
                                "cursiva" => f with { Italic = true },
                                "subrayado" => f with { Underline = true },
                                "tachado" => f with { Strike = true },
                                "alinear" => f with { Align = Enum.Parse<TextAlign>(kv[1]) },
                                "espacio" => f with { Spacing = Num() },
                                "interlineado" => f with { Leading = Num() },
                                _ => throw new ArgumentException($"formato desconocido: {part}")
                            };
                        }
                        SetFormat(f);
                        UpdatePanel();
                        await Settle(300);
                        break;
                    }
                    case "textmenu":
                        // El menú del botón derecho del cuadro de edición.
                        _editorBox?.SelectAll();
                        _editorBox?.ContextFlyout?.ShowAt(_editorBox);
                        await Settle(500);
                        break;
                    case "reflow":
                        _forceReflow = arg == "on";
                        UpdatePanel();
                        break;
                    case "commit":
                        bool ok = await CommitEditAsync();
                        await Settle(1500);
                        Log($"  {(ok ? "aplicado" : "rechazado")}: {_status.Text}");
                        break;
                    case "undo":
                        Undo();
                        await Settle(1200);
                        break;
                    case "save":
                        bool saved = await SaveToAsync(arg);
                        Log($"  guardado={saved}: {_status.Text}");
                        break;
                    case "screenshot":
                        await Settle(400);
                        { string[] shot = arg.Split(' '); Screenshot(shot[0], shot.Length > 1 ? double.Parse(shot[1], System.Globalization.CultureInfo.InvariantCulture) : 1); }
                        Log($"  captura: {arg}");
                        break;
                    case "wait":
                        await Task.Delay(int.Parse(arg)); // Aquí la espera es la prueba: no se acorta.
                        await Settle(20);
                        break;
                    case "ventana":
                    {
                        var screen = Screens.ScreenFromWindow(this);
                        Log($"  ventana: {WindowState}, posición {Position}, {Width:0}×{Height:0} DIP, marco {FrameSize}, " +
                            $"zona útil {screen?.WorkingArea}, escala {screen?.Scaling}");
                        break;
                    }
                    case "status":
                        Log($"  estado: {_status.Text}");
                        break;
                    // ── Organizar páginas (las páginas se cuentan desde 1) ──
                    case "select":
                        _organizer.Select(arg.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => int.Parse(x.Trim()) - 1));
                        await Settle(200);
                        break;
                    case "rotate":
                        await RotateSelectedAsync(arg != "left");
                        await Settle(1200);
                        LogPages(Log);
                        break;
                    case "delete":
                        await DeleteSelectedAsync();
                        await Settle(1200);
                        LogPages(Log);
                        break;
                    case "move":
                        await MovePagesAsync(_organizer.Selected.ToList(), int.Parse(arg) - 1);
                        await Settle(1200);
                        LogPages(Log);
                        break;
                    case "blank":
                        await InsertBlankAsync();
                        await Settle(1200);
                        LogPages(Log);
                        break;
                    case "insertfile":
                        await InsertFileAsync(arg, InsertionPoint());
                        await Settle(1500);
                        LogPages(Log);
                        break;
                    case "extract":
                        await ExtractToAsync(Selection, arg);
                        Log($"  {_status.Text}");
                        break;
                    case "split":
                    {
                        string[] parts = arg.Split(' ', 2);
                        Directory.CreateDirectory(parts[1]);
                        await SplitToAsync(int.Parse(parts[0]), parts[1]);
                        Log($"  {_status.Text}");
                        break;
                    }
                    case "combine":
                        await CombinePathsAsync(arg.Split('|').Select(x => x.Trim()).ToList());
                        await Settle(1500);
                        LogPages(Log);
                        break;
                    default:
                        // Con el equipo cargado, lo que se comprueba puede tardar más que la espera del guion: si no cuadra, se vuelve a mirar hasta 6 s. Solo lo que mira, no lo que hace.
                        bool looks = command is "itemis" or "measureis" or "onpages" or "told" or "fieldsare" or "panelset" or "panelsays" or "sidesays" or "windowsays" or "docis" or "docs" or "pagesare" or "sizeis" or "rescuedis" or "filesin" or "certifies" or "writtenis" or "strikes" or "calendar";
                        for (int again = looks ? 24 : 0; ; again--)
                        {
                            var lines = new List<string>();
                            Action<string> said = again > 0 ? lines.Add : Log;
                            bool known;
                            // Un fichero que tenía que estar y no está es un fallo de lo que se prueba, no del guion: se dice y se sigue.
                            try { known = !(!await RunKeyCommandAsync(command, arg, said) && !await RunFitCommandAsync(command, arg, said) && !await RunPrintCommandAsync(command, arg, said) && !await RunDailyCommandAsync(command, arg, said) && !await RunToolCommandAsync(command, arg, said) && !await RunFormCommandAsync(command, arg, said) && !await RunObjectCommandAsync(command, arg, said)); }
                            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { known = true; said("  FALLO " + e.Message); }
                            if (!known) { Log($"  FALLO orden desconocida: {command}"); break; }
                            if (again > 0 && lines.Any(l => l.Contains("FALLO", StringComparison.Ordinal))) { await Settle(250); continue; }
                            foreach (string l in lines) Log(l);
                            break;
                        }
                        break;
                    case "corpus":
                        await RunCorpusAsync(arg, Log);
                        break;
                    case "quit":
                        _closingConfirmed = true;
                        Close();
                        return;
                }
            }
        }
        catch (Exception e)
        {
            Log($"ERROR {e}");
            // Sin esto la ventana se queda abierta y la prueba no acaba hasta el tope de 300 s.
            _closingConfirmed = true;
            Close();
        }
    }

    /// <summary>Prueba de estabilidad: abre cada PDF de la carpeta, pinta sus primeras páginas, edita una línea, deshace,
    /// guarda y comprueba que lo guardado se vuelve a abrir. Apunta «FALLO» por cada excepción y por cada línea nueva de
    /// errores.log. Uso en el guion: <c>corpus &lt;carpeta&gt; [parte/partes]</c>.</summary>
    private async Task RunCorpusAsync(string arg, Action<string> log)
    {
        string[] parts = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        // «2/3» es la segunda de tres partes: así se lanzan a la vez.
        int[] share = parts.Length > 1 ? parts[1].Split('/').Select(int.Parse).ToArray() : [1, 1];
        var files = Directory.EnumerateFiles(parts[0], "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f).Where((_, i) => i % share[1] == share[0] - 1).ToList();
        string errorLog = Path.Combine(CrashLog.Folder, "errores.log");
        long errorsAtStart = File.Exists(errorLog) ? new FileInfo(errorLog).Length : 0;
        string saveTo = Path.Combine(Path.GetTempPath(), "caliopdf-corpus-guardado.pdf");
        int ok = 0, failed = 0, edited = 0, refused = 0;
        foreach (string file in files)
        {
            string name = Path.GetFileName(file);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                LoadFile(file);
                if (_session is null) { log($"  {name}: no se abre · {_status.Text}"); ok++; continue; }
                // La app se abre para leer, y así no se cargan los recuadros: sin esto, cada página espera 10 s para nada.
                SetTool(Tool.EditText);
                await Settle(300);
                DocumentSession session = _session;
                for (int i = 0; i < Math.Min(3, _pages.Count); i++)
                {
                    GoToPage(i);
                    PageView page = _pages[i];
                    for (int wait = 0; wait < 100 && (page.BitmapVersion != session.Version || page.Blocks is null); wait++) await Settle(100);
                    if (page.BitmapVersion != session.Version) throw new TimeoutException($"la página {i + 1} no se pintó en 10 s");
                }
                // Una edición: la primera línea suelta con algo de texto (o, si no hay, un párrafo), con «1» añadido al final.
                PageView first = _pages[0];
                first.Blocks ??= await Task.Run(() => session.GetBlocks(0));
                EditableBlock? block = first.Blocks.FirstOrDefault(b => b.Paragraph is null && b.Text.Trim().Length >= 6)
                    ?? first.Blocks.FirstOrDefault(b => b.Text.Trim().Length >= 6);
                string result = "sin líneas editables";
                if (block is not null)
                {
                    OpenEditor(first, block);
                    await Settle(100);
                    if (_editorBox is not null) _editorBox.Text = block.Text + "1";
                    bool applied = await CommitEditAsync();
                    if (_editorBox is not null) CloseEditor();
                    result = applied ? "editada" : "rechazada: " + _status.Text;
                    if (applied && session.CanUndo) { edited++; Undo(); await Settle(200); session.Redo(); }
                    else refused++;
                }
                if (session.CanModify) result += " · " + await CorpusObjectsAsync(session);
                bool saved = await SaveToAsync(saveTo);
                if (session.CanModify && session.Overlays.Any(o => o.Spec is { Kind: OverlayKind.Signature })) throw new InvalidDataException("la firma manuscrita no quedó fija al guardar");
                if (await QpdfAsync(saveTo) is { } broken && await QpdfAsync(file) is null) throw new InvalidDataException("qpdf ve errores que el original no tenía: " + broken);
                using (var check = PdfiumDocument.Open(File.ReadAllBytes(saveTo)))
                    if (check.PageCount != session.PageCount) throw new InvalidDataException("lo guardado tiene otro número de páginas");
                ok++;
                log($"  {name}: ok · {session.PageCount} pág · {result} · guardado={saved}{(session.NotCleanBecause is { } why ? $" SIN LIMPIAR: {why}" : "")} · {clock.ElapsedMilliseconds} ms");
            }
            catch (Exception e)
            {
                failed++;
                log($"  FALLO {name}: {e.GetType().Name}: {e.Message}");
            }
            _closingConfirmed = true;
            if (_session is not null) { CloseEditor(); CloseAllTabs(); }
            _closingConfirmed = false;
        }
        long errorsNow = File.Exists(errorLog) ? new FileInfo(errorLog).Length : 0;
        if (errorsNow > errorsAtStart)
        {
            using var stream = new FileStream(errorLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            stream.Position = errorsAtStart;
            string fresh = new StreamReader(stream).ReadToEnd();
            foreach (string entry in fresh.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
            {
                failed++;
                log("  FALLO errores.log: " + entry.Split('\n')[0] + string.Concat(entry.Split('\n').Where(l => l.Contains("CalioPdf.") || l.Contains("--->")).Take(8).Select(l => "\n      " + l.Trim())));
            }
        }
        log($"corpus: {files.Count} PDF · {ok} bien · {failed} FALLOS · {edited} editados · {refused} ediciones rechazadas");
    }

    /// <summary>Pone un texto, una marca y una firma manuscrita en la primera página, y comprueba que se leen los tres.</summary>
    private async Task<string> CorpusObjectsAsync(DocumentSession session)
    {
        PageView page = _pages[0];
        int before = session.Overlays.Count;
        double w = page.Bounds.Width, h = page.Bounds.Height;
        var signature = new OverlaySpec { Kind = OverlayKind.Signature, Color = "#14306E", Stroke = 2, Strokes = TestSignature().Result()!.Value.Strokes };
        (OverlaySpec Spec, Rect Box)[] put =
        [
            (_prefs.Default(OverlayKind.Text) with { Text = "Prueba ñ €" }, new Rect(w * 0.1, h * 0.1, w * 0.3, h * 0.05)),
            (_prefs.Default(OverlayKind.Check), new Rect(w * 0.5, h * 0.5, w * 0.03, w * 0.03)),
            (signature, new Rect(w * 0.5, h * 0.8, w * 0.3, h * 0.08))
        ];
        foreach (var (spec, box) in put)
            if (!await PutOverlayAsync(page, box, spec, null, null, "")) return "objetos rechazados: " + _status.Text;
        int added = session.Overlays.Count - before;
        if (added != put.Length) throw new InvalidDataException($"se pusieron {put.Length} objetos y se leen {added}");
        return "3 objetos";
    }

    /// <summary>Lo que dice <c>qpdf --check</c> si encuentra errores; null si no los hay o si no está qpdf.</summary>
    private static async Task<string?> QpdfAsync(string path)
    {
        if (!File.Exists("/usr/bin/qpdf")) return null;
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/qpdf", ["--check", path]) { RedirectStandardError = true, RedirectStandardOutput = true })!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode == 2 ? (await error).Split('\n')[0] : null;
    }

    private void LogPages(Action<string> log)
    {
        if (_session is null) { log("  (sin documento)"); return; }
        var sizes = Enumerable.Range(0, _session.PageCount).Select(i =>
        {
            var g = _session.Render.GetGeometry(i);
            return $"{i + 1}:{g.Displayed.Width:0}x{g.Displayed.Height:0}" + (g.Rotation != 0 ? $"/r{g.Rotation * 90}" : "");
        });
        log($"  {_status.Text} · {_session.PageCount} págs · elegidas {string.Join(",", _organizer.Selected.Select(p => p + 1))} · {string.Join(" ", sizes)}");
    }

    private async Task<bool> SaveToAsync(string path)
    {
        if (_session is null) return false;
        bool clean = await Task.Run(() => _session.Save(path));
        await LoadOverlaysAsync();
        SetStatus(clean ? $"Guardado limpio en {Path.GetFileName(path)}" : $"Guardado en {Path.GetFileName(path)}" + (_session.NotCleanBecause is { } why ? $" (sin limpiar: {why})" : ""));
        UpdateChrome();
        return true;
    }

    /// <summary>Espera <paramref name="ms"/>. Con CALIOPDF_PAUSAS=cortas, solo hasta que el programa esté quieto, con eso como tope. Medido el 29-dic: mismos registros y casi el mismo tiempo (4 guiones: 171 y 167 s; cortas, 167 y 165), así que se quedan apagadas.</summary>
    private static async Task Settle(int ms)
    {
        long end = Environment.TickCount64 + ms;
        for (int calm = 0; calm < 4 && end - Environment.TickCount64 is > 0 and var left;)
        {
            await Task.Delay(FixedPauses ? (int)left : (int)Math.Min(left, 20));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            calm = !FixedPauses && IsCalm() ? calm + 1 : 0;
        }
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private static readonly bool FixedPauses = !OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("CALIOPDF_PAUSAS") != "cortas";
    private static readonly System.Reflection.FieldInfo? Timers = typeof(Dispatcher).GetField("_timers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    /// <summary>Quieto: ningún otro hilo trabaja ni espera al disco, no hay un programa hijo en marcha y ningún temporizador corto va a saltar (el de 1 s, que vigila la impresora, está siempre). Se mira el
    /// estado de los hilos y no la CPU gastada: con la máquina cargada, un hilo que espera turno no gasta, y parecería quieto. Lo que no se puede saber cuenta como que no.</summary>
    private static bool IsCalm()
    {
        if (Timers?.GetValue(Dispatcher.UIThread) is not System.Collections.IEnumerable timers) return false;
        if (timers.OfType<DispatcherTimer>().Any(t => t.IsEnabled && t.Interval < TimeSpan.FromSeconds(1)) || ThreadPool.PendingWorkItemCount > 0) return false;
        int working = 0;
        try
        {
            foreach (string task in Directory.EnumerateDirectories("/proc/self/task"))
            {
                string stat;
                try { stat = File.ReadAllText(task + "/stat"); if (File.ReadAllText(task + "/children").Trim().Length > 0) return false; }
                catch (IOException) { continue; } // El hilo ha acabado entre medias.
                if (stat[stat.LastIndexOf(')') + 2] is 'R' or 'D') working++;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        return working <= 1; // Este mismo.
    }

    private void Screenshot(string path, double scale = 1)
    {
        var size = new PixelSize((int)(Bounds.Width * scale), (int)(Bounds.Height * scale));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        bitmap.Render(this);
        bitmap.Save(path);
    }
}

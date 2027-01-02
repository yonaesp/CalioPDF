using Avalonia.VisualTree;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

namespace CalioPdf.App.Views;

/// <summary>Leer: modo noche y en voz alta. Y recuperar lo que no se guardó si el programa se cerró de golpe.</summary>
public sealed partial class MainWindow
{
    // ───────────────────────── Modo noche ─────────────────────────

    private MenuItem? _nightItem;

    private MenuItem NightItem()
    {
        PageView.Night = _prefs.Night;
        _nightItem = new MenuItem { Header = T("Modo _noche"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = _prefs.Night };
        _nightItem.Click += (_, _) => SetNight(_nightItem.IsChecked);
        return _nightItem;
    }

    /// <summary>Solo cambia cómo se ve: ni el documento, ni lo que se imprime. Al editar, las páginas vuelven a verse como son.</summary>
    private void SetNight(bool on)
    {
        _prefs.Night = on;
        _prefs.Save();
        if (_nightItem is not null) _nightItem.IsChecked = on;
        RefreshNight();
    }

    private void RefreshNight()
    {
        bool night = _prefs.Night && _tool != Tool.EditText;
        if (PageView.Night == night) return;
        PageView.Night = night;
        foreach (PageView page in _pages) page.DropBitmap();
        _second?.Render(all: true);
        ScheduleVisibleWork();
    }

    // ───────────────────────── En voz alta ─────────────────────────

    private CancellationTokenSource? _speaking;

    private async Task ReadAloudAsync()
    {
        if (_speaking is { } now) { now.Cancel(); return; }
        if (_session is not { } session) { SetStatus(T("Abre antes un PDF.")); return; }
        var cancel = _speaking = new CancellationTokenSource();
        try
        {
            using Speaker? voice = await Task.Run(Speaker.Create);
            if (voice is null && !_testing) { SetStatus(OperatingSystem.IsMacOS() ? T("El Mac no tiene ninguna voz en español (Ajustes del Sistema → Accesibilidad → Contenido leído).") : Brand.Linux ? T("Este equipo no tiene ninguna voz instalada. Instala «speech-dispatcher» y «espeak-ng».") : T("Windows no tiene ninguna voz instalada (Configuración → Hora e idioma → Voz)."), Paleta.Bad); return; }
            // Desde lo elegido, y solo eso; si no hay nada elegido, desde esta página hasta el final.
            var ranges = SelectedRanges().Select(r => (r.Page, r.From, r.To)).ToList();
            int start = CurrentPage();
            SetStatus(T("Leyendo en voz alta. Esc para parar."));
            foreach (int page in ranges.Count > 0 ? ranges.Select(r => r.Page).Distinct() : Enumerable.Range(start, session.PageCount - start))
            {
                PageText text = await Task.Run(() => session.Render.GetText(page));
                var (from, to) = ranges.Count > 0 ? (ranges.First(r => r.Page == page).From, ranges.First(r => r.Page == page).To) : (0, text.Letters.Count - 1);
                foreach (var (a, b) in Sentences(text, from, to))
                {
                    if (cancel.IsCancellationRequested || session != _session) return;
                    string words = string.Join(' ', text.Copy(a, b).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    if (!words.Any(char.IsLetterOrDigit)) continue;
                    var boxes = text.Boxes(a, b);
                    foreach (PageView other in _pages.Where(p => p.Found.Count > 0)) { other.Found = []; other.Redraw(); }
                    if (page < _pages.Count && boxes.Count > 0) { _pages[page].Found = boxes; _pages[page].Redraw(); ScrollTo(_pages[page], boxes[0]); }
                    _spoken.Add(words);
                    if (voice is not null) await Task.Run(() => voice.Speak(words, _prefs.VoiceRate, cancel.Token));
                    else if (_spoken.Count > 7) return;
                }
            }
        }
        catch (Exception e) when (e is ObjectDisposedException or NotSupportedException or System.Runtime.InteropServices.COMException) { CrashLog.Write(e); SetStatus(T($"No se pudo leer en voz alta: {Reason.Of(e)}"), Paleta.Bad); }
        finally
        {
            _speaking = null;
            foreach (PageView page in _pages) if (page.Found.Count > 0) { page.Found = []; page.Redraw(); }
            if (_status.Text == T("Leyendo en voz alta. Esc para parar.")) SetStatus("");
        }
    }

    /// <summary>Lo leído, para las pruebas.</summary>
    private readonly List<string> _spoken = [];

    /// <summary>Trozos que se leen de una vez: hasta un punto, o hasta donde acaba el párrafo o el título si no lo hay.</summary>
    private static IEnumerable<(int From, int To)> Sentences(PageText text, int from, int to)
    {
        int start = from, last = -1;
        for (int i = from; i <= to; i++)
        {
            PageLetter letter = text.Letters[i];
            if (letter.HasBox && !string.IsNullOrWhiteSpace(letter.Text))
            {
                // Otra línea que no sigue a la de antes: muy separada, más arriba (otra columna) o de otro tamaño.
                if (last >= start && text.Letters[last] is var before && LineBreak(text, last, i))
                {
                    double height = Math.Max(before.Top - before.Bottom, 1), drop = before.Bottom - letter.Bottom;
                    if (drop < 0 || drop > height * 2.6) { yield return (start, i - 1); start = i; }
                }
                last = i;
            }
            bool stop = letter.Text is "." or "?" or "!" or ":" or ";" && (i == to || string.IsNullOrWhiteSpace(text.Letters[i + 1].Text));
            // «1.» es el número de una lista, no el final de una frase.
            int digits = 0;
            while (i - digits > start && text.Letters[i - digits - 1].Text is [>= '0' and <= '9']) digits++;
            if (stop && digits is 1 or 2 && (i - digits == start || string.IsNullOrWhiteSpace(text.Letters[i - digits - 1].Text))) stop = false;
            if (!stop && i - start < 600 && i < to) continue;
            yield return (start, i);
            start = i + 1;
        }
    }

    private static bool LineBreak(PageText text, int from, int to)
    {
        for (int i = from + 1; i < to; i++) if (text.Letters[i].Text.AsSpan().IndexOfAny('\r', '\n') >= 0) return true;
        return false;
    }

    // ───────────────────────── Recuperar ─────────────────────────

    /// <param name="Writing">Lo que había en un cuadro abierto, aún sin aplicar.</param>
    internal sealed record Rescue(string Name, string? Path, DateTime Saved, string? Writing = null);

    private static string RescueFolder => Path.Combine(CrashLog.Folder, "recuperar");
    private readonly Dictionary<DocumentSession, (string File, int Version, string Writing)> _rescued = [];

    /// <summary>Lo que se está escribiendo ahora mismo y el documento aún no tiene.</summary>
    private string WrittenSoFar()
    {
        var all = new List<string>();
        void Add(string? text, string? before) { if (!string.IsNullOrWhiteSpace(text) && text != before) all.Add(text); }
        Add(_editorBox?.Text?.Replace("\r\n", "\n"), _editorBlock?.Text);
        Add(_textEditor?.Box.Text, _textEditor?.Item?.Spec?.Text);
        if (_filling is { } f) Add(f.Box.Text, ShownIn(f.Field));
        foreach (TextBox box in _rightPanel.GetVisualDescendants().OfType<TextBox>()) if (PanelBox.Of(box)?.Pending() == true) Add(box.Text, null);
        return string.Join("\n\n", all);
    }

    /// <summary>Cada medio minuto, una copia de lo que tenga cambios sin guardar. Un documento con contraseña no se copia: la copia iría sin ella.</summary>
    private void StartRescue()
    {
        // Primero, lo que estaba abierto; después, si hubo un cierre inesperado, lo que quedó sin guardar.
        if (!_testing) _ = StartAgainAsync();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += async (_, _) => { RememberOpen(); await SaveRescueAsync(); };
        timer.Start();
        Closed += (_, _) => { foreach (var (file, _, _) in _rescued.Values) DropRescue(file); };
    }

    private async Task StartAgainAsync()
    {
        await ReopenAsync();
        await OfferRescueAsync();
    }

    private async Task SaveRescueAsync()
    {
        // Lo contado con clics pasa antes al documento, como al cambiar de página: así también va en la copia.
        if (_counting && _editGate.CurrentCount > 0) await SaveCount();
        // Lo escrito es del documento que se ve.
        DocumentSession? shown = _session;
        string typing = WrittenSoFar();
        bool Unsaved(DocumentSession s) => s.Dirty || s == shown && typing.Length > 0;
        foreach (DocumentSession gone in _rescued.Keys.Where(s => !Unsaved(s) || s.Protection is not null || _tabs.All(t => t.Session != s)).ToList()) { DropRescue(_rescued[gone].File); _rescued.Remove(gone); }
        foreach (DocumentSession session in _tabs.Select(t => t.Session).Where(s => Unsaved(s) && s is { HasPassword: false, Protection: null }).ToList())
        {
            int version = session.Version;
            string file = _rescued.TryGetValue(session, out var known) ? known.File : Path.Combine(RescueFolder, $"{Environment.ProcessId}-{Guid.NewGuid():N}");
            string writing = session == shown ? typing : "";
            bool whole = known.File is null || known.Version != version;
            if (!whole && known.Writing == writing) continue;
            byte[] bytes = session.Bytes;
            var about = new Rescue(session.DisplayName, session.FilePath, DateTime.Now, writing.Length > 0 ? writing : null);
            try
            {
                await Task.Run(() =>
                {
                    Brand.PrivateFolder(RescueFolder);
                    if (whole) SafeFile.Write(file + ".pdf", bytes);
                    SafeFile.Write(file + ".json", JsonSerializer.SerializeToUtf8Bytes(about, AppJson.Default.Rescue));
                });
                _rescued[session] = (file, version, writing);
                // Se le ha puesto contraseña, o se ha guardado, mientras se escribía.
                if (session.Protection is not null || !Unsaved(session)) { DropRescue(file); _rescued.Remove(session); }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { CrashLog.Write(e); return; }
        }
    }

    private static void DropRescue(string file)
    {
        try { foreach (string end in new[] { ".pdf", ".json", ".tmp", ".pdf.tmp", ".json.tmp" }) File.Delete(file + end); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Las copias de un programa que ya no está en marcha son de un cierre inesperado.</summary>
    private static List<(string File, Rescue About)> LostWork()
    {
        var found = new List<(string, Rescue)>();
        if (!Directory.Exists(RescueFolder)) return found;
        foreach (string file in Directory.EnumerateFiles(RescueFolder).Where(f => f.EndsWith(".pdf", StringComparison.Ordinal) || f.EndsWith(".json", StringComparison.Ordinal)).Select(f => Path.ChangeExtension(f, null)).Distinct().ToList())
        {
            try
            {
                if (int.TryParse(Path.GetFileName(file).Split('-')[0], out int id) && id != Environment.ProcessId && Running(id)) continue;
                if (new FileInfo(file + ".pdf") is not { Exists: true, Length: > 0 } pdf) { DropRescue(file); continue; }
                // Sin su nombre, o con él estropeado por un apagón, el trabajo sigue ahí: se ofrece igual.
                Rescue? about = null;
                try { about = JsonSerializer.Deserialize(File.ReadAllText(file + ".json"), AppJson.Default.Rescue); } catch (Exception e) when (e is IOException or JsonException) { }
                found.Add((file, about ?? new Rescue(T("Documento"), null, pdf.LastWriteTime)));
            }
            // Otro programa lo tiene cogido: se mirará la próxima vez. Nunca se borra lo que no se ha podido leer.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { CrashLog.Write(e); }
        }
        return found;
    }

    private static bool Running(int id)
    {
        try { using var other = Process.GetProcessById(id); using var own = Process.GetCurrentProcess(); return other.ProcessName == own.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    private async Task OfferRescueAsync()
    {
        var lost = await Task.Run(LostWork);
        if (lost.Count == 0) return;
        string names = string.Join("\n", lost.Take(8).Select(l => $"• {l.About.Name}, {l.About.Saved:dd/MM HH:mm}"));
        string answer = await Dialogs.AskAsync(this, T("Cambios sin guardar"), T($"El programa se cerró sin guardar los cambios de:\n\n{names}"), T("Recuperar"), T("Borrarlos"), T("Decidir luego"));
        if (answer == T("Decidir luego")) return;
        var done = new List<string>();
        foreach (var (file, about) in lost)
        {
            if (answer == T("Recuperar"))
            {
                try { await ShowNewAsync(DocumentSession.Rescued(await File.ReadAllBytesAsync(file + ".pdf"), T($"{Path.GetFileNameWithoutExtension(about.Name)} (recuperado).pdf"))); }
                catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException) { SetStatus(T($"No se pudo recuperar {about.Name}."), Paleta.Bad); continue; }
                if (about.Writing is { Length: > 0 } writing) await Dialogs.AskAsync(this, T("Lo que estabas escribiendo"), T($"En «{about.Name}» había un texto a medio escribir, sin aplicar. Cópialo si lo necesitas:") + "\n\n" + writing, T("Cerrar"));
            }
            done.Add(file);
        }
        // Lo recuperado sigue sin guardar: se vuelve a copiar ya, a nombre de este programa, y solo entonces se quita la copia de antes.
        await SaveRescueAsync();
        foreach (string file in done) DropRescue(file);
    }
}

using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CalioPdf.App.Windows;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Tools;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Qué se hace con lo que llega de nuestra impresora.</summary>
public sealed class PrintSaving
{
    public static string Usual => T("{título} {fecha} {hora}");
    public static string Daily => T("Impreso {fecha}");
    /// <summary>Se guarda solo. Si no, se abre aquí.</summary>
    public bool On { get; set; }
    public string Folder { get; set; } = "";
    /// <summary>Con las marcas en castellano: así vale aunque se cambie de idioma.</summary>
    public string Name { get; set; } = Texts.Marks(Usual);
    /// <summary>Lo que tenga el mismo nombre va en el mismo PDF.</summary>
    public bool Join { get; set; }
    public int Count { get; set; }
    /// <summary>Los últimos que ha hecho: solo a estos se les añaden páginas.</summary>
    public List<string> Made { get; set; } = [];
}

/// <summary>Una carpeta donde lo que se deja se trata solo.</summary>
public sealed class Watching
{
    public bool On { get; set; }
    public string Folder { get; set; } = "";
    public string Out { get; set; } = "";
    /// <summary>El nombre de la acción y sus pasos. Sin pasos, solo se pasa a PDF.</summary>
    public string Action { get; set; } = "";
    public List<BatchStep> Steps { get; set; } = [];
}

/// <summary>Lo que el programa hace solo mientras está abierto: guardar lo que se imprime y atender una carpeta.</summary>
public sealed partial class MainWindow
{
    private static string Documents(string own) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Brand.Name, own);

    /// <summary>Una fila con una carpeta y su botón.</summary>
    private (Control Row, Func<string> Path) FolderRow(string label, string start, string title, Action? changed = null)
    {
        string path = start;
        var where = new Label { Text = path, FontSize = 12.5, TextTrimming = TextTrimming.PathSegmentEllipsis, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(where, path);
        var choose = new Button { Content = T("Elegir…"), Padding = new Thickness(12, 5), Margin = new Thickness(0, 0, 10, 0) };
        choose.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
            if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } chosen) return;
            where.Text = path = chosen;
            ToolTip.SetTip(where, path);
            changed?.Invoke();
        };
        return (new StackPanel { Spacing = 4, Children = { new Label { Text = label, FontSize = 13 }, new DockPanel { Children = { Docked(choose, Dock.Left), where } } } }, () => path);
    }

    // ───────────────────────── La impresora ─────────────────────────

    /// <summary>Guarda lo impreso. False si no se ha podido, y entonces se abre: lo impreso no se pierde nunca.</summary>
    private async Task<bool> SavePrintedAsync(byte[] printed, string title)
    {
        PrintSaving how = _prefs.Printed;
        if (!how.On || how.Folder.Length == 0) return false;
        string name = AutoSave.Name(how.Name, title, DateTime.Now, ++how.Count);
        // Solo se añade a uno hecho por la impresora, y que no esté abierto aquí: al guardarlo después se perdería lo añadido.
        HashSet<string> open = new(_tabs.Select(t => t.Session.FilePath).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        try
        {
            var (path, joined) = await Task.Run(() => AutoSave.Write(how.Folder, name, printed, how.Join ? p => how.Made.Contains(p, StringComparer.OrdinalIgnoreCase) && !open.Contains(p) : null));
            how.Made.Remove(path);
            how.Made.Insert(0, path);
            if (how.Made.Count > 30) how.Made.RemoveRange(30, how.Made.Count - 30);
            _prefs.Save();
            SetStatus(joined ? T($"Lo impreso se ha añadido a «{Path.GetFileName(path)}», en {how.Folder}.") : T($"Lo impreso está en «{Path.GetFileName(path)}», en {how.Folder}."), Paleta.Good);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se ha podido guardar lo impreso en {how.Folder}: {Reason.Of(e)} Se queda abierto aquí."), Paleta.Bad); return false; }
    }

    /// <summary>La impresora ya está puesta: qué se hace con lo que llegue.</summary>
    /// <returns>Si hay que quitarla.</returns>
    private async Task<bool> PrinterFormAsync()
    {
        PrintSaving how = _prefs.Printed;
        bool remove = false;
        var here = new RadioButton { Content = T("Se abre aquí"), GroupName = "impreso", IsChecked = !how.On };
        var alone = new RadioButton { Content = T("Se guarda solo, sin preguntar"), GroupName = "impreso", IsChecked = how.On };
        var (folder, where) = FolderRow(T("Carpeta"), how.Folder.Length > 0 ? how.Folder : Documents(T("Impreso")), T("Dónde se guarda lo que imprimas"));
        var name = new TextBox { Text = Texts.ShownMarks(how.Name) };
        Label example = Muted("");
        void Example() => example.Text = T($"Quedará como «{AutoSave.Name(name.Text ?? "", T("Contrato"), DateTime.Now, how.Count + 1)}.pdf»");
        name.TextChanged += (_, _) => Example();
        var marks = new WrapPanel();
        foreach (string mark in AutoSave.Marks)
        {
            var put = new Button { Content = mark.Trim('{', '}'), Padding = new Thickness(8, 3), Margin = new Thickness(0, 0, 6, 0), FontSize = 12 };
            put.Click += (_, _) => { int at = Math.Clamp(name.CaretIndex, 0, (name.Text ?? "").Length); name.Text = (name.Text ?? "").Insert(at, mark); name.CaretIndex = at + mark.Length; name.Focus(); };
            marks.Children.Add(put);
        }
        var join = new CheckBox { Content = T("Juntar lo que tenga el mismo nombre"), IsChecked = how.Join, FontSize = 13 };
        join.IsCheckedChanged += (_, _) =>
        {
            // Con la hora o un número no habría dos iguales.
            if (join.IsChecked == true && (Texts.Marks(name.Text!) is var marked && (marked.Contains("{hora}") || marked.Contains("{número}")))) name.Text = PrintSaving.Daily;
            else if (join.IsChecked != true && name.Text == PrintSaving.Daily) name.Text = PrintSaving.Usual;
        };
        var saving = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(28, 0, 0, 0), IsVisible = how.On,
            Children = { folder, new Label { Text = T("Nombre"), FontSize = 13 }, name, marks, example, join, Muted(T("Con «Impreso {fecha}», un PDF por día. Nunca se pisa un fichero.")), Muted(T("Solo mientras el programa esté abierto, aunque sea minimizado.")) }
        };
        alone.IsCheckedChanged += (_, _) => saving.IsVisible = alone.IsChecked == true;
        var off = new Button { Content = T("Quitar la impresora…"), Padding = new Thickness(12, 5), Margin = new Thickness(0, 6, 0, 0) };
        off.Click += (_, _) => { remove = true; Dialogs.Current?.Window.Close(); };
        Example();
        var body = new StackPanel { Spacing = 8, Children = { new Label { Text = T($"Lo que imprimas en «{Brand.Name}» desde cualquier programa:"), FontSize = 13, TextWrapping = TextWrapping.Wrap }, here, alone, saving, off } };
        if (!await Dialogs.FormAsync(this, T($"Impresora «{Brand.Name}»"), 480, body, T("Guardar"))) return remove;
        (how.On, how.Folder, how.Name, how.Join) = (alone.IsChecked == true, where(), (name.Text ?? "").Trim() is { Length: > 0 } pattern ? Texts.Marks(pattern) : Texts.Marks(PrintSaving.Usual), join.IsChecked == true);
        _prefs.Save();
        SetStatus(how.On ? T($"Lo que imprimas en «{Brand.Name}» se guardará en {how.Folder}.") : T($"Lo que imprimas en «{Brand.Name}» se abrirá aquí."), Paleta.Good);
        return false;
    }

    // ───────────────────────── La carpeta vigilada ─────────────────────────

    private static string WatchFile => Path.Combine(Preferences.Folder, "vigilada.json");
    private FolderWatch? _watch;
    private DispatcherTimer? _watchClock;
    private bool _watchBusy;
    private string? _watchTrouble;
    /// <summary>Lo último que se ha hecho, para enseñarlo.</summary>
    private readonly List<(string What, string Said)> _watched = [];

    private void StartWatching()
    {
        _watchClock?.Stop();
        (_watch, _watchTrouble) = (null, null);
        Watching how = _prefs.Watched;
        if (!how.On || how.Folder.Length == 0 || how.Out.Length == 0) return;
        Dictionary<string, string> done = [];
        try { if (File.Exists(WatchFile)) done = JsonSerializer.Deserialize(File.ReadAllText(WatchFile), AppJson.Default.DictionaryStringString) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { CrashLog.Write(e); }
        _watch = new FolderWatch(how.Folder, done);
        if (_watch.Broken() is { Count: > 0 } broken)
        {
            foreach (string file in broken) _watched.Insert(0, ($"{DateTime.Now:HH:mm} · {Path.GetFileName(file)}", T("El programa se cerró mientras lo hacía. No se vuelve a intentar: ábrelo tú si lo necesitas.")));
            RememberWatched(_watch);
        }
        _watchClock = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, async (_, _) => await LookAsync());
        _watchClock.Start();
    }

    private void RememberWatched(FolderWatch watch)
    {
        try { Directory.CreateDirectory(Preferences.Folder); File.WriteAllText(WatchFile, JsonSerializer.Serialize(watch.Done, AppJson.Default.DictionaryStringString)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { CrashLog.Write(e); }
    }

    private async Task LookAsync()
    {
        if (_watchBusy || _watch is not { } watch) return;
        _watchBusy = true;
        try
        {
            Watching how = _prefs.Watched;
            IReadOnlyList<string> ready;
            try { ready = await Task.Run(watch.Ready); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Se dice una vez, y se sigue mirando: puede ser un disco que se ha desenchufado.
                if (_watchTrouble is null) SetStatus(T($"La carpeta vigilada no se puede leer: {how.Folder}. {Reason.Sentence(e)}"), Paleta.Bad);
                _watchTrouble = Reason.Sentence(e);
                return;
            }
            if (_watchTrouble is not null) SetStatus(T($"La carpeta vigilada ya se puede leer otra vez: {how.Folder}."), Paleta.Good);
            _watchTrouble = null;
            foreach (string file in ready)
            {
                var fonts = (await _editorReady).Fonts;
                string name = Path.GetFileName(file);
                BatchOutcome result;
                watch.Start(file);
                RememberWatched(watch);
                using var late = new CancellationTokenSource(TimeSpan.FromMinutes(15));
                try { result = (await Task.Run(() => Batch.Run([file], how.Steps, how.Out, fonts, cancel: late.Token, alone: true)))[0]; }
                catch (OperationCanceledException) { result = new(file, [], T("Se ha parado: llevaba más de 15 minutos."), false); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // La de salida no está: no se da por hecho, y se vuelve a probar.
                    if (_watchTrouble is null) SetStatus(T($"No se puede guardar en {how.Out}: {Reason.Of(e)}"), Paleta.Bad);
                    _watchTrouble = Reason.Sentence(e);
                    watch.Again(file);
                    RememberWatched(watch);
                    return;
                }
                catch (Exception e) { CrashLog.Write(e); result = new(file, [], Reason.Sentence(e), false); }
                // Un PDF que ya está como se quiere sale igual: en la carpeta de salida tiene que estar todo.
                string said = result.Message;
                if (result is { Ok: true, Made.Count: 0 })
                {
                    try { said = string.Join("\n", new[] { said, T("No había nada que cambiar: se ha copiado.") }.Where(s => s.Length > 0)); result = result with { Made = [await Task.Run(() => AutoSave.Write(how.Out, Path.GetFileNameWithoutExtension(file), File.ReadAllBytes(file)).Path)] }; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { (said, result) = (Reason.Sentence(e), result with { Ok = false }); }
                }
                if (_watch != watch) return;
                watch.Finish(file);
                RememberWatched(watch);
                _watched.Insert(0, ($"{DateTime.Now:HH:mm} · {name}", result.Ok ? string.Join(", ", result.Made.Select(Path.GetFileName)) + (said.Length > 0 ? "\n" + said : "") : said));
                if (_watched.Count > 30) _watched.RemoveAt(30);
                SetStatus(result.Ok ? result.Look ? T($"Carpeta vigilada: «{name}», hecho, pero míralo. {said}") : T($"Carpeta vigilada: «{name}», hecho.") : T($"Carpeta vigilada: «{name}» no se ha podido hacer. {said}"), result.Ok ? result.Look ? Paleta.Warn : Paleta.Good : Paleta.Bad);
            }
        }
        finally { _watchBusy = false; }
    }

    private async Task WatchFormAsync()
    {
        Watching how = _prefs.Watched;
        // Lo que más se pide, y las acciones que cada uno se ha guardado.
        List<(string Name, List<BatchStep> Steps)> choices =
        [
            (T("Pasar a PDF"), []), (T("Reconocer el texto"), [new("ocr", [])]), (T("Comprimir"), [new("comprimir", [])]),
            .. _prefs.Actions.OrderBy(a => a.Key, StringComparer.CurrentCultureIgnoreCase).Select(a => (a.Key, a.Value.ToList())),
        ];
        if (how.Action.Length > 0 && choices.All(c => c.Name != how.Action)) choices.Add((how.Action, how.Steps));
        var on = new CheckBox { Content = T("Atender una carpeta"), IsChecked = how.On, FontSize = 13 };
        var what = new ComboBox { ItemsSource = choices.Select(c => c.Name).ToList(), SelectedIndex = Math.Max(0, choices.FindIndex(c => c.Name == how.Action)), HorizontalAlignment = HorizontalAlignment.Stretch };
        Label message = Muted("");
        var old = new CheckBox { FontSize = 13, IsVisible = false };
        Func<string> from = () => "";
        void Look()
        {
            int there = 0;
            try { if (Directory.Exists(from())) there = new FolderWatch(from(), []).Count(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            // Si es la misma de antes, lo que hay ya se atendió o se dejó.
            old.IsVisible = there > 0 && !(how.On && from() == how.Folder);
            old.Content = there == 1 ? T("Hacer también el fichero que ya hay") : T($"Hacer también los {there} ficheros que ya hay");
        }
        var (source, picked) = FolderRow(T("Lo que se deje en"), how.Folder.Length > 0 ? how.Folder : Documents(T("Entrada")), T("Qué carpeta se atiende"), () => Look());
        from = picked;
        var (target, to) = FolderRow(T("Se guarda en"), how.Out.Length > 0 ? how.Out : Documents(T("Hecho")), T("Dónde se guarda lo que salga"));
        var set = new StackPanel
        {
            Spacing = 8, IsVisible = how.On,
            Children = { source, old, new Label { Text = T("Qué se hace"), FontSize = 13 }, what, Muted(T("Para hacer otra cosa, guárdala con un nombre en Archivo › Varias acciones seguidas.")), target, Muted(T("Los originales no se tocan. Solo mientras el programa esté abierto, aunque sea minimizado.")) }
        };
        on.IsCheckedChanged += (_, _) => set.IsVisible = on.IsChecked == true;
        Look();
        var body = new StackPanel { Spacing = 10, Children = { on, set, message } };
        if (_watchTrouble is not null) body.Children.Add(new Label { Text = T($"Ahora no se puede: {_watchTrouble}"), FontSize = 12, Foreground = Paleta.Bad, TextWrapping = TextWrapping.Wrap });
        if (_watched.Count > 0) body.Children.Add(new StackPanel { Spacing = 4, Children = { new Label { Text = T("Lo último"), FontWeight = FontWeight.SemiBold, FontSize = 13 }, new ScrollViewer { MaxHeight = 160, Content = Rows(_watched) } } });
        bool ok = await Dialogs.FormAsync(this, T("Carpeta vigilada"), 500, body, T("Guardar"), () =>
        {
            if (on.IsChecked != true) return true;
            // Con la misma carpeta, lo que sale volvería a entrar.
            if (!string.Equals(Path.GetFullPath(from()).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(to()).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return true;
            (message.Text, message.Foreground) = (T("Tienen que ser dos carpetas distintas."), Paleta.Bad);
            return false;
        });
        if (!ok) return;
        await SetWatchAsync(on.IsChecked == true, from(), to(), choices[Math.Max(0, what.SelectedIndex)].Name, choices[Math.Max(0, what.SelectedIndex)].Steps, !old.IsVisible || old.IsChecked == true);
    }

    /// <param name="old">Hacer también lo que ya hay en la carpeta.</param>
    private async Task SetWatchAsync(bool on, string from, string to, string action, List<BatchStep> steps, bool old)
    {
        (_prefs.Watched.On, _prefs.Watched.Folder, _prefs.Watched.Out, _prefs.Watched.Action, _prefs.Watched.Steps) = (on, from, to, action, steps);
        _prefs.Save();
        if (!on) { StartWatching(); SetStatus(T("Ya no se atiende ninguna carpeta.")); return; }
        try
        {
            await Task.Run(() => { Directory.CreateDirectory(from); Directory.CreateDirectory(to); });
            StartWatching();
            if (!old) { _watch!.Skip(); RememberWatched(_watch); }
            SetStatus(T($"Lo que dejes en {from} saldrá en {to}."), Paleta.Good);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se puede usar esa carpeta: {Reason.Of(e)}"), Paleta.Bad); }
    }
}

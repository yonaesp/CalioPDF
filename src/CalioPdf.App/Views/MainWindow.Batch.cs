using CalioPdf.Core.Documents;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Tools;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Varias herramientas seguidas sobre varios ficheros, y lo que llega de fuera: el Explorador o una segunda apertura.</summary>
public sealed partial class MainWindow
{
    // ───────────────────────── Lo que llega de fuera ─────────────────────────

    private readonly List<string> _arriving = [];
    private DispatcherTimer? _arrival;

    /// <summary>Los argumentos de esta apertura o de otra: ficheros para abrir, <c>--juntar</c>, <c>--imprimir</c>, <c>--firmar</c> o <c>--con herramienta</c>.</summary>
    public void Receive(string[] args) => Dispatcher.UIThread.Post(() =>
    {
        string[] files = [.. args.Where(a => !a.StartsWith("--", StringComparison.Ordinal) && File.Exists(a)).Select(Path.GetFullPath)];
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        int with = Array.IndexOf(args, "--con");
        if (args.Contains("--juntar"))
        {
            // El Explorador lanza el programa una vez por fichero elegido: se espera a que lleguen todos.
            _arriving.AddRange(files);
            _arrival ??= new DispatcherTimer(TimeSpan.FromMilliseconds(900), DispatcherPriority.Background, (_, _) =>
            {
                _arrival!.Stop();
                string[] all = [.. _arriving.Distinct().OrderBy(p => Path.GetFileName(p), StringComparer.CurrentCultureIgnoreCase)];
                _arriving.Clear();
                if (all.Length > 1 && all.All(f => Path.GetExtension(f).Equals(".pdf", StringComparison.OrdinalIgnoreCase))) _ = CombinePathsAsync(all);
                else if (all.Length == 1) _ = OpenArrivedAsync(all);
                else if (all.Select(ToolForm.OddName).FirstOrDefault(o => o is not null) is { } odd) SetStatus(odd, Paleta.Bad);
                else if (all.Length > 1 && ToolCatalog.Find("crear-desde-ficheros") is { } create) _ = OpenToolAsync(create, new Dictionary<string, string> { ["ficheros"] = string.Join('\n', all) });
            });
            _arrival.Stop();
            _arrival.Start();
            return;
        }
        // Lo que se pide para un fichero solo se hace si ese fichero se ha abierto: con otro delante, firmaría o cambiaría el que no es.
        Func<Task>? next = args.Contains("--firmar") ? () => SignWithCertificateAsync() : args.Contains("--imprimir") ? () => PrintAsync() : with >= 0 && with + 1 < args.Length && ToolCatalog.Find(args[with + 1]) is { } tool ? () => OpenToolAsync(tool) : null;
        _ = ArriveAsync(files, next);
    }, DispatcherPriority.Background);

    private async Task ArriveAsync(string[] files, Func<Task>? next)
    {
        if (!await OpenArrivedAsync(files) || next is null) return;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        while (Busy) await Task.Delay(100);
        // Lo pedido es para ese fichero: si entretanto hay otro delante, no se hace.
        if (_session is { } now && IsAt(now, files[^1])) await next();
    }

    // ───────────────────────── Lotes ─────────────────────────

    private async Task RunBatchAsync(IReadOnlyList<string>? start = null, List<BatchStep>? firstSteps = null)
    {
        var steps = new List<BatchStep>(firstSteps ?? []);
        IReadOnlyList<string> files = start ?? (_session?.FilePath is { } open ? [open] : []);
        string? folder = null;
        var message = new Label { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, IsVisible = false };
        void Say(string text, IBrush color) => (message.Text, message.Foreground, message.IsVisible) = (text, color, text.Length > 0);

        var list = new StackPanel { Spacing = 2 };
        var saved = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = T("Una acción guardada…") };
        var where = new Label { VerticalAlignment = VerticalAlignment.Center, Foreground = Paleta.TextMuted, TextTrimming = TextTrimming.CharacterEllipsis };
        var name = new TextBox { PlaceholderText = T("Guardar estos pasos con un nombre (opcional)"), FontSize = 13 };
        void ShowFolder() => where.Text = folder ?? (files.Count > 0 ? Path.Combine(Path.GetDirectoryName(files[0])!, "Hechos") : T("Una carpeta «Hechos» junto a los ficheros"));
        void ShowSteps()
        {
            list.Children.Clear();
            if (steps.Count == 0) list.Children.Add(Muted(T("Añade lo que quieres hacer con cada fichero, en su orden.")));
            for (int n = 0; n < steps.Count; n++)
            {
                int at = n;
                Button Act(string icon, string tip, Action act, bool enabled = true)
                {
                    var button = new Button { Content = Icons.Make(icon, 14), Background = Brushes.Transparent, Padding = new Thickness(7, 5), IsEnabled = enabled };
                    ToolTip.SetTip(button, tip);
                    button.Click += (_, _) => act();
                    return button;
                }
                DocumentTool? tool = ToolCatalog.Find(steps[at].Tool);
                var row = new DockPanel { Children = { Docked(new StackPanel { Orientation = Orientation.Horizontal, Children =
                {
                    Act(Icons.Tools, T("Cambiar sus opciones"), async () => { if (await AskStepAsync(tool!, steps[at].Values) is { } values) steps[at] = new(steps[at].Tool, values); }, tool?.Fields.Count > 0),
                    Act(Icons.Up, T("Antes"), () => { (steps[at - 1], steps[at]) = (steps[at], steps[at - 1]); ShowSteps(); }, at > 0),
                    Act(Icons.Trash, T("Quitar"), () => { steps.RemoveAt(at); ShowSteps(); })
                } }, Dock.Right), new Label { Text = $"{at + 1}. {steps[at].Name}", VerticalAlignment = VerticalAlignment.Center } } };
                list.Children.Add(row);
            }
        }
        void ShowSaved() { saved.Items.Clear(); foreach (string action in _prefs.Actions.Keys.Order()) saved.Items.Add(action); saved.IsVisible = saved.Items.Count > 0; }
        saved.SelectionChanged += (_, _) =>
        {
            if (saved.SelectedItem is not string action || !_prefs.Actions.TryGetValue(action, out var own)) return;
            steps.Clear();
            steps.AddRange(own.Select(s => new BatchStep(s.Tool, new(s.Values))));
            name.Text = action;
            ShowSteps();
        };
        var add = new Button { Content = T("Añadir un paso"), Padding = new Thickness(12, 5) };
        var flyout = new MenuFlyout();
        foreach (var group in Batch.Steps.GroupBy(t => t.Group))
        {
            var level = new MenuItem { Header = group.Key };
            foreach (DocumentTool tool in group)
            {
                var item = new MenuItem { Header = tool.Name, Icon = Icons.Make(Icons.Find(tool.Icon), 14) };
                item.Click += async (_, _) => { if (await AskStepAsync(tool, null) is { } values) { steps.Add(new(tool.Id, values)); Say("", Paleta.TextMuted); ShowSteps(); } };
                level.Items.Add(item);
            }
            flyout.Items.Add(level);
        }
        add.Flyout = flyout;
        var choose = new Button { Content = T("Elegir…"), Padding = new Thickness(12, 5), Margin = new Thickness(0, 0, 10, 0) };
        choose.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Dónde se guarda lo que salga") });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) { folder = path; ShowFolder(); }
        };
        ShowSteps(); ShowSaved(); ShowFolder();
        Label Title(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 14, Margin = new Thickness(0, 6, 0, 0) };
        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Title(T("Qué se hace")), saved, list, add, name,
                Title(T("Con qué ficheros")), ToolForm.FileList((Window)this, T("Ficheros"), ["pdf", .. Importer.Extensions.Select(e => e[1..])], files, all => { files = all; ShowFolder(); }),
                Title(T("Dónde se guarda")), new DockPanel { Children = { Docked(choose, Dock.Left), where } }, Muted(T("Los originales no se tocan.")), message
            }
        };
        bool ok = await Dialogs.FormAsync(this, T("Varias acciones seguidas"), 560, body, T("Empezar"), () =>
        {
            if (steps.Count == 0) { Say(T("Añade al menos un paso."), Paleta.Bad); return false; }
            if (files.Count == 0) { Say(T("Añade los ficheros."), Paleta.Bad); return false; }
            return true;
        });
        // Lo escrito se guarda aunque al final no se empiece; las contraseñas, nunca.
        if (ok && (name.Text ?? "").Trim() is { Length: > 0 } title)
        {
            _prefs.Actions[title] = [.. steps.Select(s => new BatchStep(s.Tool, s.Values.Where(v => ToolCatalog.Find(s.Tool)?.Fields.FirstOrDefault(f => f.Key == v.Key)?.Kind != FieldKind.Password).ToDictionary()))];
            _prefs.Save();
        }
        if (!ok) return;
        await DoBatchAsync(files, steps, folder ?? Path.Combine(Path.GetDirectoryName(files[0])!, "Hechos"));
    }

    private async Task<IReadOnlyList<BatchOutcome>> DoBatchAsync(IReadOnlyList<string> files, IReadOnlyList<BatchStep> steps, string folder)
    {
        var fonts = (await _editorReady).Fonts;
        SetStatus(T("Trabajando… Esc para parar."));
        IReadOnlyList<BatchOutcome> results;
        using var stop = new CancellationTokenSource();
        _job = stop;
        try { results = await Task.Run(() => Batch.Run(files, steps, folder, fonts, text => Dispatcher.UIThread.Post(() => SetStatus(text)), stop.Token)); }
        catch (OperationCanceledException) { SetStatus(T($"Parado. Lo que ya estaba hecho, en {folder}.")); return []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se ha podido: {Reason.Of(e)}"), Paleta.Bad); return []; }
        finally { _job = null; }
        int good = results.Count(r => r.Ok), look = results.Count(r => r is { Ok: true, Look: true });
        SetStatus((good == results.Count ? T($"Hechos {Plural(good, T("fichero"), T("ficheros"))}, en {folder}.") : T($"{Plural(good, T("bien"), T("bien"))} y {results.Count - good} sin hacer. Lo hecho está en {folder}."))
            + (look == 0 ? "" : results.Count(r => r is { Ok: true, Nothing: true }) == look ? T($" En {Plural(look, T("fichero"), T("ficheros"))} un paso no ha encontrado nada que hacer: míralo antes de enviarlo.")
                : T($" En {Plural(look, T("fichero"), T("ficheros"))} queda algo que mirar antes de enviarlo: lo dice debajo.")), good == results.Count && look == 0 ? Paleta.Good : Paleta.Warn);
        LastReport = [.. results.Select(r => (Path.GetFileName(r.File), r.Ok ? string.Join(", ", r.Made.Select(Path.GetFileName)) + (r.Message.Length > 0 ? "\n" + r.Message : "") : r.Message))];
        if (_testing) return results;
        var rows = Rows(LastReport);
        if (await Dialogs.FormAsync(this, good == results.Count && look == 0 ? T("Terminado") : T("Terminado, con avisos"), 560, new ScrollViewer { MaxHeight = Dialogs.Room(this, 420), Padding = new Thickness(0, 0, 14, 0), Content = rows }, T("Abrir la carpeta")) && OperatingSystem.IsWindows())
            if (OperatingSystem.IsMacOS()) Mac.MacServices.OpenFolder(folder); else if (Brand.Linux) Linux.LinuxServices.OpenFolder(folder); else Windows.Explorer.Open(folder);
        return results;
    }

    /// <summary>Pregunta las opciones de una herramienta sin usarla todavía.</summary>
    private async Task<Dictionary<string, string>?> AskStepAsync(DocumentTool tool, IReadOnlyDictionary<string, string>? start)
    {
        if (tool.Fields.Count == 0) return [];
        var form = new ToolForm(tool with { Accept = T("Añadir"), Preview = tool.Preview && _session is not null }, tool.Preview ? _session : null, _pages.Count > 0 ? CurrentPage() : 0, (await _editorReady).Fonts, start ?? Remembered(tool), (_, _, _) => Task.FromResult<string?>(null), this);
        await form.ShowDialog(Dialogs.Current?.Window ?? (Window)this);
        return form.Accepted ? new(form.Values) : null;
    }
}

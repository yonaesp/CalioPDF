using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>El formulario de una herramienta, hecho a partir de sus campos. Si tiene vista previa, enseña cómo queda la página. No se cierra
/// hasta que la herramienta acaba bien: si algo falta, se dice aquí mismo y no se pierde lo escrito.</summary>
public sealed class ToolForm : Window
{
    private readonly double _formWidth;
    private const double PreviewWidth = 340;
    /// <summary>Menos en una pantalla baja: el formulario entero tiene que caber.</summary>
    private readonly double _previewHeight;
    private readonly DocumentTool _tool;
    private readonly DocumentSession? _session;
    private readonly FontResolver _fonts;
    private readonly List<(ToolField Field, Control Row)> _rows = [];
    private readonly Label _message = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, IsVisible = false };
    private readonly Image _image = new() { Stretch = Stretch.Uniform, MaxWidth = PreviewWidth };
    private readonly Label _pageText = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Paleta.TextMuted, FontSize = 12 };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly Button _ok, _cancel;
    private readonly CancellationTokenSource _closed = new();
    private int _page, _asked, _count = 1;
    private (int Page, byte[] Bytes)? _single;
    private bool _running;
    private readonly List<(ToolField Field, TextBox Box)> _again = [];

    public Dictionary<string, string> Values { get; }
    public bool Accepted { get; private set; }
    internal Button OkButton => _ok;

    /// <param name="run">Hace el trabajo y devuelve el motivo si no ha podido; null si ha ido bien.</param>
    public ToolForm(DocumentTool tool, DocumentSession? session, int page, FontResolver fonts, IReadOnlyDictionary<string, string>? start,
        Func<IReadOnlyDictionary<string, string>, Action<string>, CancellationToken, Task<string?>> run, Window owner)
    {
        _image.MaxHeight = _previewHeight = Dialogs.Room(owner, 440, 130);
        (_tool, _session, _page, _fonts) = (tool, session, page, fonts);
        Values = tool.Defaults();
        _count = tool.Creates ? 1 : session?.PageCount ?? 1;
        if (tool.Creates) _page = 0;
        foreach (var (key, value) in start ?? new Dictionary<string, string>()) if (Values.ContainsKey(key)) Values[key] = value;
        bool preview = tool.Preview && (session is not null || tool.Creates);
        _formWidth = tool.Fields.Any(f => f.Kind == FieldKind.Table) ? 500 : 330;
        Title = tool.Name;
        Width = _formWidth + 40 + (preview ? PreviewWidth + 24 : 0);
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Paleta.Chrome;

        var form = new StackPanel { Spacing = 12, Width = _formWidth - 16, Margin = new Thickness(0, 0, 16, 0) };
        if (tool.Description.Length > 0) form.Children.Add(new Label { Text = tool.Description + (tool.Description.EndsWith('…') ? "" : "."), TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMuted, FontSize = 12.5 });
        foreach (ToolField field in tool.Fields)
        {
            Control row = Row(field);
            if (field.Section is { } section) row = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { new Label { Text = section, FontWeight = FontWeight.SemiBold, FontSize = 14 }, row } };
            _rows.Add((field, row));
            form.Children.Add(row);
        }
        _cancel = new Button { Content = T("Cancelar"), Padding = new Thickness(14, 6), IsCancel = true };
        _ok = new Button { Content = tool.Id == "tachar-datos" && session is not null ? T("Buscar") : tool.Accept, Padding = new Thickness(14, 6), IsDefault = true, Background = Paleta.AccentBrush, Foreground = Brushes.White };
        _cancel.Click += (_, _) => Close();
        _ok.Click += async (_, _) =>
        {
            if (_running) return;
            if (_again.FirstOrDefault(a => a.Field.Shown(Values) && Values[a.Field.Key].Length > 0 && a.Box.Text != Values[a.Field.Key]) is { Box: { } wrong })
            {
                Say(T("Las dos contraseñas no son iguales: escríbela otra vez."), Paleta.Bad);
                wrong.Focus();
                wrong.SelectAll();
                return;
            }
            _running = true;
            _weighing?.Cancel();
            _ok.IsEnabled = false;
            Say(T("Trabajando…"), Paleta.TextMuted);
            string? problem = await run(Values, text => Dispatcher.UIThread.Post(() => { if (_running) Say(text, Paleta.TextMuted); }), _closed.Token);
            _running = false;
            _ok.IsEnabled = true;
            if (problem is null) { Accepted = true; Close(); }
            else { Say(problem, Paleta.Bad); if (_tool.Weighs) _ = WeighAsync(); }
        };
        // Si lo primero es escribir, el cursor ya está ahí.
        Opened += (_, _) =>
        {
            if (_rows.FirstOrDefault(r => r.Row.IsVisible) is { Field.Kind: FieldKind.Text or FieldKind.Lines or FieldKind.Password, Row: { } first }) first.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus();
        };
        Closed += (_, _) => { _closed.Cancel(); _weighing?.Cancel(); _timer.Stop(); (_image.Source as IDisposable)?.Dispose(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _cancel, _ok } };
        // Con muchos campos se desplaza el formulario; los botones siempre están a la vista.
        // Con el ancho fijo: un aviso largo empujaba la vista previa fuera de la ventana.
        var left = new DockPanel { Width = _formWidth, Children = { Dock(new StackPanel { Spacing = 10, Margin = new Thickness(0, 14, 0, 0), Children = { _weight, _message, buttons } }), new ScrollViewer { Content = form, MaxHeight = Dialogs.Room(owner, 520, 180), MinHeight = preview ? _previewHeight - 50 : 0 } } };
        var root = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, Margin = new Thickness(20) };
        root.Children.Add(left);
        if (preview) root.Children.Add(Preview());
        Content = root;
        _timer.Tick += (_, _) => { _timer.Stop(); if (_tool.Preview) _ = RefreshAsync(); if (_tool.Weighs) _ = WeighAsync(); };
        ShowRows();
        if (preview) _ = RefreshAsync();
        if (tool.Weighs) _ = WeighAsync();

        static Control Dock(Control control) { DockPanel.SetDock(control, Avalonia.Controls.Dock.Bottom); return control; }
    }

    private void Say(string text, IBrush color) => (_message.Text, _message.Foreground, _message.IsVisible) = (text, color, text.Length > 0);

    private void Set(string key, string value)
    {
        if (Values[key] == value) return;
        Values[key] = value;
        // Al escribir puede sobrar un aviso o una casilla: la ventana no encoge, o el botón se va de debajo del ratón.
        if (IsVisible) MinHeight = Math.Max(MinHeight, ClientSize.Height);
        if (!_running) Say("", Paleta.TextMuted);
        ShowRows();
        if (_tool.Weighs) _weighing?.Cancel();
        if (_tool.Preview || _tool.Weighs) { _timer.Stop(); _timer.Start(); }
    }

    private readonly Label _weight = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, IsVisible = false };
    private CancellationTokenSource? _weighing;

    /// <summary>Cuánto va a ocupar con lo elegido. No se calcula a ojo: se hace, y se mira lo que sale.</summary>
    private async Task WeighAsync()
    {
        if (_session is not { } session || _closed.IsCancellationRequested) return;
        _weighing?.Cancel();
        var mine = _weighing = new CancellationTokenSource();
        Settled = false;
        var values = new Dictionary<string, string>(Values);
        byte[] source = session.Bytes;
        string now = PageTools.Size(source.Length);
        (_weight.Text, _weight.IsVisible) = (T($"Ahora ocupa {now}. Calculando cómo quedaría…"), true);
        string? said = null;
        try
        {
            byte[]? made = await Task.Run(() => ToolCatalog.Run(_tool, new ToolInput(source, session.DisplayName, values, _fonts) { Cancel = mine.Token }).Document, mine.Token);
            said = made is null ? T($"Ahora ocupa {now}, y así no bajaría.") : T($"Ahora ocupa {now}. Quedaría en {PageTools.Size(made.Length)}, un {100 - 100.0 * made.Length / source.Length:0} % menos.");
        }
        // Si no se puede calcular, no se dice nada: el motivo saldrá al hacerlo.
        catch (Exception e) when (e is not OutOfMemoryException) { }
        if (mine != _weighing || mine.IsCancellationRequested) return;
        (_weight.Text, _weight.IsVisible) = (said, said is not null);
        Settled = true;
    }

    private void ShowRows() { foreach (var (field, row) in _rows) row.IsVisible = field.Shown(Values); }

    private Control Row(ToolField field)
    {
        string value = Values[field.Key];
        Control Labelled(Control control) => new StackPanel { Spacing = 4, Children = { new Label { Text = field.Label, FontSize = 12.5, Foreground = Paleta.TextMain }, control } };
        Control Beside(Control control)
        {
            DockPanel.SetDock(control, Avalonia.Controls.Dock.Right);
            return new DockPanel { Children = { control, new Label { Text = field.Label, FontSize = 12.5, Foreground = Paleta.TextMain, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap } } };
        }
        switch (field.Kind)
        {
            case FieldKind.Check:
                var check = new CheckBox { Content = new Label { Text = field.Label, TextWrapping = TextWrapping.Wrap }, IsChecked = value == "sí", FontSize = 13, MinHeight = 26 };
                if (field.Hint is not null) ToolTip.SetTip(check, field.Hint);
                check.IsCheckedChanged += (_, _) => Set(field.Key, check.IsChecked == true ? "sí" : "no");
                return check;
            case FieldKind.Choice:
                var combo = new ComboBox { ItemsSource = field.Choices.Select(c => c.Text).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 13 };
                combo.SelectedIndex = Math.Max(0, field.Choices.ToList().FindIndex(c => c.Value == value));
                combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) Set(field.Key, field.Choices[combo.SelectedIndex].Value); };
                return Labelled(combo);
            case FieldKind.Number:
                double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double start);
                var number = new NumberBox { Minimum = (decimal)field.Min, Maximum = (decimal)field.Max, Increment = (decimal)field.Step, Value = (decimal)start, FormatString = "0.##", Width = 128, FontSize = 13 };
                number.ValueChanged += (_, _) => { if (number.Value is { } v) Set(field.Key, v.ToString(CultureInfo.InvariantCulture)); };
                return Beside(number);
            case FieldKind.Color:
                return Beside(FormatControls.ColorButton(value, false, field.Label, hex => Set(field.Key, hex ?? value)));
            case FieldKind.File:
                var name = new Label { Text = value.Length > 0 ? Path.GetFileName(value) : T("Sin elegir"), Foreground = Paleta.TextMuted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 0, 0) };
                var choose = new Button { Content = T("Elegir…"), Padding = new Thickness(12, 5) };
                choose.Click += async (_, _) =>
                {
                    var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        Title = field.Label, FileTypeFilter = [new FilePickerFileType(field.Label) { Patterns = [.. field.Extensions.Select(e => "*." + e)] }]
                    });
                    if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
                    name.Text = Path.GetFileName(path);
                    Set(field.Key, path);
                };
                DockPanel.SetDock(choose, Avalonia.Controls.Dock.Left);
                var none = new Button { Content = Icons.Make(Icons.Trash, 14), Background = Brushes.Transparent, Padding = new Thickness(8, 5), IsVisible = field.Keep };
                ToolTip.SetTip(none, T("Sin fichero"));
                none.Click += (_, _) => { name.Text = T("Sin elegir"); Set(field.Key, ""); };
                DockPanel.SetDock(none, Avalonia.Controls.Dock.Right);
                return Labelled(new DockPanel { Children = { choose, none, name } });
            case FieldKind.Files: return Labelled(FileList(this, field.Label, field.Extensions, Values[field.Key].Split(['\n', '*'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), paths => Set(field.Key, string.Join('\n', paths)), pages: _tool.Id is "combinar" or "crear-desde-ficheros"));
            case FieldKind.Table: return Table(field);
            default:
                var box = new TextBox { Text = value, PlaceholderText = field.Hint ?? (field.Kind == FieldKind.Pages ? T("Todas. O, por ejemplo: 1-3, 7, 10-") : null), FontSize = 13 };
                if (field.Hint is { Length: > 40 }) ToolTip.SetTip(box, field.Hint);
                if (field.Kind == FieldKind.Lines) (box.AcceptsReturn, box.MinHeight, box.MaxHeight) = (true, 64, 120);
                if (field.Kind == FieldKind.Password) { box.PasswordChar = '●'; box.Classes.Add("revealPasswordButton"); }
                box.TextChanged += (_, _) => Set(field.Key, box.Text ?? "");
                if (field.Twice)
                {
                    // Con una letra mal puesta, el documento no se vuelve a abrir.
                    var again = new TextBox { Text = value, PlaceholderText = T("Escríbela otra vez"), FontSize = 13, PasswordChar = '●', IsEnabled = value.Length > 0 };
                    again.Classes.Add("revealPasswordButton");
                    AutomationProperties.SetName(again, T("Escríbela otra vez"));
                    box.TextChanged += (_, _) => again.IsEnabled = !string.IsNullOrEmpty(box.Text);
                    again.TextChanged += (_, _) => { if (!_running) Say("", Paleta.TextMuted); };
                    _again.Add((field, again));
                    return Labelled(new StackPanel { Spacing = 6, Children = { box, again } });
                }
                return Labelled(box);
        }
    }

    /// <summary>Una tabla de datos: una fila por concepto, con su botón para quitarla, y otra para añadir.</summary>
    private Control Table(ToolField field)
    {
        string[] fresh = (field.Hint ?? "").Split('|');
        List<string[]> data = [.. Values[field.Key].Split('\n').Where(r => r.Trim().Length > 0).Select(r => r.Split('\t')).Select(r => field.Columns.Select((_, n) => n < r.Length ? r[n] : "").ToArray())];
        var list = new StackPanel { Spacing = 4 };
        string widths = string.Join(",", field.Columns.Select(c => c.Width.ToString(CultureInfo.InvariantCulture) + "*")) + ",28";
        void Changed() => Set(field.Key, string.Join('\n', data.Select(r => string.Join('\t', r.Select(c => c.Replace('\t', ' ').Replace('\n', ' '))))));
        void Draw(bool focus)
        {
            list.Children.Clear();
            var head = new Avalonia.Controls.Grid { ColumnDefinitions = new ColumnDefinitions(widths), ColumnSpacing = 4 };
            for (int c = 0; c < field.Columns.Count; c++) { var name = new Label { Text = field.Columns[c].Name, FontSize = 11.5, Foreground = Paleta.TextMuted }; Avalonia.Controls.Grid.SetColumn(name, c); head.Children.Add(name); }
            list.Children.Add(head);
            foreach (string[] row in data)
            {
                var line = new Avalonia.Controls.Grid { ColumnDefinitions = new ColumnDefinitions(widths), ColumnSpacing = 4 };
                for (int c = 0; c < field.Columns.Count; c++)
                {
                    int column = c;
                    var cell = new TextBox { Text = row[c], FontSize = 12.5, MinWidth = 0, Padding = new Thickness(6, 5), TextWrapping = c == 0 || field.Columns[c].Width > 2 ? TextWrapping.Wrap : TextWrapping.NoWrap };
                    cell.TextChanged += (_, _) => { row[column] = cell.Text ?? ""; Changed(); };
                    Avalonia.Controls.Grid.SetColumn(cell, c);
                    line.Children.Add(cell);
                    if (focus && c == 0 && ReferenceEquals(row, data[^1])) Dispatcher.UIThread.Post(() => cell.Focus());
                }
                var remove = new Button { Content = Icons.Make(Icons.Trash, 13), Background = Brushes.Transparent, Padding = new Thickness(5), VerticalAlignment = VerticalAlignment.Center, IsEnabled = data.Count > 1 };
                ToolTip.SetTip(remove, T("Quitar esta fila"));
                remove.Click += (_, _) => { data.Remove(row); Draw(false); Changed(); };
                Avalonia.Controls.Grid.SetColumn(remove, field.Columns.Count);
                line.Children.Add(remove);
                list.Children.Add(line);
            }
        }
        string[] New() => [.. field.Columns.Select((_, n) => fresh.Length == field.Columns.Count - 1 && n > 0 ? fresh[n - 1] : "")];
        if (data.Count == 0) data.Add(New());
        var add = new Button { Content = T("Añadir otra fila"), Padding = new Thickness(12, 5) };
        add.Click += (_, _) => { data.Add(New()); Draw(true); };
        Draw(false);
        return new StackPanel { Spacing = 6, Children = { list, add } };
    }

    /// <summary>Un fichero de la lista y qué páginas se cogen de él; vacío, todas.</summary>
    private sealed class Piece(string entry)
    {
        public string Path { get; } = entry.Split('\t')[0];
        public string Pages { get; set; } = entry.Contains('\t') ? entry.Split('\t')[1] : "";
        public string Entry => Pages.Trim().Length > 0 ? $"{Path}\t{Pages.Trim()}" : Path;
    }

    /// <summary>Por qué un fichero no puede ir en una lista; null, si puede. La lista se guarda en un texto, separada por saltos de línea o «*», y en Linux y en Mac un nombre puede llevarlos: se leería como otro fichero.</summary>
    internal static string? OddName(string path) => path.IndexOfAny(['\n', '\r', '\t', '*']) < 0 ? null
        : T($"«{ForeignFile.SafeName(Path.GetFileName(path))}» no se puede usar: su nombre o su carpeta lleva un «*», un tabulador o un salto de línea. Cámbiaselo antes.");

    /// <summary>Varios ficheros: se añaden, se quitan y se cambian de orden. Se ve la primera página de cada uno.</summary>
    /// <param name="pages">Se puede decir qué páginas de cada uno.</param>
    internal static Control FileList(Window owner, string title, IReadOnlyList<string> extensions, IEnumerable<string> start, Action<IReadOnlyList<string>> changed, bool pages = false)
    {
        var paths = new System.Collections.ObjectModel.ObservableCollection<Piece>(start.Select(s => new Piece(s)));
        var odd = new Label { FontSize = 12, Foreground = Paleta.Bad, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        void Put(string path)
        {
            if (OddName(path) is null) { paths.Add(new Piece(path)); return; }
            (odd.Text, odd.IsVisible) = (OddName(path), true);
        }
        var list = new ListBox { Height = pages ? 210 : 150, FontSize = 12.5, ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Piece>((p, scope) =>
        {
            if (p is null) return null;
            var name = new Label { Text = Path.GetFileName(p.Path), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(name, p.Path);
            if (!pages) return name;
            var picture = new Image { Width = 30, Height = 38, Stretch = Stretch.Uniform };
            var count = new Label { FontSize = 11.5, Foreground = Paleta.TextMuted };
            var range = new TextBox { Text = p.Pages, PlaceholderText = T("todas", "páginas"), Width = 86, FontSize = 12, MinHeight = 26, Padding = new Thickness(6, 3), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(range, T("Qué páginas: 1-3, 5, 8-"));
            Avalonia.Automation.AutomationProperties.SetName(range, T("Páginas") + ": " + Path.GetFileName(p.Path));
            range.TextChanged += (_, _) => { if (p.Pages == (range.Text ?? "")) return; p.Pages = range.Text ?? ""; Changed(); };
            _ = ShowFirstPageAsync(p.Path, picture, count);
            DockPanel.SetDock(picture, Dock.Left);
            DockPanel.SetDock(range, Dock.Right);
            return new DockPanel { Children = { new Border { Child = picture, Margin = new Thickness(0, 0, 8, 0), [DockPanel.DockProperty] = Dock.Left }, range, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Children = { name, count } } } };
        }), ItemsSource = paths, Background = Paleta.Workspace };
        list.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x)) { Setters = { new Avalonia.Styling.Setter(PaddingProperty, new Thickness(8, pages ? 3 : 6)) } });
        Button Act(string icon, string tip, Action act)
        {
            var button = new Button { Content = Icons.Make(icon, 14), Background = Brushes.Transparent, Padding = new Thickness(8, 5) };
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) => act();
            return button;
        }
        void Changed() => changed([.. paths.Select(p => p.Entry)]);
        void Shift(int step)
        {
            int at = list.SelectedIndex, to = at + step;
            if (at < 0 || to < 0 || to >= paths.Count) return;
            paths.Move(at, to);
            list.SelectedIndex = to;
            Changed();
        }
        var add = new Button { Content = T("Añadir…"), Padding = new Thickness(12, 5) };
        add.Click += async (_, _) =>
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = true, FileTypeFilter = [new FilePickerFileType(T("Ficheros que se pueden usar")) { Patterns = [.. extensions.Select(e => "*." + e)] }] });
            foreach (var f in files) if (f.TryGetLocalPath() is { } path) Put(path);
            Changed();
        };
        DragDrop.SetAllowDrop(list, true);
        list.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            foreach (string path in (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>())
                if (extensions.Contains(Path.GetExtension(path).TrimStart('.').ToLowerInvariant())) Put(path);
            Changed();
        });
        var side = new StackPanel { Orientation = Orientation.Horizontal, Children = { Act(Icons.Up, T("Subir"), () => Shift(-1)), Act(Icons.Down, T("Bajar"), () => Shift(1)), Act(Icons.Trash, T("Quitar"), () => { if (list.SelectedIndex >= 0) { paths.RemoveAt(list.SelectedIndex); Changed(); } }), add } };
        side.HorizontalAlignment = HorizontalAlignment.Right;
        return new StackPanel { Spacing = 6, Children = { list, odd, side } };
    }

    private Control Preview()
    {
        Button Arrow(string icon, string tip, int step)
        {
            var button = new Button { Content = Icons.Make(icon, 14), Background = Brushes.Transparent, Padding = new Thickness(8, 4) };
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) => { _page = Math.Clamp(_page + step, 0, _count - 1); _ = RefreshAsync(); };
            return button;
        }
        return new StackPanel
        {
            Width = PreviewWidth, Spacing = 6,
            Children =
            {
                new Border { Background = Paleta.Workspace, Width = PreviewWidth, Height = _previewHeight, Child = new Border { Child = _image, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8) } },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, IsVisible = _count > 1 || _tool.Creates, Children = { Arrow(Icons.Prev, T("Página anterior"), -1), _pageText, Arrow(Icons.Next, T("Página siguiente"), +1) } }
            }
        };
    }

    /// <summary>La última vista previa pedida ya está pintada (lo esperan las pruebas).</summary>
    internal bool Settled { get; private set; } = true;

    private async Task RefreshAsync()
    {
        if (_session is null && !_tool.Creates) return;
        Settled = false;
        int turn = ++_asked, page = _page, count = _count, made = 1;
        _pageText.Text = T($"Página {page + 1} de {count}");
        byte[] source = _tool.Creates ? [] : _session!.Bytes;
        var values = new Dictionary<string, string>(Values);
        var known = _single;
        double scaling = RenderScaling;
        var (bitmap, single, problem) = await Task.Run(() =>
        {
            byte[]? one = known?.Page == page ? known.Value.Bytes : null;
            string? why = null;
            if (_tool.Creates)
            {
                try
                {
                    if (ToolCatalog.Run(_tool, new ToolInput([], "", values, _fonts) { Preview = (page, count), Cancel = _closed.Token }).Document is not { } whole) return ((PageBitmap?)null, null, null);
                    using PdfiumDocument render = PdfiumDocument.Open(whole);
                    made = render.PageCount;
                    page = Math.Min(page, made - 1);
                    var (w, h) = render.GetGeometry(page).Displayed;
                    return (render.Render(page, Math.Min(PreviewWidth / w, _previewHeight / h) * scaling), null, null);
                }
                catch (Exception e) when (e is not OutOfMemoryException) { return ((PageBitmap?)null, null, e is OperationCanceledException ? null : Reason.Of(e)); }
            }
            try
            {
                one ??= count == 1 ? source : PageOperations.Extract(source, [page]);
                byte[] shown = one;
                try { shown = ToolCatalog.Run(_tool, new ToolInput(one, _session!.DisplayName, values, _fonts) { Preview = (page, count), Cancel = _closed.Token }).Document ?? one; }
                catch (ToolError e) { why = Reason.Of(e); }
                using PdfiumDocument render = PdfiumDocument.Open(shown);
                var (w, h) = render.GetGeometry(0).Displayed;
                return (render.Render(0, Math.Min(PreviewWidth / w, _previewHeight / h) * scaling), one, why);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { return ((PageBitmap?)null, one, e is OperationCanceledException ? null : why ?? Reason.Of(e)); }
        });
        if (turn != _asked || _closed.IsCancellationRequested) return;
        if (_tool.Creates && bitmap is not null) { (_count, _page) = (made, page); _pageText.Text = T($"Página {page + 1} de {made}"); }
        if (single is not null) _single = (page, single);
        if (bitmap is not null)
        {
            var next = new WriteableBitmap(new PixelSize(bitmap.Width, bitmap.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (ILockedFramebuffer buffer = next.Lock())
                for (int y = 0; y < bitmap.Height; y++) System.Runtime.InteropServices.Marshal.Copy(bitmap.Bgra, y * bitmap.Stride, buffer.Address + y * buffer.RowBytes, bitmap.Stride);
            (_image.Source as IDisposable)?.Dispose();
            _image.Source = next;
        }
        // Lo que falta por rellenar no es un error mientras se rellena: se dice en gris.
        if (!_running) Say(problem is null ? "" : char.ToUpper(problem[0]) + problem[1..], Paleta.TextMuted);
        Settled = true;
    }

    private static async Task ShowFirstPageAsync(string path, Image picture, Label count)
    {
        try
        {
            var (first, pages) = await Task.Run<(PageBitmap?, int)>(() =>
            {
                if (new FileInfo(path) is not { Exists: true, Length: < 300_000_000 }) return (null, 0);
                if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    using PdfiumDocument document = PdfiumDocument.Open(File.ReadAllBytes(path));
                    (double w, double h) = document.GetGeometry(0).Displayed;
                    return (document.Render(0, Math.Min(90 / w, 114 / h)), document.PageCount);
                }
                return (null, 0);
            });
            if (first is not null) { picture.Source = PageView.ToBitmap(first); count.Text = pages == 1 ? T("1 página") : T($"{pages} páginas"); return; }
            if (Core.Creation.PictureReader.Extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
                picture.Source = await Task.Run(() =>
                {
                    using (var codec = SkiaSharp.SKCodec.Create(path)) if (codec is null || (long)codec.Info.Width * codec.Info.Height > Limits.Pixels * 2) return null;
                    using var file = File.OpenRead(path);
                    return Avalonia.Media.Imaging.Bitmap.DecodeToWidth(file, 90);
                });
            count.Text = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        }
        // Con contraseña, dañado o de un formato que aquí no se dibuja: se queda con su nombre, y al combinar dirá qué pasa.
        catch (Exception e) when (e is not OutOfMemoryException) { count.Text = Path.GetExtension(path).TrimStart('.').ToUpperInvariant(); }
    }
}

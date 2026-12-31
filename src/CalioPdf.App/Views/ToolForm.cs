using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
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
        form.Children.Add(new Label { Text = tool.Description + (tool.Description.EndsWith('…') ? "" : "."), TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMuted, FontSize = 12.5 });
        foreach (ToolField field in tool.Fields)
        {
            Control row = Row(field);
            if (field.Section is { } section) row = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { new Label { Text = section, FontWeight = FontWeight.SemiBold, FontSize = 14 }, row } };
            _rows.Add((field, row));
            form.Children.Add(row);
        }
        _cancel = new Button { Content = T("Cancelar"), Padding = new Thickness(14, 6), IsCancel = true };
        _ok = new Button { Content = tool.Accept, Padding = new Thickness(14, 6), IsDefault = true, Background = Paleta.AccentBrush, Foreground = Brushes.White };
        _cancel.Click += (_, _) => Close();
        _ok.Click += async (_, _) =>
        {
            if (_running) return;
            _running = true;
            _ok.IsEnabled = false;
            Say(T("Trabajando…"), Paleta.TextMuted);
            string? problem = await run(Values, text => Dispatcher.UIThread.Post(() => { if (_running) Say(text, Paleta.TextMuted); }), _closed.Token);
            _running = false;
            _ok.IsEnabled = true;
            if (problem is null) { Accepted = true; Close(); }
            else Say(problem, Paleta.Bad);
        };
        Closed += (_, _) => { _closed.Cancel(); _timer.Stop(); (_image.Source as IDisposable)?.Dispose(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _cancel, _ok } };
        // Con muchos campos se desplaza el formulario; los botones siempre están a la vista.
        // Con el ancho fijo: un aviso largo empujaba la vista previa fuera de la ventana.
        var left = new DockPanel { Width = _formWidth, Children = { Dock(new StackPanel { Spacing = 10, Margin = new Thickness(0, 14, 0, 0), Children = { _message, buttons } }), new ScrollViewer { Content = form, MaxHeight = Dialogs.Room(owner, 520, 180), MinHeight = preview ? _previewHeight - 50 : 0 } } };
        var root = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, Margin = new Thickness(20) };
        root.Children.Add(left);
        if (preview) root.Children.Add(Preview());
        Content = root;
        _timer.Tick += (_, _) => { _timer.Stop(); _ = RefreshAsync(); };
        ShowRows();
        if (preview) _ = RefreshAsync();

        static Control Dock(Control control) { DockPanel.SetDock(control, Avalonia.Controls.Dock.Bottom); return control; }
    }

    private void Say(string text, IBrush color) => (_message.Text, _message.Foreground, _message.IsVisible) = (text, color, text.Length > 0);

    private void Set(string key, string value)
    {
        if (Values[key] == value) return;
        Values[key] = value;
        if (!_running) Say("", Paleta.TextMuted);
        ShowRows();
        if (_tool.Preview) { _timer.Stop(); _timer.Start(); }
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
                var number = new NumericUpDown { Minimum = (decimal)field.Min, Maximum = (decimal)field.Max, Increment = (decimal)field.Step, Value = (decimal)start, FormatString = "0.##", Width = 128, FontSize = 13 };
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
            case FieldKind.Files: return Labelled(FileList(this, field.Label, field.Extensions, Values[field.Key].Split(['\n', '*'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), paths => Set(field.Key, string.Join('\n', paths))));
            case FieldKind.Table: return Table(field);
            default:
                var box = new TextBox { Text = value, PlaceholderText = field.Hint ?? (field.Kind == FieldKind.Pages ? T("Todas. O, por ejemplo: 1-3, 7, 10-") : null), FontSize = 13 };
                if (field.Hint is { Length: > 40 }) ToolTip.SetTip(box, field.Hint);
                if (field.Kind == FieldKind.Lines) (box.AcceptsReturn, box.MinHeight, box.MaxHeight) = (true, 64, 120);
                if (field.Kind == FieldKind.Password) { box.PasswordChar = '●'; box.Classes.Add("revealPasswordButton"); }
                box.TextChanged += (_, _) => Set(field.Key, box.Text ?? "");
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

    /// <summary>Varios ficheros: se añaden, se quitan y se cambian de orden.</summary>
    internal static Control FileList(Window owner, string title, IReadOnlyList<string> extensions, IEnumerable<string> start, Action<IReadOnlyList<string>> changed)
    {
        var paths = new System.Collections.ObjectModel.ObservableCollection<string>(start);
        var list = new ListBox { Height = 150, FontSize = 12.5, ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((p, _) =>
        {
            var line = new Label { Text = Path.GetFileName(p), TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(line, p);
            return line;
        }), ItemsSource = paths, Background = Paleta.Workspace };
        Button Act(string icon, string tip, Action act)
        {
            var button = new Button { Content = Icons.Make(icon, 14), Background = Brushes.Transparent, Padding = new Thickness(8, 5) };
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) => act();
            return button;
        }
        void Changed() => changed([.. paths]);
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
            foreach (var f in files) if (f.TryGetLocalPath() is { } path) paths.Add(path);
            Changed();
        };
        DragDrop.SetAllowDrop(list, true);
        list.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            foreach (string path in (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>())
                if (extensions.Contains(Path.GetExtension(path).TrimStart('.').ToLowerInvariant())) paths.Add(path);
            Changed();
        });
        var side = new StackPanel { Orientation = Orientation.Horizontal, Children = { Act(Icons.Up, T("Subir"), () => Shift(-1)), Act(Icons.Down, T("Bajar"), () => Shift(1)), Act(Icons.Trash, T("Quitar"), () => { if (list.SelectedIndex >= 0) { paths.RemoveAt(list.SelectedIndex); Changed(); } }), add } };
        side.HorizontalAlignment = HorizontalAlignment.Right;
        return new StackPanel { Spacing = 6, Children = { list, side } };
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
}

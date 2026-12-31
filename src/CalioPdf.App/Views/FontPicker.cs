using CalioPdf.Core.Documents;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using CalioPdf.Core.Fonts;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Las fuentes que se ofrecen y lo que el usuario ha marcado en ellas.</summary>
internal sealed class FontShelf(FontResolver fonts, Preferences prefs)
{
    public FontResolver Fonts { get; } = fonts;
    public IReadOnlyList<string> Favorites => prefs.FavoriteFonts;
    public IReadOnlyList<string> Recent => prefs.RecentFonts;

    public void ToggleFavorite(string name)
    {
        if (!prefs.FavoriteFonts.Remove(name)) prefs.FavoriteFonts.Add(name);
        prefs.FavoriteFonts.Sort(StringComparer.CurrentCultureIgnoreCase);
        prefs.Save();
    }

    public void Used(string name)
    {
        prefs.RecentFonts.Remove(name);
        prefs.RecentFonts.Insert(0, name);
        if (prefs.RecentFonts.Count > 6) prefs.RecentFonts.RemoveRange(6, prefs.RecentFonts.Count - 6);
        prefs.Save();
    }

    /// <summary>Cómo se pinta en pantalla una fuente instalada o añadida; null si no está en el equipo.</summary>
    public (FontFamily Family, FontWeight Weight, FontStyle Style)? Look(string name, bool bold = false, bool italic = false)
    {
        const string fallback = "Arial, Liberation Sans, Inter";
        if (Fonts.FacesOf(name, bold, italic).FirstOrDefault() is not { } face) return null;
        var weight = (FontWeight)Math.Clamp(face.Info.Weight, 1, 950);
        FontStyle style = face.Info.Italic ? FontStyle.Italic : FontStyle.Normal;
        if (!face.Path.StartsWith(Preferences.FontsFolder, StringComparison.OrdinalIgnoreCase)) return (new FontFamily($"{FontNames.Plain(face.Info.Family)}, {fallback}"), weight, style);
        // Windows no conoce las añadidas desde un fichero.
        try { return PdfFontFamilies.Get(File.ReadAllBytes(face.Path), fallback) is { } own ? (own.Family, own.Face.Weight, own.Face.Style) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Copia un fichero de fuente a la carpeta del programa y la ofrece desde ya. Devuelve su nombre.</summary>
    public string Import(string path)
    {
        Directory.CreateDirectory(Preferences.FontsFolder);
        // Nunca encima de otra: si esta estuviera rota, se perdería la buena que tenía ese nombre.
        string target = Path.Combine(Preferences.FontsFolder, Path.GetFileName(path));
        byte[] own = File.ReadAllBytes(path);
        for (int n = 2; File.Exists(target) && !own.AsSpan().SequenceEqual(File.ReadAllBytes(target)); n++) target = Path.Combine(Preferences.FontsFolder, $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}");
        bool there = File.Exists(target);
        if (!there) File.WriteAllBytes(target, own);
        try { if (Fonts.Add(target) is { } name) return name; }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); }
        // Rota o sin permiso, no se queda en la carpeta que se lee en cada arranque.
        if (!there) File.Delete(target);
        throw new NotSupportedException(T("ese fichero no es una fuente que se pueda usar, o su licencia no deja meterla en un PDF."));
    }
}

/// <summary>El selector de fuentes: un botón que abre un buscador con todas, cada una pintada con su letra.</summary>
internal sealed class FontPicker : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    public sealed record Row(string Name, string Tag = "", bool Header = false);

    private static readonly (string Label, FontKind? Kind)[] Kinds =
        [(T("Todas"), null), (T("Con remate"), FontKind.Serif), (T("Sin remate"), FontKind.Sans), (T("Monoespaciada"), FontKind.Mono), (T("Manuscrita"), FontKind.Script)];

    private readonly FontShelf _shelf;
    private readonly string? _original;
    private readonly IReadOnlyList<string> _document;
    private readonly string _text;
    private readonly Action<string> _chosen;
    private readonly Action<string?>? _preview;
    private string _current;
    private FontKind? _kind;
    private bool _done;
    private readonly TextBox _search = new() { PlaceholderText = T("Buscar: nombre, iniciales, «manuscrita»…"), FontSize = 13, MinHeight = 30 };
    private readonly ListBox _list = new() { Height = 330, Background = Brushes.Transparent, Padding = new Thickness(0) };
    private readonly Label _none = new() { Text = T("Ninguna fuente responde a esa búsqueda."), FontSize = 12.5, Foreground = Paleta.TextMuted, Margin = new Thickness(8), IsVisible = false, TextWrapping = TextWrapping.Wrap };
    private readonly Flyout _flyout = new() { Placement = PlacementMode.BottomEdgeAlignedRight };
    private readonly Label _name = new() { FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };

    /// <param name="original">La que tenía este texto al abrir el PDF, si ahora tiene otra.</param>
    /// <param name="document">Las que lleva el documento.</param>
    /// <param name="text">Lo que hay que escribir: avisa de las fuentes a las que les faltan letras.</param>
    /// <param name="preview">Enseña cómo quedaría una sin elegirla; con null, vuelve a la elegida.</param>
    public FontPicker(FontShelf shelf, string current, string? original, IReadOnlyList<string> document, string text, Action<string> chosen, Action<string?>? preview = null)
    {
        (_shelf, _current, _original, _document, _text, _chosen, _preview) = (shelf, current, original, document, text, chosen, preview);
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Padding = new Thickness(10, 5);
        MinHeight = 32;
        Background = Paleta.Field;
        BorderBrush = Paleta.TextMuted;
        BorderThickness = new Thickness(1);
        var arrow = Icons.Make(Icons.Down, 12);
        DockPanel.SetDock(arrow, Dock.Right);
        Content = new DockPanel { Children = { arrow, _name } };
        ToolTip.SetTip(this, T("Fuente"));
        ShowName();

        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>()) { Setters = { new Setter(PaddingProperty, new Thickness(8, 1)), new Setter(MinHeightProperty, 28.0) } });
        _list.ItemTemplate = new FuncDataTemplate<Row>((row, _) => row is null ? null : BuildRow(row));
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is Row { Header: false } row && _flyout.IsOpen) Show(row.Name); };
        _search.TextChanged += (_, _) => Fill();
        _search.AddHandler(KeyDownEvent, OnSearchKey, RoutingStrategies.Tunnel);

        var kinds = new WrapPanel();
        foreach (var (label, kind) in Kinds)
        {
            var chip = new ToggleButton { Content = label, FontSize = 11.5, Padding = new Thickness(7, 3), Margin = new Thickness(0, 0, 4, 4), IsChecked = kind is null, Focusable = false };
            chip.Click += (_, _) =>
            {
                _kind = kind;
                foreach (ToggleButton other in kinds.Children.OfType<ToggleButton>()) other.IsChecked = ReferenceEquals(other, chip);
                Fill();
                _search.Focus();
            };
            kinds.Children.Add(chip);
        }
        var add = new Button { Content = T("Añadir una fuente desde un fichero…"), FontSize = 12, Padding = new Thickness(8, 5), Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) => _ = ImportAsync();
        _flyout.Content = new StackPanel { Width = 306, Spacing = 6, Children = { _search, kinds, new Panel { Children = { _list, _none } }, new Border { Height = 1, Background = Paleta.Divider }, add } };
        Flyout = _flyout;
        _flyout.Opened += (_, _) =>
        {
            _done = false;
            Fill();
            Dispatcher.UIThread.Post(() => _search.Focus(), DispatcherPriority.Input);
        };
        _flyout.Closed += (_, _) => { if (!_done) _preview?.Invoke(null); };
    }

    private void ShowName()
    {
        _name.Text = _current;
        if (_shelf.Look(_current) is { } look && _shelf.Fonts.Choices.FirstOrDefault(c => c.Name == _current)?.Kind != FontKind.Symbol)
            (_name.FontFamily, _name.FontWeight, _name.FontStyle) = look;
    }

    // ───────────────────────── La lista ─────────────────────────

    private string TagOf(string name) =>
        Is(name, _original) ? T("la original") : Is(name, _current) ? T("la de ahora") : _document.Contains(name, StringComparer.OrdinalIgnoreCase) ? T("en el PDF") : "";

    private static bool Is(string name, string? other) => name.Equals(other, StringComparison.OrdinalIgnoreCase);

    /// <summary>Lo que sale para una búsqueda y un tipo.</summary>
    internal IReadOnlyList<Row> Rows(string query, FontKind? kind)
    {
        IReadOnlyList<FontChoice> all = _shelf.Fonts.Choices;
        // Las del documento que no están instaladas también se pueden elegir y buscar.
        var own = _document.Concat([_original, _current]).OfType<string>().Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(n => !all.Any(c => Is(c.Name, n))).Select(n => new FontChoice(n, n, 400, 5, FontChoice.KindOf(n, null))).ToList();
        var pool = own.Concat(all).Where(c => kind is null || c.Kind == kind).ToList();
        if (query.Trim().Length > 0)
            return [.. pool.Select(c => (Font: c, Score: FontSearch.Score(c, query))).Where(x => x.Score is not null)
                .OrderByDescending(x => x.Score + (TagOf(x.Font.Name).Length > 0 ? 4 : _shelf.Recent.Contains(x.Font.Name) || _shelf.Favorites.Contains(x.Font.Name) ? 3 : 0))
                .ThenBy(x => x.Font.Name.Length).ThenBy(x => x.Font.Name, StringComparer.CurrentCultureIgnoreCase).Select(x => new Row(x.Font.Name, TagOf(x.Font.Name)))];
        var rows = new List<Row>();
        void Group(string title, IEnumerable<string?> names)
        {
            var here = names.OfType<string>().Where(n => pool.Any(c => Is(c.Name, n))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (here.Count == 0) return;
            rows.Add(new Row(title, Header: true));
            rows.AddRange(here.Select(n => new Row(n, TagOf(n))));
        }
        Group(T("Este texto"), [_original, _current]);
        Group(T("En este documento"), _document.Where(n => !Is(n, _original) && !Is(n, _current)));
        Group(T("Favoritas"), _shelf.Favorites);
        Group(T("Usadas hace poco"), _shelf.Recent.Where(n => !rows.Any(r => Is(r.Name, n))));
        Group(T("Todas"), all.Select(c => c.Name));
        return rows;
    }

    private void Fill()
    {
        string query = _search.Text ?? "";
        var rows = Rows(query, _kind);
        _list.ItemsSource = rows;
        _none.IsVisible = rows.Count == 0;
        // Al escribir, la primera queda elegida: Intro la pone.
        _list.SelectedIndex = query.Trim().Length > 0 && rows.Count > 0 ? 0 : -1;
        if (rows.Count > 0) _list.ScrollIntoView(0);
    }

    private Control BuildRow(Row row)
    {
        if (row.Header) return new Label { Text = row.Name, FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = Paleta.TextMuted, Margin = new Thickness(0, 6, 0, 2), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var name = new Label { Text = row.Name, FontSize = 14.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        string tag = row.Tag;
        // Entre cientos de fuentes puede haber una rota: esa sale con la letra de siempre, y las demás se siguen viendo.
        try
        {
            // Una de símbolos no puede escribir ni su nombre.
            if (_shelf.Look(row.Name) is { } look && FontManager.Current.TryGetGlyphTypeface(new Typeface(look.Family, look.Style, look.Weight), out GlyphTypeface? face))
            {
                bool Has(string text) => text.EnumerateRunes().All(r => System.Text.Rune.IsWhiteSpace(r) || System.Text.Rune.IsControl(r) || face.CharacterToGlyphMap.ContainsGlyph(r.Value));
                if (Has(row.Name)) (name.FontFamily, name.FontWeight, name.FontStyle) = look;
                if (!Has(_text)) tag = tag.Length > 0 && _document.Contains(row.Name, StringComparer.OrdinalIgnoreCase) ? tag : T("le faltan letras");
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); }
        var star = new Button
        {
            Content = Icons.Make(Icons.Star, 14), Padding = new Thickness(4), Background = Brushes.Transparent, Focusable = false, VerticalAlignment = VerticalAlignment.Center,
            Opacity = _shelf.Favorites.Contains(row.Name) ? 1 : 0.18
        };
        ToolTip.SetTip(star, T("Favorita"));
        star.Click += (_, e) => { _shelf.ToggleFavorite(row.Name); star.Opacity = _shelf.Favorites.Contains(row.Name) ? 1 : 0.18; e.Handled = true; };
        DockPanel.SetDock(star, Dock.Right);
        var note = new Label { Text = tag, FontSize = 11, Foreground = tag == T("le faltan letras") ? Paleta.Warn : Paleta.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0) };
        DockPanel.SetDock(note, Dock.Right);
        var line = new DockPanel { Background = Brushes.Transparent, Children = { star, note, name } };
        line.Tapped += (_, _) => Choose(row.Name);
        line.PointerEntered += (_, _) => Show(row.Name);
        return line;
    }

    private void Show(string name) => _preview?.Invoke(name);

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (_list.ItemsSource is not IReadOnlyList<Row> rows) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (_list.SelectedItem is Row { Header: false } row) Choose(row.Name);
            return;
        }
        int step = e.Key switch { Key.Down => 1, Key.Up => -1, Key.PageDown => 8, Key.PageUp => -8, _ => 0 };
        if (step == 0 || rows.Count == 0) return;
        e.Handled = true;
        int at = Math.Clamp(_list.SelectedIndex + step, 0, rows.Count - 1), direction = Math.Sign(step);
        while (at >= 0 && at < rows.Count && rows[at].Header) at += direction;
        if (at < 0 || at >= rows.Count) return;
        _list.SelectedIndex = at;
        _list.ScrollIntoView(at);
    }

    internal void Choose(string name)
    {
        _done = true;
        _flyout.Hide();
        _current = name;
        ShowName();
        _shelf.Used(name);
        _chosen(name);
    }

    private async Task ImportAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window window) return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Añadir una fuente"), FileTypeFilter = [new FilePickerFileType(T("Fuentes")) { Patterns = ["*.ttf", "*.otf", "*.ttc"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) Import(path, window);
    }

    internal void Import(string path, Window window)
    {
        try { Choose(_shelf.Import(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidDataException)
        {
            _ = Dialogs.AskAsync(window, T("No se pudo añadir la fuente"), Reason.Sentence(e), T("Cerrar"));
        }
    }

    // ───────────────────────── Pruebas ─────────────────────────

    internal void OpenWith(string query)
    {
        _flyout.ShowAt(this);
        _search.Text = query;
    }

    internal IReadOnlyList<Row> Listed => _list.ItemsSource as IReadOnlyList<Row> ?? [];
    internal void Press(Key key) => _search.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key });
}

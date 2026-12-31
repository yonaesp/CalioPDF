using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CalioPdf.Core;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Un capítulo de la guía. Sale de Assets/guia/guia.&lt;idioma&gt;.md, que usa también la web (scripts/guia-web.py).</summary>
public sealed record GuideChapter(string Title, string Icon, string Lead, IReadOnlyList<string> Steps, IReadOnlyList<string> Tips, string? Image, string ImageText, int Page, string Mode)
{
    public static Stream Asset(string name) => AssetLoader.Open(new Uri($"avares://{Brand.Id}/Assets/guia/{name}"));

    /// <summary>Una captura o el PDF de prácticas en el idioma de ahora: «texto.webp» es la castellana, y «texto.de.webp», la alemana.</summary>
    public static Stream LocalAsset(string name) => Asset(Texts.Language == "es" ? name : Path.GetFileNameWithoutExtension(name) + "." + Texts.Language + Path.GetExtension(name));

    public static IReadOnlyList<GuideChapter> Load()
    {
        using var reader = new StreamReader(Asset($"guia.{Texts.Language}.md"));
        return Parse(reader.ReadToEnd());
    }

    public static IReadOnlyList<GuideChapter> Parse(string text)
    {
        var chapters = new List<GuideChapter>();
        foreach (string part in text.Replace("\r", "").Split("\n# ", StringSplitOptions.RemoveEmptyEntries))
        {
            string[] lines = part.TrimStart('#', ' ').Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string icon = "Info", lead = "", mode = "", about = "";
            string? image = null;
            int page = 0;
            List<string> steps = [], tips = [];
            foreach (string line in lines.Skip(1))
            {
                if (line.StartsWith("@icono ", StringComparison.Ordinal)) icon = line[7..];
                else if (line.StartsWith("@prueba ", StringComparison.Ordinal)) { string[] w = line[8..].Split(' '); (page, mode) = (int.Parse(w[0]), w[1]); }
                else if (line.StartsWith("@imagen ", StringComparison.Ordinal)) { string[] w = line[8..].Split('|', 2, StringSplitOptions.TrimEntries); (image, about) = (w[0], w[1]); }
                else if (line.StartsWith("> ", StringComparison.Ordinal)) tips.Add(line[2..]);
                // La de la Store y la de Mac no llevan impresora.
                else if (line.StartsWith("@impresora ", StringComparison.Ordinal)) { if (CalioPdf.App.Windows.VirtualPrinter.Available) tips.Add(line[11..]); }
                // Lo que solo usa la web (@slug).
                else if (line[0] == '@') continue;
                else if (char.IsAsciiDigit(line[0]) && line.IndexOf(". ", StringComparison.Ordinal) is > 0 and < 3 and int dot) steps.Add(line[(dot + 2)..]);
                else lead = line;
            }
            chapters.Add(new GuideChapter(lines[0], icon, lead, steps, tips, image, about, page, mode));
        }
        return chapters;
    }
}

/// <summary>La guía: capítulos a la izquierda y el elegido a la derecha. No bloquea el programa, para poder tenerla al lado mientras se prueba.</summary>
public sealed partial class GuideWindow : Window
{
    /// <summary>Por debajo de este ancho, la lista de capítulos pasa a ser un desplegable.</summary>
    private const double RoomForList = 640;

    private readonly IReadOnlyList<GuideChapter> _chapters = GuideChapter.Load();
    private readonly IReadOnlyList<(string Group, IReadOnlyList<(string Keys, string What)> Rows)> _keys;
    private readonly Action<GuideChapter> _practice;
    private readonly ListBox _list = new() { Background = Brushes.Transparent, Padding = new Thickness(8, 12) };
    private readonly ComboBox _pick = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(20, 14, 20, 0), IsVisible = false };
    private readonly StackPanel _body = new() { Spacing = 14, Margin = new Thickness(28, 24, 28, 28), MaxWidth = 672, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Border _side;
    private Bitmap? _image;

    /// <summary>El último capítulo es la lista de atajos.</summary>
    public int KeysChapter => _chapters.Count;
    public int Chapters => _chapters.Count + 1;
    public int Current => _list.SelectedIndex;

    public GuideWindow(Window owner, IReadOnlyList<(string, IReadOnlyList<(string, string)>)> keys, Action<GuideChapter> practice)
    {
        (_keys, _practice) = (keys, practice);
        Title = T("Guía de ") + Brand.Name;
        Icon = owner.Icon;
        Width = 980;
        Height = Dialogs.Room(owner, 720, 40);
        (MinWidth, MinHeight) = (380, 320);
        Background = Paleta.Chrome;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        string[] titles = [.. _chapters.Select(c => c.Title), T("Atajos de teclado")];
        string[] icons = [.. _chapters.Select(c => Icons.Find(c.Icon)), Icons.Grid];
        for (int i = 0; i < titles.Length; i++)
        {
            _list.Items.Add(new ListBoxItem
            {
                Padding = new Thickness(10, 8), CornerRadius = new CornerRadius(6),
                Content = new DockPanel { Children = { Left(Icons.Make(icons[i], 17)), new Label { Text = titles[i], FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center } } }
            });
            _pick.Items.Add(titles[i]);
        }
        _side = new Border { Width = 252, Background = Paleta.ChromeAlt, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(0, 0, 1, 0), Child = _list };
        DockPanel.SetDock(_side, Dock.Left);
        DockPanel.SetDock(_pick, Dock.Top);
        _scroll.Content = _body;
        Content = new DockPanel { Children = { _side, _pick, _scroll } };
        _list.SelectionChanged += (_, _) => { if (_list.SelectedIndex >= 0) { _pick.SelectedIndex = _list.SelectedIndex; Fill(); } };
        _pick.SelectionChanged += (_, _) => { if (_pick.SelectedIndex >= 0) _list.SelectedIndex = _pick.SelectedIndex; };
        SizeChanged += (_, e) => { bool wide = e.NewSize.Width >= RoomForList; (_side.IsVisible, _pick.IsVisible) = (wide, !wide); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !_pick.IsDropDownOpen) Close(); };
        Closed += (_, _) => _image?.Dispose();
    }

    public void Go(int chapter) => _list.SelectedIndex = Math.Clamp(chapter, 0, Chapters - 1);

    private static Control Left(Control c)
    {
        c.Margin = new Thickness(0, 0, 10, 0);
        c.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(c, Dock.Left);
        return c;
    }

    private void Fill()
    {
        int at = _list.SelectedIndex;
        _body.Children.Clear();
        _image?.Dispose();
        _image = null;
        _scroll.Offset = default;
        if (at == KeysChapter) FillKeys();
        else FillChapter(_chapters[at]);
        if (at + 1 < Chapters)
        {
            string next = at + 1 == KeysChapter ? T("Atajos de teclado") : _chapters[at + 1].Title;
            var go = new Button
            {
                Background = Brushes.Transparent, Foreground = Paleta.AccentInk, Padding = new Thickness(0, 6), Margin = new Thickness(0, 8, 0, 0),
                Content = new Label { Text = T($"Siguiente: {next} →"), TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Paleta.AccentInk }
            };
            go.Click += (_, _) => Go(at + 1);
            _body.Children.Add(go);
        }
    }

    private void FillChapter(GuideChapter chapter)
    {
        _body.Children.Add(Big(chapter.Title));
        _body.Children.Add(Rich(chapter.Lead, 14.5));
        if (chapter.Image is { } name)
        {
            using Stream stream = GuideChapter.LocalAsset(name + ".webp");
            _image = new Bitmap(stream);
            var picture = new Image { Source = _image, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left };
            Avalonia.Automation.AutomationProperties.SetName(picture, chapter.ImageText);
            RenderOptions.SetBitmapInterpolationMode(picture, BitmapInterpolationMode.HighQuality);
            _body.Children.Add(new Border { BorderBrush = Paleta.Divider, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, Child = picture });
        }
        for (int i = 0; i < chapter.Steps.Count; i++)
        {
            var number = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = Paleta.AccentSoft, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top,
                Child = new Label { Text = $"{i + 1}", FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = Paleta.AccentInk, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            DockPanel.SetDock(number, Dock.Left);
            Label step = Rich(chapter.Steps[i]);
            step.VerticalAlignment = VerticalAlignment.Center;
            _body.Children.Add(new DockPanel { Children = { number, step } });
        }
        if (chapter.Page > 0)
        {
            var practice = new Button { Content = T("Probarlo con un PDF de prácticas"), Background = Paleta.AccentBrush, Foreground = Brushes.White, Padding = new Thickness(16, 8) };
            practice.Classes.Add("accent");
            practice.Click += (_, _) => _practice(chapter);
            _body.Children.Add(practice);
        }
        if (chapter.Tips.Count == 0) return;
        var tips = new StackPanel { Spacing = 9 };
        foreach (string tip in chapter.Tips) tips.Children.Add(Rich(tip));
        _body.Children.Add(new Border { Background = Paleta.ChromeAlt, CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 13), Child = tips });
    }

    private void FillKeys()
    {
        _body.Children.Add(Big(T("Atajos de teclado")));
        _body.Children.Add(Rich(T("Si vienes de Acrobat, los de siempre hacen lo mismo. Las teclas sueltas se apagan en **Edición › Preferencias**.")));
        foreach (var (group, rows) in _keys)
        {
            _body.Children.Add(new Label { Text = group, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Paleta.TextMain, Margin = new Thickness(0, 10, 0, 0) });
            var table = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            for (int i = 0; i < rows.Count; i++)
            {
                table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                Control keys = Rich(string.Join(" ", KeyParts(rows[i].Keys).Select(k => $"[[{k}]]"))), what = Rich(rows[i].What);
                keys.MaxWidth = 210;
                keys.Margin = new Thickness(0, 4, 18, 4);
                what.Margin = new Thickness(0, 6, 0, 4);
                Grid.SetRow(keys, i);
                Grid.SetRow(what, i);
                Grid.SetColumn(what, 1);
                table.Children.Add(keys);
                table.Children.Add(what);
            }
            _body.Children.Add(table);
        }
    }

    /// <summary>«Ctrl+Z Ctrl+Y» son dos teclas; «Mayús al colocar», una explicación.</summary>
    internal static IEnumerable<string> KeyParts(string keys) =>
        keys.Contains(", ") ? keys.Split(", ") : keys.Contains(" Ctrl+") || keys.Contains(" Alt+") ? Regex.Split(keys, " (?=Ctrl|Alt)") : [keys];

    private static Label Big(string text) => new() { Text = text, FontSize = 23, FontWeight = FontWeight.SemiBold, Foreground = Paleta.TextMain, TextWrapping = TextWrapping.Wrap };

    [GeneratedRegex(@"\*\*(?<b>.+?)\*\*|\[\[(?<k>.+?)\]\]")]
    private static partial Regex Marks();

    /// <summary>Un texto con sus **negritas** y sus [[teclas]].</summary>
    private static Label Rich(string text, double size = 13.5)
    {
        text = Keyboard.Say(text);
        var label = new Label { FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMain, LineHeight = size * 1.55 };
        InlineCollection to = label.Inlines ??= [];
        int from = 0;
        foreach (Match m in Marks().Matches(text))
        {
            if (m.Index > from) to.Add(new Run(text[from..m.Index]));
            if (m.Groups["b"].Success) to.Add(new Run(m.Groups["b"].Value) { FontWeight = FontWeight.SemiBold });
            else
                to.Add(new InlineUIContainer(new Border
                {
                    Background = Paleta.Chrome, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(1, 1, 1, 2), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 0),
                    Child = new Label { Text = m.Groups["k"].Value, FontSize = size - 1.5, Foreground = Paleta.TextMain, LineHeight = double.NaN }
                }) { BaselineAlignment = BaselineAlignment.Center });
            from = m.Index + m.Length;
        }
        if (from < text.Length) to.Add(new Run(text[from..]));
        return label;
    }
}

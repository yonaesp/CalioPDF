using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Una entrada de «Todas las herramientas».</summary>
public sealed record ToolEntry(string Group, string Name, string Icon, string Description, Action Run, string Words = "");

/// <summary>Todas las herramientas, por grupos y con buscador. Tapa el documento mientras se elige.</summary>
public sealed class ToolsView : Border
{
    private readonly TextBox _search = new() { PlaceholderText = T("Buscar una herramienta: comprimir, firmar, tachar…"), Width = 420, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _list = new() { Spacing = 18 };
    private IReadOnlyList<ToolEntry> _entries = [];
    public event Action? Dismissed;

    public ToolsView()
    {
        Background = Paleta.ChromeAlt;
        IsVisible = false;
        var close = new Button { Content = Icons.Make(Icons.Close, 14), Background = Brushes.Transparent, Padding = new Thickness(8, 6) };
        ToolTip.SetTip(close, T("Volver al documento (Esc)"));
        close.Click += (_, _) => Dismissed?.Invoke();
        DockPanel.SetDock(close, Dock.Right);
        var head = new DockPanel { Margin = new Thickness(28, 20, 20, 14), Children = { close, _search } };
        DockPanel.SetDock(head, Dock.Top);
        Child = new DockPanel { Children = { head, new ScrollViewer { Content = _list, Padding = new Thickness(28, 0, 20, 24) } } };
        _search.TextChanged += (_, _) => Fill();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Matches().FirstOrDefault() is not { } first) return;
            e.Handled = true;
            Choose(first);
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Dismissed?.Invoke(); } };
    }

    public void Open(IReadOnlyList<ToolEntry> entries)
    {
        _entries = entries;
        _search.Text = "";
        Fill();
        IsVisible = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _search.Focus());
    }

    internal void Search(string text) => _search.Text = text;

    private void Choose(ToolEntry entry)
    {
        Dismissed?.Invoke();
        entry.Run();
    }

    private static string Plain(string text) => string.Concat(text.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD)
        .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark));

    /// <summary>Todas las palabras escritas tienen que estar; las que casan en el nombre, primero.</summary>
    private IEnumerable<ToolEntry> Matches()
    {
        string[] words = Plain(_search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? _entries : _entries.Where(e => { string all = Plain($"{e.Name} {e.Description} {e.Words} {e.Group}"); return words.All(all.Contains); })
            .OrderBy(e => words.All(Plain(e.Name).Contains) ? 0 : 1);
    }

    private void Fill()
    {
        _list.Children.Clear();
        bool searching = !string.IsNullOrWhiteSpace(_search.Text);
        var found = Matches().ToList();
        if (found.Count == 0) { _list.Children.Add(new Label { Text = T("No hay ninguna con ese nombre."), Foreground = Paleta.TextMuted }); return; }
        foreach (var group in searching ? found.GroupBy(_ => T("Resultados")) : found.GroupBy(e => e.Group))
        {
            var cards = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (ToolEntry entry in group) cards.Children.Add(Card(entry));
            _list.Children.Add(new StackPanel { Spacing = 8, Children = { new Label { Text = group.Key, FontWeight = FontWeight.SemiBold, FontSize = 14, Foreground = Paleta.TextMain }, cards } });
        }
    }

    private Control Card(ToolEntry entry)
    {
        var icon = new Border { Child = Icons.Make(entry.Icon, 22, Paleta.AccentBrush), Width = 34, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 6, 0) };
        DockPanel.SetDock(icon, Dock.Left);
        var button = new Button
        {
            Width = 262, Height = 76, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(12, 9), Background = Paleta.Chrome, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
            Content = new DockPanel
            {
                Children =
                {
                    icon,
                    new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            new Label { Text = entry.Name, FontSize = 13.5, Foreground = Paleta.TextMain, TextTrimming = TextTrimming.CharacterEllipsis },
                            new Label { Text = entry.Description, FontSize = 11.5, Foreground = Paleta.TextMuted, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis }
                        }
                    }
                }
            }
        };
        button.Classes.Add("card");
        ToolTip.SetTip(button, $"{entry.Name}\n{entry.Description}");
        button.Click += (_, _) => Choose(entry);
        return button;
    }
}

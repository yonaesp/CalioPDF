using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Todos los comentarios, en el panel de la izquierda: se buscan, se ordenan y se filtran.</summary>
public sealed partial class MainWindow
{
    /// <summary>Los que caben en el panel de la derecha. Los demás, en la lista.</summary>
    private const int FewComments = 12;

    // Lo elegido se conserva al rehacer el panel, que pasa con cada cambio.
    private string _commentQuery = "";
    private int _commentOrder;
    private (string Kind, string Value) _commentFilter = ("", "");
    private ListBox? _commentList;

    /// <summary>Qué es, dónde está, de quién, en qué estado y lo que dice.</summary>
    private Control CommentCard(OverlayItem item)
    {
        string text = item.Contents.Trim();
        int replies = item.Replies.Count(r => r.State is null);
        string head = T($"{item.Label} · pág. {item.PageIndex + 1}") + (item.Author.Length > 0 ? $" · {item.Author}" : "") + (item.State != ReviewState.None ? $" · {StateName(item.State)}" : "")
            + (replies > 0 ? " · " + Plural(replies, T("respuesta"), T("respuestas")) : "");
        return new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new Label { Text = head, FontSize = 11.5, Foreground = Paleta.TextMuted, TextTrimming = TextTrimming.CharacterEllipsis },
                new Label { Text = text.Length > 0 ? text : MarkedText(item), FontSize = 12.5, Foreground = Paleta.TextMain, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis }
            }
        };
    }

    private List<OverlayItem> ListedComments()
    {
        IEnumerable<OverlayItem> some = _items.Where(IsComment);
        var (kind, value) = _commentFilter;
        some = kind switch
        {
            "autor" => some.Where(i => i.Author == value), "tipo" => some.Where(i => i.Label == value), "estado" => some.Where(i => i.State.ToString() == value),
            "sin" => some.Where(i => i.Replies.Count == 0), _ => some
        };
        if (_commentQuery.Trim().Length > 0)
            some = some.Where(i => PageText.FindIn(string.Join(' ', new[] { i.Contents, i.Author, i.Contents.Length == 0 ? MarkedText(i) : "" }.Concat(i.Replies.Select(r => r.Text))), _commentQuery).Count > 0);
        // Dentro de cada grupo, como se leen: por página y de arriba abajo.
        some = some.OrderBy(i => i.PageIndex).ThenByDescending(i => i.Bounds.Top);
        return [.. _commentOrder switch { 1 => some.OrderByDescending(i => i.Modified ?? DateTimeOffset.MinValue), 2 => some.OrderBy(i => i.Author, StringComparer.CurrentCultureIgnoreCase), 3 => some.OrderBy(i => i.Label, StringComparer.CurrentCultureIgnoreCase), _ => some }];
    }

    private void BuildCommentList()
    {
        List<OverlayItem> all = [.. _items.Where(IsComment)];
        var query = new TextBox { Text = _commentQuery, PlaceholderText = T("Buscar en los comentarios"), FontSize = 12.5, MinHeight = 28 };
        var order = new ComboBox { ItemsSource = new[] { T("Por página"), T("Los últimos, primero"), T("Por autor"), T("Por tipo") }, SelectedIndex = _commentOrder, FontSize = 12.5, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        // Solo se ofrece lo que hay, y si hay más de uno.
        List<(string Text, string Kind, string Value)> filters = [(T("Todos"), "", "")];
        void Offer(string kind, IEnumerable<(string Text, string Value)> values) { var some = values.Distinct().ToList(); if (some.Count > 1) filters.AddRange(some.Select(v => (v.Text, kind, v.Value))); }
        Offer("autor", all.Where(i => i.Author.Length > 0).Select(i => (T($"De {i.Author}"), i.Author)).Order());
        Offer("tipo", all.Select(i => (i.Label, i.Label)).Order());
        if (all.Any(i => i.State != ReviewState.None)) filters.AddRange(all.Select(i => i.State).Distinct().Order().Select(s => (s == ReviewState.None ? T("Sin revisar") : StateName(s), "estado", s.ToString())));
        if (all.Any(i => i.Replies.Count > 0) && all.Any(i => i.Replies.Count == 0)) filters.Add((T("Sin contestar"), "sin", ""));
        int at = filters.FindIndex(f => (f.Kind, f.Value) == _commentFilter);
        if (at < 0) { at = 0; _commentFilter = ("", ""); }
        var filter = new ComboBox { ItemsSource = filters.Select(f => f.Text).ToList(), SelectedIndex = at, FontSize = 12.5, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, IsVisible = filters.Count > 1 };
        Avalonia.Automation.AutomationProperties.SetName(order, T("Orden"));
        Avalonia.Automation.AutomationProperties.SetName(filter, T("Qué comentarios se ven"));
        var count = new Label { FontSize = 12, Foreground = Paleta.TextMuted };
        ListBox list = _commentList = new ListBox { Background = Brushes.Transparent, ItemTemplate = new FuncDataTemplate<OverlayItem>((item, _) => item is null ? null : CommentCard(item)) };
        list.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x)) { Setters = { new Avalonia.Styling.Setter(PaddingProperty, new Thickness(12, 7)) } });
        bool filling = false;
        void Fill()
        {
            filling = true;
            List<OverlayItem> some = ListedComments();
            list.ItemsSource = some;
            if (_picked?.Overlay is { } now) list.SelectedItem = some.FirstOrDefault(i => i.ObjectNumber == now.ObjectNumber && i.PageIndex == now.PageIndex);
            count.Text = some.Count == all.Count ? Plural(all.Count, T("comentario"), T("comentarios")) : T($"{some.Count} de {all.Count}");
            filling = false;
        }
        query.TextChanged += (_, _) => { _commentQuery = query.Text ?? ""; Fill(); };
        order.SelectionChanged += (_, _) => { _commentOrder = Math.Max(0, order.SelectedIndex); Fill(); };
        filter.SelectionChanged += (_, _) => { if (filter.SelectedIndex >= 0) _commentFilter = (filters[filter.SelectedIndex].Kind, filters[filter.SelectedIndex].Value); Fill(); };
        list.SelectionChanged += (_, _) => { if (!filling && list.SelectedItem is OverlayItem item) GoToItem(item); };
        _sideContent.Children.Add(Docked(new StackPanel { Spacing = 6, Margin = new Thickness(10, 2, 10, 8), Children = { query, order, filter, count } }, Avalonia.Controls.Dock.Top));
        _sideContent.Children.Add(list);
        Fill();
    }
}

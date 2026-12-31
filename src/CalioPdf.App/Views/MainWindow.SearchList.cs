using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>La lista de lo encontrado, con unas palabras alrededor: también en los comentarios y en los marcadores.</summary>
public sealed partial class MainWindow
{
    /// <param name="Hit">El número de resultado en las páginas; −1, si es de un comentario o de un marcador.</param>
    private sealed record Found(int Page, string Before, string Match, string After, string From = "", int Hit = -1, OverlayItem? Item = null, int Bookmark = -1);

    private const int MostListed = 5000;
    private ToggleButton _matchCase = null!, _wholeWord = null!, _listToggle = null!;
    private readonly ListBox _searchList = new() { MaxHeight = 300, FontSize = 12.5, Background = Brushes.Transparent, SelectionMode = SelectionMode.Single };
    private readonly Label _searchListNote = new() { FontSize = 12, Foreground = Paleta.TextMuted, Margin = new Thickness(2, 2, 0, 0) };
    private StackPanel? _searchListPanel;
    private bool _fillingList;

    private void MakeSearchToggles()
    {
        _matchCase = FormatControls.Toggle(new Label { Text = "Aa", FontSize = 13 }, T("Distinguir mayúsculas y tildes"), false, on => { _ = SearchAsync(); });
        _wholeWord = FormatControls.Toggle(new Label { Text = "ab", FontSize = 13, TextDecorations = TextDecorations.Underline }, T("Palabra entera"), false, on => { _ = SearchAsync(); });
        _listToggle = FormatControls.Toggle(Icons.Make(Icons.Results), T("Lista de resultados"), _prefs.SearchList, on => { _prefs.SearchList = on; _prefs.Save(); ShowSearchList(on); });
        foreach (ToggleButton b in new[] { _matchCase, _wholeWord, _listToggle }) Avalonia.Automation.AutomationProperties.SetName(b, (string)ToolTip.GetTip(b)!);
    }

    private Control BuildSearchList()
    {
        _searchList.ItemTemplate = new FuncDataTemplate<Found>((row, _) =>
        {
            if (row is null) return null;
            var line = new Label { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
            line.Inlines = [new Run(row.Before.TrimStart()), new Run(row.Match) { FontWeight = FontWeight.Bold }, new Run(row.After)];
            var page = new Label { Text = row.From.Length > 0 ? row.From : $"{row.Page + 1}", Foreground = Paleta.TextMuted, MinWidth = 30, Margin = new Thickness(0, 0, 8, 0) };
            DockPanel.SetDock(page, Dock.Left);
            return new DockPanel { Children = { page, line } };
        });
        _searchList.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x)) { Setters = { new Avalonia.Styling.Setter(PaddingProperty, new Thickness(6, 3)), new Avalonia.Styling.Setter(MinHeightProperty, 0.0) } });
        _searchList.SelectionChanged += (_, _) => { if (!_fillingList && _searchList.SelectedItem is Found row) GoToFound(row); };
        return _searchListPanel = new StackPanel { IsVisible = false, Spacing = 2, Children = { _searchList, _searchListNote } };
    }

    private void ShowSearchList(bool show)
    {
        _listToggle.IsChecked = show;
        if (_searchListPanel is not null) _searchListPanel.IsVisible = show && _searchList.ItemCount > 0;
        MarkInList();
    }

    private void FillSearchList(IReadOnlyList<Found> hits, IReadOnlyList<Found> aside)
    {
        _fillingList = true;
        _searchList.ItemsSource = (List<Found>)[.. hits.Take(MostListed).Select((h, i) => h with { Hit = i }), .. aside];
        _fillingList = false;
        // Lo que no cabe se dice: una lista cortada sin avisar parece entera.
        _searchListNote.Text = hits.Count > MostListed ? T($"Se listan los primeros {MostListed} de {hits.Count}.") : "";
        _searchListNote.IsVisible = _searchListNote.Text.Length > 0;
        ShowSearchList(_listToggle.IsChecked == true);
    }

    private void MarkInList()
    {
        if (_searchListPanel is not { IsVisible: true } || _hit < 0 || _hit >= Math.Min(_hits.Count, MostListed)) return;
        _fillingList = true;
        _searchList.SelectedIndex = _hit;
        _searchList.ScrollIntoView(_hit);
        _fillingList = false;
    }

    private void GoToFound(Found row)
    {
        if (row.Hit >= 0 && row.Hit < _hits.Count) { _hit = row.Hit; ShowHits(scroll: true); return; }
        if (row.Bookmark >= 0) { GoToBookmark(row.Bookmark); return; }
        if (row.Item is { } was && _items.FirstOrDefault(i => i.PageIndex == was.PageIndex && i.ObjectNumber == was.ObjectNumber) is { } item) GoToItem(item);
    }

    private void GoToItem(OverlayItem item)
    {
        PageView page = _pages[item.PageIndex];
        ScrollTo(page, item.Bounds);
        if (_tool == Tool.Hand) SetTool(Tool.Select);
        Pick(page, item);
    }

    private static string Around(PageText text, int from, int to)
    {
        var said = new StringBuilder();
        for (int i = Math.Max(0, from); i < Math.Min(to, text.Letters.Count); i++)
            foreach (char c in text.Letters[i].Text) if (!char.IsWhiteSpace(c)) said.Append(c); else if (said.Length == 0 || said[^1] != ' ') said.Append(' ');
        return said.ToString();
    }

    /// <summary>Lo que no está escrito en las páginas: lo que dicen los comentarios, quién los puso, sus respuestas y los marcadores.</summary>
    private List<Found> FoundAside(DocumentSession session, string query, bool word, bool exact)
    {
        var found = new List<Found>();
        void Look(string text, Func<string, string, string, Found> make)
        {
            if (string.IsNullOrWhiteSpace(text) || PageText.FindIn(text, query, word, exact) is not [var (from, to), ..]) return;
            static string One(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            int start = Math.Max(0, from - 40), end = Math.Min(text.Length, to + 71);
            string before = text[start..from], after = text[(to + 1)..end];
            found.Add(make(One(before) + (before.Length > 0 && char.IsWhiteSpace(before[^1]) ? " " : ""), One(text[from..(to + 1)]), (after.Length > 0 && char.IsWhiteSpace(after[0]) ? " " : "") + One(after)));
        }
        foreach (OverlayItem item in _items.Where(IsComment))
            Look(string.Join(" · ", new[] { item.Contents, item.Author }.Concat(item.Replies.Select(r => r.Text)).Where(t => t.Length > 0)), (b, m, a) => new Found(item.PageIndex, b, m, a, T($"Comentario, pág. {item.PageIndex + 1}"), Item: item));
        if (_navOf == (session, session.Version))
            for (int i = 0; i < _nav.Bookmarks.Count; i++)
            {
                int at = i;
                Look(_nav.Bookmarks[i].Title ?? "", (b, m, a) => new Found(0, b, m, a, T("Marcador"), Bookmark: at));
            }
        return found;
    }
}

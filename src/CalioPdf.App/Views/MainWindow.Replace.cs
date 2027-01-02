using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CalioPdf.Core.Editing;

namespace CalioPdf.App.Views;

/// <summary>Reemplazar: la segunda fila de la barra de búsqueda.</summary>
public sealed partial class MainWindow
{
    private readonly StackPanel _replaceRow = new() { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false };
    private readonly TextBox _replaceBox = new() { PlaceholderText = T("Reemplazar por"), Width = 220, FontSize = 13, MinHeight = 28 };

    private Control BuildReplaceRow()
    {
        Button Make(string text, bool all)
        {
            var button = new Button { Content = text, Padding = new Avalonia.Thickness(12, 5), FontSize = 13 };
            if (!all) { button.Background = Paleta.AccentBrush; button.Foreground = Brushes.White; }
            button.Click += (_, _) => _ = ReplaceAsync(all);
            return button;
        }
        _replaceBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Tab && (e.Held() & KeyModifiers.Shift) != 0) { _searchBox.Focus(); _searchBox.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Enter) { e.Handled = true; _ = ReplaceAsync(all: false); }
        };
        _replaceRow.Children.AddRange([_replaceBox, Make(T("Todos"), true), Make(T("Reemplazar"), false)]);
        return _replaceRow;
    }

    private void ShowReplace(bool show)
    {
        if (_session is null) return;
        if (_searchBar?.IsVisible != true) ShowSearch();
        _replaceRow.IsVisible = show;
        if (show && !string.IsNullOrEmpty(_searchBox.Text)) _replaceBox.Focus();
    }

    /// <summary>Cambia la aparición marcada (y pasa a la siguiente) o todas.</summary>
    private async Task ReplaceAsync(bool all)
    {
        if (_session is not { } session) return;
        if (!session.CanModify) { SetStatus(LockedMessage, Paleta.Bad); return; }
        if (!await CommitAllAsync()) return;
        string query = _searchBox.Text ?? "";
        await SearchedAsync();
        if (session != _session) return;
        if (_wildSearch && _hits.Count > 0) { SetStatus(T("Con comodines se busca, pero no se reemplaza: escribe el texto entero."), Paleta.Bad); return; }
        // Lo encontrado puede cambiar mientras se contesta a la pregunta: se guarda antes.
        var (hits, at) = (_hits, _hit);
        if (hits.Count == 0 || at < 0 || !await SignedChangeAcceptedAsync() || session != _session) return;
        var options = new TextReplacer.Options(query, _replaceBox.Text ?? "", _wholeWord.IsChecked == true, _matchCase.IsChecked == true);
        TextReplacer.Only? only = null;
        if (!all)
        {
            var (page, boxes) = hits[at];
            PageView view = _pages[page];
            only = new TextReplacer.Only(page, InEngine(view, boxes[0]), [.. hits.Take(at).Where(h => h.Page == page).Select(h => InEngine(view, h.Boxes[0]))]);
        }
        TextEditService editor = await _editorReady;
        TextReplacer.Result? result = null;
        SetStatus(T("Reemplazando…"));
        await RunEditAsync(bytes =>
        {
            TextReplacer.Result made = TextReplacer.Run(editor, bytes, options, only);
            result ??= made;
            // Sin nada cambiado no se apunta un paso en Deshacer.
            return made.Replaced == 0 ? throw new NotSupportedException(made.Why ?? T("ese texto no está entre lo que se puede editar.")) : made.Document;
        }, T("Reemplazado."));
        if (result is not { Replaced: > 0 } done) return;
        SetStatus((done.Replaced == 1 ? T("1 cambio hecho.") : T($"{done.Replaced} cambios hechos."))
            + (done.Refused == 0 ? "" : T($" {done.Refused} no se han podido: {done.Why}"))
            + (done.Unread == 0 ? "" : done.Unread == 1 ? T(" Hay 1 página que no se ha podido mirar.") : T($" Hay {done.Unread} páginas que no se han podido mirar.")), done.Refused + done.Unread == 0 ? Paleta.Good : Paleta.Warn);
    }
}

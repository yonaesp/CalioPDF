using Avalonia.Controls;
using CalioPdf.Core.Documents;

namespace CalioPdf.App.Views;

/// <summary>Las etiquetas de página («E-03», «iii»): bajo la miniatura, en la casilla de la página y para ir a una. Sin ellas, los números de siempre.</summary>
public sealed partial class MainWindow
{
    /// <summary>Las del documento de delante; null si no lleva, o si aún no se han leído las de su última versión.</summary>
    private IReadOnlyList<string>? Labels => _session is { } session && _nav.Labels is { } labels && labels.Count == session.PageCount ? labels : null;

    private string LabelOf(int page) => Labels is { } labels && page >= 0 && page < labels.Count ? labels[page] : $"{page + 1}";

    private void ShowLabels()
    {
        IReadOnlyList<string>? labels = Labels;
        for (int i = 0; i < _thumbs.Children.Count; i++) ((ThumbItem)_thumbs.Children[i]).SetLabel(labels?[i]);
        _organizer.SetLabels(labels);
        // Lo justo para la más larga, sin comerse la barra: una muy larga se corta, y se ve entera al pasar el puntero por su miniatura.
        _pageBox.Width = labels is null ? 46 : Math.Clamp(labels.Max(l => l.Length) * 8 + 14, 46, 104);
        ToolTip.SetTip(_pageBox, labels is null ? T("Escribe un número de página y pulsa Intro (Ctrl+G)") : T("Escribe la etiqueta o el número de una página y pulsa Intro (Ctrl+G)"));
        UpdatePageLabel();
    }

    private void GoToWritten()
    {
        string wanted = _pageBox.Text?.Trim() ?? "";
        if (wanted.Length == 0 || _session is null) return;
        if (PageLabels.Find(Labels, _pages.Count, wanted, CurrentPage()) is { } page) { GoToPage(page); SetStatus(""); }
        else SetStatus(T($"No hay ninguna página «{Short(wanted)}»."), Paleta.Warn);
    }

    private async Task RenameLabelAsync(int page)
    {
        if (_session is not { } session) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!session.CanModify) { SetStatus(LockedMessage, Paleta.Bad); return; }
        string now = LabelOf(page);
        if (await Dialogs.AskTextAsync(this, T($"Etiqueta de la página {page + 1}"), T("Lo que se enseña en vez del número, por ejemplo E-03. En blanco, vuelve a ser el número."), value: now) is not { } text || session != _session) return;
        text = PageLabels.Clean(text);
        if (text == now) return;
        await PageOperationAsync(page, (b, p) => PageLabels.Set(b, new Dictionary<int, string> { [p] = text }), text.Length == 0 ? T("Etiqueta quitada.") : T($"Etiqueta puesta: «{Short(text)}»."));
    }
}

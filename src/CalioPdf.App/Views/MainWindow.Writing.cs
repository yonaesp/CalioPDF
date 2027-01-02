using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;

namespace CalioPdf.App.Views;

/// <summary>Lo que está a medio escribir, esté donde esté: en un texto de la página, en uno añadido, en una casilla, en el panel o contando. Aquí está el único sitio que lo
/// aplica todo, y el único que dice si queda algo: quien guarde, imprima, cierre o cambie de documento pasa por <see cref="CommitAllAsync"/>.</summary>
public sealed partial class MainWindow
{
    // ───────────────────────── Aplicarlo todo ─────────────────────────

    /// <summary>Los cambios pedidos que aún no han entrado en el documento.</summary>
    private Task _edits = Task.CompletedTask;
    /// <summary>Cuántos cambios no han podido entrar. Quien los espera mira si ha subido.</summary>
    private int _refused;

    /// <summary>Hay algo escrito, movido o contado que aún no está en el documento.</summary>
    private bool Unapplied => WritingOnPage || _filling is not null || PanelBoxes().Any(b => b.Pending()) || CountPending || Unstruck || _nudge != default || _groupTimer is { IsEnabled: true }
        || !_groupWork.IsCompleted || !_restyling.IsCompleted || !_remeasuring.IsCompleted || !_edits.IsCompleted || _editGate.CurrentCount == 0;

    /// <summary>Aplica lo que esté a medio escribir, sea del PDF, nuevo, de una casilla o del panel, y espera a lo que ya estuviera entrando. False: algo no ha podido entrar, y no hay que seguir.</summary>
    /// <param name="stay">Se sigue escribiendo donde se estaba: para Guardar a mitad de una frase.</param>
    private async Task<bool> CommitAllAsync(bool stay = false)
    {
        int refused = _refused;
        foreach (PanelBox box in PanelBoxes()) box.Say();
        await FlushNudgesAsync();
        if (!await CommitWritingAsync(stay)) return false;
        while (!_remeasuring.IsCompleted || !_restyling.IsCompleted || !_edits.IsCompleted)
        {
            await _remeasuring;
            await _restyling;
            await _edits;
        }
        return _refused == refused;
    }

    /// <summary>Lo mismo, cuando el documento va a salir de aquí (a un fichero, al papel, a un correo) o se va a cerrar: mira además que no queden zonas marcadas sin tachar.</summary>
    private async Task<bool> CommitOutAsync(bool stay = false) => await StruckAsync() && await CommitAllAsync(stay);

    private async Task<bool> CommitWritingAsync(bool stay = false) =>
        await CommitFieldAsync(stay) && await CommitOverlayTextAsync(stay) && await CommitEditAsync(stay) && await SaveCount();

    /// <summary>Algo escrito no ha podido entrar y su cuadro ya no está: se dice con ello dentro, para poder copiarlo.</summary>
    private void TellLost(string what, string written)
    {
        string why = _status.Text ?? "";
        _ = Dialogs.AskAsync(this, what, $"{why}\n\n{T("Lo que habías escrito:")}\n{written}", T("Cerrar"));
    }

    // ───────────────────────── Los cuadros del panel ─────────────────────────

    /// <summary>Un cuadro del panel. Lo escrito entra al salir de él, con Intro, o cuando alguien lo pide.</summary>
    internal sealed class PanelBox(string name, Func<bool> pending, Action say)
    {
        /// <summary>Con él se encuentra en el panel nuevo: el rótulo de su fila, si va en una.</summary>
        public string Name { get; set; } = name;
        /// <summary>El panel se ha rehecho y su texto ya está en el cuadro nuevo: este no dice nada.</summary>
        public bool Retired { get; set; }
        public bool Pending() => !Retired && pending();
        public void Say() { if (Pending()) say(); }

        public static PanelBox? Of(Control? control) => control?.Tag as PanelBox;
        public static void On(Control control, string name, Func<bool> pending, Action say)
        {
            var box = new PanelBox(name, pending, say);
            control.Tag = box;
            control.LostFocus += (_, _) => box.Say();
        }
    }

    private List<PanelBox> PanelBoxes() => [.. new Visual[] { _rightPanel, _sideContent }.SelectMany(v => v.GetVisualDescendants()).OfType<Control>().Select(PanelBox.Of).OfType<PanelBox>()];

    /// <param name="Touched">Se ha escrito algo que aún no se ha aplicado. Si no, lo que vale es lo que traiga el panel nuevo.</param>
    private sealed record PanelTyping(PanelBox Box, string Text, int Caret, int From, int To, object? About, bool Touched);
    /// <summary>De qué es el panel que se ve: lo elegido, o lo que se está colocando.</summary>
    private object? _panelAbout;
    private object? PanelAbout() => _picked?.Overlay is { } o ? (o.PageIndex, o.Index) : _placing is { } kind ? kind : null;

    /// <summary>Lo que se está escribiendo en el panel, antes de rehacerlo.</summary>
    private PanelTyping? TakePanelTyping()
    {
        if (FocusManager?.GetFocusedElement() is not TextBox text || !text.GetVisualAncestors().Contains(_rightPanel)) return null;
        PanelBox? box = text.GetSelfAndVisualAncestors().OfType<Control>().Select(PanelBox.Of).FirstOrDefault(b => b is not null);
        return box is null ? null : new PanelTyping(box, text.Text ?? "", text.CaretIndex, text.SelectionStart, text.SelectionEnd, _panelAbout, box.Pending());
    }

    /// <summary>El panel nuevo trae el mismo cuadro: el de antes se calla, y se sigue escribiendo en este por donde se iba.</summary>
    private Control? SamePanelBox(PanelTyping? typing, Control panel)
    {
        if (typing is null || !Equals(typing.About, PanelAbout())) return null;
        Control? same = panel.GetLogicalDescendants().OfType<Control>().FirstOrDefault(c => PanelBox.Of(c)?.Name == typing.Box.Name);
        if (same is not null) typing.Box.Retired = true;
        return same;
    }

    private void GoOnTyping(PanelTyping typing, Control same)
    {
        // Sin colocar aún, un cuadro no puede tener el foco, y las teclas que llegaran se perderían.
        _rightPanel.UpdateLayout();
        if ((same as TextBox ?? same.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()) is not { } text) return;
        // Solo lo que se estaba escribiendo: con el cursor puesto y nada a medias, devolver el texto de antes borraba el que llegara por otro lado (al deshacer, por ejemplo).
        if (typing.Touched && text.Text != typing.Text) text.Text = typing.Text;
        text.Focus();
        int end = text.Text?.Length ?? 0;
        (text.CaretIndex, text.SelectionStart, text.SelectionEnd) = (Math.Min(typing.Caret, end), Math.Min(typing.From, end), Math.Min(typing.To, end));
    }

    // ───────────────────────── Los cuadros de la página ─────────────────────────

    /// <summary>Un cuadro recién puesto en la página coge el foco ya: lo que se teclee desde ahora es suyo.</summary>
    private static void FocusBox(TextBox box, bool all)
    {
        box.UpdateLayout();
        box.Focus();
        if (all) box.SelectAll(); else box.CaretIndex = box.Text?.Length ?? 0;
        // Recién abierta la ventana, o sin estar a la vista, aún no puede.
        if (!box.IsFocused) Dispatcher.UIThread.Post(() => { if (!box.IsFocused) { box.Focus(); if (all && box.SelectionStart == box.SelectionEnd) box.SelectAll(); } }, DispatcherPriority.Input);
    }

    /// <summary>La página ha cambiado de tamaño en la pantalla: los cuadros abiertos la siguen, con lo escrito.</summary>
    /// <param name="before">A qué escala estaba la página de cada cuadro.</param>
    private void RescaleWriting(Func<PageView, double> before)
    {
        if (_editorBox is { } box && _editorPage is { } page)
        {
            double by = page.Scale / before(page);
            _editorScale = page.Scale;
            Canvas.SetLeft(box, (Canvas.GetLeft(box) + 3) * by - 3);
            Canvas.SetTop(box, (Canvas.GetTop(box) + 1) * by - 1);
            box.MinWidth = Math.Max(40, (box.MinWidth - 6) * by + 6);
            (double size, double line) = (box.FontSize * by, box.LineHeight * by);
            (box.FontSize, box.LineHeight, box.LetterSpacing) = (Math.Max(1, size), Math.Max(1, line), box.LetterSpacing * by);
        }
        if (_textEditor is { } t)
        {
            _textEditor = t = t with { At = t.At * (t.Page.Scale / before(t.Page)) };
            if (t.Width is { } width) t.Box.Width = width * t.Page.Scale + 2;
            Canvas.SetLeft(t.Box, t.At.X - 1);
            Canvas.SetTop(t.Box, t.At.Y - 1);
            SetOverlayTextStyle(t.Spec);
        }
        if (_filling is { } f) { CloseOffer(); PlaceFieldBox(f); }
    }

    /// <summary>Tras aplicar un texto de la página sin dejar de escribir: el cuadro pasa a ser el del texto ya cambiado, con lo que se haya tecleado entretanto.</summary>
    /// <param name="applied">Lo que se aplicó.</param>
    private async Task GoOnEditingAsync(DocumentSession session, PageView page, EditableBlock old, TextBox box, string applied)
    {
        int version = session.Version;
        IReadOnlyList<EditableBlock> blocks;
        try { blocks = await Task.Run(() => session.GetBlocks(page.PageIndex)); }
        catch (Exception e) when (e is InvalidDataException or ObjectDisposedException) { blocks = []; }
        // Entretanto se ha cancelado, o se ha ido a otra parte.
        if (_editorBox != box || session != _session) return;
        string typed = (box.Text ?? "").Replace("\r\n", "\n");
        (int caret, int from, int to) = (box.CaretIndex, box.SelectionStart, box.SelectionEnd);
        EditableBlock? now = version != session.Version ? null : blocks.Where(b => Math.Abs(b.Bounds.Left - old.Bounds.Left) < 2 && Math.Abs(b.Rows[0].Bounds.Top - old.Rows[0].Bounds.Top) < 2).FirstOrDefault(b => b.Text == applied);
        if (now is null)
        {
            // No se encuentra igual: lo aplicado está en la página, y lo tecleado después se dice.
            CloseEditor();
            if (typed != applied) TellLost(T("Hay un texto sin aplicar"), typed);
            return;
        }
        page.Blocks ??= blocks;
        OpenEditor(page, now, quiet: true);
        if (_editorBox is not { } next) return;
        if (typed != applied) next.Text = typed;
        (next.CaretIndex, next.SelectionStart, next.SelectionEnd) = (caret, from, to);
    }
}

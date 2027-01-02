using CalioPdf.Core.Documents;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;

namespace CalioPdf.App.Views;

/// <summary>Varias cosas elegidas a la vez: textos, imágenes, recuadros de fondo y añadidos de una página. Se eligen con un marco, o una a
/// una con Mayúsculas (o Ctrl). Con una sola que no sea un texto se sigue usando <see cref="_picked"/>, que tiene tiradores.</summary>
public sealed partial class MainWindow
{
    private sealed record Piece(EditableBlock? Text = null, PageObject? Object = null, OverlayItem? Overlay = null);

    private PageView? _groupPage;
    private List<Piece> _group = [];

    private static Rect PieceRect(PageView page, Piece p) => p.Overlay is { } o ? page.FromUser(o.Bounds) : page.ToRect(p.Text?.Bounds ?? p.Object!.Bounds);

    private static bool Same(Piece a, Piece b) =>
        a.Text is { } t ? b.Text is { } u && (ReferenceEquals(t, u) || t.Bounds == u.Bounds && t.Text == u.Text)
        : a.Object is { } o ? b.Object is { } q && o.Kind == q.Kind && o.Order == q.Order
        : b.Overlay?.ObjectNumber == a.Overlay!.ObjectNumber;

    /// <summary>Lo que hay bajo el ratón: primero lo añadido, después el texto y al final la imagen o el recuadro más pequeño.</summary>
    private Piece? PieceAt(PageView page, Point point)
    {
        if (OverlayAt(page, point) is { Spec: not { IsMarkup: true } } overlay) return new Piece(Overlay: overlay);
        if (_tool != Tool.EditText) return null;
        if (page.HitTest(point) is { } block) return new Piece(block);
        return page.ObjectAt(point) is { } o ? new Piece(Object: o) : null;
    }

    private void ClearGroup()
    {
        if (_groupPage is not null && _status.Text == _groupStatus) SetStatus("");
        if (_groupPage is not { } page) return;
        // Lo que ya habían pedido las flechas se aplica a lo que estaba elegido.
        if (_groupTimer is { IsEnabled: true })
        {
            _groupTimer.Stop();
            if (page.PicksShift != default && _groupWork.IsCompleted && _pages.Contains(page)) _ = MoveGroupAsync(page, page.PicksShift);
        }
        _groupPage = null;
        _group = [];
        page.Picks = [];
        page.PicksShift = default;
        page.Redraw();
    }

    private string _groupStatus = "";

    private void SetGroup(PageView page, IEnumerable<Piece> pieces)
    {
        // Sin comparar todos con todos: un plano trae decenas de miles de trazos.
        List<Piece> list = [.. pieces.DistinctBy(p => (p.Text?.Bounds, p.Text?.Text, p.Object?.Kind, p.Object?.Order, p.Overlay?.ObjectNumber))];
        if (list.Count == 0) { Pick(null); return; }
        if (list is [{ Text: null } one]) { Pick(page, one.Overlay, one.Object); return; }
        Pick(null);
        _groupPage = page;
        _group = list;
        page.Picks = [.. list.Select(p => PieceRect(page, p))];
        page.Redraw();
        UpdatePanel();
        SetStatus(_groupStatus = list.Count == 1 ? T("1 texto elegido: arrástralo, o Supr para borrarlo.") : T($"{list.Count} elegidos: arrástralos juntos, o Supr para borrarlos."));
    }

    /// <summary>Lo que hay elegido en una página, sea uno o varios.</summary>
    private List<Piece> PiecesOf(PageView page) => _groupPage == page ? [.. _group]
        : _picked is { Field: null } p && p.Page == page ? [p.Overlay is { } o ? new Piece(Overlay: o) : new Piece(Object: p.Image)] : [];

    private void TogglePiece(PageView page, Piece piece)
    {
        List<Piece> now = PiecesOf(page);
        List<Piece> whole = [.. Whole(page, [piece])];
        if (now.Any(p => Same(p, piece))) now.RemoveAll(p => whole.Any(w => Same(w, p))); else now.AddRange(whole);
        SetGroup(page, now);
    }

    private bool InGroup(PageView page, Point point) => _groupPage == page && PieceAt(page, point) is { } at && _group.Any(p => Same(p, at));

    /// <summary>Un clic, sin arrastrar, sobre uno de los elegidos: se queda solo ese.</summary>
    private async Task PressPieceAsync(PageView page, Piece? piece)
    {
        page.PicksShift = default;
        // De un grupo no se queda uno solo: para eso está el doble clic.
        if (piece?.Overlay is { } one && Members(page, one) is { Count: > 1 } all && all.All(m => _group.Any(p => p.Overlay?.ObjectNumber == m.ObjectNumber))) { SetGroup(page, all.Select(o => new Piece(Overlay: o))); return; }
        if (piece?.Text is { } block) { Pick(null); await OpenEditorAfterCommitAsync(page, block); }
        else Pick(page, piece?.Overlay, piece?.Object);
    }

    // ───────────────────────── Marco ─────────────────────────

    /// <summary>Lo que coge el marco: los textos y, con <paramref name="all"/>, también recuadros, líneas, imágenes y todo lo añadido.
    /// Con <paramref name="inside"/>, solo lo que queda entero dentro; si no, lo que toca.</summary>
    private IEnumerable<Piece> Framed(PageView page, Rect box, bool all, bool inside = false)
    {
        // Un fondo puede salirse de la página, y el marco no: cuenta la parte que se ve.
        var sheet = new Rect(0, 0, page.Width, page.Height);
        bool In(Rect r) => inside ? box.Contains(PageView.Touches(sheet, r) ? r.Intersect(sheet) : r) : PageView.Touches(box, r);
        foreach (OverlayItem o in _items.Where(i => i.PageIndex == page.PageIndex && i.Spec is not { IsMarkup: true }))
            if ((all || o.Spec is { Kind: OverlayKind.Text }) && In(page.FromUser(o.Bounds))) yield return new Piece(Overlay: o);
        foreach (EditableBlock b in page.Blocks ?? [])
            if (In(page.ToRect(b.Bounds))) yield return new Piece(b);
        if (!all) yield break;
        // El fondo de toda la página lo toca cualquier marco: solo entra si se ha abarcado entero.
        foreach (PageObject o in page.Images.Concat(page.Paths.Where(p => inside || !page.IsBackdrop(p))))
            if (In(page.ToRect(o.Bounds))) yield return new Piece(Object: o);
    }

    private void ContinueFrame(Drag drag, Point point)
    {
        PageView page = drag.Page;
        drag.Last = point = new Point(Math.Clamp(point.X, 0, page.Width), Math.Clamp(point.Y, 0, page.Height));
        // De fábrica manda la tecla. Como en AutoCAD: hacia la derecha, lo que queda entero dentro; hacia la izquierda, lo que toca. En los dos, también
        // lo de detrás: recuadros, líneas e imágenes (user, 30-dic-2026).
        bool byWay = _prefs.FrameByDirection && !drag.All, back = point.X < drag.Start.X, all = byWay || drag.All;
        var box = new Rect(new Point(Math.Min(point.X, drag.Start.X), Math.Min(point.Y, drag.Start.Y)), new Point(Math.Max(point.X, drag.Start.X), Math.Max(point.Y, drag.Start.Y)));
        page.Frame = (box, byWay ? back : all);
        drag.Framed = [.. Framed(page, box, all, inside: byWay && !back)];
        page.Picks = [.. drag.Before.Concat(drag.Framed).Select(p => PieceRect(page, p))];
        page.Redraw();
        SetStatus(byWay && !back ? T($"Todo lo que queda entero dentro: {drag.Framed.Count}. Hacia la izquierda, basta con tocarlo.")
            : all ? T($"Todo lo que toca el marco: {drag.Framed.Count}")
            : T($"Textos: {drag.Framed.Count}. Con Ctrl, también recuadros, líneas e imágenes."));
    }

    /// <summary>Ctrl se puede pulsar o soltar a mitad del marco.</summary>
    private void FrameKey(Key key, bool down)
    {
        if (key is not (Key.LeftCtrl or Key.RightCtrl) || _drag is not { Mode: DragMode.Frame, Moved: true } drag || drag.All == down) return;
        drag.All = down;
        ContinueFrame(drag, drag.Last);
    }

    private void FinishFrame(Drag drag)
    {
        PageView page = drag.Page;
        page.Frame = null;
        if (drag.Moved)
        {
            SetGroup(page, drag.Before.Concat(Whole(page, drag.Framed)));
            if (_picked is null && _group.Count == 0) SetStatus("");
        }
        else if (drag.More) { if (drag.Under is { } piece) TogglePiece(page, piece); }
        else Pick(drag.Under is null ? null : page, null, drag.Under?.Object);
        if (_groupPage is null) page.Picks = [];
        page.Redraw();
    }

    /// <summary>Lo que se puede dejar a gusto de cada uno y no hace falta tener a la vista.</summary>
    private async Task ShowPreferencesAsync()
    {
        CheckBox Box(string text, string about, bool on, StackPanel to)
        {
            var box = new CheckBox { Content = text, IsChecked = on, FontSize = 13 };
            to.Children.Add(box);
            var more = Muted(about);
            more.Margin = new Thickness(28, -4, 0, 8);
            to.Children.Add(more);
            return box;
        }
        var form = new StackPanel { Spacing = 2 };
        string[] themes = ["claro", "oscuro", "sistema"];
        var theme = new ComboBox { ItemsSource = new[] { T("Claro"), T("Oscuro"), T("El del equipo") }, SelectedIndex = Math.Max(0, Array.IndexOf(themes, _prefs.Theme)), MinWidth = 150 };
        // Se ve al elegirlo; si se cancela, vuelve el de antes.
        theme.SelectionChanged += (_, _) => Paleta.Set(Application.Current!, themes[Math.Max(0, theme.SelectedIndex)]);
        form.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 12), Children = { Docked(theme, Dock.Right), new TextBlock { Text = T("Aspecto de la ventana"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center } } });
        string[] codes = ["", .. Texts.Languages.Select(l => l.Code)];
        var language = new ComboBox { ItemsSource = (string[])[T("El del equipo"), .. Texts.Languages.Select(l => l.Name)], SelectedIndex = Math.Max(0, Array.IndexOf(codes, _prefs.Language)), MinWidth = 150 };
        Avalonia.Automation.AutomationProperties.SetName(language, T("Idioma"));
        form.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 12), Children = { Docked(language, Dock.Right), new TextBlock { Text = T("Idioma"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center } } });
        var author = new TextBox { Text = _prefs.Author, PlaceholderText = Environment.UserName, FontSize = 13, MinHeight = 28, Width = 200, MaxLength = 80 };
        Avalonia.Automation.AutomationProperties.SetName(author, T("Tu nombre en los comentarios"));
        form.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 12), Children = { Docked(author, Dock.Right), new TextBlock { Text = T("Tu nombre en los comentarios"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center } } });
        CheckBox way = Box(T("Elegir con el marco como en AutoCAD"), T("Coge textos, recuadros, líneas e imágenes, también lo de detrás. Hacia la derecha, lo que queda entero dentro. Hacia la izquierda, todo lo que toca. Sin marcar: solo textos, y con Ctrl todo."), _prefs.FrameByDirection, form);
        CheckBox keys = Box(T("Elegir herramientas con una sola tecla"), T("V seleccionar, H mano, T editar, U resaltar, S nota, K sello… La lista entera, en Ayuda › Atajos de teclado."), _prefs.LetterTools, form);
        CheckBox outlines = Box(T("Mostrar los recuadros al editar"), T("Sin ellos se marca solo lo que hay bajo el ratón."), _prefs.ShowOutlines, form);
        CheckBox again = Box(T("Volver a abrir lo de la última vez"), T("Al abrir el programa, los mismos documentos, por la página donde estabas. Solo se apunta dónde están, nunca lo que dicen."), _prefs.Reopen, form);
        CheckBox places = Box(T("Abrir cada documento por donde lo dejaste"), T("La misma página, el mismo tamaño y la misma escala de medir."), _prefs.KeepPlaces, form);
        CheckBox written = Box(T("Recordar lo que escribo en los formularios"), T("Lo propone en casillas parecidas. Se queda en este equipo. Nunca recuerda contraseñas, cuentas ni tarjetas. Al quitarlo, se borra."), _prefs.KeepWritten, form);
        if (!await Dialogs.FormAsync(this, T("Preferencias"), 460, form, T("Guardar"))) { Paleta.Set(Application.Current!, _prefs.Theme); return; }
        _prefs.Theme = themes[Math.Max(0, theme.SelectedIndex)];
        string spoken = codes[Math.Max(0, language.SelectedIndex)];
        bool other = spoken != _prefs.Language;
        _prefs.Language = spoken;
        _prefs.FrameByDirection = way.IsChecked == true;
        _prefs.LetterTools = keys.IsChecked == true;
        _prefs.Reopen = again.IsChecked == true;
        _prefs.KeepPlaces = places.IsChecked == true;
        _prefs.Author = (author.Text ?? "").Trim();
        // Al quitarlo, la lista se borra ya.
        if (!_prefs.KeepPlaces) _prefs.Places = [];
        _prefs.KeepWritten = written.IsChecked == true;
        if (!_prefs.KeepWritten) _prefs.Written = [];
        _prefs.LeftOpen = OpenNow();
        _prefs.Save();
        ShowOutlines(outlines.IsChecked == true);
        UpdatePanel();
        if (other) SetStatus(T("El idioma cambia al volver a abrir el programa."), Paleta.Good);
    }

    // ───────────────────────── Cambios ─────────────────────────

    /// <summary>Lleva cada cosa a su recuadro nuevo, en un solo paso de Deshacer, y las deja elegidas.</summary>
    private Task ReshapeGroupAsync(PageView page, IReadOnlyList<(Piece Piece, Rect To)> changes, string done) => _groupWork = ReshapeGroupNowAsync(page, changes, done);

    private async Task ReshapeGroupNowAsync(PageView page, IReadOnlyList<(Piece Piece, Rect To)> changes, string done)
    {
        if (changes.Count == 0) return;
        int index = page.PageIndex, rotation = page.Geometry.Rotation;
        List<Piece> chosen = _group;
        Vector moving = page.PicksShift;
        var inPage = new List<Moved>();
        var added = new List<(OverlayItem Item, PdfContentBounds To)>();
        foreach (var (piece, to) in changes)
        {
            PdfContentBounds a = page.ToUser(PieceRect(page, piece)), z = page.ToUser(to), b = piece.Overlay?.Bounds ?? piece.Text?.Bounds ?? piece.Object!.Bounds;
            double dx = z.Left - a.Left, dy = z.Bottom - a.Bottom, w = b.Width + z.Width - a.Width, h = b.Height + z.Height - a.Height;
            var target = new PdfContentBounds(b.Left + dx, b.Bottom + dy, b.Left + dx + w, b.Bottom + dy + h);
            if (piece.Overlay is { } item) added.Add((item, target));
            else inPage.Add(new Moved(piece.Text, piece.Object, target));
        }
        List<Piece> pieces = [.. changes.Select(c => c.Piece)];
        var move = new GroupMove(index, inPage, added.Count == 0 ? null : bytes =>
        {
            foreach (var (item, to) in added) bytes = Overlays.Move(bytes, item, rotation, to);
            return bytes;
        });
        bool ok = await RunEditAsync(move.Run, done, move);
        // Mientras se aplicaba se puede haber elegido otra cosa, o estar ya en otro documento.
        if (!_pages.Contains(page) || !ReferenceEquals(_group, chosen) || _groupPage != page) return;
        // Lo que hayan pedido entretanto las flechas o el ratón sigue pendiente: de lo que se ve corrido se quita lo que ya está puesto.
        page.PicksShift -= moving;
        if (_drag is { Mode: DragMode.Group } holding) holding.Owed -= moving;
        _groupTimer?.Stop();
        if (!ok) { SetGroup(page, pieces); return; }
        await RegroupAsync(page, inPage, added.Select(a => a.Item), chosen);
        if (_groupPage == page && page.PicksShift != default && _drag is null) _groupTimer?.Start();
    }

    /// <summary>Vuelve a encontrar lo elegido después de cambiarlo: un texto, por lo que dice y dónde está; lo demás, por su puesto.</summary>
    private async Task RegroupAsync(PageView page, IEnumerable<Moved> inPage, IEnumerable<OverlayItem> added, List<Piece> chosen)
    {
        if (_session is null) return;
        if (_tool == Tool.EditText) await LoadBlocksAsync([page]);
        if (!_pages.Contains(page) || !ReferenceEquals(_group, chosen)) return;
        var again = new List<Piece>();
        foreach (Moved m in inPage)
        {
            if (m.Object is { } o)
            {
                if ((o.Kind == PageObjectKind.Path ? page.Paths : page.Images).FirstOrDefault(i => i.Kind == o.Kind && i.Order == o.Order) is { } same) again.Add(new Piece(Object: same));
                continue;
            }
            EditableBlock? near = (page.Blocks ?? []).Where(b => b.Text == m.Text!.Text)
                .MinBy(b => Math.Abs(b.Bounds.Left - m.To.Left) + Math.Abs(b.Bounds.Bottom - m.To.Bottom));
            if (near is not null && Math.Abs(near.Bounds.Left - m.To.Left) + Math.Abs(near.Bounds.Bottom - m.To.Bottom) < 4) again.Add(new Piece(near));
        }
        foreach (OverlayItem old in added)
            if (_items.FirstOrDefault(i => i.PageIndex == old.PageIndex && i.Index == old.Index) is { } now) again.Add(new Piece(Overlay: now));
        string said = _status.Text ?? "";
        Vector shown = page.PicksShift;
        SetGroup(page, again);
        if (_groupPage == page) { page.PicksShift = shown; page.Redraw(); }
        SetStatus(said, Paleta.Good);
    }

    /// <summary>El movimiento del grupo que se está aplicando.</summary>
    private Task _groupWork = Task.CompletedTask;

    private async Task FlushGroupAsync()
    {
        try { await _groupWork; }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); _groupWork = Task.CompletedTask; }
        _groupTimer?.Stop();
        if (_groupPage is { } page && page.PicksShift != default && _drag is null) await MoveGroupAsync(page, page.PicksShift);
    }

    private Task MoveGroupAsync(PageView page, Vector by) =>
        ReshapeGroupAsync(page, [.. _group.Select(p => (p, PieceRect(page, p).Translate(by)))], _group.Count == 1 ? T("Movido.") : T($"{_group.Count} movidos."));

    private async Task DeleteGroupAsync()
    {
        // Lo que pidan las flechas va antes: borra lo que hay donde se ve.
        await FlushGroupAsync();
        if (_groupPage is not { } page || _group.Count == 0) return;
        int index = page.PageIndex, count = _group.Count;
        List<Moved> inPage = [.. _group.Where(p => p.Overlay is null).Select(p => new Moved(p.Text, p.Object, p.Text?.Bounds ?? p.Object!.Bounds))];
        List<OverlayItem> added = [.. _group.Where(p => p.Overlay is not null).Select(p => p.Overlay!)];
        List<Piece> pieces = [.. _group];
        Pick(null);
        if (!await RunEditAsync(bytes =>
        {
            if (inPage.Count > 0) bytes = PageSurgeon.DeleteAll(bytes, index, inPage);
            return added.Count > 0 ? OverlayService.Delete(bytes, added) : bytes;
        }, count == 1 ? T("Borrado.") : T($"{count} borrados.")) && _pages.Contains(page) && _groupPage is null && _picked is null) SetGroup(page, pieces);
    }

    /// <summary>El texto de lo elegido, de arriba abajo y de izquierda a derecha.</summary>
    private string GroupText() => _groupPage is not { } page ? "" : string.Join(Environment.NewLine, _group
        .Where(p => p.Text is not null || p.Overlay?.Spec is { Kind: OverlayKind.Text }).Select(p => (Rect: PieceRect(page, p), Text: p.Text?.Text ?? p.Overlay!.Spec!.Text))
        .OrderBy(p => Math.Round(p.Rect.Center.Y / 6)).ThenBy(p => p.Rect.X).Select(p => p.Text));

    private bool GroupKey(Key key, bool ctrl, double step)
    {
        if (_groupPage is null) return false;
        switch (key)
        {
            case Key.Delete or Key.Back: _ = DeleteGroupAsync(); return true;
            case Key.C when ctrl && _group.Any(p => p.Overlay is not null): _ = CopyPickedAsync(); return true;
            case Key.C when ctrl && GroupText() is { Length: > 0 } text: _ = CopyToClipboardAsync(text); return true;
            case Key.Left: NudgeGroup(-step, 0); return true;
            case Key.Right: NudgeGroup(step, 0); return true;
            case Key.Up: NudgeGroup(0, -step); return true;
            case Key.Down: NudgeGroup(0, step); return true;
        }
        return false;
    }

    private Avalonia.Threading.DispatcherTimer? _groupTimer;

    /// <summary>Las flechas se juntan en un solo paso de Deshacer.</summary>
    private void NudgeGroup(double x, double y)
    {
        if (_groupPage is not { } page) return;
        page.PicksShift += new Vector(x, y) * page.Scale;
        page.Redraw();
        if (_groupTimer is null)
        {
            _groupTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _groupTimer.Tick += (_, _) =>
            {
                // Con el paso anterior aún en marcha se espera a que acabe.
                if (!_groupWork.IsCompleted || _drag is not null) return;
                _groupTimer.Stop();
                if (_groupPage is { } now && now.PicksShift != default) _ = MoveGroupAsync(now, now.PicksShift);
            };
        }
        _groupTimer.Stop();
        _groupTimer.Start();
    }

    /// <summary>Todo lo de la página: textos, imágenes, recuadros y añadidos.</summary>
    private void PickAll()
    {
        if (_pages.Count == 0) return;
        PageView page = _pages[CurrentPage()];
        LoadBlocksNow(page);
        SetGroup(page, Framed(page, new Rect(0, 0, page.Width, page.Height), all: true));
    }

    // ───────────────────────── Alinear y repartir ─────────────────────────

    private enum Arrange { Left, Center, Right, Top, Middle, Bottom, SpreadAcross, SpreadDown, SameWidth, SameHeight }

    private async Task ArrangeAsync(Arrange how)
    {
        if (_groupPage is not { } page || _group.Count < 2) return;
        var all = _group.Select(p => (Piece: p, Rect: PieceRect(page, p))).ToList();
        Rect whole = all.Skip(1).Aggregate(all[0].Rect, (r, p) => r.Union(p.Rect));
        List<(Piece Piece, Rect To)> next;
        if (how is Arrange.SpreadAcross or Arrange.SpreadDown)
        {
            bool across = how == Arrange.SpreadAcross;
            if (all.Count < 3) { SetStatus(T("Para repartir hacen falta tres o más.")); return; }
            all = [.. all.OrderBy(p => across ? p.Rect.Center.X : p.Rect.Center.Y)];
            // El mismo hueco entre uno y otro; los de los extremos no se mueven.
            double gap = across ? (whole.Width - all.Sum(p => p.Rect.Width)) / (all.Count - 1) : (whole.Height - all.Sum(p => p.Rect.Height)) / (all.Count - 1), at = across ? whole.X : whole.Y;
            next = [];
            foreach (var (piece, r) in all)
            {
                next.Add((piece, across ? r.WithX(at) : r.WithY(at)));
                at += (across ? r.Width : r.Height) + gap;
            }
        }
        else if (how is Arrange.SameWidth or Arrange.SameHeight)
        {
            // Un texto de la página no se estira. La medida es la del primero que se eligió.
            var can = all.Where(p => p.Piece.Text is null && p.Piece.Overlay?.Spec is not { Kind: OverlayKind.Text }).ToList();
            if (can.Count < 2) { SetStatus(T("Los textos no se estiran: elige al menos dos imágenes, recuadros o añadidos.")); return; }
            Size like = can[0].Rect.Size;
            next = [.. can.Select(p => (p.Piece, how == Arrange.SameWidth ? p.Rect.WithWidth(like.Width) : p.Rect.WithHeight(like.Height)))];
        }
        else next = [.. all.Select(p => (p.Piece, how switch
        {
            Arrange.Left => p.Rect.WithX(whole.X), Arrange.Right => p.Rect.WithX(whole.Right - p.Rect.Width), Arrange.Center => p.Rect.WithX(whole.Center.X - p.Rect.Width / 2),
            Arrange.Top => p.Rect.WithY(whole.Y), Arrange.Bottom => p.Rect.WithY(whole.Bottom - p.Rect.Height), _ => p.Rect.WithY(whole.Center.Y - p.Rect.Height / 2)
        }))];
        next = [.. next.Where(n => PieceRect(page, n.Piece) is var r && (Math.Abs(r.X - n.To.X) + Math.Abs(r.Y - n.To.Y) + Math.Abs(r.Width - n.To.Width) + Math.Abs(r.Height - n.To.Height)) > 0.05)];
        if (next.Count == 0) { SetStatus(T("Ya estaban así.")); return; }
        List<Piece> group = [.. _group];
        await ReshapeGroupAsync(page, next, T("Colocados."));
        // Los que no se han movido también siguen elegidos.
        if (_groupPage == page || _picked?.Page == page) SetGroup(page, PiecesOf(page).Concat(group.Where(g => !next.Any(n => Same(n.Piece, g)))));
    }

    private void BuildGroupPanel(StackPanel panel)
    {
        int texts = _group.Count(p => p.Text is not null);
        panel.Children.Add(Heading(_group.Count == 1 ? T("Texto elegido") : T($"{_group.Count} elegidos")));
        panel.Children.Add(Muted(T("Arrástralos juntos o muévelos con las flechas. Mayúsculas + clic añade o quita uno.")));
        if (_group.Count > 1)
        {
            var row = new WrapPanel();
            void Add(string icon, string tip, Arrange how)
            {
                var b = new Button { Content = Icons.Make(icon, 16), Padding = new Thickness(7), Margin = new Thickness(0, 0, 4, 4), Background = Paleta.ChromeAlt };
                ToolTip.SetTip(b, tip);
                Avalonia.Automation.AutomationProperties.SetName(b, tip);
                b.Click += (_, _) => _ = ArrangeAsync(how);
                row.Children.Add(b);
            }
            Add(Icons.EdgeLeft, T("Alinear por la izquierda"), Arrange.Left);
            Add(Icons.EdgeCenter, T("Centrar en vertical"), Arrange.Center);
            Add(Icons.EdgeRight, T("Alinear por la derecha"), Arrange.Right);
            Add(Icons.EdgeTop, T("Alinear por arriba"), Arrange.Top);
            Add(Icons.EdgeMiddle, T("Alinear por el medio"), Arrange.Middle);
            Add(Icons.EdgeBottom, T("Alinear por abajo"), Arrange.Bottom);
            if (_group.Count > 2) { Add(Icons.SpreadAcross, T("Repartir a lo ancho"), Arrange.SpreadAcross); Add(Icons.SpreadDown, T("Repartir a lo alto"), Arrange.SpreadDown); }
            if (_group.Count - texts > 1) { Add(Icons.SameWidth, T("El mismo ancho que el primero"), Arrange.SameWidth); Add(Icons.SameHeight, T("El mismo alto que el primero"), Arrange.SameHeight); }
            panel.Children.Add(row);
        }
        AddGroupMeasures(panel);
        List<OverlayItem> marks = [.. PickedMarks().Where(i => i is { Foreign: false, Spec.IsMarkup: false })];
        if (marks.Count > 1)
        {
            bool joined = marks[0].Spec!.Group is { } name && marks.All(m => m.Spec!.Group == name);
            panel.Children.Add(WideButton(joined ? Icons.Split : Icons.Combine, joined ? T("Desagrupar") : T("Agrupar"), () => _ = GroupPickedAsync(!joined)));
        }
        if (GroupText().Length > 0) panel.Children.Add(WideButton(Icons.Copy, T("Copiar el texto"), () => _ = CopyToClipboardAsync(GroupText())));
        panel.Children.Add(WideButton(Icons.Trash, _group.Count == 1 ? T("Eliminar") : T($"Eliminar los {_group.Count}"), () => _ = DeleteGroupAsync()));
    }

    // ───────────────────────── Un recuadro de fondo ─────────────────────────

    private void BuildPathPanel(StackPanel panel, PageObject path)
    {
        PathLook look = path.Look ?? new PathLook(null, null, 1);
        bool line = Math.Min(path.Bounds.Width, path.Bounds.Height) < 4;
        panel.Children.Add(Heading(line ? T("Línea de la página") : T("Recuadro de fondo")));
        panel.Children.Add(Muted(T("Ya elegido, arrástralo para moverlo o usa los tiradores para cambiar su tamaño.")));
        panel.Children.Add(FormatControls.Row(T("Fondo"), FormatControls.ColorButton(look.Fill, true, T("Color de fondo"), c => _ = PaintPathAsync(path, l => l with { Fill = c }))));
        panel.Children.Add(FormatControls.Row(T("Borde"), FormatControls.ColorButton(look.Stroke, true, T("Color del borde"), c => _ = PaintPathAsync(path, l => l with { Stroke = c }))));
        if (look.Stroke is not null)
            panel.Children.Add(FormatControls.Row(T("Grosor"), FormatControls.Number(Math.Round(look.Width, 2), 0.25, 40, 0.5, "0.##", T("En puntos"), v => _ = PaintPathAsync(path, l => l with { Width = v }))));
    }

    private async Task PaintPathAsync(PageObject path, Func<PathLook, PathLook> change)
    {
        PageView page = _pages[path.PageIndex];
        // Dos cambios seguidos van uno sobre otro.
        PageObject now = page.Paths.FirstOrDefault(p => p.Order == path.Order) ?? path;
        PathLook old = now.Look ?? new PathLook(null, null, 1), look = change(old);
        if (look == old) return;
        if (look.Stroke is not null && look.Width < 0.25) look = look with { Width = 1 };
        if (look is { Fill: null, Stroke: null }) { SetStatus(T("Sin fondo ni borde no se vería: bórralo con Supr si no lo quieres.")); return; }
        if (await RunEditAsync(b => PageSurgeon.PaintPath(b, now, look), T("Color cambiado."))) await RepickImageAsync(page, now);
    }
}

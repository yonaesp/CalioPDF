using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

public sealed partial class MainWindow
{
    /// <param name="quiet">Se sigue escribiendo en el mismo texto: la barra de estado dice otra cosa.</param>
    private void OpenEditor(PageView page, EditableBlock block, bool quiet = false)
    {
        if (_session is null) return;
        CloseEditor();
        BlockStyle style;
        try
        {
            lock (_session.EngineLock)
                style = (_editor ?? _editorReady.Result).DescribeStyle(_session.Engine, _session.Fonts, block);
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e))
        {
            style = new BlockStyle(block.FontName, "", block.FontSize, false, false, false, false, "");
        }
        _editor ??= _editorReady.Result;

        Rect rect = page.ToRect(block.Bounds);
        double fontSize = Math.Max(4, style.FontSize * page.Scale);
        double leading = block.Paragraph is { Leading: > 0 } p ? p.Leading * page.Scale
            : block.Rows.Count > 1 ? (block.Rows[0].Bounds.Top - block.Rows[^1].Bounds.Top) / (block.Rows.Count - 1) * page.Scale
            : fontSize * 1.2;
        PageGeometry g = page.Geometry;
        PdfContentBounds row0 = block.Rows[0].Bounds;
        _editorColor = _session.Render.GetTextColor(block.PageIndex, row0.Left + g.CropLeft, row0.Bottom + g.CropBottom, row0.Right + g.CropLeft, row0.Top + g.CropBottom) ?? "#000000";
        _format = TextFormat.None;
        IBrush foreground = new SolidColorBrush(Color.Parse(_editorColor));
        var box = new TextBox
        {
            Text = block.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontSize = fontSize,
            LetterSpacing = block.Rows[0].Tracking * page.Scale,
            LineHeight = Math.Max(fontSize, leading),
            FontWeight = style.Bold ? FontWeight.Bold : FontWeight.Normal,
            FontStyle = style.Italic ? FontStyle.Italic : FontStyle.Normal,
            Foreground = foreground,
            CaretBrush = foreground,
            BorderBrush = Paleta.AccentBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(2, 0),
            MinHeight = 0,
            MinWidth = Math.Max(40, rect.Width + 6),
            CornerRadius = new CornerRadius(0),
            VerticalContentAlignment = VerticalAlignment.Top
        };
        const string fallback = "Arial, Liberation Sans, Inter";
        string installed = style.DisplayFamily.Length > 0 ? $"{FontNames.Plain(style.DisplayFamily)}, {fallback}" : fallback;
        // La letra incrustada en el PDF, si dibuja todo el bloque; si no, la misma instalada o una parecida.
        if (style.Program is { } program && PdfFontFamilies.Get(program, installed) is { } embedded)
        {
            box.FontFamily = embedded.Family;
            // El programa ya es negrita o cursiva: pedirlo otra vez haría que Avalonia la simulara encima.
            box.FontWeight = embedded.Face.Weight;
            box.FontStyle = embedded.Face.Style;
        }
        else if (style.DisplayFamily.Length > 0)
            box.FontFamily = new FontFamily(installed);
        // Que el cuadro se vea como la página, con su mismo fondo y sin el resaltado azul de Fluent al enfocar.
        _editorPaper = page.PaperAround(rect);
        SetPaper(box, PaperFor(Color.Parse(_editorColor), _editorPaper));
        box.Resources["TextControlBorderBrushFocused"] = Paleta.AccentBrush;
        box.Resources["TextControlForegroundFocused"] = foreground;
        // La primera línea del cuadro queda sobre la primera línea del PDF.
        double top = rect.Top - Math.Max(0, (Math.Max(fontSize, leading) - (block.Rows[0].Bounds.Top - block.Rows[0].Bounds.Bottom) * page.Scale) / 2) - 1;
        Canvas.SetLeft(box, rect.Left - 3);
        Canvas.SetTop(box, top);
        page.Children.Add(box);
        page.Editing = block;
        page.Redraw();
        _editorBox = box;
        _editorFont = (box.FontFamily, box.FontWeight, box.FontStyle);
        _editorScale = page.Scale;
        _editorPage = page;
        _editorBlock = block;
        _editorStyle = style;
        _forceReflow = false;
        _lastError = null;
        _history = _session.HistoryOf(block);
        box.TextChanged += (_, _) => UpdateRestore();
        FocusBox(box, all: false);
        UpdateChrome();
        UpdatePanel();
        if (!quiet) SetStatus(block.Paragraph is not null
            ? T("Editando un párrafo · Ctrl+Intro aplica, Esc cancela · un clic fuera también aplica.")
            : T("Editando una línea · Ctrl+Intro aplica, Esc cancela · un clic fuera también aplica."));
    }

    private Color _editorPaper;

    /// <summary>El fondo de un cuadro de texto: el de la página, salvo que la letra no se distinga de él (blanco sobre blanco).</summary>
    private static Color PaperFor(Color ink, Color paper)
    {
        static double Light(Color c)
        {
            static double Linear(byte v) => v <= 10 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
            return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        }
        double a = Light(ink), b = Light(paper);
        if ((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05) >= 1.6) return paper;
        return a > 0.4 ? Color.Parse("#4A4A4A") : Colors.White;
    }

    private static void SetPaper(TextBox box, Color paper)
    {
        var brush = new SolidColorBrush(paper);
        box.Background = brush;
        box.Resources["TextControlBackgroundFocused"] = brush;
        box.Resources["TextControlBackgroundPointerOver"] = brush;
    }

    /// <summary>El último texto por el que se ha pasado con Tab. Por su sitio: tras editarlo, los recuadros son otros.</summary>
    private (int Page, PdfContentBounds Box)? _keyBlock;

    private bool PageHasKeys => FocusManager?.GetFocusedElement() switch { null => true, Visual v => ReferenceEquals(v, _scroll) || _scroll.IsVisualAncestorOf(v), _ => false };

    /// <summary>«Editar» sin ratón: Tab pasa de un texto a otro, también al de la página siguiente, e Intro lo abre.</summary>
    private bool EditKey(Key key, bool ctrl, bool shift)
    {
        if (_tool != Tool.EditText || ctrl || _drag is not null || _pages.Count == 0 || key is not (Key.Tab or Key.Enter) || !PageHasKeys) return false;
        static double Away(PdfContentBounds a, PdfContentBounds b) => Math.Abs(a.Left - b.Left) + Math.Abs(a.Top - b.Top);
        List<EditableBlock> Of(int page) { LoadBlocksNow(_pages[page]); return [.. (_pages[page].Blocks ?? []).OrderByDescending(b => Math.Round(b.Bounds.Top / 3)).ThenBy(b => b.Bounds.Left)]; }
        // Si se ha ido a otra parte del documento, se empieza por lo que se ve.
        if (_keyBlock is { } old && (old.Page >= _pages.Count || Math.Abs(old.Page - CurrentPage()) > 1)) _keyBlock = null;
        int at = _keyBlock?.Page ?? CurrentPage();
        List<EditableBlock> blocks = Of(at);
        int now = _keyBlock is { } last && blocks.Count > 0 ? blocks.IndexOf(blocks.MinBy(b => Away(b.Bounds, last.Box))!) : shift ? blocks.Count : -1;
        if (key == Key.Enter)
        {
            if (_keyBlock is null || now < 0 || now >= blocks.Count) return false;
            Pick(null);
            OpenEditor(_pages[at], blocks[now]);
            return true;
        }
        now += shift ? -1 : 1;
        while (now < 0 || now >= blocks.Count)
        {
            at += shift ? -1 : 1;
            if (at < 0 || at >= _pages.Count) { SetStatus(T("No hay más textos en el documento.")); return true; }
            blocks = Of(at);
            now = shift ? blocks.Count - 1 : 0;
        }
        EditableBlock block = blocks[now];
        PageView page = _pages[at];
        _keyBlock = (at, block.Bounds);
        Pick(null);
        foreach (PageView other in _pages.Where(p => p.Hover is not null)) { other.Hover = null; other.Redraw(); }
        page.Hover = block;
        page.Redraw();
        ScrollTo(page, page.ToUser(page.ToRect(block.Bounds)));
        SetStatus(T($"«{Short(block.Text)}» · Intro lo edita · Tab, el siguiente"));
        return true;
    }

    private void CloseEditor()
    {
        if (_editorBox is null) return;
        bool had = _editorBox.IsKeyboardFocusWithin;
        _editorPage?.Children.Remove(_editorBox);
        // Lo siguiente que se teclee es de la página, no de nadie.
        if (had) _scroll.Focus();
        if (_editorPage is not null)
        {
            _editorPage.Editing = null;
            _editorPage.Redraw();
        }
        _editorBox = null;
        _editorPage = null;
        _editorBlock = null;
        _editorStyle = null;
        _history = null;
        UpdateChrome();
        UpdatePanel();
    }

    /// <summary>Aplica lo escrito. Devuelve false si no se pudo (el cuadro sigue abierto con el motivo).</summary>
    /// <param name="stay">Se sigue escribiendo en él después.</param>
    private async Task<bool> CommitEditAsync(bool stay = false)
    {
        // Guardado y aplicado seguidos: el segundo espera al primero, y aplica lo que se haya tecleado después.
        while (_applying)
        {
            await _editGate.WaitAsync();
            _editGate.Release();
        }
        if (_editorBox is not { } box || _editorBlock is null || _editorPage is not { } page || _session is null) return true;
        string text = (box.Text ?? "").Replace("\r\n", "\n");
        if (text == _editorBlock.Text && !_forceReflow && _format.IsEmpty)
        {
            if (stay) return true;
            CloseEditor();
            SetStatus(T("Sin cambios."));
            return true;
        }
        _applying = true;
        box.IsReadOnly = !stay;
        SetStatus(T("Aplicando…"));
        await _editGate.WaitAsync();
        // Cancelado mientras esperaba.
        if (_session is not { } session || _editorBlock is null || _editorBox != box) { _editGate.Release(); _applying = false; return true; }
        byte[] source = session.Bytes;
        EditableBlock block = _editorBlock;
        bool reflow = _forceReflow;
        TextFormat format = _format;
        BlockStyle style = _editorStyle!;
        TextEditService editor = _editor ?? await _editorReady;
        try
        {
            if (format.OriginalFont && _history is { } history)
            {
                // Con la letra que tenía: se deshace solo el cambio de fuente y lo demás se vuelve a poner.
                DocumentVersion? restored = null;
                try { restored = await Task.Run(() => DocumentSession.BuildRestored(history, onlyFont: true, new TextEdit(editor, block, style, text, reflow, format))); }
                catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { } // se escribe con la que trae el PDF, aquí debajo
                if (restored is not null && session == _session)
                {
                    _applying = false;
                    CloseEditor();
                    session.Restore(history, restored);
                    SetStatus(T($"Texto con su fuente original ({format.Family})."), Paleta.Good);
                    return true;
                }
            }
            EditOutcome outcome = await Task.Run(() => editor.Apply(source, block, text, reflow, format));
            if (_testSlow > 0) await Task.Delay(_testSlow);
            _applying = false;
            // Este cambio es del documento en el que se escribió. Con otro delante, no se pone en ninguno.
            if (session != _session) { CloseEditor(); SetStatus(T("Ese texto no se ha cambiado: su documento ya no está delante."), Paleta.Bad); return true; }
            // Cancelado mientras se aplicaba: no se aplica.
            if (_editorBox != box) return true;
            if (!stay || outcome.RowsChanged == 0) CloseEditor();
            if (outcome.RowsChanged == 0) { SetStatus(T("Sin cambios.")); return true; }
            session.Push(outcome.Document, new TextEdit(editor, block, style, text, reflow, format));
            if (stay) await GoOnEditingAsync(session, page, block, box, text);
            IBrush brush = outcome.Match is FontMatch.Original or FontMatch.Embedded or FontMatch.Installed ? Paleta.Good : Paleta.Warn;
            SetStatus(outcome.Summary, brush);
            return true;
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e))
        {
            if (_editorBox is not null) _editorBox.IsReadOnly = false;
            _lastError = Reason.Of(e);
            SetStatus(T($"No se pudo aplicar: {_lastError}"), Paleta.Bad);
            // Se aplicaba al cambiar de herramienta: se vuelve a donde está el cuadro, para que se vea qué pasa.
            if (_editorBox is not null && _tool != Tool.EditText) { string why = _status.Text ?? ""; SetTool(Tool.EditText); SetStatus(why, Paleta.Bad); }
            UpdatePanel();
            _editorBox?.Focus();
            return false;
        }
        catch (Exception e)
        {
            if (_editorBox is not null) _editorBox.IsReadOnly = false;
            CrashLog.Write(e);
            SayFailure(e);
            return false;
        }
        // Con un fallo que no se espera, también: si no, no se podría volver a cambiar ningún texto.
        finally { _applying = false; _editGate.Release(); }
    }

    // ───────────────────────── Restaurar ─────────────────────────

    private TextHistory? _history;
    private readonly Button _restore = new() { Padding = new Thickness(8, 4), FontSize = 12.5, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>El botón solo se puede pulsar si hay algo que devolver a como estaba.</summary>
    private void UpdateRestore() => _restore.IsEnabled = _editorBlock is { } block
        && (_history is not null || !_format.IsEmpty || (_editorBox?.Text ?? "").Replace("\r\n", "\n") != block.Text);

    private Control RestoreHeading(string title)
    {
        (_restore.Parent as Panel)?.Children.Remove(_restore);
        if (_restore.Content is null)
        {
            _restore.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { Icons.Make(Icons.Restore, 14), new Label { Text = T("Restaurar") } } };
            _restore.Click += (_, _) => _ = RestoreEditedAsync();
        }
        ToolTip.SetTip(_restore, _history is { } h ? T($"Volver a como estaba al abrir el PDF: «{(h.OriginalText.Length > 80 ? h.OriginalText[..80] + "…" : h.OriginalText)}»{(h.OriginalStyle is { } s ? $", {s.Family} {s.FontSize:0.#}" : "")}")
            : T("Quitar los cambios de este texto"));
        UpdateRestore();
        DockPanel.SetDock(_restore, Dock.Right);
        return new DockPanel { Children = { _restore, Heading(title) } };
    }

    private async Task RestoreEditedAsync()
    {
        if (_editorBox is not { } box || _editorBlock is not { } block || _applying) return;
        if (_history is { } history) { await RestoreAsync(history); return; }
        // Nada aplicado aún: basta con dejar el cuadro como se abrió.
        box.Text = block.Text;
        _forceReflow = false;
        _lastError = null;
        SetFormat(TextFormat.None);
        UpdatePanel();
        box.Focus();
        SetStatus(T("El texto vuelve a estar como en el PDF."));
    }

    /// <summary>Devuelve un texto a como estaba al abrir el PDF, sin perder los cambios que se hicieron después en otros sitios.</summary>
    private async Task RestoreAsync(TextHistory history)
    {
        await _editGate.WaitAsync();
        try
        {
            if (_session is not { } session) return;
            SetStatus(T("Restaurando…"));
            DocumentVersion restored = await Task.Run(() => DocumentSession.BuildRestored(history));
            if (session != _session) return;
            CloseEditor();
            if (!session.Restore(history, restored)) { SetStatus(T("El documento ha cambiado mientras tanto: prueba otra vez."), Paleta.Warn); return; }
            await LoadOverlaysAsync();
            SetStatus(T("Texto restaurado como estaba al abrir el PDF."), Paleta.Good);
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e))
        {
            SetStatus(T($"No se pudo restaurar: {Reason.Of(e)} Con Deshacer (Ctrl+Z) sí se puede ir hacia atrás."), Paleta.Bad);
        }
        finally { _editGate.Release(); }
    }

    // ───────────────────────── Fuentes ─────────────────────────

    private FontShelf? _shelf;
    private FontShelf Shelf => _shelf ??= new FontShelf(_editorReady.Result.Fonts, _prefs);
    private FontPicker? _fontPicker;

    private FontPicker PickFont(string current, string? original, string text, Action<string> chosen, Action<string?>? preview = null)
    {
        IReadOnlyList<string> document = _session is { CanModify: true } session ? session.DocumentFonts(Shelf.Fonts).Families : [];
        // Un texto añadido se escribe con una fuente del equipo: las que solo están en el PDF valen para el texto del PDF.
        if (preview is null) document = [.. document.Where(d => Shelf.Fonts.Choices.Any(c => c.Name.Equals(d, StringComparison.OrdinalIgnoreCase)))];
        return _fontPicker = new FontPicker(Shelf, current, original, document, text, chosen, preview);
    }

    /// <summary>El formato con otra fuente: la que tiene ahora, la que tenía al abrir el PDF, otra del documento o una del equipo.</summary>
    private TextFormat WithFont(TextFormat format, string name, BlockStyle style)
    {
        format = format with { Family = null, OriginalFont = false, DocumentFonts = null };
        if (name.Equals(style.Family, StringComparison.OrdinalIgnoreCase)) return format;
        DocumentFonts fonts = _session!.DocumentFonts(Shelf.Fonts);
        return format with
        {
            Family = name,
            OriginalFont = name.Equals(_history?.OriginalStyle?.Family, StringComparison.OrdinalIgnoreCase),
            DocumentFonts = fonts.Families.Contains(name, StringComparer.OrdinalIgnoreCase) ? fonts : null
        };
    }

    /// <summary>Con qué letra se enseña el cuadro para un formato.</summary>
    private (FontFamily Family, FontWeight Weight, FontStyle Style) EditorLook(TextFormat format, BlockStyle style)
    {
        if (!format.ChangesFont) return _editorFont;
        const string fallback = "Arial, Liberation Sans, Inter";
        bool bold = format.Bold ?? style.Bold, italic = format.Italic ?? style.Italic;
        string name = format.Family ?? style.DisplayFamily;
        ReadOnlyMemory<byte>? program = format.OriginalFont && _history?.OriginalStyle is { Program: not null } was && was.Bold == bold && was.Italic == italic ? was.Program
            : format.DocumentFonts?.Find(name, bold, italic, _editorBlock?.Text.Replace("\n", "") ?? "")?.Font.FontData;
        if (program is { } own && PdfFontFamilies.Get(own, fallback) is { } embedded) return (embedded.Family, embedded.Face.Weight, embedded.Face.Style);
        return Shelf.Look(name, bold, italic) ?? (new FontFamily($"{FontNames.Plain(Shelf.Fonts.InstalledFamilyName(FontNames.Normalize(name)) ?? name)}, {fallback}"),
            bold ? FontWeight.Bold : FontWeight.Normal, italic ? FontStyle.Italic : FontStyle.Normal);
    }

    // ───────────────────────── Panel derecho ─────────────────────────

    private void UpdatePanel()
    {
        MarkToolbar();
        var panel = new StackPanel { Spacing = 10 };
        if (_session is null)
        {
            panel.Children.Add(Heading(T("Herramientas")));
            panel.Children.Add(Muted(T("Abre un PDF para empezar.")));
        }
        else if (!_session.CanModify) BuildLockedPanel(panel, _session);
        else if (_tool == Tool.Organize) BuildOrganizePanel(panel);
        else if (_tool == Tool.EditText && _editorBlock is not null && _editorStyle is not null) BuildFormatPanel(panel, _editorBlock, _editorStyle);
        else if (_textEditor is { } writing)
        {
            panel.Children.Add(Heading(T("Texto")));
            OverlayControls(panel, writing.Spec, SetOverlayTextStyle);
            var apply = new Button { Content = T("Aplicar"), Background = Paleta.AccentBrush, Foreground = Brushes.White, Padding = new Thickness(16, 6) };
            apply.Click += (_, _) => _ = CommitOverlayTextAsync();
            var cancel = new Button { Content = T("Cancelar"), Padding = new Thickness(16, 6) };
            cancel.Click += (_, _) => { CloseOverlayText(); ShowPicked(); };
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, apply } });
            panel.Children.Add(Muted(T("Ctrl+Intro aplica · Esc cancela")));
        }
        else if (_zone is { } zone) BuildZonePanel(panel, zone);
        else if (_placing is { } kind && _placingSpec is { } placing)
        {
            panel.Children.Add(Heading(_keptMark is { } mine ? mine.Mark.Name : _holeOf is null ? new OverlayItem(0, 0, 0, "", default, placing, "", "", null).Label : T("Hueco")));
            panel.Children.Add(_placingHint = Muted(_status.Text ?? ""));
            if (kind is not (OverlayKind.Image or OverlayKind.Signature or OverlayKind.Seal) && _holeOf is null)
                OverlayControls(panel, placing, next => { _placingSpec = next; RememberLook(next); CountChanged(); });
            panel.Children.Add(WideButton(Icons.Close, T("Terminar (Esc)"), () => { if (_counting) { _ = EndCountAsync(); return; } StopPlacing(); SetStatus(""); }));
        }
        else if (_groupPage is not null) BuildGroupPanel(panel);
        else if (_picked is { } picked) BuildObjectPanel(panel, picked);
        else if (HasTextSelection)
        {
            panel.Children.Add(Heading(T("Texto seleccionado")));
            panel.Children.Add(WideButton(Icons.Copy, T("Copiar"), () => _ = CopySelectionAsync()));
            panel.Children.Add(WideButton(Icons.Highlight, T("Resaltar"), () => _ = PlaceAsync(OverlayKind.Highlight)));
            panel.Children.Add(WideButton(Icons.Underline, T("Subrayar"), () => _ = PlaceAsync(OverlayKind.Underline)));
            panel.Children.Add(WideButton(Icons.Strike, T("Tachar", "texto"), () => _ = PlaceAsync(OverlayKind.StrikeOut)));
            panel.Children.Add(WideButton(Icons.Redact, T("Borrar y tapar en negro"), () => _ = RedactZonesAsync()));
        }
        else if (_preparing) BuildPreparePanel(panel);
        else BuildToolsPanel(panel);
        PanelTyping? typing = TakePanelTyping();
        Control? same = SamePanelBox(typing, panel);
        _panelAbout = PanelAbout();
        _rightPanel.Content = panel;
        ShowPanel();
        if (same is not null) GoOnTyping(typing!, same);
    }

    private TextFormat _format = TextFormat.None;
    private string _editorColor = "#000000";
    private double _editorScale = 1;
    private (FontFamily Family, FontWeight Weight, FontStyle Style) _editorFont;

    private void BuildFormatPanel(StackPanel panel, EditableBlock block, BlockStyle style)
    {
        string current = style.Family.Length > 0 ? style.Family : style.PdfFontName;
        string? original = _history?.OriginalStyle?.Family;
        panel.Children.Add(RestoreHeading(block.Paragraph is not null ? T("Párrafo") : T("Texto")));
        panel.Children.Add(PickFont(_format.Family ?? current, original, block.Text,
            f => SetFormat(WithFont(_format, f == current ? style.Family : f, style)),
            f => ShowFormat(f is null ? _format : WithFont(_format, f == current ? style.Family : f, style))));
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children =
            {
                FormatControls.Number(_format.Size ?? Math.Round(style.FontSize, 1), 1, 400, 1, "0.#", T("Tamaño en puntos"),
                    v => SetFormat(_format with { Size = Math.Abs(v - Math.Round(style.FontSize, 1)) < 0.05 ? null : v })),
                FormatControls.ColorButton(_format.Color is { } c ? FormatControls.Hex(c) : _editorColor, false, T("Color del texto"),
                    hex => SetFormat(_format with { Color = hex is null || hex.Equals(_editorColor, StringComparison.OrdinalIgnoreCase) ? null : OverlayService.Rgb(hex) }))
            }
        });
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children =
            {
                FormatControls.Toggle(FormatControls.Letter("N", bold: true), T("Negrita (Ctrl+B)"), _format.Bold ?? style.Bold, v => SetFormat(_format with { Bold = v == style.Bold ? null : v })),
                FormatControls.Toggle(FormatControls.Letter("K", italic: true), T("Cursiva (Ctrl+I)"), _format.Italic ?? style.Italic, v => SetFormat(_format with { Italic = v == style.Italic ? null : v })),
                FormatControls.Toggle(FormatControls.Letter("S", decoration: TextDecorations.Underline), T("Subrayado (Ctrl+U)"), _format.Underline, v => SetFormat(_format with { Underline = v })),
                FormatControls.Toggle(FormatControls.Letter(T("abc"), decoration: TextDecorations.Strikethrough), T("Tachado"), _format.Strike, v => SetFormat(_format with { Strike = v }))
            }
        });
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children =
            {
                AlignButton(TextAlign.Left, Icons.AlignLeft, T("Alinear a la izquierda")),
                AlignButton(TextAlign.Center, Icons.AlignCenter, T("Centrar")),
                AlignButton(TextAlign.Right, Icons.AlignRight, T("Alinear a la derecha"))
            }
        });
        panel.Children.Add(FormatControls.Row(T("Espacio entre letras"), FormatControls.Number(_format.Spacing ?? 0, -5, 50, 0.1, "0.##", T("En puntos"),
            v => SetFormat(_format with { Spacing = Math.Abs(v) < 0.005 ? null : v }))));
        if (block.Paragraph is not null)
        {
            panel.Children.Add(FormatControls.Row(T("Interlineado"), FormatControls.Number(_format.Leading ?? 1, 0.5, 4, 0.05, "0.##", T("Veces el que tenía"),
                v => SetFormat(_format with { Leading = Math.Abs(v - 1) < 0.005 ? null : v }))));
            var reflow = new CheckBox { Content = T("Rehacer los saltos de línea"), IsChecked = _forceReflow };
            reflow.IsCheckedChanged += (_, _) => _forceReflow = reflow.IsChecked == true;
            panel.Children.Add(reflow);
            if (block.Paragraph.MixedStyles) panel.Children.Add(Muted(T("Este párrafo mezcla estilos: si se reajusta entero, toma el más usado.")));
        }
        panel.Children.Add(Muted(T($"En el PDF: {(style.PdfFontName.Length > 0 ? style.PdfFontName : T("fuente sin nombre"))}, {style.Note}. ") +
            T("Si no cambias la fuente, se conserva la original.")));

        if (_lastError is not null)
            panel.Children.Add(Hint(Icons.Warning, Paleta.Bad, _lastError));

        var apply = new Button { Content = T("Aplicar"), Background = Paleta.AccentBrush, Foreground = Brushes.White, Padding = new Thickness(16, 6) };
        apply.Click += (_, _) => _ = CommitEditAsync();
        var cancel = new Button { Content = T("Cancelar"), Padding = new Thickness(16, 6) };
        cancel.Click += (_, _) => { CloseEditor(); SetStatus(T("Edición cancelada.")); };
        var delete = ToolButton(Icons.Trash, T("Borrar este texto"), () => _ = DeleteBlockAsync(_editorPage!, block));
        panel.Children.Add(new DockPanel
        {
            Margin = new Thickness(0, 6, 0, 0),
            LastChildFill = false,
            Children =
            {
                Docked(delete, Dock.Left),
                Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cancel, apply } }, Dock.Right)
            }
        });
        panel.Children.Add(Muted(T("Ctrl+Intro aplica · Esc cancela")));
    }

    private Control AlignButton(TextAlign align, string icon, string tip) =>
        FormatControls.Toggle(Icons.Make(icon, 16), tip, _format.Align == align, on => { SetFormat(_format with { Align = on ? align : null }); UpdatePanel(); });

    /// <summary>Cambia el formato y lo enseña en el propio cuadro, sin aplicarlo aún al PDF.</summary>
    private void SetFormat(TextFormat format)
    {
        if (_editorBox is null || _editorStyle is not { } style) return;
        // Pedir lo que ya tiene no es un cambio: así se conserva la fuente original.
        _format = format with { Bold = format.Bold == style.Bold ? null : format.Bold, Italic = format.Italic == style.Italic ? null : format.Italic };
        ShowFormat(_format);
        UpdateRestore();
        BackToWriting();
    }

    /// <summary>Pinta el cuadro con un formato, sin quedárselo.</summary>
    private void ShowFormat(TextFormat format)
    {
        if (_editorBox is not { } box || _editorStyle is not { } style) return;
        (box.FontFamily, box.FontWeight, box.FontStyle) = EditorLook(format, style);
        double size = (format.Size ?? style.FontSize) * _editorScale, before = box.FontSize;
        box.FontSize = Math.Max(4, size);
        box.LineHeight = Math.Max(box.FontSize, box.LineHeight * box.FontSize / before);
        IBrush color = new SolidColorBrush(Color.Parse(format.Color is { } c ? FormatControls.Hex(c) : _editorColor));
        box.Foreground = color;
        box.CaretBrush = color;
        SetPaper(box, PaperFor(((SolidColorBrush)color).Color, _editorPaper));
        box.Resources["TextControlForegroundFocused"] = color;
        box.Resources["TextControlForegroundPointerOver"] = color;
        box.LetterSpacing = (format.Spacing ?? _editorBlock?.Rows[0].Tracking ?? 0) * _editorScale;
        box.TextAlignment = format.Align switch { TextAlign.Center => TextAlignment.Center, TextAlign.Right => TextAlignment.Right, _ => TextAlignment.Left };
    }

    /// <summary>Ctrl+B, Ctrl+I y Ctrl+U dentro del cuadro.</summary>
    private bool FormatKey(Key key)
    {
        if (_editorStyle is not { } style) return false;
        switch (key)
        {
            case Key.B: bool bold = !(_format.Bold ?? style.Bold); SetFormat(_format with { Bold = bold == style.Bold ? null : bold }); break;
            case Key.I: bool italic = !(_format.Italic ?? style.Italic); SetFormat(_format with { Italic = italic == style.Italic ? null : italic }); break;
            case Key.U: SetFormat(_format with { Underline = !_format.Underline }); break;
            default: return false;
        }
        UpdatePanel();
        return true;
    }

    private async Task DeleteBlockAsync(PageView page, EditableBlock block)
    {
        CloseEditor();
        await RunEditAsync(bytes => PageSurgeon.DeleteText(bytes, block), T("Texto borrado."), new TextDelete(block));
    }

    /// <summary>Lo que dice la barra de estado mientras se coloca algo, repetido en el panel.</summary>
    private Label? _placingHint;

    private static Label Heading(string text) => new() { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Paleta.TextMain };

    private static Label Muted(string text) => new() { Text = Keyboard.Say(text), FontSize = 12, Foreground = Paleta.TextMuted, TextWrapping = TextWrapping.Wrap };

    private static Control Field(string label, string value) => new StackPanel
    {
        Spacing = 1,
        Children =
        {
            new Label { Text = label, FontSize = 11, Foreground = Paleta.TextMuted },
            new Label { Text = value, FontSize = 13, Foreground = Paleta.TextMain, TextWrapping = TextWrapping.Wrap }
        }
    };

    private static Control Hint(string icon, IBrush brush, string text) => new DockPanel
    {
        Children =
        {
            Docked(new Border { Child = Icons.Make(icon, 14, brush, 2), Margin = new Thickness(0, 2, 8, 0), VerticalAlignment = VerticalAlignment.Top }, Dock.Left),
            new Label { Text = text, FontSize = 12, Foreground = Paleta.TextMain, TextWrapping = TextWrapping.Wrap }
        }
    };
}

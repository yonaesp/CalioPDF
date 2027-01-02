using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Documents;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Tachar de verdad: primero se ve, en la página y en una lista, todo lo que se va a borrar; después se aplica.</summary>
public sealed partial class MainWindow
{
    /// <summary>Un dato por tachar. Puede ocupar varias líneas.</summary>
    private sealed class Strike(string text, IReadOnlyList<(int Page, PdfContentBounds Area)> areas, bool found)
    {
        public string Text { get; } = text;
        public IReadOnlyList<(int Page, PdfContentBounds Area)> Areas { get; } = areas;
        /// <summary>Lo ha encontrado la búsqueda; si no, se ha marcado a mano.</summary>
        public bool Found { get; } = found;
        public bool On { get; set; } = true;
    }

    private List<Strike> _strikes = [];
    private string _strikeLabel = "";

    /// <summary>Marcar a mano. Si había texto elegido, ya sale marcado.</summary>
    private Task RedactZonesAsync()
    {
        var chosen = _pages.SelectMany(p => p.SelectedText.Select(b => (p.PageIndex, new PdfContentBounds(b.Left - 1, b.Bottom - 0.5, b.Right + 1, b.Top + 0.5)))).ToList();
        _strikeLabel = "";
        return StrikeAsync([.. chosen.Select(c => new Strike(TextIn(c.Item1, c.Item2), [c], false))], null);
    }

    private string TextIn(int page, PdfContentBounds area) => string.Join(' ', LinesIn(page, area).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private string LinesIn(int page, PdfContentBounds area)
    {
        if (_session is not { } session) return "";
        try { return session.Render.GetText(page).Copy(area); }
        catch (Exception e) when (e is InvalidDataException or ObjectDisposedException) { return ""; }
    }

    /// <summary>«Buscar y tachar datos»: enseña lo encontrado y deja quitar lo que no sea. Falso si no hay nada en las páginas que enseñar.</summary>
    private async Task<bool> ReviewStrikesAsync(DocumentSession session, IReadOnlyDictionary<string, string> values)
    {
        var asked = new Dictionary<string, string>(values);
        var fonts = (await _editorReady).Fonts;
        SetStatus(T("Buscando…"));
        // El que busca cuenta desde la esquina de la parte visible, y las zonas, desde la de la página.
        PageGeometry Of(int page) => session.Render.GetGeometry(page);
        List<Strike> found = await Task.Run(() => ProtectTools.Find(new ToolInput(session.Bytes, session.DisplayName, asked, fonts))
            .Select(f => new Strike(f.Text, [.. f.Areas.Select(a => (f.Page, Of(f.Page) is var g ? new PdfContentBounds(a.Left + g.CropLeft, a.Bottom + g.CropBottom, a.Right + g.CropLeft, a.Top + g.CropBottom) : a))], true))
            .OrderBy(s => s.Areas[0].Page).ThenByDescending(s => Math.Round(s.Areas[0].Area.Top / 6)).ThenBy(s => s.Areas[0].Area.Left).ToList());
        if (session != _session || found.Count == 0) return false;
        _strikeLabel = asked.GetValueOrDefault("rótulo") ?? "";
        await StrikeAsync(found, asked);
        if (_zone is not null) { GoToStrike(found[0]); SetStatus(T($"{Plural(found.Count, T("dato encontrado"), T("datos encontrados"))}. Quita los que no haya que tachar y pulsa «Tachar».")); }
        return true;
    }

    /// <summary>Las marcas que se dejaron sin aplicar al elegir otra cosa.</summary>
    private (DocumentSession Session, IReadOnlyList<int> Pages, List<(int Page, PdfContentBounds Area)> Zones)? _strikesLeft;
    /// <summary>Lo ya tachado, y lo que se ha dicho que se deja sin tachar.</summary>
    private ZoneMode? _struck, _leftUnstruck;

    private bool Unstruck => _zone is { Warns: true, Zones.Count: > 0 } mode && mode != _struck && mode != _leftUnstruck;

    /// <summary>Con zonas marcadas y sin tachar, el fichero saldría con los datos a la vista. False: no hay que seguir.</summary>
    private async Task<bool> StruckAsync()
    {
        if (!Unstruck || _zone is not { } mode) return true;
        string strike = T("Tachar ahora"), leave = T("Seguir sin tachar");
        string answer = await Dialogs.AskAsync(this, T("Hay zonas sin tachar"), (mode.Zones.Count == 1 ? T("Has marcado 1 zona, pero aún no está tachada") : T($"Has marcado {mode.Zones.Count} zonas, pero aún no están tachadas")) + T(": lo que hay debajo sigue en el documento."), strike, leave, T("Cancelar"));
        if (_zone != mode) return false;
        if (answer == leave) { _leftUnstruck = mode; return true; }
        if (answer != strike) return false;
        await ApplyZonesAsync();
        return mode == _struck;
    }

    private void GoToStrike(Strike strike)
    {
        if (strike.Areas[0].Page < _pages.Count) ScrollTo(_pages[strike.Areas[0].Page], strike.Areas[0].Area);
    }

    /// <param name="asked">Lo que se pidió buscar, para taparlo también en las propiedades y los marcadores. Null si se marca a mano.</param>
    private async Task StrikeAsync(List<Strike> start, Dictionary<string, string>? asked)
    {
        if (asked is null && start.Count == 0 && _strikesLeft is { } left && left.Session == _session && left.Pages.SequenceEqual(_session.PageIds)) start = [.. left.Zones.Select(z => new Strike(TextIn(z.Page, z.Area), [z], false))];
        _strikesLeft = null;
        List<Strike> strikes = _strikes = start;
        ZoneMode mode = null!;
        void Sync() { _leftUnstruck = null; mode.Zones.Clear(); mode.Zones.AddRange(strikes.Where(s => s.On).SelectMany(s => s.Areas)); ShowZones(); }
        mode = new ZoneMode(T("Tachar datos"), asked is null ? T("Arrastra sobre lo que haya que tapar. Al aplicar, se borra del documento: no se puede recuperar del fichero guardado.")
            : T("Esto es lo que se va a borrar. Puedes quitar lo que no sea y arrastrar en la página para añadir más."), T("Tachar"))
        {
            Many = true, Lists = true, Warns = true, Keeps = asked is null,
            Added = zone => strikes.Add(new Strike(TextIn(zone.Page, zone.Area), [zone], false)),
            Options = panel => BuildStrikes(panel, strikes, Sync),
            Run = async zones =>
            {
                if (_session is not { } session || !await SignedChangeAcceptedAsync()) return false;
                string note = "", label = _strikeLabel, message = "";
                var own = zones.Where(z => z.Page < _pages.Count).Select(z => (z.Page, InEngine(_pages[z.Page], z.Area))).ToList();
                // Lo marcado a mano también se tapa donde se repita fuera de las páginas.
                string[] byHand = [.. strikes.Where(s => s is { Found: false, On: true }).SelectMany(s => s.Areas).Where(z => z.Page < _pages.Count).Select(z => LinesIn(z.Page, z.Area)).Where(t => t.Length > 0)];
                SetStatus(T("Tachando…"));
                if (asked is null)
                {
                    if (!await RunEditAsync(b => ProtectTools.RedactZones(b, own, byHand, label, CancellationToken.None, out note), T("Tachado.", "datos"))) return false;
                    message = $"{(own.Count == 1 ? T("1 zona tachada") : T($"{own.Count} zonas tachadas"))}.";
                }
                else
                {
                    var fonts = (await _editorReady).Fonts;
                    var values = new Dictionary<string, string>(asked) { ["rótulo"] = label };
                    // Un texto que se queda en un sitio y se tacha en otro, fuera de las páginas se tapa.
                    string[] spared = [.. strikes.Where(s => s is { Found: true, On: false }).Select(s => s.Text).Except(strikes.Where(s => s is { Found: true, On: true }).Select(s => s.Text), StringComparer.OrdinalIgnoreCase)];
                    if (!await RunEditAsync(b =>
                    {
                        ToolResult made = ProtectTools.RedactChosen(new ToolInput(b, "", values, fonts), own, spared, byHand, strikes.Count(k => k.On));
                        message = made.Message;
                        return made.Document ?? throw new NotSupportedException(made.Message);
                    }, T("Tachado.", "datos"))) return false;
                }
                SetStatus(T($"{message} Guarda el documento para que el fichero quede limpio.{note}"), Paleta.Good);
                return true;
            }
        };
        mode.Zones.AddRange(strikes.SelectMany(s => s.Areas));
        await StartZoneAsync(mode);
        if (_zone == mode && strikes.Count > 0) ShowZones();
    }

    private void BuildStrikes(StackPanel panel, List<Strike> strikes, Action sync)
    {
        var label = new TextBox { Text = _strikeLabel, PlaceholderText = T("Escribir encima (opcional)"), FontSize = 12.5, MinHeight = 28, MaxLength = 60 };
        label.TextChanged += (_, _) => _strikeLabel = label.Text ?? "";
        ToolTip.SetTip(label, T("Por ejemplo: CONFIDENCIAL"));
        panel.Children.Add(label);
        if (strikes.Count == 0) return;
        // Las mismas palabras salen muchas veces: se encienden y se apagan de golpe.
        var all = new CheckBox { Content = T($"{strikes.Count(s => s.On)} de {strikes.Count}"), IsThreeState = false, IsChecked = strikes.All(s => s.On) ? true : strikes.Any(s => s.On) ? null : false, FontSize = 12.5, MinHeight = 24 };
        Avalonia.Automation.AutomationProperties.SetName(all, T("Todos"));
        all.Click += (_, _) => { bool on = !strikes.All(s => s.On); foreach (Strike s in strikes) s.On = on; sync(); };
        panel.Children.Add(all);
        var list = new ListBox { MaxHeight = 300, Background = Brushes.Transparent, ItemsSource = strikes.ToList(), ItemTemplate = new FuncDataTemplate<Strike>((strike, _) =>
        {
            if (strike is null) return null;
            var box = new CheckBox { IsChecked = strike.On, MinHeight = 22, MinWidth = 0 };
            Avalonia.Automation.AutomationProperties.SetName(box, strike.Text);
            box.Click += (_, _) => { strike.On = box.IsChecked == true; sync(); };
            var page = new Label { Text = T($"pág. {strike.Areas[0].Page + 1}"), FontSize = 11.5, Foreground = Paleta.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            var text = new Label { Text = strike.Text.Length > 0 ? strike.Text : T("(zona sin texto)"), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            ToolTip.SetTip(text, text.Text);
            return new DockPanel { Background = Brushes.Transparent, Children = { Docked(box, Dock.Left), Docked(page, Dock.Right), text } };
        }) };
        list.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x)) { Setters = { new Avalonia.Styling.Setter(PaddingProperty, new Thickness(4, 1)), new Avalonia.Styling.Setter(MinHeightProperty, 0.0) } });
        list.SelectionChanged += (_, _) => { if (list.SelectedItem is Strike strike) GoToStrike(strike); };
        panel.Children.Add(list);
        if (_pages.Count > 1 && strikes[^1] is { Found: false, Areas: [var last, ..] })
            panel.Children.Add(WideButton(Icons.Pages, T("Repetir la última en todas las páginas"), () =>
            {
                // Un membrete o un pie: el mismo sitio en cada página que mida lo mismo.
                PageGeometry g = _pages[last.Page].Geometry;
                foreach (PageView page in _pages.Where(p => p.PageIndex != last.Page && Math.Abs(p.Geometry.Width - g.Width) < 2 && Math.Abs(p.Geometry.Height - g.Height) < 2))
                {
                    var area = new PdfContentBounds(last.Area.Left - g.CropLeft + page.Geometry.CropLeft, last.Area.Bottom - g.CropBottom + page.Geometry.CropBottom, last.Area.Right - g.CropLeft + page.Geometry.CropLeft, last.Area.Top - g.CropBottom + page.Geometry.CropBottom);
                    if (!strikes.Any(s => s.Areas.Contains((page.PageIndex, area)))) strikes.Insert(strikes.Count - 1, new Strike("", [(page.PageIndex, area)], false));
                }
                sync();
                SetStatus(T($"Marcado en {Plural(strikes.Count(s => s.Areas.Any(a => a.Area.Height == last.Area.Height)), T("página"), T("páginas"))}."));
            }));
    }
}

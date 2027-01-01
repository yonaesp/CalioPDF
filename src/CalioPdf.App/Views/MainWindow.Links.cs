using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CalioPdf.Core;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Documents;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Poner y cambiar enlaces, y abrir los que llevan a otro fichero.</summary>
public sealed partial class MainWindow
{
    /// <summary>Lo que se está eligiendo de un enlace: adónde lleva y cómo se ve.</summary>
    private sealed class LinkChoice
    {
        public int Kind;
        public string Address = "", File = "";
        public int Page = 1, FilePage = 1;
        public LinkLook Look = new();
    }

    private LinkLook _linkLook = new();
    /// <summary>En los guiones, el fichero que se habría elegido.</summary>
    private string? _testPick;

    private void LinkFields(Panel panel, LinkChoice c, Action? changed = null)
    {
        var kinds = new ComboBox { ItemsSource = new[] { T("A una dirección web"), T("A una página"), T("A otro fichero") }, SelectedIndex = c.Kind, HorizontalAlignment = HorizontalAlignment.Stretch };
        var web = new TextBox { Text = c.Address, PlaceholderText = T("https://…") };
        var page = new NumericUpDown { Value = c.Page, Minimum = 1, Maximum = Math.Max(1, _pages.Count), FormatString = "0" };
        var name = new Label { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5 };
        var pick = new Button { Content = T("Elegir…") };
        DockPanel.SetDock(pick, Dock.Left);
        name.Margin = new Avalonia.Thickness(8, 0, 0, 0);
        var file = new DockPanel { Children = { pick, name } };
        Control filePage = FormatControls.Row(T("Abrirlo por la página"), FormatControls.Number(c.FilePage, 1, 99999, 1, "0", T("La página de ese PDF"), v => c.FilePage = (int)v));
        void Show()
        {
            (web.IsVisible, page.IsVisible, file.IsVisible) = (c.Kind == 0, c.Kind == 1, c.Kind == 2);
            filePage.IsVisible = c.Kind == 2 && c.File.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
            name.Text = c.File.Length == 0 ? T("Ninguno") : Path.GetFileName(c.File);
            ToolTip.SetTip(name, c.File.Length == 0 ? null : c.File);
            changed?.Invoke();
        }
        kinds.SelectionChanged += (_, _) => { c.Kind = Math.Max(0, kinds.SelectedIndex); Show(); };
        web.TextChanged += (_, _) => c.Address = web.Text ?? "";
        page.ValueChanged += (_, _) => c.Page = (int)(page.Value ?? 1);
        pick.Click += async (_, _) =>
        {
            if (_testing && _testPick is { } given) { c.File = given; Show(); return; }
            var types = new FilePickerFileType(T("Documentos")) { Patterns = [.. Links.Kinds.Select(k => "*" + k)] };
            _choosing++;
            try
            {
                var found = await (TopLevel.GetTopLevel(pick) ?? this).StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Fichero al que lleva el enlace"), FileTypeFilter = [types] });
                if (found is [var one, ..] && one.TryGetLocalPath() is { } path) { c.File = path; Show(); }
            }
            finally { _choosing--; }
        };
        foreach (Control one in (Control[])[kinds, web, page, file, filePage]) panel.Children.Add(one);

        var frame = new ComboBox { ItemsSource = new[] { T("Sin marco"), T("Con un recuadro"), T("Subrayado") }, SelectedIndex = (int)c.Look.Frame, HorizontalAlignment = HorizontalAlignment.Stretch };
        Control color = FormatControls.Row(T("Color"), FormatControls.ColorButton(c.Look.Color, false, T("Color"), v => c.Look = c.Look with { Color = v ?? c.Look.Color }));
        Control width = FormatControls.Row(T("Grosor"), FormatControls.Number(c.Look.Width, 0.25, 12, 0.5, "0.##", T("En puntos"), v => c.Look = c.Look with { Width = v }));
        void Framed() => color.IsVisible = width.IsVisible = c.Look.Frame != LinkFrame.None;
        frame.SelectionChanged += (_, _) => { c.Look = c.Look with { Frame = (LinkFrame)Math.Max(0, frame.SelectedIndex) }; Framed(); };
        foreach (Control one in (Control[])[frame, color, width]) panel.Children.Add(one);
        Show();
        Framed();
    }

    /// <summary>Lo elegido, listo para guardarse; si falta algo, qué.</summary>
    private (LinkGoal? Goal, string Why) GoalOf(LinkChoice c)
    {
        if (c.Kind == 1) return (new LinkGoal(Page: Math.Clamp(c.Page, 1, _pages.Count) - 1), "");
        if (c.Kind == 0) return Address(c.Address) is { } whole ? (new LinkGoal(whole), "") : (null, T("Escribe antes la dirección, por ejemplo https://ejemplo.es"));
        if (c.File.Length == 0) return (null, T("Elige antes el fichero."));
        // El que ya llevaba se queda como está: puede que aquí no exista.
        if (Path.IsPathFullyQualified(c.File) && _session is { } session)
        {
            if (session.FilePath is not { } own) return (null, T("Guarda antes el documento: el enlace se cuenta desde su carpeta."));
            string to = Links.Relative(c.File, own);
            if (Links.Locate(to, own, OperatingSystem.IsWindows()).Why is not LinkRefusal.None and var why) return (null, Refused(why));
            return (new LinkGoal(File: to, FilePage: c.FilePage - 1), "");
        }
        return (new LinkGoal(File: c.File, FilePage: c.FilePage - 1), "");
    }

    private static string Refused(LinkRefusal why) => why switch
    {
        LinkRefusal.Network => T("Este enlace lleva a otro equipo de la red, y no se abre: podría quedarse con tu contraseña de Windows."),
        LinkRefusal.Kind => T("Este enlace lleva a un fichero que no es un documento, y no se abre."),
        LinkRefusal.Nowhere => T("Guarda antes este documento: su enlace se cuenta desde la carpeta en la que esté."),
        _ => T("El fichero de este enlace no está donde dice.")
    };

    private async Task AddLinkAsync(string address = "")
    {
        var choice = new LinkChoice { Look = _linkLook, Address = address };
        await StartZoneAsync(new ZoneMode(T("Enlace nuevo"), T("Escribe adónde lleva y arrastra sobre la zona que se podrá pulsar."), T("Crear"))
        {
            Options = panel => LinkFields(panel, choice),
            Run = async zones =>
            {
                if (GoalOf(choice) is not ({ } goal, _)) { SetStatus(GoalOf(choice).Why, Paleta.Bad); return false; }
                var (page, zone) = zones[0];
                LinkLook look = _linkLook = choice.Look;
                bool done = await RunEditAsync(b => Links.Add(b, page, zone, goal, look), T("Enlace creado. Se pulsa con la herramienta Seleccionar."));
                if (done) await LoadNavAsync();
                return done;
            }
        });
    }

    /// <summary>Lo escrito, como dirección entera: «ejemplo.es» es «https://ejemplo.es». Null si no es una web ni un correo.</summary>
    private static string? Address(string text)
    {
        text = text.Trim();
        if (text.Length > 0 && !text.Contains(':')) text = text.Contains('@') ? "mailto:" + text : "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" or "mailto" ? uri.AbsoluteUri : null;
    }

    private async Task ChangeLinkAsync(PdfLinkInfo link)
    {
        if (_session is not { } session) return;
        int at = link.PageIndex, index = link.AnnotationIndex;
        var file = Links.FileOf(link.Uri);
        LinkLook before = await Task.Run(() => { lock (session.EngineLock) return Links.LookOf(session.Engine, at, index); });
        if (session != _session) return;
        var choice = new LinkChoice
        {
            Kind = file is not null ? 2 : link.Uri is null ? 1 : 0, Address = file is null ? link.Uri ?? "" : "", Page = (link.DestinationPageIndex ?? 0) + 1,
            File = file?.File ?? "", FilePage = (file?.Page ?? 0) + 1, Look = before
        };
        var was = (choice.Kind, choice.Address, choice.Page, choice.File, choice.FilePage);
        // Si no se toca adónde lleva, se queda como estaba escrito: puede ir a un punto de la página, a un destino con nombre o a una acción que aquí no se sabe escribir.
        bool Same() => was == (choice.Kind, choice.Address, choice.Page, choice.File, choice.FilePage);
        var panel = new StackPanel { Spacing = 10 };
        var note = new Label { Foreground = Paleta.Bad, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        LinkFields(panel, choice, () => note.IsVisible = false);
        panel.Children.Add(note);
        LinkGoal? goal = null;
        if (!await Dialogs.FormAsync(this, T("Cambiar el enlace"), 420, panel, T("Cambiar"), () =>
            {
                if (Same()) { goal = null; return true; }
                (goal, string why) = GoalOf(choice);
                (note.Text, note.IsVisible) = (why, goal is null);
                return goal is not null;
            }) || session != _session) return;
        LinkGoal? to = goal;
        LinkLook? look = choice.Look == before ? null : choice.Look;
        if (to is null && look is null) return;
        await RunEditAsync(b => Links.Change(b, at, index, to, look), T("Enlace cambiado."));
        await LoadNavAsync();
    }

    /// <summary>Abre el fichero de un enlace. Se pregunta siempre, con la ruta entera: lo que se lee en la página puede no ser adonde lleva.</summary>
    private async Task FollowFileAsync(string file, int? page)
    {
        if (_session is not { } session) return;
        var (path, why) = Links.Locate(file, session.FilePath, OperatingSystem.IsWindows());
        if (why == LinkRefusal.None && !File.Exists(path)) why = LinkRefusal.Missing;
        if (why != LinkRefusal.None) { SetStatus(Refused(why), Paleta.Bad); return; }
        if (await Dialogs.AskAsync(this, T("Abrir un fichero"), T($"Este enlace abre un fichero de tu equipo:\n\n{path}"), T("Abrir"), T("Cancelar")) != T("Abrir") || session != _session) return;
        if (!path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            if (_testing) { SetStatus(T($"Se abriría {path}")); return; }
            if (!await Launcher.LaunchFileInfoAsync(new FileInfo(path))) SetStatus(T($"{Brand.System} no ha podido abrir el fichero."), Paleta.Bad);
            return;
        }
        if (await OpenFileAsync(path) && page is { } n && n < _pages.Count) GoToPage(n);
    }
}

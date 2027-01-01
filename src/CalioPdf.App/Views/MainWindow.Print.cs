using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Printing;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Imprimir: el diálogo y el envío.</summary>
public sealed partial class MainWindow
{
    /// <summary>Lo elegido en la ventana de cada impresora, mientras la app está abierta.</summary>
    private readonly Dictionary<string, byte[]> _printerSettings = [];
    private string? _lastPrinter;

    /// <param name="only">Con esta página ya elegida en el diálogo.</param>
    /// <param name="view">Solo esta parte de la página, en puntos.</param>
    private async Task PrintAsync(int? only = null, Rect? view = null)
    {
        if (_session is not { } session) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!session.CanPrint) { SetStatus(T("El autor de este PDF no permite imprimirlo."), Paleta.Bad); return; }
        if (!await CommitAllAsync()) return;
        if (OperatingSystem.IsMacOS()) { await PrintOnMacAsync(session, only, view); return; }
        IReadOnlyList<string> printers = await Task.Run(Printing.Printers);
        if (printers.Count == 0) { await Dialogs.AskAsync(this, T("Imprimir"), T("No hay ninguna impresora instalada en este equipo."), T("Cerrar")); return; }
        string? usual = await Task.Run(Printing.DefaultPrinter);
        PrintJob? job = await AskPrintAsync(session, printers, _lastPrinter is { } last && printers.Contains(last) ? last : usual, only, view);
        if (job is null) return;
        _lastPrinter = job.Printer;
        SetStatus(T("Imprimiendo…"));
        try
        {
            string name = session.DisplayName;
            // De una copia: si se edita mientras imprime, el trabajo no se corta. Uno protegido se abre con su contraseña quitada, solo en memoria.
            byte[] bytes = PrintableCopy(session);
            int total = job.Sheets.Count;
            await Task.Run(() =>
            {
                using PdfiumDocument copy = PdfiumDocument.Open(bytes);
                Printing.Print(copy, job, name, sheet => Avalonia.Threading.Dispatcher.UIThread.Post(() => SetStatus(T($"Imprimiendo… hoja {sheet} de {total}"))));
            });
            SetStatus(T($"Enviado a {job.Printer}: {Plural(total, T("hoja"), T("hojas"))}") + (job.Copies > 1 ? T($", {job.Copies} copias.") : "."), Paleta.Good);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); SetStatus(T($"No se pudo imprimir: {Reason.Of(e)}"), Paleta.Bad); }
    }

    private static byte[] PrintableCopy(DocumentSession session) => session.WithLayers(session.CanModify ? null : session.Render.SaveCopy(removeSecurity: true));

    private static string Millimetres(double w, double h) => $"{w * 25.4 / 72:0.#} × {h * 25.4 / 72:0.#} mm";

    /// <param name="facts">En las pruebas, lo que dice cada impresora.</param>
    /// <param name="many">Se imprimen tantos PDF con estos ajustes; este es la muestra.</param>
    private async Task<PrintJob?> AskPrintAsync(DocumentSession session, IReadOnlyList<string> printers, string? preferred, int? only = null, Rect? view = null, Func<string, PrinterFacts>? facts = null, int many = 0)
    {
        PrintChoices kept = _prefs.Printing;
        // Lo que pide el PDF manda sobre lo de la última vez, y no se recuerda para los demás.
        PrintWishes wishes = many > 0 ? new PrintWishes(false, null, 1) : session.Render.PrintWishes();
        PrintSetup setup = wishes.ActualSize ? kept.Setup with { Size = PrintSize.Actual } : kept.Setup;
        PrinterFacts now = PrinterFacts.Unknown;
        PdfiumDocument? copy = null;
        PrintInk copyInk = PrintInk.All;
        bool closed = false, filling = true;

        static ComboBox Wide(params string[] options) { var box = Choice(options); box.Width = 214; return box; }
        static NumericUpDown Number(double min, double max, double value, double step = 1) => new() { Minimum = (decimal)min, Maximum = (decimal)max, Value = (decimal)Math.Clamp(value, min, max), Increment = (decimal)step, FormatString = "0", Width = 118, FontSize = 13 };
        static CheckBox Check(string text, bool on) => new() { Content = new Label { Text = text, TextWrapping = TextWrapping.Wrap }, IsChecked = on, MinHeight = 26 };

        var printer = Choice([.. printers]);
        (printer.Width, printer.HorizontalAlignment) = (double.NaN, HorizontalAlignment.Stretch);
        printer.SelectedIndex = Math.Max(0, printers.ToList().IndexOf(preferred ?? ""));
        var own = new Button { Content = T("Propiedades…"), FontSize = 12.5, Padding = new Thickness(10, 5), Margin = new Thickness(8, 0, 0, 0), IsVisible = OperatingSystem.IsWindows() || facts is not null };
        ToolTip.SetTip(own, T("La ventana de la propia impresora: calidad, grapado, ahorro de tóner…"));
        DockPanel.SetDock(own, Dock.Right);
        var copies = Number(1, 999, wishes.Copies);
        var gray = Check(T("En escala de grises"), kept.Gray);

        var (picker, read, onPages) = PagePicker(only);
        if (view is not null)
        {
            picker = new Label { Text = T($"Lo que se ve ahora de la página {only + 1}"), Foreground = Paleta.TextMain, TextWrapping = TextWrapping.Wrap };
            read = () => [only ?? CurrentPage()];
        }
        if (many > 0)
        {
            picker = new Label { Text = many == 1 ? session.DisplayName : T($"{many} PDF, enteros. Aquí se ve «{session.DisplayName}»; cada uno sale con estos ajustes y en el papel de sus páginas."), Foreground = Paleta.TextMain, TextWrapping = TextWrapping.Wrap };
            read = () => [.. Enumerable.Range(0, session.PageCount)];
        }
        var note = new Label { Foreground = Paleta.Bad, FontSize = 12, IsVisible = false, Text = T("No entiendo las páginas: escribe, por ejemplo, 1-3, 5."), TextWrapping = TextWrapping.Wrap };

        var paper = Wide(T("Según la página"));
        var tray = Wide(T("La que elija la impresora"));
        var trayRow = FormatControls.Row(T("Bandeja"), tray);
        var layout = Wide(T("Una página"), T("Varias páginas"), T("Folleto"), T("Póster en varias hojas"));
        layout.SelectedIndex = view is null ? (int)setup.Layout : 0;
        // Una página
        var size = Wide(T("Ajustar a la hoja"), T("Reducir solo las grandes"), T("Tamaño real"), T("Personalizado"));
        size.SelectedIndex = (int)setup.Size;
        var percent = Number(5, 1000, setup.Scale * 100, 5);
        // Varias
        int[] several = [2, 4, 6, 8, 9, 16];
        var per = Wide([.. several.Select(n => $"{n}")]);
        per.SelectedIndex = Math.Max(0, Array.IndexOf(several, setup.PerSheet));
        var order = Wide(T("Por filas"), T("Por columnas"));
        order.SelectedIndex = setup.ByColumns ? 1 : 0;
        var border = Check(T("Un marco alrededor de cada página"), setup.Border);
        // Folleto
        var half = Wide(T("Las dos caras"), T("Solo la de delante"), T("Solo la de detrás"));
        var spine = Check(T("Se abre al revés, con el lomo a la derecha"), setup.RightSpine);
        // Póster
        var lap = Number(0, 60, Math.Round(setup.Overlap * 25.4 / 72));
        var cuts = Check(T("Marcas para cortar y pegar"), setup.Marks);

        Control sizeRow = FormatControls.Row(T("Tamaño"), size), percentRow = FormatControls.Row(T("Escala (%)"), percent), perRow = FormatControls.Row(T("Páginas por hoja"), per), orderRow = FormatControls.Row(T("Orden"), order),
            halfRow = FormatControls.Row(T("Caras del folleto"), half), lapRow = FormatControls.Row(T("Lo que se repite (mm)"), lap);
        var duplex = Wide(T("Una cara"), T("Doble cara, borde largo"), T("Doble cara, borde corto"));
        var duplexRow = FormatControls.Row(T("Caras"), duplex);
        var turn = Wide(T("Automática"), T("Vertical"), T("Horizontal"));
        turn.SelectedIndex = (int)setup.Turn;
        var turnRow = FormatControls.Row(T("Orientación"), turn);
        var ink = Wide(T("Todo"), T("Todo menos comentarios"), T("Solo lo rellenado"));
        ink.SelectedIndex = (int)kept.Ink;
        ToolTip.SetTip(ink, T("«Solo lo rellenado» deja fuera la página: para un impreso que ya tienes en papel."));

        // Lo que se usa poco, plegado.
        var which = Wide(T("Todas"), T("Impares"), T("Pares"));
        var backwards = Check(T("De la última a la primera"), false);
        var collate = Check(T("Copias completas, una detrás de otra"), true);
        int[] dots = [300, 600, 150];
        var quality = Wide(T("300 ppp · normal"), T("600 ppp · máxima"), T("150 ppp · borrador"));
        quality.SelectedIndex = Math.Max(0, Array.IndexOf(dots, kept.Dpi));
        var picture = Check(T("Imprimir como imagen, si algo sale mal dibujado"), kept.AsImage);
        picture.IsVisible = OperatingSystem.IsWindows() || facts is not null;
        var more = new StackPanel { Spacing = 8, IsVisible = false, Children = { FormatControls.Row(T("De esas páginas"), which), FormatControls.Row(T("Calidad"), quality), backwards, collate, picture } };
        var moreText = new Label { Text = "▸  " + T("Más opciones"), FontSize = 12.5, Foreground = Paleta.AccentInk };
        var moreButton = new Button { Content = moreText, Background = Brushes.Transparent, Padding = new Thickness(0, 4) };
        moreButton.Click += (_, _) => { more.IsVisible = !more.IsVisible; moreText.Text = (more.IsVisible ? "▾  " : "▸  ") + T("Más opciones"); };

        double room = Dialogs.Room(this, 620);
        var sheet = new PrintPreview { Width = 330, Height = Math.Clamp(room - 128, 170, 350) };
        Label Small() => new() { FontSize = 12, Foreground = Paleta.TextMuted, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        Label document = Small(), onPaper = Small(), at = Small(), warning = Small();
        onPaper.Foreground = Paleta.TextMain;
        (warning.Foreground, warning.IsVisible) = (Paleta.Warn, false);
        var slider = new Slider { Minimum = 1, Maximum = 1, Value = 1, TickFrequency = 1, IsSnapToTickEnabled = true, MinHeight = 0 };
        Button Step(string text, string tip, int by)
        {
            var button = new Button { Content = text, Padding = new Thickness(12, 4), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(button, tip);
            Avalonia.Automation.AutomationProperties.SetName(button, tip);
            button.Click += (_, _) => slider.Value = Math.Clamp(slider.Value + by, slider.Minimum, slider.Maximum);
            return button;
        }
        Button back = Step("‹", T("Hoja anterior"), -1), forward = Step("›", T("Hoja siguiente"), 1);
        DockPanel.SetDock(back, Dock.Left);
        DockPanel.SetDock(forward, Dock.Right);
        var turnPages = new DockPanel { Children = { back, forward, slider } };

        string Printer() => printers[Math.Max(0, printer.SelectedIndex)];
        PrintSetup Setup() => new()
        {
            Layout = (PrintLayout)layout.SelectedIndex, Size = (PrintSize)size.SelectedIndex, Scale = (double)(percent.Value ?? 100) / 100, Turn = (PrintTurn)turn.SelectedIndex, PerSheet = several[per.SelectedIndex],
            ByColumns = order.SelectedIndex == 1, Border = border.IsChecked == true, RightSpine = spine.IsChecked == true, Half = (PrintHalf)half.SelectedIndex, Overlap = (double)(lap.Value ?? 5) * 72 / 25.4, Marks = cuts.IsChecked == true
        };
        IReadOnlyList<int>? Pages()
        {
            if (read() is not { } pages) return null;
            return Some(pages);
        }
        IReadOnlyList<int> Some(IReadOnlyList<int> pages)
        {
            // «Pares» es por el número de la página, no por su puesto en la lista.
            IEnumerable<int> some = view is null && which.SelectedIndex > 0 ? pages.Where(p => p % 2 == which.SelectedIndex - 1) : pages;
            return [.. backwards.IsChecked == true ? some.Reverse() : some];
        }
        PrintPaper? Chosen() => paper.SelectedIndex > 0 ? now.Papers[paper.SelectedIndex - 1] : null;
        PrintJob? Job(IReadOnlyList<int> pages)
        {
            PrintSetup s = Setup();
            List<PrintPage> list = [.. pages.Select(p => session.Render.GetGeometry(p).Displayed is var d && view is { } v ? new PrintPage(p, new PrintBox(v.X, v.Y, v.Width, v.Height)) : new PrintPage(p, new PrintBox(0, 0, d.Width, d.Height)))];
            var sheets = PrintPlan.Make(list, s, Chosen(), now.Papers, now.Usual);
            // Un folleto va siempre por las dos caras y girando por el lado corto; por separado, cada mitad, a una.
            PrintSides sides = s.Layout == PrintLayout.Booklet ? s.Half == PrintHalf.Both && now.Duplex ? PrintSides.ShortEdge : PrintSides.One : now.Duplex && s.Layout != PrintLayout.Poster ? (PrintSides)duplex.SelectedIndex : PrintSides.One;
            return new PrintJob(Printer(), (int)(copies.Value ?? 1), sheets, dots[quality.SelectedIndex], sides, gray.IsChecked == true || !now.Color, (PrintInk)ink.SelectedIndex)
            {
                Tray = tray.SelectedIndex > 0 ? now.Trays[tray.SelectedIndex - 1].Id : "", Collate = collate.IsChecked == true, AsImage = picture.IsChecked == true, Device = _printerSettings.GetValueOrDefault(Printer())
            };
        }

        int previewed = 0;
        var pencil = new SemaphoreSlim(1);
        async void Preview()
        {
            if (filling) return;
            PrintLayout kind = (PrintLayout)layout.SelectedIndex;
            (sizeRow.IsVisible, percentRow.IsVisible) = (kind == PrintLayout.Single, kind == PrintLayout.Poster || kind == PrintLayout.Single && size.SelectedIndex == (int)PrintSize.Custom);
            perRow.IsVisible = orderRow.IsVisible = kind == PrintLayout.Several;
            border.IsVisible = kind is PrintLayout.Several or PrintLayout.Booklet;
            halfRow.IsVisible = spine.IsVisible = kind == PrintLayout.Booklet;
            lapRow.IsVisible = cuts.IsVisible = kind == PrintLayout.Poster;
            duplexRow.IsVisible = now.Duplex && kind is PrintLayout.Single or PrintLayout.Several && now.Duplex;
            turnRow.IsVisible = kind != PrintLayout.Booklet;
            gray.IsVisible = now.Color;
            note.IsVisible = false;
            int mine = ++previewed;
            if (Pages() is not { } pages) return;
            PrintJob? job = null;
            string? wrong = pages.Count == 0 ? T("No hay ninguna página que imprimir.") : null;
            try { if (wrong is null) job = Job(pages); }
            catch (NotSupportedException e) { wrong = Reason.Of(e); }
            if (job is null || job.Sheets.Count == 0)
            {
                sheet.Show(null, []);
                (document.Text, onPaper.Text, at.Text, warning.Text, warning.IsVisible, turnPages.IsVisible) = ("", "", "", wrong ?? T("No hay ninguna página que imprimir."), true, false);
                return;
            }
            slider.Maximum = job.Sheets.Count;
            turnPages.IsVisible = job.Sheets.Count > 1;
            int index = Math.Clamp((int)slider.Value, 1, job.Sheets.Count) - 1;
            PrintSheet one = job.Sheets[index];
            PrintPiece? first = one.Pieces.FirstOrDefault();
            document.Text = first is null ? T("Cara en blanco") : T($"Página {first.Page.Index + 1}: {Millimetres(first.Page.Area.Width, first.Page.Area.Height)}");
            onPaper.Text = $"{one.Paper.Name} · {Millimetres(one.Width, one.Height)}" + (first is null ? "" : $" · {T($"al {(first.Scale * 100).ToString("0.#", System.Globalization.CultureInfo.CurrentCulture)} %")}");
            int both = job.Sides == PrintSides.One ? job.Sheets.Count : (job.Sheets.Count + 1) / 2;
            at.Text = job.Sides == PrintSides.One ? T($"Hoja {index + 1} de {job.Sheets.Count}") : T($"Cara {index + 1} de {job.Sheets.Count}") + " · " + Plural(both, T("hoja"), T("hojas"));
            // Lo que se va a perder o a encoger, antes de gastar papel.
            PrintBox ends = one.Printable;
            bool cut = kind == PrintLayout.Single && one.Pieces.Any(p => p.To.Width > one.Width + 3 || p.To.Height > one.Height + 3);
            bool shrunk = kind == PrintLayout.Single && Chosen() is null && size.SelectedIndex < 2 && first is { Scale: < 0.9 };
            warning.Text = cut ? T("La página es más grande que el papel: se cortará.") : shrunk ? T("La impresora no tiene un papel tan grande: sale reducida.") : "";
            warning.IsVisible = warning.Text.Length > 0;
            // Pintar va por detrás. Si entretanto se cambia algo, no se pinta lo que ya no vale.
            await Task.Delay(40);
            if (mine != previewed || closed) return;
            await pencil.WaitAsync();
            try
            {
                if (mine != previewed || closed) return;
                double k = Math.Min(310 / one.Width, 330 / one.Height) * 2;
                byte[]? bytes = copy is null || copyInk != job.Ink ? PrintableCopy(session) : null;
                List<PageBitmap> painted = await Task.Run(() =>
                {
                    // Sin comentarios, se quitan de la copia: al volver a pedirlos hace falta otra.
                    if (bytes is not null) { copy?.Dispose(); (copy, copyInk) = (PdfiumDocument.Open(bytes), job.Ink); }
                    return one.Pieces.Select(p => job.Paint(copy!, p, Math.Clamp(k * 72, 20, 400))).ToList();
                });
                if (mine == previewed && !closed) sheet.Show(one, painted);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); }
            finally { pencil.Release(); if (closed) { copy?.Dispose(); copy = null; } }
        }

        // Lo que dice la impresora: una de red puede tardar, y mientras se ve con lo corriente.
        int asked = 0;
        bool first = true;
        async Task AskPrinterAsync(bool fresh)
        {
            string name = Printer();
            int mine = ++asked;
            byte[]? device = _printerSettings.GetValueOrDefault(name);
            PrinterFacts found = await Task.Run(() => facts?.Invoke(name) ?? Printing.Facts(name, device));
            if (mine != asked || closed) return;
            filling = true;
            string wanted = first ? kept.Paper : Chosen()?.Name ?? "";
            first = false;
            now = found;
            paper.Items.Clear();
            paper.Items.Add(T("Según la página"));
            foreach (PrintPaper p in found.Papers) paper.Items.Add(p.Name);
            int put = found.Papers.ToList().FindIndex(p => p.Name == wanted);
            // Lo elegido en la ventana de la impresora manda sobre lo de antes.
            if (device is not null && !fresh) put = found.Papers.ToList().FindIndex(p => p.Id == found.Usual.Id);
            paper.SelectedIndex = put + 1;
            tray.Items.Clear();
            tray.Items.Add(T("La que elija la impresora"));
            foreach (var (_, tag) in found.Trays) tray.Items.Add(tag);
            tray.SelectedIndex = device is null ? 0 : found.Trays.ToList().FindIndex(t => t.Id == found.Tray) + 1;
            trayRow.IsVisible = found.Trays.Count > 1;
            duplex.SelectedIndex = (int)(device is null ? wishes.Sides ?? kept.Sides ?? found.Sides : found.Sides);
            if (device is not null && !fresh) (gray.IsChecked, copies.Value) = (found.Gray, found.Copies);
            filling = false;
            Preview();
            await MarginsAsync();
        }

        // Los márgenes de verdad, de los papeles que salen en este trabajo.
        async Task MarginsAsync()
        {
            if (facts is not null || !OperatingSystem.IsWindows() || Pages() is not { Count: > 0 } pages) return;
            string name = Printer();
            PrinterFacts before = now;
            List<PrintPaper> used;
            try { used = [.. Job(pages)!.Sheets.Select(s => s.Paper).DistinctBy(p => p.Id).Take(6)]; } catch (NotSupportedException) { return; }
            List<PrintPaper> exact = await Task.Run(() => used.Select(p => Printing.WithMargins(name, p)).ToList());
            if (!ReferenceEquals(before, now) || closed) return;
            PrintPaper Exact(PrintPaper p) => exact.FirstOrDefault(e => e.Id == p.Id) ?? p;
            now = now with { Papers = [.. now.Papers.Select(Exact)], Usual = Exact(now.Usual) };
            Preview();
        }

        foreach (ComboBox box in new[] { layout, size, per, order, half, duplex, turn, ink, which, quality, tray }) box.SelectionChanged += (_, _) => Preview();
        foreach (NumericUpDown box in new[] { percent, lap }) box.ValueChanged += (_, _) => Preview();
        foreach (CheckBox box in new[] { gray, border, spine, cuts, backwards }) box.IsCheckedChanged += (_, _) => Preview();
        paper.SelectionChanged += (_, _) => { if (filling) return; Preview(); _ = MarginsAsync(); };
        slider.ValueChanged += (_, _) => Preview();
        printer.SelectionChanged += (_, _) => _ = AskPrinterAsync(true);
        onPages(() => { slider.Value = 1; Preview(); _ = MarginsAsync(); });
        own.Click += async (_, _) =>
        {
            if (!OperatingSystem.IsWindows() || Dialogs.Current?.Window.TryGetPlatformHandle()?.Handle is not { } owner) return;
            string name = Printer();
            if (Windows.PrinterWindow.Ask(owner, name, _printerSettings.GetValueOrDefault(name)) is not { } chosen) return;
            _printerSettings[name] = chosen;
            await AskPrinterAsync(false);
        };

        var options = new StackPanel
        {
            Width = 372, Spacing = 8, Margin = new Thickness(0, 0, 12, 0),
            Children =
            {
                new DockPanel { Children = { own, printer } }, FormatControls.Row(T("Copias"), copies), gray, picker, note, new Border { Height = 1, Background = Paleta.Divider },
                FormatControls.Row(T("Papel"), paper), trayRow, FormatControls.Row(T("En cada hoja"), layout), sizeRow, percentRow, perRow, orderRow, halfRow, lapRow, border, spine, cuts, duplexRow, turnRow, FormatControls.Row(T("Qué se imprime"), ink), moreButton, more
            }
        };
        var side = new StackPanel { Width = 330, Spacing = 5, Children = { document, sheet, onPaper, warning, turnPages, at } };
        var body = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { new ScrollViewer { Content = options, MaxHeight = room, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, side } };
        // Con lo elegido al aceptar: después el cuadro ya no está.
        PrintJob Repeatable(PrintJob job)
        {
            PrintSetup s = Setup();
            PrintPaper? chosen = Chosen();
            PrinterFacts printerFacts = now;
            int odd = which.SelectedIndex;
            bool reverse = backwards.IsChecked == true;
            return job with
            {
                Again = (document, exact) =>
                {
                    PrintPaper Exact(PrintPaper p) => exact.GetValueOrDefault(p.Id, p);
                    IEnumerable<int> pages = Enumerable.Range(0, document.PageCount).Where(p => odd == 0 || p % 2 == odd - 1);
                    List<PrintPage> list = [.. (reverse ? pages.Reverse() : pages).Select(p => document.GetGeometry(p).Displayed is var d ? new PrintPage(p, new PrintBox(0, 0, d.Width, d.Height)) : throw new InvalidOperationException())];
                    return job with { Sheets = list.Count == 0 ? [] : PrintPlan.Make(list, s, chosen is null ? null : Exact(chosen), [.. printerFacts.Papers.Select(Exact)], Exact(printerFacts.Usual)) };
                }
            };
        }
        PrintJob? result = null;
        _ = AskPrinterAsync(true);
        bool ok = await Dialogs.FormAsync(this, many > 1 ? T("Imprimir varios PDF") : T("Imprimir"), 772, body, T("Imprimir"), () =>
        {
            if (Pages() is not { } pages) { note.IsVisible = true; return false; }
            try { result = pages.Count == 0 ? null : Job(pages); } catch (NotSupportedException) { return false; }
            return result is { Sheets.Count: > 0 };
        });
        closed = true;
        if (pencil.Wait(0)) { copy?.Dispose(); copy = null; pencil.Release(); }
        if (!ok) return null;
        if (many > 0) result = Repeatable(result!);
        if (view is null)
        {
            _prefs.Printing = new PrintChoices { Paper = Chosen()?.Name ?? "", Setup = Setup() with { Half = PrintHalf.Both, Size = wishes.ActualSize && size.SelectedIndex == (int)PrintSize.Actual ? kept.Setup.Size : (PrintSize)size.SelectedIndex }, Sides = !now.Duplex || (PrintSides)duplex.SelectedIndex == wishes.Sides ? kept.Sides : (PrintSides)duplex.SelectedIndex, Ink = (PrintInk)ink.SelectedIndex, Gray = gray.IsChecked == true, Dpi = dots[quality.SelectedIndex], AsImage = picture.IsChecked == true };
            _prefs.Save();
        }
        return result;
    }
}

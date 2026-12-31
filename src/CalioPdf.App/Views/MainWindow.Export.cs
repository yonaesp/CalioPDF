using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Elegir páginas e imprimir.</summary>
public sealed partial class MainWindow
{
    /// <summary>«1-3, 5, 8-» → índices desde 0, en el orden escrito. Null si no se entiende.</summary>
    public static IReadOnlyList<int>? ParsePages(string text, int count)
    {
        var pages = new List<int>();
        foreach (string part in text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2) return null;
            int first = 1, last = count;
            if (ends[0].Length > 0 && !int.TryParse(ends[0], out first)) return null;
            if (ends.Length == 1) last = first;
            else if (ends[1].Length > 0 && !int.TryParse(ends[1], out last)) return null;
            if (first < 1 || last > count || first > last) return null;
            for (int p = first; p <= last; p++) if (!pages.Contains(p - 1)) pages.Add(p - 1);
        }
        return pages.Count > 0 ? pages : null;
    }

    /// <summary>Todas, la actual o un intervalo. Devuelve el control y cómo leerlo (null si el intervalo está mal).</summary>
    private (Control Control, Func<IReadOnlyList<int>?> Read, Action<Action> OnChange) PagePicker(int? only = null)
    {
        int count = _session!.PageCount, current = only ?? CurrentPage();
        var all = new RadioButton { Content = count == 1 ? T("La única página") : T($"Todas ({count})"), IsChecked = only is null || count == 1, GroupName = "páginas" };
        var one = new RadioButton { Content = only is null ? T($"La actual ({current + 1})") : T($"Solo la {current + 1}"), IsChecked = only is not null && count > 1, GroupName = "páginas", IsVisible = count > 1 };
        var some = new RadioButton { Content = T("Estas:"), GroupName = "páginas", IsVisible = count > 1 };
        var range = new TextBox { PlaceholderText = "1-3, 5, 8-", Width = 130, FontSize = 13, MinHeight = 28, IsVisible = count > 1 };
        range.TextChanged += (_, _) => { if (!string.IsNullOrEmpty(range.Text)) some.IsChecked = true; };
        var control = new StackPanel { Spacing = 0, Children = { all, one, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { some, range } } } };
        return (control,
            () => all.IsChecked == true ? Enumerable.Range(0, count).ToList() : one.IsChecked == true ? [current] : ParsePages(range.Text ?? "", count),
            changed => { all.IsCheckedChanged += (_, _) => changed(); one.IsCheckedChanged += (_, _) => changed(); range.TextChanged += (_, _) => changed(); });
    }

    private static ComboBox Choice(params string[] options)
    {
        var box = new ComboBox { Width = 190, FontSize = 13 };
        foreach (string o in options) box.Items.Add(o);
        box.SelectedIndex = 0;
        return box;
    }

    // ───────────────────────── Imprimir ─────────────────────────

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
        PrintJob? job = await AskPrintAsync(session, printers, Printing.DefaultPrinter(), only, view);
        if (job is null) return;
        SetStatus(T("Imprimiendo…"));
        try
        {
            string name = session.DisplayName;
            // De una copia: si se edita mientras imprime, el trabajo no se corta. Uno protegido no se puede editar.
            byte[] bytes = session.Bytes;
            await Task.Run(() => Printing.Print(bytes, session.CanModify ? null : session.Render, job, name, page => Avalonia.Threading.Dispatcher.UIThread.Post(() => SetStatus(T($"Imprimiendo… página {page} de {job.Pages.Count}")))));
            SetStatus(T($"Enviado a {job.Printer}: {Plural(job.Pages.Count, T("página"), T("páginas"))}") + (job.Copies > 1 ? T($", {job.Copies} copias.") : "."), Paleta.Good);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); SetStatus(T($"No se pudo imprimir: {Reason.Of(e)}"), Paleta.Bad); }
    }

    private async Task<PrintJob?> AskPrintAsync(DocumentSession session, IReadOnlyList<string> printers, string? preferred, int? only = null, Rect? view = null)
    {
        var printer = Choice([.. printers]);
        printer.Width = double.NaN;
        printer.HorizontalAlignment = HorizontalAlignment.Stretch;
        printer.SelectedIndex = Math.Max(0, printers.ToList().IndexOf(preferred ?? ""));
        var copies = new NumericUpDown { Minimum = 1, Maximum = 99, Value = 1, Increment = 1, FormatString = "0", Width = 118, FontSize = 13 };
        var size = Choice(T("Ajustar a la hoja"), T("Tamaño real"), T("Personalizado"));
        var percent = new NumericUpDown { Minimum = 10, Maximum = 400, Value = 100, Increment = 5, FormatString = "0", Width = 118, FontSize = 13 };
        var percentRow = FormatControls.Row(T("Escala (%)"), percent);
        var quality = Choice(T("300 ppp · normal"), T("600 ppp · máxima"), T("150 ppp · borrador"));
        var duplex = Choice(T("Una cara"), T("Doble cara, borde largo"), T("Doble cara, borde corto"));
        var gray = new CheckBox { Content = T("En escala de grises") };
        var marks = new CheckBox { Content = T("Imprimir también comentarios y marcas"), IsChecked = true };
        var (picker, read, onPages) = PagePicker(only);
        if (view is not null)
        {
            picker = new Label { Text = T($"Lo que se ve ahora de la página {only + 1}"), Foreground = Paleta.TextMain, TextWrapping = TextWrapping.Wrap };
            read = () => [only ?? CurrentPage()];
        }
        var note = new Label { Foreground = Paleta.Bad, FontSize = 12, IsVisible = false, Text = T("No entiendo las páginas: escribe, por ejemplo, 1-3, 5.") };
        var sheet = new PrintPreview { Width = 270, Height = 350 };
        PrintJob Job(IReadOnlyList<int> pages) => new(printers[Math.Max(0, printer.SelectedIndex)], (int)(copies.Value ?? 1), pages, (PrintSize)size.SelectedIndex,
            (double)(percent.Value ?? 100) / 100, new[] { 300, 600, 150 }[quality.SelectedIndex], (PrintSides)duplex.SelectedIndex, gray.IsChecked == true, marks.IsChecked == true, view);
        int previewed = 0;
        async void Preview()
        {
            percentRow.IsVisible = size.SelectedIndex == 2;
            note.IsVisible = false;
            if (read() is not { } pages) return;
            int turn = ++previewed;
            PrintJob job = Job(pages);
            int page = pages[Math.Clamp(sheet.Index, 0, pages.Count - 1)];
            Size area = job.Area(session.Render, page);
            PageBitmap bitmap = await Task.Run(() => job.Paint(session.Render, page, Math.Clamp(480 / area.Width, 0.8, 5)));
            if (turn != previewed) return;
            sheet.Show(bitmap, (area.Width, area.Height), job, pages.Count);
        }
        foreach (ComboBox box in new[] { size, quality, duplex }) box.SelectionChanged += (_, _) => Preview();
        percent.ValueChanged += (_, _) => Preview();
        gray.IsCheckedChanged += (_, _) => Preview();
        marks.IsCheckedChanged += (_, _) => Preview();
        onPages(() => { sheet.Index = 0; Preview(); });
        sheet.Turned += Preview;
        percentRow.IsVisible = false;
        var options = new StackPanel
        {
            Width = 330, Spacing = 9,
            Children =
            {
                printer, FormatControls.Row(T("Copias"), copies), picker, note, new Border { Height = 1, Background = Paleta.Divider },
                FormatControls.Row(T("Tamaño"), size), percentRow, FormatControls.Row(T("Calidad"), quality), FormatControls.Row(T("Caras"), duplex), gray, marks
            }
        };
        PrintJob? result = null;
        Preview();
        bool ok = await Dialogs.FormAsync(this, T("Imprimir"), 680, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, Children = { sheet, options } }, T("Imprimir"), () =>
        {
            if (read() is not { } pages) { note.IsVisible = true; return false; }
            result = Job(pages);
            return true;
        });
        return ok ? result : null;
    }
}

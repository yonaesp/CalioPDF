using Avalonia.Controls;
using Avalonia.Media;
using CalioPdf.Core;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Printing;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Imprimir varios PDF seguidos: en el orden de la lista y con los mismos ajustes, cada uno con su propio trabajo.</summary>
public sealed partial class MainWindow
{
    /// <param name="start">En las pruebas, los ficheros, y a quién se le manda cada trabajo.</param>
    private async Task PrintManyAsync(IReadOnlyList<string>? start = null, Action<PdfiumDocument, PrintJob, string>? to = null)
    {
        if (_session is not null && !await CommitAllAsync()) return;
        IReadOnlyList<string> printers = to is not null ? ["Impresora de prueba", "Otra impresora"] : OperatingSystem.IsMacOS() ? [] : await Task.Run(Printing.Printers);
        if (printers.Count == 0 && !OperatingSystem.IsMacOS()) { await Dialogs.AskAsync(this, T("Imprimir"), T("No hay ninguna impresora instalada en este equipo."), T("Cerrar")); return; }
        // Los que ya están abiertos, si lo del disco es lo mismo que se ve.
        IReadOnlyList<string> files = start ?? [.. _tabs.Select(t => t.Session).Where(s => s is { FilePath: not null, Dirty: false }).Select(s => s.FilePath!).Distinct()];
        var none = new Label { Text = T("Añade algún PDF a la lista."), Foreground = Paleta.Bad, FontSize = 12, IsVisible = false };
        var body = new StackPanel { Spacing = 10, Children = { new Label { Text = T("Se imprimen en este orden, uno detrás de otro. Los ajustes, en el paso siguiente."), Foreground = Paleta.TextMain, TextWrapping = TextWrapping.Wrap }, ToolForm.FileList(this, T("PDF que se imprimen"), ["pdf"], files, chosen => files = chosen), none } };
        if (!await Dialogs.FormAsync(this, T("Imprimir varios PDF"), 520, body, T("Continuar"), () => { none.IsVisible = files.Count == 0; return files.Count > 0; })) return;

        // El primero que se pueda imprimir sirve de muestra para elegir los ajustes.
        var skipped = new List<(string Name, string Why)>();
        var left = new Queue<string>(files);
        DocumentSession? sample = null;
        while (sample is null && left.Count > 0) sample = await Printable(left.Dequeue());
        if (sample is null) { await SkippedAsync(0, 0, ""); return; }
        if (OperatingSystem.IsMacOS() && to is null) { await ManyOnMacAsync(sample, left); return; }
        PrintJob? job;
        string? usual = to is not null ? printers[0] : await Task.Run(Printing.DefaultPrinter);
        int count = files.Count;
        try { job = await AskPrintAsync(sample, printers, _lastPrinter is { } last && printers.Contains(last) ? last : usual, facts: to is null ? null : TestFacts, many: count); }
        catch { sample.Dispose(); throw; }
        if (job is null) { sample.Dispose(); return; }
        _lastPrinter = job.Printer;
        int sent = 0, sheets = 0;
        // Los márgenes de cada papel se le piden una vez a la impresora.
        var exact = new Dictionary<string, PrintPaper>();
        for (DocumentSession? now = sample; now is not null; now = await Next())
            using (now)
            {
                string name = now.DisplayName;
                SetStatus(T($"Imprimiendo {sent + skipped.Count + 1} de {count}: {name}"));
                try
                {
                    byte[] bytes = PrintableCopy(now);
                    sheets += await Task.Run(() =>
                    {
                        using PdfiumDocument copy = PdfiumDocument.Open(bytes);
                        PrintJob mine = job.Again!(copy, exact);
                        if (to is null)
                        {
                            foreach (PrintPaper paper in mine.Sheets.Select(s => s.Paper).DistinctBy(p => p.Id)) if (!exact.ContainsKey(paper.Id)) exact[paper.Id] = Printing.WithMargins(job.Printer, paper);
                            mine = job.Again(copy, exact);
                        }
                        if (mine.Sheets.Count == 0) throw new NotSupportedException(T("no tiene páginas de las elegidas."));
                        if (to is not null) to(copy, mine, name); else Printing.Print(copy, mine, name, _ => { });
                        return mine.Sheets.Count;
                    });
                    sent++;
                }
                catch (Exception e) when (e is not OutOfMemoryException) { if (e is not NotSupportedException) CrashLog.Write(e); skipped.Add((name, Reason.Of(e))); }
            }
        await SkippedAsync(sent, sheets, job.Printer);

        async Task<DocumentSession?> Next()
        {
            DocumentSession? found = null;
            while (found is null && left.Count > 0) found = await Printable(left.Dequeue());
            return found;
        }

        // Uno que no se puede abrir o imprimir se salta y se dice: los demás salen igual.
        async Task<DocumentSession?> Printable(string path)
        {
            try
            {
                DocumentSession opened = await Task.Run(() => DocumentSession.Open(path));
                if (opened.CanPrint) return opened;
                opened.Dispose();
                skipped.Add((Path.GetFileName(path), T("su autor no permite imprimirlo.")));
            }
            catch (UnauthorizedAccessException e) when (Reason.IsOurs(e)) { skipped.Add((Path.GetFileName(path), T("pide una contraseña para abrirlo."))); }
            catch (Exception e) when (e is not OutOfMemoryException) { skipped.Add((Path.GetFileName(path), Reason.Of(e))); }
            return null;
        }

        async Task SkippedAsync(int done, int pages, string printer)
        {
            string said = done == 0 ? T("No se ha imprimido nada.") : T($"Enviado a {printer}: {Plural(done, "PDF", T("PDF", "varios"))}, {Plural(pages, T("hoja"), T("hojas"))}.");
            SetStatus(said + (skipped.Count > 0 ? " " + T($"Sin imprimir: {skipped.Count}.") : ""), skipped.Count == 0 ? Paleta.Good : Paleta.Warn);
            if (skipped.Count == 0) return;
            await Dialogs.AskAsync(this, T("Imprimir varios PDF"), said + "\n\n" + T("Estos no se han imprimido:") + "\n" + string.Join("\n", skipped.Take(12).Select(s => $"• {s.Name}: {s.Why}")) + (skipped.Count > 12 ? "\n…" : ""), T("Cerrar"));
        }

        // El Mac trae su propio cuadro, y saldría uno por fichero: van todos juntos, en un solo trabajo.
        async Task ManyOnMacAsync(DocumentSession first, Queue<string> rest)
        {
            var all = new List<byte[]>();
            for (DocumentSession? now = first; now is not null; now = await Next()) using (now) { byte[] bytes = PrintableCopy(now); all.Add(bytes); }
            try
            {
                byte[] joined = all.Count == 1 ? all[0] : await Task.Run(() => PageOperations.Combine(all));
                string path = Path.Combine(Brand.NewTempFolder(), "imprimir.pdf");
                await File.WriteAllBytesAsync(path, joined);
                SetStatus("");
                if (!Mac.MacServices.Print(path, Plural(all.Count, "PDF", T("PDF", "varios")), null, null, null)) return;
                using PdfiumDocument counted = PdfiumDocument.Open(joined);
                await SkippedAsync(all.Count, counted.PageCount, T("la impresora"));
            }
            catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); SetStatus(T($"No se pudo imprimir: {Reason.Of(e)}"), Paleta.Bad); }
        }
    }
}

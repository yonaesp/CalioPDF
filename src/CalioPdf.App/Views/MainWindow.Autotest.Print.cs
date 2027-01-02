using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using CalioPdf.Core.Printing;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Las órdenes de los guiones para el diálogo de imprimir. Las impresoras son de mentira: una con A3 y dos caras, y otra pequeña que solo tiene A4.</summary>
public sealed partial class MainWindow
{
    private Task<PrintJob?>? _printAsked;
    private readonly List<string> _printedMany = [];

    private static PrinterFacts TestFacts(string printer) => printer.StartsWith("Otra", StringComparison.Ordinal)
        ? new([PrinterFacts.A4], PrinterFacts.A4) { Duplex = false, Color = false }
        : new([PrinterFacts.A4, new("env", "Sobre C3", 918, 1298), new("A3", "A3", 841.89, 1190.55), new("A5", "A5", 419.53, 595.28), PrinterFacts.Letter], PrinterFacts.A4) { Trays = [("1", "Bandeja 1"), ("2", "Bandeja 2")] };

    private Task AskTestPrint(int? only = null, Rect? view = null) => _printAsked = AskPrintAsync(_session!, ["Impresora de prueba", "Otra impresora"], "Impresora de prueba", only, view, TestFacts);

    private static string Described(PrintJob job)
    {
        PrintSheet s = job.Sheets[0];
        string scale = s.Pieces.Count == 0 ? "-" : (s.Pieces[0].Scale * 100).ToString("0.#", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"hojas={job.Sheets.Count} papeles={job.Papers} papel={string.Join('+', job.Sheets.Select(x => x.Paper.Name).Distinct())} {(s.Landscape ? "apaisada" : "vertical")} trozos={s.Pieces.Count} escala={scale} caras={job.Sides} tinta={job.Ink} copias={job.Copies} bandeja={job.Tray} gris={job.Gray} páginas={string.Join(',', job.Sheets.SelectMany(x => x.Pieces).Select(p => p.Page.Index + 1).Take(12))} ");
    }

    private async Task<bool> RunPrintCommandAsync(string command, string arg, Action<string> log)
    {
        switch (command)
        {
            case "printset":
            {
                // printset <rótulo>=<valor>: una lista por el texto de la opción, un número, o una casilla con sí o no.
                if (Dialogs.Current is not { } open) { log("  FALLO no hay diálogo"); return true; }
                string label = arg[..arg.IndexOf('=')], value = arg[(arg.IndexOf('=') + 1)..];
                Control? found = open.Window.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault(c => (c.Content as Label)?.Text == label) ?? (Control?)open.Window.GetVisualDescendants().OfType<Panel>()
                    .FirstOrDefault(d => d.Children.OfType<Label>().Any(l => l.Text == label) && d.Children.Any(c => c is ComboBox or NumericUpDown))?.Children.FirstOrDefault(c => c is ComboBox or NumericUpDown);
                if (label == "Impresora") found = open.Window.GetVisualDescendants().OfType<ComboBox>().First();
                if (found is null || !found.IsEffectivelyVisible) { log($"  FALLO no se ve «{label}»"); return true; }
                if (found is CheckBox check) check.IsChecked = value == "sí";
                else if (found is NumericUpDown number) number.Value = decimal.Parse(value, CultureInfo.InvariantCulture);
                else if (found is ComboBox box && box.Items.IndexOf(value) is >= 0 and var at) box.SelectedIndex = at;
                else log($"  FALLO «{label}» no tiene «{value}»");
                await Settle(700);
                return true;
            }
            // printmany a.pdf|b.pdf: la lista ya puesta. Cada trabajo se apunta en vez de mandarse, y manyis <n>|<cómo> mira el enésimo
            case "printmany":
                _printedMany.Clear();
                _ = PrintManyAsync(arg.Split('|'), (_, job, name) => { lock (_printedMany) _printedMany.Add($"{name} {Described(job)}"); });
                await Settle(900);
                return true;
            case "manyis":
            {
                string[] w = arg.Split('|');
                string got = _printedMany.ElementAtOrDefault(int.Parse(w[0]) - 1) ?? "(nada)";
                log(w[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).All(x => (got + " ").Contains(x + " ", StringComparison.Ordinal)) ? $"  bien {got}" : $"  FALLO {got}: se esperaba {w[1]}");
                return true;
            }
            case "realprint": _ = PrintAsync(); await Settle(500); return true;
            case "winprint":
            {
                // winprint <impresora>|<fichero>|<imagen, gris, dos, folleto…>: imprime de verdad en Windows, a un fichero, y dice lo que tarda.
                string[] w = arg.Split('|');
                PrinterFacts real = await Task.Run(() => Printing.Facts(w[0]));
                log($"  {w[0]}: {real.Papers.Count} papeles ({string.Join(", ", real.Papers.Take(12).Select(p => p.Name))}), puesto {real.Usual.Name}; dos caras {real.Duplex}, color {real.Color}, bandejas {real.Trays.Count}");
                List<PrintPage> pages = [.. Enumerable.Range(0, _session!.PageCount).Select(i => _session.Render.GetGeometry(i).Displayed is var d ? new PrintPage(i, new PrintBox(0, 0, d.Width, d.Height)) : throw new InvalidOperationException())];
                var setup = new PrintSetup { Size = PrintSize.Shrink, Layout = w[2].Contains("dos") ? PrintLayout.Several : w[2].Contains("folleto") ? PrintLayout.Booklet : w[2].Contains("póster") ? PrintLayout.Poster : PrintLayout.Single, PerSheet = 2, Border = true, Scale = 2 };
                // Los márgenes, solo de los papeles que salen, como el diálogo: cada uno son 0,2 s.
                HashSet<string> used = [.. PrintPlan.Make(pages, setup, null, real.Papers, real.Usual).Select(s => s.Paper.Id), real.Usual.Id];
                List<PrintPaper> papers = [.. real.Papers.Select(p => used.Contains(p.Id) ? Printing.WithMargins(w[0], p) : p)];
                var job = new PrintJob(w[0], 1, PrintPlan.Make(pages, setup, null, papers, papers.First(p => p.Id == real.Usual.Id)), w[2].Contains("600") ? 600 : 300, PrintSides.One, w[2].Contains("gris"), PrintInk.All) { AsImage = w[2].Contains("imagen"), ToFile = w[1] };
                using PdfiumDocument copy = PdfiumDocument.Open(PrintableCopy(_session));
                var clock = System.Diagnostics.Stopwatch.StartNew();
                await Task.Run(() => Printing.Print(copy, job, _session.DisplayName, _ => { }));
                log($"  bien {Path.GetFileName(w[1])}: {job.Sheets.Count} hojas, papel {string.Join('+', job.Sheets.Select(s => s.Paper.Name).Distinct())}, {clock.ElapsedMilliseconds} ms");
                return true;
            }
            case "printsees":
            {
                // printsees <texto>: el diálogo lo enseña. printsees no <texto>: no lo enseña.
                bool wanted = !arg.StartsWith("no ", StringComparison.Ordinal);
                string text = wanted ? arg : arg[3..];
                bool seen = Dialogs.Current?.Window.GetVisualDescendants().OfType<Label>().Any(l => l.IsEffectivelyVisible && l.Text?.Contains(text, StringComparison.Ordinal) == true) == true;
                log($"  {(seen == wanted ? "bien" : "FALLO")} {(seen ? "se ve" : "no se ve")} «{text}»");
                return true;
            }
            case "printis":
            {
                // printis hojas=2 papel=A3 …: lo que se mandaría a la impresora tiene todo eso.
                if (_printAsked is not { IsCompleted: true } done || await done is not { } job) { log("  FALLO no se ha aceptado el diálogo"); return true; }
                string is_ = Described(job);
                string[] missing = [.. arg.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !is_.Contains(w + " ", StringComparison.Ordinal))];
                log(missing.Length == 0 ? $"  bien {is_}" : $"  FALLO {is_}: falta {string.Join(' ', missing)}");
                return true;
            }
            case "printto":
            {
                // printto <carpeta>: pinta las hojas del último trabajo, cada una en su PNG, como las recibiría la impresora.
                if (_printAsked is not { IsCompleted: true } done || await done is not { } job) { log("  FALLO no se ha aceptado el diálogo"); return true; }
                Directory.CreateDirectory(arg);
                using PdfiumDocument copy = PdfiumDocument.Open(PrintableCopy(_session!));
                string file = Path.Combine(arg, "hojas.pdf");
                foreach (var group in job.Sheets.GroupBy(s => s.Paper.Id))
                    using (var sheets = new Linux.LinuxServices.SheetFile(job.Sheets.Select(s => s.Paper.Id).Distinct().Count() > 1 ? Path.Combine(arg, $"hojas-{group.First().Paper.Name}.pdf") : file, new Size(group.First().Paper.Width, group.First().Paper.Height)))
                        foreach (PrintSheet s in group) sheets.Add(s, p => job.Paint(copy, p, 100), job.Gray);
                log($"  bien hojas en {arg}");
                return true;
            }
            default: return false;
        }
    }
}

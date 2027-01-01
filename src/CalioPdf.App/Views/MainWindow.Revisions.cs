using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CalioPdf.Core.Compare;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Dos revisiones de un plano, una encima de otra: cuando no casan solas, se encajan con puntos.</summary>
public sealed partial class MainWindow
{
    private static readonly IBrush OldMark = new SolidColorBrush(Color.Parse("#C62828")), NewMark = new SolidColorBrush(Color.Parse("#00808C"));

    private bool IsOverlaid(int page) => _nav.Overlaid.Contains(page) && _session is { CanModify: true };

    /// <summary>Un punto en lo rojo y el mismo en lo azul, dos veces. Con el primer par ya se puede solo mover.</summary>
    private async Task FitByPointsAsync(int page)
    {
        string[] steps =
        [
            T("Haz clic en un punto de lo rojo (el plano de antes): una esquina o un cruce."), T("Ahora, en ese mismo punto de lo azul."),
            T("Otro punto de lo rojo, lo más lejos posible del primero."), T("Y el mismo punto de lo azul.")
        ];
        // En el espacio de usuario del PDF: siguen en su sitio al cambiar el zoom.
        var marks = new List<(double X, double Y)>();
        ZoneMode mode = null!;
        void Say() { ShowZones(); if (marks.Count < 4) SetStatus($"{marks.Count + 1}/4 · {steps[marks.Count]}"); }
        async Task Fit(Affine? more)
        {
            if (more is not { } fit)
            {
                marks.RemoveRange(2, marks.Count - 2);
                Say();
                SetStatus(T("Esos dos puntos están demasiado juntos: elige otro más lejos."), Paleta.Bad);
                return;
            }
            StopZone();
            double scale = Math.Sqrt(fit.A * fit.A + fit.B * fit.B), turn = Math.Atan2(fit.B, fit.A) * 180 / Math.PI;
            string more1 = Math.Abs(scale - 1) > 0.0005 ? T($", a ×{scale:0.###}") : "", more2 = Math.Abs(turn) > 0.02 ? T($", girado {turn:0.##}°") : "";
            await RunEditAsync(b => RevisionOverlay.Adjust(b, page, fit), T($"Plano encajado{more1}{more2}."));
        }
        mode = new ZoneMode(T("Encajar con dos puntos"), T("Se mueve el plano de antes hasta que casa con el de ahora."), "")
        {
            Immediate = true, Lists = true, Run = _ => Task.FromResult(true),
            Options = panel =>
            {
                for (int i = 0; i < steps.Length; i++)
                    panel.Children.Add(new TextBlock { Text = $"{(i < marks.Count ? "✓" : $"{i + 1}.")} {steps[i]}", TextWrapping = TextWrapping.Wrap, FontWeight = i == marks.Count ? FontWeight.SemiBold : FontWeight.Normal, Opacity = i < marks.Count ? 0.6 : 1 });
                if (marks.Count is 0) return;
                panel.Children.Add(WideButton(Icons.Undo, T("Quitar el último punto"), () => { marks.RemoveAt(marks.Count - 1); Say(); }));
                if (marks.Count >= 2) panel.Children.Add(WideButton(Icons.Check, T("Solo moverlo, con ese punto"), () => _ = Fit(Affine.Translate(marks[1].X - marks[0].X, marks[1].Y - marks[0].Y))));
            },
            Click = async (at, point) =>
            {
                if (at.PageIndex != page) { SetStatus(T("Los puntos van en la misma página."), Paleta.Bad); return; }
                if (marks.Count == 4) return;
                marks.Add(at.Geometry.ToUser(point.X, point.Y, at.Scale));
                Say();
                if (marks.Count == 4) await Fit(Alignment.ByPoints(marks[0], marks[2], marks[1], marks[3]));
            },
            Draw = (at, context) =>
            {
                if (at.PageIndex != page) return;
                for (int i = 0; i < marks.Count; i++)
                {
                    var (x, y) = at.Geometry.ToDevice(marks[i].X, marks[i].Y, at.Scale);
                    var pen = new Pen(i % 2 == 0 ? OldMark : NewMark, 2);
                    context.DrawEllipse(null, new Pen(Brushes.White, 4.5), new Point(x, y), 7, 7);
                    context.DrawEllipse(null, pen, new Point(x, y), 7, 7);
                    if (i % 2 == 1 && at.Geometry.ToDevice(marks[i - 1].X, marks[i - 1].Y, at.Scale) is var (fx, fy)) context.DrawLine(pen, new Point(fx, fy), new Point(x, y));
                }
            }
        };
        await StartZoneAsync(mode);
        if (_zone == mode) Say();
    }

    // ───────────────────────── Sustituir hojas revisadas ─────────────────────────

    private const int AtTheEnd = -1, NotUsed = -2;

    private async Task ReplaceSheetsAsync(string? path = null)
    {
        if (_session is not { } session) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!session.CanModify) { SetStatus(LockedMessage, Paleta.Bad); return; }
        if (!await CommitAllAsync()) return;
        if (path is null)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = T("PDF con las hojas revisadas"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(T("Documentos PDF")) { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] }]
            });
            if (files.Count == 0 || (path = files[0].TryGetLocalPath()) is null) return;
        }
        if (session != _session) return;
        SetStatus(T("Buscando qué hoja es cada una…"));
        byte[] revised;
        PdfiumDocument now;
        IReadOnlyList<(int? Old, PairedBy By)> found;
        // Las de antes: recién cambiadas las hojas, las etiquetas se están leyendo otra vez.
        IReadOnlyList<string>? names = null, mine = Labels;
        try
        {
            revised = await Task.Run(() => DocumentSession.Readable(File.ReadAllBytes(path)));
            now = await Task.Run(() => PdfiumDocument.Open(revised));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { SetStatus(T($"No se pudo leer: {Reason.Of(e)}"), Paleta.Bad); return; }
        using (now)
        {
            try
            {
                found = await Task.Run(() =>
                {
                    try { names = PageLabels.Read(TextEditService.OpenDocument(revised), now.PageCount); }
                    catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { }
                    return SheetPairs.Targets(session.Render, mine, now, names, CancellationToken.None);
                });
            }
            catch (Exception e) when (e is not OutOfMemoryException) { if (session == _session) SetStatus(T($"No se pudo: {Reason.Of(e)}"), Paleta.Bad); return; }
            if (session != _session) return;
            SetStatus("");
            int[] target = [.. found.Select(f => f.Old ?? AtTheEnd)];
            if (!await ReviewSwapsAsync(session, now, names, found, target) || session != _session) return;
            List<SheetSwap> swaps = [.. target.Select((t, i) => (t, i)).Where(t => t.t != NotUsed).Select(t => new SheetSwap(t.i, t.t == AtTheEnd ? null : t.t))];
            var chosen = _prefs.Tools["sustituir"];
            bool carry = chosen["marcas"] == "sí", keep = chosen["antiguas"] == "guardar";
            var fonts = (await _editorReady).Fonts;
            SheetReplacement? made = null;
            if (!await RunPageOperationAsync(b => (made = SheetReplace.Apply(b, revised, swaps, carry, keep, fonts, CancellationToken.None)).Bytes, "") || made is null || session != _session) return;
            string[] said = [.. new[]
            {
                made.Replaced > 0 ? Plural(made.Replaced, T("hoja sustituida"), T("hojas sustituidas")) : "", made.Added > 0 ? Plural(made.Added, T("hoja añadida al final"), T("hojas añadidas al final")) : "",
                made.Marks > 0 ? Plural(made.Marks, T("marca pasada a la hoja nueva"), T("marcas pasadas a las hojas nuevas")) : "",
                made.Boxes is { Filled: > 0 and var passed } ? Plural(passed, T("casilla rellenada con lo que tenía la antigua"), T("casillas rellenadas con lo que tenían las antiguas")) : "",
                made.Shifted.Count > 0 ? T($"el plano estaba corrido en {PagesText(made.Shifted)}, y sus marcas se han corrido con él") : ""
            }.Where(t => t.Length > 0)];
            string[] careful = [.. new[]
            {
                made.Unsure.Count > 0 ? T($"no se ha podido ver cómo encaja {PagesText(made.Unsure)}: mira si sus marcas están en su sitio") : "",
                made.Outside > 0 ? Plural(made.Outside, T("marca cae fuera de la hoja nueva"), T("marcas caen fuera de la hoja nueva")) : "",
                // Si la antigua se guarda, lo escrito sigue en ella.
                made.Boxes is { Lost: { Count: > 0 } lost } ? keep ? T($"la hoja nueva no tiene dónde poner lo escrito en {BoxesText(lost)}: sigue en la antigua") : T($"la hoja nueva no tiene dónde poner lo escrito en {BoxesText(lost)}, y se ha quitado con la antigua") : "",
                made.Boxes is { Kept: { Count: > 0 } other } ? T($"la hoja nueva ya traía otro dato en {BoxesText(other)}, y es el que queda") : ""
            }.Where(t => t.Length > 0)];
            SetStatus(string.Join("; ", said) + "." + (careful.Length > 0 ? " " + T("Ojo:") + " " + string.Join("; ", careful) + "." : ""), careful.Length > 0 ? Paleta.Warn : Paleta.Good);
        }

        string BoxesText(IReadOnlyList<string> names) => string.Join(", ", names.Take(4).Select(n => $"«{n}»")) + (names.Count > 4 ? $"… ({names.Count})" : "");
        string Named(int page) => mine?[page] ?? $"{page + 1}";
        string PagesText(IReadOnlyList<int> pages) => pages.Count == 1 ? T($"la página {Named(pages[0])}") : T($"las páginas {string.Join(", ", pages.Take(8).Select(Named))}{(pages.Count > 8 ? "…" : "")}");
    }

    private async Task<bool> ReviewSwapsAsync(DocumentSession session, PdfiumDocument now, IReadOnlyList<string>? names, IReadOnlyList<(int? Old, PairedBy By)> found, int[] target)
    {
        var summary = new Label { TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMain };
        List<string> choices = [T("Es nueva: al final"), T("No usarla"), .. Enumerable.Range(0, session.PageCount).Select(p => Labels is { } own && own[p] != $"{p + 1}" ? $"{own[p]} ({p + 1})" : T($"Página {p + 1}"))];
        HashSet<int> Twice() => target.Where(t => t >= 0).GroupBy(t => t).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        bool Check()
        {
            int twice = Twice().Count, used = target.Count(t => t >= 0), added = target.Count(t => t == AtTheEnd);
            bool right = twice == 0 && used + added > 0;
            summary.Text = twice > 0 ? T("Dos hojas no pueden sustituir a la misma página.") : used + added == 0 ? T("No hay ninguna hoja elegida.")
                : string.Join("; ", new[] { used > 0 ? Plural(used, T("hoja sustituye a la antigua"), T("hojas sustituyen a las antiguas")) : "", added > 0 ? Plural(added, T("es nueva y va al final"), T("son nuevas y van al final")) : "" }.Where(t => t.Length > 0)) + ".";
            summary.Foreground = right ? Paleta.TextMain : Paleta.Bad;
            return right;
        }
        var rows = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 14, 0) };
        for (int i = 0; i < target.Length; i++)
        {
            int sheet = i;
            string name = names is not null ? names[i] : $"{i + 1}";
            var choice = new ComboBox { ItemsSource = choices, SelectedIndex = target[i] + 2 - (target[i] == AtTheEnd ? 1 : 0), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, MinHeight = 30 };
            Avalonia.Automation.AutomationProperties.SetName(choice, T($"A qué página sustituye la hoja {name}"));
            var why = new Label { Width = 118, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), TextWrapping = TextWrapping.Wrap, Foreground = found[i].By == PairedBy.Look ? Paleta.Warn : Paleta.TextMuted };
            why.Text = Why(found[i].By);
            choice.SelectionChanged += (_, _) =>
            {
                target[sheet] = choice.SelectedIndex switch { 0 => AtTheEnd, 1 => NotUsed, var n => n - 2 };
                why.Text = target[sheet] == (found[sheet].Old ?? AtTheEnd) ? Why(found[sheet].By) : "";
                Check();
            };
            var picture = new Image { Height = 54, MaxWidth = 84, Stretch = Stretch.Uniform };
            var row = new DockPanel
            {
                Children =
                {
                    Docked(new Border { Width = 88, Child = picture }, Dock.Left), Docked(new Label { Text = name, Width = 76, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0), TextTrimming = TextTrimming.CharacterEllipsis }, Dock.Left),
                    Docked(why, Dock.Right), choice
                }
            };
            rows.Children.Add(row);
            Dialogs.WhenSeen(row, () => ShowSheetAsync(now, sheet, picture));
        }
        if (!_prefs.Tools.TryGetValue("sustituir", out var chosen)) _prefs.Tools["sustituir"] = chosen = [];
        chosen.TryAdd("marcas", "sí");
        chosen.TryAdd("antiguas", "quitar");
        var carry = new CheckBox { Content = T("Pasar las marcas y los comentarios a la hoja nueva"), IsChecked = chosen["marcas"] == "sí" };
        var keep = new CheckBox { Content = T("Guardar las antiguas al final, con el sello «ANULADO»"), IsChecked = chosen["antiguas"] == "guardar" };
        Check();
        bool go = await Dialogs.FormAsync(this, T("Sustituir hojas revisadas"), 600, new StackPanel { Spacing = 12, Children = { summary, Dialogs.Rows(this, rows, 140), new StackPanel { Spacing = 2, Children = { carry, keep } } } }, T("Sustituir"), Check);
        if (!go) return false;
        (chosen["marcas"], chosen["antiguas"]) = (carry.IsChecked == true ? "sí" : "no", keep.IsChecked == true ? "guardar" : "quitar");
        _prefs.Save();
        return true;

        static string Why(PairedBy by) => by switch { PairedBy.Label => T("por su etiqueta"), PairedBy.Written => T("por el número escrito en ella"), PairedBy.Look => T("porque se parece: compruébalo"), _ => T("no está en el juego") };
    }

    private async Task ShowSheetAsync(PdfiumDocument document, int page, Image into)
    {
        if (into.Source is not null) return;
        try
        {
            var (w, h) = document.GetGeometry(page).Displayed;
            into.Source = PageView.ToBitmap(await Task.Run(() => document.Render(page, Math.Min(84 / w, 54 / h) * RenderScaling)));
        }
        catch (Exception e) when (e is InvalidDataException or ObjectDisposedException) { }
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Ocr;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Etiquetas leídas del cajetín: se marca el número en una hoja, se lee en todas, se repasa la lista y se ponen.</summary>
public sealed partial class MainWindow
{
    /// <summary>Lo leído en una hoja. <see cref="Picture"/>: reconocido de la imagen, que puede fallar.</summary>
    private sealed class SheetNumber(int page, string text, bool picture)
    {
        public int Page { get; } = page;
        public string Text { get; set; } = text;
        public bool Picture { get; } = picture;
    }

    private Task LabelsFromSheetsAsync()
    {
        ZoneMode mode = null!;
        mode = new ZoneMode(T("Etiquetas desde el cajetín"), T("Arrastra sobre el número del plano, en una hoja cualquiera. Se busca en la misma esquina de todas las demás."), T("Leer"))
        {
            Run = async zones =>
            {
                if (_session is not { } session || zones[0].Page >= _pages.Count) return false;
                TitleZone zone = TitleZone.Of(_pages[zones[0].Page].Geometry, zones[0].Area);
                if (await ReadSheetsAsync(session, zone, () => session == _session && _zone == mode) is not { } read) return false;
                if (read.All(r => r.Text.Length == 0)) { SetStatus(T("Ahí no hay nada escrito en ninguna hoja. Marca la zona un poco más grande."), Paleta.Bad); return false; }
                SetStatus("");
                if (!await ReviewSheetsAsync(session, zone, read) || session != _session) return false;
                var labels = read.Where(r => r.Text.Length > 0).ToDictionary(r => r.Page, r => r.Text);
                StopZone();
                await RunPageOperationAsync(b => PageLabels.Set(b, labels), $"{Plural(labels.Count, T("etiqueta puesta"), T("etiquetas puestas"))}.");
                return true;
            }
        };
        return StartZoneAsync(mode);
    }

    /// <summary>Null si entretanto se deja o se pasa a otro documento.</summary>
    private async Task<List<SheetNumber>?> ReadSheetsAsync(DocumentSession session, TitleZone zone, Func<bool> still)
    {
        var read = new List<SheetNumber>();
        string[] languages = ReadingLanguages();
        bool recognize = true;
        try
        {
            for (int i = 0; i < session.PageCount; i++)
            {
                int page = i;
                if (i % 10 == 0) SetStatus(T($"Leyendo las hojas… {i + 1} de {session.PageCount}"));
                string text = await Task.Run(() => zone.Read(session.Render, page));
                bool picture = false;
                // Un escaneo, o un plano con las letras dibujadas a trazos: se reconoce solo ese trozo.
                if (text.Length == 0 && recognize && zone.Part(session.Render.GetGeometry(page)) is { } part)
                {
                    SetStatus(T($"Reconociendo el número en la imagen… {i + 1} de {session.PageCount}"));
                    try { text = PageLabels.Clean(await Task.Run(() => OcrService.ReadArea(session.Render, page, part, languages, CancellationToken.None))); }
                    // Sin reconocimiento, las demás se leen igual y estas salen en blanco para escribirlas.
                    catch (Exception e) when (e is not (OutOfMemoryException or ObjectDisposedException)) { CrashLog.Write(e); recognize = false; }
                    picture = text.Length > 0;
                }
                if (!still()) return null;
                read.Add(new SheetNumber(page, text, picture));
            }
            return read;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { if (session == _session) SetStatus(T($"No se pudo: {Reason.Of(e)}"), Paleta.Bad); return null; }
    }

    private string[] ReadingLanguages()
    {
        var chosen = _prefs.Tools.GetValueOrDefault("ocr");
        return [.. new[] { chosen?.GetValueOrDefault("idioma") ?? OcrLanguages.Usual, chosen?.GetValueOrDefault("otro") ?? "" }.Where(l => l.Length > 0).Distinct()];
    }

    private async Task<bool> ReviewSheetsAsync(DocumentSession session, TitleZone zone, List<SheetNumber> read)
    {
        var summary = new Label { TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMain };
        var notes = new List<Action>();
        var rows = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 14, 0) };
        HashSet<SheetNumber> twice = [];
        void Check()
        {
            twice = read.Where(r => r.Text.Length > 0).GroupBy(r => r.Text, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
            int empty = read.Count(r => r.Text.Length == 0), pictures = read.Count(r => r.Picture);
            string[] said = [.. new[]
            {
                empty > 0 ? Plural(empty, T("hoja sin nada en esa zona, que se queda con su número"), T("hojas sin nada en esa zona, que se quedan con su número")) : "",
                twice.Count > 0 ? T($"{twice.Count} con la etiqueta repetida") : "", pictures > 0 ? T($"{pictures} reconocidas en la imagen: míralas bien") : ""
            }.Where(s => s.Length > 0)];
            summary.Text = said.Length == 0 ? T("Todas tienen número y ninguno se repite.") : T("Repasa antes de ponerlas: ") + string.Join("; ", said) + ".";
            foreach (Action note in notes) note();
        }
        foreach (SheetNumber sheet in read)
        {
            var box = new TextBox { Text = sheet.Text, MaxLength = PageLabels.Longest, MinHeight = 28, FontSize = 13 };
            Avalonia.Automation.AutomationProperties.SetName(box, T($"Etiqueta de la página {sheet.Page + 1}"));
            var note = new Label { Width = 96, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Foreground = Paleta.Warn };
            notes.Add(() => note.Text = sheet.Text.Length == 0 ? T("sin número") : twice.Contains(sheet) ? T("repetida") : sheet.Picture ? T("de la imagen") : "");
            box.TextChanged += (_, _) => { sheet.Text = PageLabels.Clean(box.Text ?? ""); Check(); };
            var row = new DockPanel
            {
                Children = { Docked(new Label { Text = $"{sheet.Page + 1}", Width = 34, VerticalAlignment = VerticalAlignment.Center, Foreground = Paleta.TextMuted }, Dock.Left), Docked(note, Dock.Right) }
            };
            // El trozo de plano, al lado: se corrige sin ir a mirar la hoja.
            var picture = new Image { Height = 26, MaxWidth = 130, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 8, 0) };
            row.Children.Add(Docked(new Border { Width = 138, Child = picture }, Dock.Left));
            row.Children.Add(box);
            rows.Children.Add(row);
            Dialogs.WhenSeen(row, () => ShowZonePictureAsync(session, zone, sheet.Page, picture));
        }
        Check();
        return await Dialogs.FormAsync(this, T("Etiquetas desde el cajetín"), 560, new StackPanel { Spacing = 12, Children = { summary, Dialogs.Rows(this, rows, 60) } }, T("Poner las etiquetas"));
    }

    private async Task ShowZonePictureAsync(DocumentSession session, TitleZone zone, int page, Image into)
    {
        if (into.Source is not null || zone.Part(session.Render.GetGeometry(page)) is not { } p) return;
        try
        {
            var (w, h) = session.Render.GetGeometry(page).Displayed;
            double wide = (p.Right - p.Left) * w, high = (p.Bottom - p.Top) * h, scale = Math.Min(Math.Min(130 / wide, 26 / high), 4) * RenderScaling;
            PageBitmap part = await Task.Run(() => session.View.RenderPart(page, scale, (int)(p.Left * w * scale), (int)(p.Top * h * scale), Math.Max(1, (int)(wide * scale)), Math.Max(1, (int)(high * scale))));
            into.Source = PageView.ToBitmap(part);
        }
        catch (Exception e) when (e is InvalidDataException or ObjectDisposedException) { }
    }
}

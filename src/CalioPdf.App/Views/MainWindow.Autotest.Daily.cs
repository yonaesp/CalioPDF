using System.Globalization;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace CalioPdf.App.Views;

/// <summary>Las órdenes de los guiones para lo de cada día: volver a la página, cambios desde fuera, escala de medir.</summary>
public sealed partial class MainWindow
{
    private async Task<bool> RunDailyCommandAsync(string command, string arg, Action<string> log)
    {
        string[] w = arg.Split('|');
        void Say(bool good, string what) => log($"  {(good ? "bien" : "FALLO")} {what}");
        switch (command)
        {
            case "places":
                // places on: desde aquí se recuerda por dónde se iba. places close: cierra la pestaña. places at <página> <zoom %>: se está ahí.
                if (arg == "on") _placesInTests = true;
                else if (arg == "close") { await CloseTabAsync(_tab!); await Settle(500); }
                else
                {
                    string[] v = arg.Split(' ');
                    Say(CurrentPage() + 1 == int.Parse(v[1], CultureInfo.InvariantCulture) && Math.Abs(_zoom * 100 - double.Parse(v[2], CultureInfo.InvariantCulture)) < 1, $"página {CurrentPage() + 1} al {_zoom * 100:0} %");
                }
                return true;
            case "copyfile": File.Copy(w[0], w[1], true); File.SetLastWriteTimeUtc(w[1], DateTime.UtcNow.AddSeconds(5)); return true;
            case "outside":
                // Lo que se hace al volver a la ventana. outside <texto>: el estado lo dice.
                SetStatus("");
                await LookOutsideAsync();
                await Settle(900);
                if (arg.Length > 0) Say(_status.Text?.Contains(arg, StringComparison.Ordinal) == true, $"{_status.Text}"); else Say(string.IsNullOrEmpty(_status.Text) || !_status.Text.Contains("disco"), "nada que decir");
                return true;
            case "savenow": _ = SaveAsync(false); await Settle(900); return true;
            case "dialogscale": _ = AskScaleAsync(); await Settle(500); return true;
            case "searchopts":
                // searchopts Aa=sí ab=no lista=sí
                foreach (string one in arg.Split(' '))
                {
                    var toggle = one[..2] switch { "Aa" => _matchCase, "ab" => _wholeWord, _ => _listToggle };
                    if (toggle.IsChecked == one.EndsWith("sí", StringComparison.Ordinal)) continue;
                    toggle.IsChecked = !toggle.IsChecked;
                    toggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                }
                await Settle(900);
                return true;
            case "listis":
            {
                // listis <cuántos>|<texto de alguna fila>: lo que enseña la lista de resultados.
                var rows = (_searchList.ItemsSource as IEnumerable<Found> ?? []).ToList();
                Say(_searchListPanel is { IsVisible: true } == rows.Count > 0 && rows.Count == int.Parse(w[0]) && (w.Length < 2 || rows.Any(r => $"{r.From} {r.Before}{r.Match}{r.After}".Contains(w[1], StringComparison.Ordinal))),
                    $"lista de {rows.Count}: {string.Join(" / ", rows.Take(3).Select(r => $"[{r.Page + 1} {r.From}] {r.Before}«{r.Match}»{r.After}"))}");
                return true;
            }
            case "layers":
            {
                // layers todas|ninguna|guardar|antes  ·  layers ver|<nombre>=sí|no  ·  layers solo|<nombre>
                await LoadNavAsync();
                ShowSide(Side.Layers);
                await Settle(200);
                if (_side != Side.Layers) { Say(false, "este documento no tiene capas"); return true; }
                string[] pair = w.Length > 1 ? w[1].Split('=') : [""];
                Core.Pdf.LayerInfo? one = _nav.Layers.FirstOrDefault(l => l.Name == pair[0]);
                if (w[0] is "ver" or "solo" && one is null) { Say(false, $"no hay capa «{pair[0]}»: {string.Join(", ", _nav.Layers.Select(l => l.Name))}"); return true; }
                switch (w[0])
                {
                    case "todas": ShowLayers(_session!, _nav.Layers.Select(l => (l, true))); break;
                    case "ninguna": ShowLayers(_session!, _nav.Layers.Select(l => (l, false))); break;
                    case "antes": ShowLayers(_session!, _nav.Layers.Select(l => (l, l.Visible))); break;
                    case "solo": ShowLayers(_session!, _nav.Layers.Select(l => (l, l == one))); break;
                    case "ver": ShowLayers(_session!, [(one!, pair[1] == "sí")]); break;
                    case "guardar": await KeepLayersAsync(_session!); break;
                }
                await Settle(900);
                return true;
            }
            case "layersare":
            {
                // layersare <a la vista>|<cambiadas a mano>|<sí|no: sin guardar>: y lo pintado, lo impreso y la ventana dicen lo mismo.
                static long Ink(Core.Rendering.PageBitmap p) { long n = 0; for (int i = 1; i < p.Bgra.Length; i += 4) if (p.Bgra[i] < 200) n++; return n; }
                Core.Documents.DocumentSession doc = _session!;
                long whole = Ink(doc.Render.Render(0, 1)), seen = Ink(doc.View.Render(0, 1));
                using var paper = Core.Rendering.PdfiumDocument.Open(PrintableCopy(doc));
                long printed = Ink(paper.Render(0, 1));
                int shown = _nav.Layers.Count(l => doc.LayersShown.TryGetValue((l.Index, l.Name), out bool on) ? on : l.Visible);
                Say(shown == int.Parse(w[0]) && doc.LayersShown.Count == int.Parse(w[1]) && doc.Dirty == (w[2] == "sí") && printed == seen && (w[1] == "0" ? seen == whole : seen != whole),
                    $"capas: {shown} de {_nav.Layers.Count} a la vista, {doc.LayersShown.Count} a mano, sin guardar {doc.Dirty}; tinta {whole} en el documento, {seen} a la vista, {printed} impresa");
                return true;
            }
            case "signmany":
            {
                // signmany <p12>|<contraseña>|<carpeta>|<esquina 0-3, o no>|<fichero>*<fichero>…
                string[] v = arg.Split('|');
                if (Directory.Exists(v[2])) foreach (string old in Directory.GetFiles(v[2])) File.Delete(old);
                Directory.CreateDirectory(v[2]);
                await SignManyAsync(new SealRequest(Core.Signing.SigningService.FromFile(v[0], v[1]), new Core.Signing.SignRequest("Conforme"), null), v[4].Split('*'), v[2], v[3] == "no" ? null : (false, int.Parse(v[3])));
                foreach (var (name, value) in LastReport) log($"  {name}: {value.ReplaceLineEndings(" ")}");
                foreach (string made in Directory.GetFiles(v[2]))
                    Say(Core.Signing.SigningService.Check(File.ReadAllBytes(made)) is { Count: > 0 } checks && checks[^1].Intact && checks[^1].CoversAll, $"{Path.GetFileName(made)}: la firma vale");
                return true;
            }
            case "offers":
                // offers <nombre de la casilla>|<lo que se escribe, o nada>|<cuántas>|<la primera>: lo que propone al rellenarla
            {
                string[] v = arg.Split('|');
                StopFilling();
                if (_fields.FirstOrDefault(f => f.Name == v[0]) is not { } field) { Say(false, $"no hay casilla «{v[0]}»"); return true; }
                StartFilling(field);
                await Settle(200);
                if (v[1].Length > 0) { _filling!.Box.Text = v[1]; await Settle(200); }
                string[] shown = [.. _offer?.List.Items.OfType<string>() ?? []];
                Say(shown.Length == int.Parse(v[2]) && (v.Length < 4 || shown.FirstOrDefault() == v[3]), $"propone {shown.Length}: {string.Join(" / ", shown)}");
                return true;
            }
            case "offerkeys":
                // offerkeys Down Enter
                foreach (string one in arg.Split(' ')) _filling?.Box.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Enum.Parse<Avalonia.Input.Key>(one) });
                await Settle(400);
                log($"  escrito: {_filling?.Box.Text ?? "(cerrada)"} · se proponen {_offer?.List.ItemCount ?? 0}");
                return true;
            case "pageis": Say(CurrentPage() + 1 == int.Parse(arg), $"está en la página {CurrentPage() + 1}, al {_zoom:P0}"); return true;
            case "sideis": Say(arg == "cerrado" ? !_leftPanel.IsVisible : _leftPanel.IsVisible && _side.ToString() == arg, $"panel: {(_leftPanel.IsVisible ? _side : "cerrado")}"); return true;
            case "extracteach":
            {
                // extracteach <carpeta>|1,3: cada página en su PDF
                string[] v = arg.Split('|');
                if (Directory.Exists(v[0])) foreach (string old in Directory.GetFiles(v[0])) File.Delete(old);
                Directory.CreateDirectory(v[0]);
                await ExtractEachAsync([.. v[1].Split(',').Select(n => int.Parse(n) - 1)], v[0]);
                log($"  {_status.Text} · {string.Join(", ", Directory.GetFiles(v[0]).Select(Path.GetFileName).Order())}");
                return true;
            }
            case "extractout": { string[] v = arg.Split('|'); await ExtractToAsync([.. v[1].Split(',').Select(n => int.Parse(n) - 1)], v[0], remove: true); await Settle(300); log($"  {_status.Text}"); return true; }
            case "pinrecent": if (!_prefs.Pinned.Remove(arg)) _prefs.Pinned.Add(arg); RefreshRecent(); log($"  recientes: {string.Join(" / ", _recentMenu.Items.OfType<Avalonia.Controls.MenuItem>().Take(4).Select(m => m.Header))}"); return true;
            case "thumbspot":
            {
                // thumbspot <página> 0.8,0.2: pulsa en ese punto de la miniatura
                double[] n01 = [.. w[1].Split(',').Select(n => double.Parse(n, System.Globalization.CultureInfo.InvariantCulture))];
                var xy = new Avalonia.Point(n01[0], n01[1]);
                Say(GoToSpot(int.Parse(w[0]) - 1, new Avalonia.Point(xy.X, xy.Y)), "va al punto de la miniatura");
                await Settle(400);
                Avalonia.Rect seen = SeenOf(_scroll, _pages[int.Parse(w[0]) - 1]);
                Say(Math.Abs(seen.Center.X / _pages[int.Parse(w[0]) - 1].Bounds.Width - xy.X) < 0.12, $"se ve el centro en {seen.Center.X / _pages[int.Parse(w[0]) - 1].Bounds.Width:0.00}");
                return true;
            }
            case "removelink": await RemoveLinkAsync(_nav.Links.Values.SelectMany(l => l).First()); return true;
            case "dialoglink": _ = ChangeLinkAsync(_nav.Links.Values.SelectMany(l => l).First()); await Settle(500); return true;
            case "import": await ImportAsync(arg); return true;
            case "magnet": _magnetInTests = arg != "off"; return true;
            case "lines":
            {
                // lines: lee las líneas de la página que se ve y dice cuántas y cuánto tarda
                var watch = System.Diagnostics.Stopwatch.StartNew();
                PageView own = _pages[CurrentPage()];
                while (LinesOf(own) is null && watch.ElapsedMilliseconds < 20000) await Task.Delay(5);
                log($"  líneas: {LinesOf(own)?.Count} en {watch.ElapsedMilliseconds} ms");
                return true;
            }
            case "near":
            {
                // near <x,y del ratón>|<x,y donde se engancha, en DIP de la página>|<clase>, o «nada»
                double[] At(string t) => [.. t.Split(',').Select(n => double.Parse(n, CultureInfo.InvariantCulture))];
                PageView own = _pages[CurrentPage()];
                double[] from = At(w[0]);
                Avalonia.Point got = Magnet(own, new Avalonia.Point(from[0], from[1]), default);
                string what = own.Caught is { } c ? c.Kind.ToString() : "nada";
                Say(w[1] == "nada" ? what == "nada" : what == w[2] && Math.Abs(got.X - At(w[1])[0]) < 0.6 && Math.Abs(got.Y - At(w[1])[1]) < 0.6, $"de {w[0]} a {got.X:0.0},{got.Y:0.0}: {what}");
                return true;
            }
            case "strikes":
                // strikes <marcados> <en total>|<texto que sale en la lista>
                Say(_zone is not null && $"{_strikes.Count(k => k.On)} {_strikes.Count}" == w[0] && (w.Length < 2 || _strikes.Any(k => k.Text.Contains(w[1], StringComparison.Ordinal))) && _zone.Zones.Count == _strikes.Where(k => k.On).Sum(k => k.Areas.Count),
                    $"por tachar: {_strikes.Count(k => k.On)} de {_strikes.Count}, {_zone?.Zones.Count} zonas: {string.Join(" / ", _strikes.Take(6).Select(k => $"{(k.On ? "" : "no ")}p{k.Areas[0].Page + 1} {k.Text}"))}");
                return true;
            case "panelpress":
            {
                // panelpress <texto>: pulsa ese botón de la ventana principal
                string Of(Avalonia.Visual v) => string.Join(" ", Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(v).OfType<Avalonia.Controls.TextBlock>().Select(t => t.Text));
                var button = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<Avalonia.Controls.Button>().FirstOrDefault(b => b.IsEffectivelyVisible && Of(b).Contains(arg, StringComparison.Ordinal));
                if (button is null) { Say(false, $"no hay botón «{arg}»"); return true; }
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                await Settle(500);
                return true;
            }
            case "dochas":
            {
                // dochas sí|no <texto>: si está en el texto de alguna página
                string text = arg[(arg.IndexOf(' ') + 1)..];
                bool there = Enumerable.Range(0, _session!.PageCount).Any(n => _session.Render.GetText(n).Find(text).Count > 0);
                Say(there == arg.StartsWith("sí", StringComparison.Ordinal), $"«{text}» {(there ? "está" : "no está")} en el documento");
                return true;
            }
            case "strike":
            {
                // strike <texto>=no: su casilla de la lista
                string[] pair = arg.Split('=');
                foreach (Strike k in _strikes.Where(k => k.Text == pair[0])) k.On = pair[1] == "sí";
                _zone!.Zones.Clear(); _zone.Zones.AddRange(_strikes.Where(k => k.On).SelectMany(k => k.Areas)); ShowZones();
                await Settle(200);
                return true;
            }
            case "clipexact":
            {
                // clipexact <texto>: todo lo copiado, tal cual. «¦» es un tabulador y «|» un salto de línea.
                // Con la máquina cargada, leer la tabla puede tardar más que la pausa de después del ratón.
                for (int i = 0; i < 100 && _status.Text?.EndsWith('…') == true; i++) await Settle(200);
                string copied = (await Clipboard!.TryGetTextAsync() ?? "").Replace("\r\n", "|").Replace('\n', '|').Replace('\t', '¦');
                Say(copied == arg, $"copiado «{copied}»");
                return true;
            }
            case "seltable": await CopySelectionAsTableAsync(); await Settle(500); return true;
            case "savetable":
            {
                if (_copiedTable is not { } made) { Say(false, "no hay tabla copiada"); return true; }
                await File.WriteAllBytesAsync(arg, Core.Conversion.SheetWriter.Excel([("Tabla", [made])]));
                return true;
            }
            case "listgo": _searchList.SelectedIndex = int.Parse(arg); await Settle(700); log($"  página {CurrentPage() + 1}, {_searchCount.Text}, elegido {_picked?.Overlay?.Label}"); return true;
            case "comments":
            {
                // comments <cuántos>|<buscar>|<orden 0-3>|<filtro clase>|<filtro valor>: la lista de comentarios, así.
                (_commentQuery, _commentOrder, _commentFilter) = (w.ElementAtOrDefault(1) ?? "", int.Parse(w.ElementAtOrDefault(2) is { Length: > 0 } o ? o : "0"), (w.ElementAtOrDefault(3) ?? "", w.ElementAtOrDefault(4) ?? ""));
                ShowSide(Side.Comments);
                await Settle(500);
                var some = (_commentList?.ItemsSource as IEnumerable<Core.Overlay.OverlayItem> ?? []).ToList();
                Say(_side == Side.Comments && some.Count == int.Parse(w[0]), $"comentarios: {some.Count} — {string.Join(" / ", some.Take(4).Select(i => $"{i.Label} p{i.PageIndex + 1} {i.Author} «{(i.Contents.Length > 0 ? i.Contents : MarkedText(i))}»"))}");
                return true;
            }
            case "author": _prefs.Author = arg; return true;
            case "clip":
                // clip texto|<texto>, clip imagen|<fichero>, clip fichero|<fichero>: lo que habría copiado otro programa.
                if (w[0] == "texto") await Clipboard!.SetTextAsync(w[1].Replace("\\n", "\n"));
                else if (w[0] == "imagen") { var bitmap = new Avalonia.Media.Imaging.Bitmap(w[1]); await Clipboard!.SetBitmapAsync(bitmap); }
                else await Clipboard!.SetFileAsync((await StorageProvider.TryGetFileFromPathAsync(w[1]))!);
                await Settle(300);
                return true;
            case "paste": await PasteAsync(); await Settle(900); log($"  {_status.Text}"); return true;
            case "copypicked": await CopyPickedAsync(); await Settle(300); log($"  {_status.Text}"); return true;
            case "pickedis":
            {
                // pickedis <clase> <ancho mínimo> <ancho máximo>: lo elegido, y que cabe en su página.
                string[] v = arg.Split(' ');
                Say(_picked?.Overlay is { } o && (o.Spec?.Kind.ToString() ?? o.Subtype) == v[0] && o.Bounds.Right - o.Bounds.Left is var wide && wide >= double.Parse(v[1], CultureInfo.InvariantCulture) && wide <= double.Parse(v[2], CultureInfo.InvariantCulture)
                    && _picked.Page.Geometry is var g && o.Bounds.Left >= g.CropLeft - 1 && o.Bounds.Right <= g.CropRight + 1 && o.Bounds.Bottom >= g.CropBottom - 1 && o.Bounds.Top <= g.CropTop + 1,
                    $"elegido: {_picked?.Overlay?.Spec?.Kind} {_picked?.Overlay?.Bounds} «{_picked?.Overlay?.Spec?.Text}» en la página {_picked?.Page.PageIndex + 1}");
                return true;
            }
            case "measureis":
            {
                // measureis <puesto> <texto>: lo que dice esa medida.
                string[] v = arg.Split(' ', 2);
                string? said = _items.ElementAtOrDefault(int.Parse(v[0], CultureInfo.InvariantCulture))?.Spec?.Text;
                Say(said == v[1], $"la medida {v[0]} dice «{said}»");
                return true;
            }
            case "scaleis": Say($"{(ScaleNow.PerPoint * 72 / 2.54).ToString("0.###", CultureInfo.InvariantCulture)} {ScaleNow.Unit}" == arg, $"escala: 1 cm = {ScaleNow.PerPoint * 72 / 2.54:0.###} {ScaleNow.Unit} · {_status.Text}"); return true;
            default: return false;
        }
    }
}

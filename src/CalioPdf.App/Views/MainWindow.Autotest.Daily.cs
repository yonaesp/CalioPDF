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
            case "told": Say(_status.Text?.Contains(arg, StringComparison.Ordinal) == true, $"dice: {_status.Text}"); return true;
            // labels i|ii|E-03: lo que pone bajo las miniaturas (en Organizar, bajo las casillas). boxis E-03 (3 / 4): la casilla de la página. typedialog <texto>: en el cuadro abierto
            case "labels": { string shown = string.Join('|', _tool == Tool.Organize ? _organizer.Shown : _thumbs.Children.OfType<ThumbItem>().Select(t => t.Shown)); Say(shown == arg, $"etiquetas: {shown}"); return true; }
            case "fromsheets": await LabelsFromSheetsAsync(); await Settle(300); return true;
            // applyzone: el botón de la zona, sin esperar a que se cierre el cuadro que abra. rows <n> <texto>: escribe en la casilla n del cuadro
            // applyzone <espera> <página> <izquierda> <abajo> <derecha> <arriba>: además, la marca ella, en puntos: no depende del tamaño de la ventana
            case "applyzone":
            {
                double[] v = [.. arg.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, CultureInfo.InvariantCulture))];
                if (v.Length == 6) { _zone!.Zones.Clear(); _zone.Zones.Add(((int)v[1] - 1, new(v[2], v[3], v[4], v[5]))); ShowZones(); }
                _ = ApplyZonesAsync();
                await Settle(v.Length > 0 ? (int)v[0] : 2500);
                log($"  {_status.Text}");
                return true;
            }
            case "rows":
            {
                string[] v = arg.Split(' ', 2);
                var boxes = (Dialogs.Current is { } form ? Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(form.Window) : []).OfType<Avalonia.Controls.TextBox>().ToList();
                if (v.Length > 1) boxes[int.Parse(v[0]) - 1].Text = v[1].Trim('"'); else log("  " + string.Join('|', boxes.Select(b => b.Text)));
                await Settle(200);
                return true;
            }
            case "boxis": { string shown = $"{_pageBox.Text} {_pageCount.Text}"; Say(shown == arg, $"casilla: {shown}"); return true; }
            case "typedialog": if ((Dialogs.Current is { } box ? Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(box.Window) : []).OfType<Avalonia.Controls.TextBox>().FirstOrDefault() is { } asked) asked.Text = arg; else Say(false, "no hay ningún cuadro con una casilla"); return true;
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
            case "turnview": await TurnViewAsync(int.Parse(arg)); await Settle(900); log($"  {_status.Text}"); return true;
            case "turnis": Say(ViewTurn == int.Parse(arg) && _pages.All(p => p.Turn == ViewTurn), $"vista con {ViewTurn} cuartos de vuelta"); return true;
            case "leftis": Say(Math.Abs(_scroll.Offset.X - double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)) < 30, $"la página va corrida {_scroll.Offset.X:0} a la derecha"); return true;
            case "marksare":
            {
                // marksare Uno/-Dos/--Tres: los marcadores, con un guion por nivel; + si está desplegado
                string have = string.Join("/", _nav.Bookmarks.Select(m => new string('-', m.Level) + m.Title + (m.SourceObjectNumber is { } id && _openBookmarks.Contains(id) ? "+" : "")));
                Say(have == arg, $"marcadores: {have}");
                return true;
            }
            case "markdrag":
            {
                // markdrag <de> <a> <antes|dentro|detrás|quieto>: con el ratón del sistema. Solo en Linux.
                if (!OperatingSystem.IsLinux()) return true;
                string[] way = arg.Split(' ');
                Avalonia.Controls.Border Row(string n) => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(_bookmarkTree!).OfType<Avalonia.Controls.Border>().First(b => b.Tag is int own && own == int.Parse(n));
                Avalonia.Controls.Border from = Row(way[0]), to = Row(way[1]);
                Avalonia.PixelPoint a = Avalonia.VisualExtensions.PointToScreen(from, new Avalonia.Point(12, from.Bounds.Height / 2)), z = Avalonia.VisualExtensions.PointToScreen(to, new Avalonia.Point(20, to.Bounds.Height * (way[2] == "antes" ? 0.12 : way[2] == "detrás" ? 0.88 : 0.5)));
                string moves = way[2] == "quieto" ? "" : string.Concat(Enumerable.Range(1, 6).Select(i => $"mousemove {a.X + (z.X - a.X) * i / 6} {a.Y + (z.Y - a.Y) * i / 6} sleep 0.06 "));
                async Task Do(string what) { using var mouse = System.Diagnostics.Process.Start("xdotool", what); await mouse.WaitForExitAsync(); await Settle(250); }
                await Do($"mousemove {a.X} {a.Y} sleep 0.1 mousedown 1 sleep 0.1 {moves}sleep 0.1");
                if (way.Length > 3) Screenshot(way[3]);
                await Do("mouseup 1");
                await Settle(700);
                log($"  {_status.Text}");
                return true;
            }
            case "pickfile": _testPick = arg; return true;
            case "numbers":
            {
                // numbers <página:texto> …: las marcas numeradas que hay, en orden
                string have = string.Join(" ", _items.Where(i => i.Spec is { Kind: CalioPdf.Core.Overlay.OverlayKind.Number }).OrderBy(i => i.PageIndex).ThenBy(i => i.Index).Select(i => $"{i.PageIndex + 1}:{i.Spec!.Text}"));
                Say(have == arg, $"numeradas: {have}");
                return true;
            }
            case "onpages":
            {
                // onpages <n> <n> …: cuántos añadidos hay en cada página
                string have = "";
                // Con el equipo cargado, el cambio puede tardar un poco más que la espera del guion.
                for (int i = 0; i < 50; i++) { have = string.Join(" ", _pages.Select(p => _items.Count(o => o.PageIndex == p.PageIndex))); if (have == arg) break; await Settle(100); }
                Say(have == arg, $"por página: {have}");
                return true;
            }
            case "specsays":
            {
                // specsays <trozo> (o no: <trozo>): lo que lleva la ficha de lo elegido
                string json = string.Join(" ", PickedMarks().Select(i => i.Spec?.ToJson() ?? "-"));
                bool not = arg.StartsWith("no: ", StringComparison.Ordinal);
                Say(json.Contains(not ? arg[4..] : arg, StringComparison.Ordinal) != not, $"la ficha {arg}" + (json.Contains(not ? arg[4..] : arg, StringComparison.Ordinal) != not ? "" : $": {json}"));
                return true;
            }
            case "panelchoose":
            {
                // panelchoose <rótulo>=<opción>: elige en una lista del panel de la derecha
                string label = arg[..arg.IndexOf('=')], value = arg[(arg.IndexOf('=') + 1)..];
                var list = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(_rightPanel).OfType<Avalonia.Controls.ComboBox>().FirstOrDefault(c => Avalonia.Automation.AutomationProperties.GetName(c) == label);
                int at = list?.ItemsSource?.Cast<string>().ToList().IndexOf(value) ?? -1;
                if (at < 0) { Say(false, $"no hay lista «{label}» con «{value}»"); return true; }
                list!.SelectedIndex = at;
                await Settle(1200);
                return true;
            }
            case "paneltick":
            {
                // paneltick <casilla>: cambia una casilla del panel de la derecha
                var tick = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(_rightPanel).OfType<Avalonia.Controls.CheckBox>().FirstOrDefault(c => c.Content as string == arg);
                if (tick is null) { Say(false, $"no hay casilla «{arg}»"); return true; }
                tick.IsChecked = tick.IsChecked != true;
                await Settle(1200);
                return true;
            }
            case "dialogput":
            {
                // dialogput <rótulo>=<valor>: escribe en un cuadro del diálogo, o marca (sí, no) una casilla
                string label = arg[..arg.IndexOf('=')], value = arg[(arg.IndexOf('=') + 1)..];
                if (Dialogs.Current is not { } shown) { Say(false, "no hay diálogo"); return true; }
                var inside = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(shown.Window).ToList();
                if (inside.OfType<Avalonia.Controls.AutoCompleteBox>().FirstOrDefault(t => Avalonia.Automation.AutomationProperties.GetName(t) == label) is { } guess) guess.Text = value;
                else if (inside.OfType<Avalonia.Controls.TextBox>().FirstOrDefault(t => Avalonia.Automation.AutomationProperties.GetName(t) == label) is { } text) text.Text = value;
                else if (inside.OfType<Avalonia.Controls.Primitives.ToggleButton>().FirstOrDefault(t => t.Content as string == label) is { } tick) tick.IsChecked = value == "sí";
                else Say(false, $"el diálogo no tiene «{label}»");
                await Settle(300);
                return true;
            }
            case "kept":
                // kept <nombre>, <nombre>…: las de Mis herramientas, en el orden en que se ven
                Say(string.Join(", ", KeptShown().Select(k => k.Name)) == arg, $"mis herramientas: {string.Join(", ", KeptShown().Select(k => k.Name))}");
                return true;
            case "keptexport": await ExportKeptAsync(arg); log($"  {_status.Text}"); return true;
            case "keptimport": await ImportKeptAsync(arg); await Settle(400); log($"  {_status.Text}"); return true;
            case "keptforget": await ChangeKeptAsync(all => all.RemoveAll(k => arg.Length == 0 || k.Name == arg)); await Settle(300); return true;
            case "stamppicture": Say(KeepStampPicture(arg) is not null, "la imagen del sello, guardada"); return true;
            case "stamp": _ = AddStampAsync(); await Settle(900); return true;
            case "selectin": { int[] ends = [.. arg.Split(' ').Select(int.Parse)]; (_textEditor!.Box.SelectionStart, _textEditor.Box.SelectionEnd) = (ends[0], ends[1]); return true; }
            case "enterin": { _textEditor!.Box.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter, Source = _textEditor.Box }); await Settle(200); return true; }
            case "writes": Say((_textEditor?.Box.Text ?? "").Replace("\r", "").Replace("\n", "/").TrimEnd() == arg.TrimEnd(), $"en el cuadro pone «{(_textEditor?.Box.Text ?? "nada").Replace("\n", "/")}»"); return true;
            case "follow": _ = FollowAsync(_nav.Links.Values.SelectMany(l => l).First()); await Settle(900); log($"  {_status.Text}"); return true;
            case "removelink": await RemoveLinkAsync(_nav.Links.Values.SelectMany(l => l).First()); return true;
            case "dialoglink": _ = ChangeLinkAsync(_nav.Links.Values.SelectMany(l => l).First()); await Settle(500); return true;
            case "import": await ImportAsync(arg); return true;
            // replacesheets <pdf>: sin el cuadro de elegir fichero. combo <n> <puesto>: elige en la lista n del cuadro abierto. tick <n>: marca o desmarca su casilla n
            // settled: espera a que acabe lo que está en marcha, tarde lo que tarde
            case "settled": await Settle(300); await SettledAsync(); await Settle(500); return true;
            case "replacesheets": _ = ReplaceSheetsAsync(arg); await Settle(3000); return true;
            case "combo": case "tick":
            {
                var inside = (Dialogs.Current is { } opened ? Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(opened.Window) : []).ToList();
                int[] v = [.. arg.Split(' ').Select(int.Parse)];
                if (command == "combo") inside.OfType<Avalonia.Controls.ComboBox>().ElementAt(v[0] - 1).SelectedIndex = v[1];
                else if (inside.OfType<Avalonia.Controls.CheckBox>().ElementAt(v[0] - 1) is var tick) tick.IsChecked = tick.IsChecked != true;
                await Settle(200);
                return true;
            }
            case "redo": Redo(); await Settle(600); return true;
            case "tint":
            {
                // tint <página>|<menos de, en %>|<más de>: cuánto hay en rojo o en azul, es decir, sin coincidir
                var map = _session!.Render.Render(int.Parse(w[0]) - 1, 1);
                int tinted = 0;
                for (int at = 0; at + 3 < map.Bgra.Length; at += 4) if (Math.Max(map.Bgra[at], Math.Max(map.Bgra[at + 1], map.Bgra[at + 2])) - Math.Min(map.Bgra[at], Math.Min(map.Bgra[at + 1], map.Bgra[at + 2])) > 60) tinted++;
                double share = 100.0 * tinted / map.Width / map.Height;
                Say(share < double.Parse(w[1], CultureInfo.InvariantCulture) && share > double.Parse(w[2], CultureInfo.InvariantCulture), $"sin coincidir, {share:0.00} %");
                return true;
            }
            case "magnet": _magnetInTests = arg != "off"; return true;
            case "snap": _snapInTests = arg != "off"; return true;
            case "gridstep": SetGridStep(double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); return true;
            case "guides": SetStatus($"guías: {string.Join(" · ", _pages.SelectMany(p => GuidesOf(p).Select(g => { var (v, at) = Seen(p, g); return $"{p.PageIndex + 1}{(v ? "|" : "-")}{(at / p.Scale * 25.4 / 72).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}"; })))}"); log($"  {_status.Text}"); return true;
            case "box": { Avalonia.Rect b = _groupPage is { } gp ? gp.Picks.Aggregate((x, y) => x.Union(y)) : PickedRect(_picked!); double k = (_groupPage ?? _picked!.Page).Scale; SetStatus($"caja: {string.Join(" ", new[] { b.Left, b.Top, b.Right, b.Bottom }.Select(n => (n / k).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)))}"); log($"  {_status.Text}"); return true; }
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
                var button = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<Avalonia.Controls.Button>().FirstOrDefault(b => b.IsEffectivelyVisible && (Of(b).Contains(arg, StringComparison.Ordinal) || Avalonia.Automation.AutomationProperties.GetName(b) == arg));
                if (button is null) { Say(false, $"no hay botón «{arg}»"); return true; }
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                await Settle(500);
                return true;
            }
            case "panelset":
            {
                // panelset <rótulo>=<valor>: escribe en ese cuadro de la ventana principal (un número, o vacío, o un texto)
                string label = arg[..arg.IndexOf('=')], value = arg[(arg.IndexOf('=') + 1)..];
                foreach (var folded in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(_rightPanel).OfType<Avalonia.Controls.Expander>().Where(x => !x.IsExpanded).ToList()) folded.IsExpanded = true;
                await Settle(300);
                var inside = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).ToList();
                var text = inside.OfType<Avalonia.Controls.TextBox>().FirstOrDefault(t => t.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(t) == label);
                var number = inside.OfType<Avalonia.Controls.DockPanel>().FirstOrDefault(d => d.IsEffectivelyVisible && d.Children.OfType<Avalonia.Controls.TextBlock>().Any(t => t.Text == label))?.Children.OfType<Avalonia.Controls.NumericUpDown>().FirstOrDefault()
                    ?? inside.OfType<Avalonia.Controls.NumericUpDown>().FirstOrDefault(n => n.IsEffectivelyVisible && (Avalonia.Automation.AutomationProperties.GetName(n) == label || Avalonia.Controls.ToolTip.GetTip(n) as string == label));
                if (text is not null) { text.Text = value; text.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Avalonia.Input.Key.Enter, Source = text }); }
                else if (number is not null) number.Value = value.Length == 0 ? null : decimal.Parse(value, CultureInfo.InvariantCulture);
                else { Say(false, $"no hay ningún cuadro «{label}»"); return true; }
                await Settle(900);
                for (int i = 0; i < 100 && (_editGate.CurrentCount == 0 || !_remeasuring.IsCompleted); i++) await Settle(100);
                await Settle(300);
                return true;
            }
            case "panelsays" or "sidesays":
            {
                // panelsays <texto> (o no: <texto>): lo que enseña el panel de la derecha; sidesays, el de la izquierda
                Avalonia.Visual where = command == "panelsays" ? _rightPanel : _sideContent;
                bool not = arg.StartsWith("no: ", StringComparison.Ordinal);
                string want = not ? arg[4..] : arg, said = "";
                for (int i = 0; i < 20; i++)
                {
                    said = string.Join(" | ", Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(where).OfType<Avalonia.Controls.TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).Select(t => t.Text));
                    if (said.Contains(want, StringComparison.Ordinal) != not) break;
                    await Settle(100);
                }
                Say(said.Contains(want, StringComparison.Ordinal) != not, $"el panel {(not ? "no dice" : "dice")} «{want}»" + (said.Contains(want, StringComparison.Ordinal) != not ? "" : $": {said}"));
                return true;
            }
            case "measures": ShowMeasures(); await Settle(700); return true;
            case "shapeis":
            {
                // shapeis <puesto> <puntos> <huecos>: los de esa forma
                var of = _items.ElementAtOrDefault(int.Parse(w[0].Split(' ')[0], CultureInfo.InvariantCulture))?.Spec;
                string made = $"{(of?.Strokes?[0].Length ?? 0) / 2} {of?.Holes?.Length ?? 0}";
                Say(arg[(arg.IndexOf(' ') + 1)..] == made, $"la forma tiene {made} (puntos y huecos)");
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

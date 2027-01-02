using CalioPdf.Core.Editing;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Forms;

namespace CalioPdf.App.Views;

/// <summary>Órdenes de los guiones que teclean como una persona: cada tecla llega a lo que tenga el foco en ese momento, sin esperar a que acabe lo anterior.</summary>
public sealed partial class MainWindow
{
    /// <summary>Lo que tarda de más cada cambio, en las pruebas: con un equipo lento se pierde lo que con uno rápido no.</summary>
    private int _testSlow;

    /// <summary>keys texto{Tab}más{Ctrl+S}{pausa 300} · slow ms · panelfocus rótulo|comentario · fieldsare a=1|b=2 · boxhas texto · boxfits · ondisk [no: ]texto</summary>
    private async Task<bool> RunKeyCommandAsync(string command, string arg, Action<string> log)
    {
        void Say(bool good, string what) => log($"  {(good ? "bien" : "FALLO")} {what}");
        switch (command)
        {
            case "movetwice":
            {
                // movetwice <página> <texto> <dx,dy> <dx,dy>: lo arrastra y, sin esperar, lo arrastra otra vez desde donde se ve. Cada desplazamiento, desde su sitio de siempre
                string[] w = arg.Split(' ');
                PageView page = _pages[int.Parse(w[0]) - 1];
                LoadBlocksNow(page);
                EditableBlock block = page.Blocks!.First(b => b.Text.StartsWith(w[1], StringComparison.Ordinal));
                _testBlock = (block.Bounds.Left, block.Bounds.Bottom);
                Task[] drops = [.. w[2..].Select(Drop)];
                await Task.WhenAll(drops);
                return true;

                Task Drop(string by)
                {
                    double[] d = [.. by.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture))];
                    Rect from = page.FromUser(block.Bounds);
                    return FinishDragAsync(new Drag { Page = page, Mode = DragMode.Block, Block = block, Start = from.Center, From = from, To = from.Translate(new Vector(d[0] * page.Scale, d[1] * page.Scale)), Moved = true });
                }
            }
            case "texthere":
            {
                // texthere <página> <texto> <dx,dy>: está a esa distancia de donde estaba al principio
                string[] w = arg.Split(' ');
                double[] d = [.. w[2].Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture))];
                LoadBlocksNow(_pages[int.Parse(w[0]) - 1]);
                var found = _pages[int.Parse(w[0]) - 1].Blocks!.Where(b => b.Text.StartsWith(w[1], StringComparison.Ordinal)).ToList();
                Say(found.Count == 1 && Math.Abs(found[0].Bounds.Left - _testBlock.Left - d[0]) < 1 && Math.Abs(found[0].Bounds.Bottom - _testBlock.Bottom + d[1]) < 1, $"{found.Count} «{w[1]}», movido {(found.Count > 0 ? $"{found[0].Bounds.Left - _testBlock.Left:0.#}, {_testBlock.Bottom - found[0].Bounds.Bottom:0.#}" : "")} · {_status.Text}");
                return true;
            }
            case "savethrows": _testSaveThrows = true; return true;
            case "pages500":
            {
                // pages500 <n> <fichero>: un PDF de n páginas distintas, para lo que solo pasa con muchas
                string[] w = arg.Split(' ', 2);
                await System.IO.File.WriteAllBytesAsync(w[1], ManyPages(int.Parse(w[0])));
                return true;
            }
            case "thumbto": _thumbScroll.Offset = new Vector(0, _thumbs.Children[int.Parse(arg) - 1].Bounds.Top); await Settle(900); return true;
            case "thumbpainted":
            {
                // thumbpainted <página> …: esas miniaturas están pintadas con lo que hay ahora
                foreach (int n in arg.Split(' ').Select(int.Parse))
                    Say(_thumbs.Children.ElementAtOrDefault(n - 1) is ThumbItem t && t.Version == _session!.Version, $"miniatura {n} al día");
                return true;
            }
            case "symlink":
            {
                // symlink <enlace> <fichero>
                string[] w = arg.Split(' ');
                if (System.IO.File.Exists(w[0])) System.IO.File.Delete(w[0]);
                System.IO.File.CreateSymbolicLink(w[0], w[1]);
                return true;
            }
            case "islink": Say(new FileInfo(arg).LinkTarget is not null, $"{arg} sigue siendo un enlace"); return true;
            case "slow": _testSlow = int.Parse(arg); return true;
            case "keys":
            case "keysgo":
                await TypeAsync(arg);
                // keysgo no espera a que acabe lo que ha puesto en marcha.
                if (command == "keysgo") return true;
                for (int i = 0; i < 100 && (_editGate.CurrentCount == 0 || !_remeasuring.IsCompleted); i++) await Settle(100);
                await Settle(900);
                log($"  {_status.Text}");
                return true;
            // dragwheel <pág> x,y x,y: Ctrl y la rueda con el botón aún pulsado. deletetwice 2,3: Supr dos veces seguidas en Organizar, sin esperar. marktwice 0 1: borra dos marcadores seguidos.
            case "dragwheel":
            {
                string[] w = arg.Split(' ');
                await MouseAsync(_pages[int.Parse(w[0]) - 1], [.. w.Skip(1).Select(ParsePoint)], middle: () => StepZoom(+1, new Point(200, 200)));
                return true;
            }
            case "deletetwice":
                _organizer.Select(arg.Split(',').Select(x => int.Parse(x) - 1));
                await Task.WhenAll(DeleteSelectedAsync(), DeleteSelectedAsync());
                await Settle(1200);
                return true;
            case "marktwice":
            {
                int[] at = [.. arg.Split(' ').Select(int.Parse)];
                await Task.WhenAll(ChangeBookmarksAsync(l => l.RemoveAt(at[0]), "Marcador borrado."), ChangeBookmarksAsync(l => l.RemoveAt(at[1]), "Marcador borrado."));
                await Settle(600);
                return true;
            }
            // realkeys alt+c Down Return: con el teclado del sistema (xdotool, solo en Linux), que es como se ve si un menú y la página se quitan las teclas. realtype <texto>, lo mismo para escribir.
            case "realkeys" or "realtype":
            {
                Window front = TopWindow();
                string window = (front.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero).ToString();
                async Task Run(params string[] what) { using var tool = System.Diagnostics.Process.Start("xdotool", what); await tool.WaitForExitAsync(); }
                // Sin gestor de ventanas, al cerrarse un menú el foco no es de nadie.
                await Run("windowfocus", window);
                await Settle(200);
                if (command == "realtype") await Run("type", "--delay", "60", arg);
                else await Run(["key", "--delay", "150", .. arg.Split(' ')]);
                await Settle(500);
                for (int i = 0; i < 60 && _editGate.CurrentCount == 0; i++) await Settle(100);
                log($"  {_status.Text} · foco {front.FocusManager?.GetFocusedElement()?.GetType().Name ?? "nadie"}{(_menuBar?.IsOpen == true ? ", menú abierto" : "")}");
                return true;
            }
            // tooldialog <herramienta>: su ventana, para usarla con el teclado
            case "tooldialog":
                _ = OpenToolAsync(CalioPdf.Core.Tools.ToolCatalog.Find(arg)!, CalioPdf.Core.Tools.ToolCatalog.Find(arg)!.Defaults());
                await Settle(900);
                return true;
            // steady <n>: los botones de la ventana de delante siguen donde estaban en el «steady» anterior
            case "steady":
            {
                Window front = TopWindow();
                string now = string.Join(" ", front.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Content is string).Select(b => $"{b.Content}:{b.TranslatePoint(default, front)?.Y:0}"));
                if (arg == "1") { _steady = now; log($"  {now}"); }
                else Say(now == _steady, now == _steady ? "los botones no se han movido" : $"los botones se han movido: {_steady} → {now}");
                return true;
            }
            // squaresare <pág> <cuántos>: los cuadritos que encuentra para marcar
            case "squaresare":
            {
                string[] w = arg.Split(' ');
                IReadOnlyList<KillerPdf.Engine.Documents.PdfContentBounds> squares = (await SquaresOf(_pages[int.Parse(w[0]) - 1])).All;
                Say(squares.Count == int.Parse(w[1]), $"{squares.Count} cuadritos: {string.Join(" ", squares.Select(s => $"{s.Left:0},{s.Bottom:0} {s.Width:0.#}×{s.Height:0.#}"))}");
                return true;
            }
            // realmove <pág> x,y o realmove <nombre de un botón>: lleva allí el ratón del sistema, para ver lo que sale al pasar por encima
            case "realmove":
            {
                string[] w = arg.Split(' ');
                PixelPoint to;
                if (int.TryParse(w[0], out int page)) to = _pages[page - 1].PointToScreen(ParsePoint(w[1]) * _pages[page - 1].Scale);
                else if (this.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == arg) is { } button) to = button.PointToScreen(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2));
                else { Say(false, $"no hay un botón «{arg}»"); return true; }
                foreach (int near in (int[])[6, 3, 0]) { using var tool = System.Diagnostics.Process.Start("xdotool", $"mousemove {to.X - near} {to.Y - near}"); await tool.WaitForExitAsync(); await Settle(60); }
                await Settle(300);
                return true;
            }
            // realclick <pág> x,y [veces]: con el ratón del sistema
            case "realclick":
            {
                string[] w = arg.Split(' ');
                PageView on = _pages[int.Parse(w[0]) - 1];
                PixelPoint to = on.PointToScreen(ParsePoint(w[1]) * on.Scale);
                using (var tool = System.Diagnostics.Process.Start("xdotool", $"mousemove {to.X} {to.Y} sleep 0.1 click --repeat {(w.Length > 2 ? w[2] : "1")} --delay 120 1")) await tool.WaitForExitAsync();
                await Settle(700);
                for (int i = 0; i < 60 && _editGate.CurrentCount == 0; i++) await Settle(100);
                log($"  {_status.Text}");
                return true;
            }
            // hintis <botón> = <texto>: la pista de ese botón lo dice. Con «no: », no lo dice
            case "hintis":
            {
                string[] w = arg.Split(" = ", 2);
                Button? button = this.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == w[0]);
                string said = button is not null && ToolTip.GetTip(button) is StackPanel { Children: [_, Avalonia.Controls.TextBlock hint] } ? hint.Text ?? "" : "";
                bool not = w[1].StartsWith("no: ", StringComparison.Ordinal);
                Say(said.Length > 0 && said.Contains(not ? w[1][4..] : w[1], StringComparison.OrdinalIgnoreCase) != not, $"{w[0]}: «{said}»");
                return true;
            }
            case "clouds":
                // clouds <nombre>|<carpeta>;…: las carpetas de la nube de la portada, como si estuvieran en el equipo.
                ShowClouds([.. arg.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(c => c.Split('|')).Select(c => new Core.CloudFolder(c[0], c[1]))]);
                await Settle(200);
                return true;
            // nextfile <fichero>: lo que devuelve la siguiente ventana de abrir. askedin <carpeta>: dónde se ha abierto la última.
            case "nextfile": Pickers.Next = arg; return true;
            case "askedin": log(string.Equals(Pickers.Asked?.TrimEnd((char)47), arg, StringComparison.Ordinal) ? $"  bien, en {arg}" : $"  FALLO la ventana de abrir se abrió en «{Pickers.Asked}», y no en «{arg}»"); return true;
            // press <texto>: el botón o la orden de menú que lo lleva escrito, en la ventana de delante, con el ratón del sistema
            case "press":
            {
                static string Said(Visual v) => string.Join(' ', v.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t is Avalonia.Controls.Primitives.AccessText ? t.Text?.Replace("_", "") : t.Text));
                Visual[] places = [TopWindow(), .. ((IEnumerable<Visual>)[.. TopWindow().GetVisualDescendants()]).OfType<Button>().Select(b => (b.Flyout as MenuFlyout)?.Items.OfType<MenuItem>().FirstOrDefault()).OfType<MenuItem>().Select(m => TopLevel.GetTopLevel(m)).OfType<Visual>()];
                Control? target = places.Reverse().Distinct().SelectMany(v => v.GetVisualDescendants()).OfType<Control>().Where(c => c is Button or MenuItem && c.IsEffectivelyVisible && c.Bounds.Width > 1).FirstOrDefault(c => Said(c).Contains(arg, StringComparison.Ordinal) || Avalonia.Automation.AutomationProperties.GetName(c) == arg);
                if (target is null) { Say(false, $"no se ve ningún botón con «{arg}»"); return true; }
                PixelPoint at = target.PointToScreen(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2));
                using (var tool = System.Diagnostics.Process.Start("xdotool", $"mousemove {at.X - 2} {at.Y - 2} sleep 0.1 mousemove {at.X} {at.Y} sleep 0.1 click 1")) await tool.WaitForExitAsync();
                await Settle(900);
                log($"  {_status.Text}");
                return true;
            }
            case "panelis": Say(_rightBorder.IsVisible == (arg == "abierto"), _rightBorder.IsVisible ? "el panel está abierto" : "el panel está plegado"); return true;
            case "handle": _panelHandle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); await Settle(200); return true;
            case "launchedis": Say(_launched == arg, $"abre «{_launched}»"); return true;
            // real on: desde aquí, como en casa de quien lo usa: preguntas, calendario, imán y todo lo que las pruebas callan. La batería tiene que pasar también por ahí.
            case "real": _testing = arg != "on"; if (!_testing) StartRoutines(); return true;
            case "samefile": { string[] w = arg.Split('|'); bool same = File.ReadAllBytes(w[0]).AsSpan().SequenceEqual(File.ReadAllBytes(w[1])); Say(same == (w[2] == "sí"), same ? "son el mismo, byte a byte" : "no son el mismo"); return true; }
            case "copyfile": { string[] w = arg.Split('|'); File.Copy(w[0], w[1], true); return true; }
            // pagesare HOJA1 - HOJA3: qué palabra de esas lleva cada página; «-», ninguna. Con «fichero|», las de ese fichero
            // Con un número solo, cuántas hay: lo mira la otra orden.
            case "pagesare" when !int.TryParse(arg, out _):
            {
                string[] w = arg.Split('|'), want = w[^1].Split(' ');
                using PdfiumDocument? other = w.Length > 1 ? PdfiumDocument.Open(File.ReadAllBytes(w[0])) : null;
                PdfiumDocument on = other ?? _session!.Render;
                string have = string.Join(' ', Enumerable.Range(0, on.PageCount).Select(i => Enumerable.Range(1, 9).Select(n => $"HOJA{n}").FirstOrDefault(h => on.GetText(i).Find(h).Count > 0) ?? "-"));
                Say(have == string.Join(' ', want), $"páginas: {have}");
                return true;
            }
            // choose <nombre>=<opción>: la lista de ese nombre, en la ventana de delante
            case "choose":
            {
                string[] w = arg.Split('=', 2);
                ComboBox? list = TopWindow().GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == w[0])
                    ?? TopWindow().GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(c => c.IsEffectivelyVisible && c.Items.Any(i => Text(i) == w[1]));
                int at = list?.Items.Select(Text).ToList().IndexOf(w[1]) ?? -1;
                if (at >= 0) list!.SelectedIndex = at;
                Say(at >= 0, at >= 0 ? $"elegido «{w[1]}»" : $"no hay una lista «{w[0]}» con «{w[1]}»: {string.Join(" | ", list?.Items.Select(Text) ?? [])}");
                await Settle(200);
                return true;
                static string Text(object? item) => item is ContentControl c ? c.Content as string ?? "" : item?.ToString() ?? "";
            }
            case "calendar":
            {
                // calendar 2027-04-03: esa fecha en el calendario abierto de la casilla
                var open = (_filling?.Box is { } cell ? Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(cell) : null) as Flyout;
                Say(open?.IsOpen == true, open?.IsOpen == true ? "se abre el calendario" : "no se ha abierto el calendario");
                if (open?.Content is Avalonia.Controls.Calendar days) days.SelectedDate = DateTime.Parse(arg, System.Globalization.CultureInfo.InvariantCulture);
                await Settle(900);
                return true;
            }
            // dragcell 1 3: en Organizar, con el ratón del sistema, la página 1 detrás de la 3
            case "dragcell":
            {
                int[] w = [.. arg.Split(' ').Select(int.Parse)];
                var (from, to) = (_organizer.CellAt(w[0] - 1), _organizer.CellAt(w[1] - 1));
                PixelPoint a = from.PointToScreen(new Point(from.Bounds.Width / 2, from.Bounds.Height / 2)), b = to.PointToScreen(new Point(to.Bounds.Width - 3, to.Bounds.Height / 2));
                using (var tool = System.Diagnostics.Process.Start("xdotool", $"mousemove {a.X} {a.Y} sleep 0.1 mousedown 1 sleep 0.1 mousemove {a.X + 12} {a.Y} sleep 0.1 mousemove {(a.X + b.X) / 2} {(a.Y + b.Y) / 2} sleep 0.1 mousemove {b.X} {b.Y} sleep 0.2 mouseup 1")) await tool.WaitForExitAsync();
                await Settle(1500);
                return true;
            }
            case "dropfile":
            {
                // dropfile <pdf>: como si se soltase desde el Explorador
                var data = new DataTransfer();
                data.Add(DataTransferItem.CreateFile((await StorageProvider.TryGetFileFromPathAsync(arg))!));
                DragEventArgs Made(Avalonia.Interactivity.RoutedEvent<DragEventArgs> which) => new(which, data, this, new Point(300, 300), KeyModifiers.None) { DragEffects = DragDropEffects.Copy | DragDropEffects.Move };
                DragEventArgs over = Made(DragDrop.DragOverEvent);
                RaiseEvent(over);
                Say(over.DragEffects == DragDropEffects.Copy, $"al pasar por encima: {over.DragEffects}");
                RaiseEvent(Made(DragDrop.DropEvent));
                await Settle(1800);
                return true;
            }
            case "rescuedis": { int many = Directory.Exists(RescueFolder) ? Directory.GetFiles(RescueFolder, "*.pdf").Length : 0; Say(many == int.Parse(arg), $"{many} copias contra cierres"); return true; }
            case "filesin": { string[] w = arg.Split('|'); int many = Directory.Exists(w[0]) ? Directory.GetFiles(w[0], w[1]).Length : 0; Say(many == int.Parse(w[2]), $"{many} ficheros {w[1]}"); return true; }
            case "writtenis": Say(_prefs.Written.Count == int.Parse(arg), $"{_prefs.Written.Count} casillas recordadas"); return true;
            // sizeis <página> <tamaño> <texto>: el tamaño de letra de ese texto en la página, en puntos
            case "sizeis":
            {
                string[] w = arg.Split(' ', 3);
                double? size = _session!.GetBlocks(int.Parse(w[0]) - 1).SelectMany(b => b.Rows).FirstOrDefault(r => r.Text.Contains(w[2], StringComparison.Ordinal))?.FontSize;
                Say(size is { } is_ && Math.Abs(is_ - double.Parse(w[1], System.Globalization.CultureInfo.InvariantCulture)) < 0.2, $"«{w[2]}» mide {size:0.#} puntos");
                return true;
            }
            // addcert <p12>|<clave>: lo instala, como una FNMT. certifies <fichero> <qué>: lo que deja cambiar la primera firma
            case "addcert":
            {
                string[] w = arg.Split('|');
                using var store = new System.Security.Cryptography.X509Certificates.X509Store(System.Security.Cryptography.X509Certificates.StoreName.My, System.Security.Cryptography.X509Certificates.StoreLocation.CurrentUser);
                store.Open(System.Security.Cryptography.X509Certificates.OpenFlags.ReadWrite);
                store.Add(System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(w[0], w[1], System.Security.Cryptography.X509Certificates.X509KeyStorageFlags.PersistKeySet | System.Security.Cryptography.X509Certificates.X509KeyStorageFlags.Exportable));
                return true;
            }
            case "certifies":
            {
                string[] w = arg.Split(' ');
                string said = string.Join(", ", Core.Signing.SigningService.Check(File.ReadAllBytes(w[0])).Select(r => $"{r.Certifies}"));
                Say(said == w[1], $"deja cambiar: {said}");
                return true;
            }
            case "replacewith": _replaceBox.Text = arg; return true;
            case "foundare": Say(_hits.Count == int.Parse(arg), $"encontrados: {_hits.Count}"); return true;
            case "offerdefault": ShowDefaultOffer(); await Settle(200); return true;
            case "askpassword": _testAsks = true; return true;
            case "windowsays":
            {
                bool there = TopWindow().GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Any(l => l.IsEffectivelyVisible && l.Text?.Contains(arg, StringComparison.OrdinalIgnoreCase) == true);
                Say(there, $"la ventana {(there ? "dice" : "no dice")} «{arg}»");
                return true;
            }
            case "noask": Say(TopWindow() == this, TopWindow() == this ? "no pregunta nada" : $"hay una ventana delante: {TopWindow().Title}"); return true;
            // needspw <fichero>|<contraseña>: no se abre sin ella, y con ella sí. Con |<contraseña>|libre, se abre sin ella pero con límites
            case "needspw":
            {
                string[] w = arg.Split('|');
                byte[] file = File.ReadAllBytes(w[0]);
                string Try(string? word) { try { using var open = PdfiumDocument.Open(file, word); return open.AllAllowed ? "entero" : "con límites"; } catch (Exception e) when (e is not OutOfMemoryException) { return "no"; } }
                string without = Try(null), with = Try(w[1]), want = w.Length > 2 ? "con límites" : w[1].Length == 0 ? "entero" : "no";
                Say(without == want && with == "entero", $"sin contraseña, {without}; con «{w[1]}», {with}");
                return true;
            }
            // buttonis Comentar=sí|Seleccionar=no: qué enseña marcado la barra
            case "buttonis":
                foreach (string pair in arg.Split('|'))
                {
                    string[] kv = pair.Split('=');
                    bool on = Enum.TryParse(kv[0], out Tool which) ? _toolButtons[which].IsChecked == true : ReferenceEquals(_dropButtons[kv[0] switch { "Añadir" => Icons.Text, "Comentar" => Icons.Note, _ => Icons.Signature }].Background, Paleta.Checked);
                    Say(on == (kv[1] == "sí"), $"{kv[0]} {(on ? "marcado" : "sin marcar")}");
                }
                return true;
            case "panelfocus":
            {
                Control? box = arg == "comentario" ? _noteBox : _rightPanel.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c is TextBox or NumericUpDown && AutomationProperties.GetName(c) == arg)
                    ?? _rightPanel.GetVisualDescendants().OfType<DockPanel>().FirstOrDefault(d => d.Children.OfType<TextBlock>().Any(t => t.Text == arg))?.Children.OfType<NumericUpDown>().FirstOrDefault();
                TextBox? into = box as TextBox ?? box?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                if (into is null) { Say(false, $"no hay ningún cuadro «{arg}»"); return true; }
                into.Focus();
                into.CaretIndex = into.Text?.Length ?? 0;
                await Settle(100);
                return true;
            }
            case "fieldsare":
                foreach (string pair in arg.Split('|'))
                {
                    string[] kv = pair.Split('=', 2);
                    string? now = _fields.FirstOrDefault(f => f.Name == kv[0]) is { } f ? f.Kind is FormKind.Check or FormKind.Radio ? f.On ? "x" : "" : f.Value : null;
                    Say(now == kv[1], $"{kv[0]} vale «{now}»" + (now == kv[1] ? "" : $", y se esperaba «{kv[1]}»"));
                }
                return true;
            case "boxhas":
            {
                string now = (WritingBox()?.Text ?? "(no hay cuadro abierto)").Replace("\r", "").Replace("\n", "/");
                Say(now == arg, $"en el cuadro pone «{now}»" + (now == arg ? "" : $", y se esperaba «{arg}»"));
                return true;
            }
            case "boxfits":
            {
                // boxfits: el cuadro abierto sigue encima de lo suyo, y con su tamaño
                if (WritingBox() is not { } box) { Say(false, "no hay cuadro abierto"); return true; }
                (PageView page, Rect own) = _editorBox is not null ? (_editorPage!, _editorPage!.ToRect(_editorBlock!.Bounds)) : _filling is { } f ? (f.Page, f.Page.FromUser(f.Field.Bounds)) : (_textEditor!.Page, new Rect(_textEditor.At, new Size(box.Bounds.Width, 8)));
                var at = new Rect(Canvas.GetLeft(box), Canvas.GetTop(box), box.Bounds.Width, box.Bounds.Height);
                bool good = Math.Abs(at.Left - own.Left) < 6 && at.Top < own.Top + 6 && at.Bottom > own.Bottom - 6 && (_textEditor is not null || at.Height < own.Height * 2.2 + 12);
                Say(good, $"el cuadro está en {at} y lo suyo en {own}, al {_zoom:P0}");
                return true;
            }
            case "ondisk":
            {
                // ondisk <texto> (o no: <texto>): si está en el fichero guardado, sea en una página, en un comentario, en una partida o en una casilla
                bool not = arg.StartsWith("no: ", StringComparison.Ordinal);
                string want = not ? arg[4..] : arg;
                bool there = false;
                // Guardar con el equipo cargado tarda: se vuelve a mirar hasta 5 s.
                for (int i = 0; i < 25; i++)
                {
                    using (DocumentSession saved = DocumentSession.Open(_session!.FilePath!))
                        there = saved.Overlays.Any(o => o.Spec?.Text.Contains(want, StringComparison.Ordinal) == true || o.Contents.Contains(want, StringComparison.Ordinal) || o.Spec?.Item == want)
                    || saved.Fields.Any(x => x.Value == want) || Enumerable.Range(0, saved.PageCount).Any(n => saved.Render.GetText(n).Find(want).Count > 0);
                    if (there != not) break;
                    await Settle(200);
                }
                Say(there != not, $"«{want}» {(there ? "está" : "no está")} en el fichero guardado");
                return true;
            }
        }
        return false;
    }

    private TextBox? WritingBox() => _editorBox ?? _textEditor?.Box ?? _filling?.Box;

    private async Task TypeAsync(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            string press = text[i].ToString();
            if (text[i] == '{' && text.IndexOf('}', i) is > 0 and var end) (press, i) = (text[(i + 1)..end], end);
            if (press.StartsWith("pausa ", StringComparison.Ordinal)) { await Task.Delay(int.Parse(press[6..])); continue; }
            Press(press);
            // Como teclea quien va deprisa. Aquí la espera es la prueba: no se acorta.
            await Task.Delay(45);
        }
    }

    /// <summary>Una tecla, como la reparte Avalonia: a lo que tiene el foco y, si nadie la coge, su letra como texto.</summary>
    private void Press(string press)
    {
        string[] parts = press.Length == 1 ? [press] : press.Split('+');
        KeyModifiers held = Keyboard.Swap(parts[..^1].Aggregate(KeyModifiers.None, (m, k) => m | (k == "Ctrl" ? KeyModifiers.Control : Enum.Parse<KeyModifiers>(k))));
        string name = parts[^1];
        char letter = name.Length == 1 ? char.ToUpperInvariant(name[0]) : '\0';
        Key key = letter is >= 'A' and <= 'Z' ? Key.A + (letter - 'A') : letter is >= '0' and <= '9' ? Key.D0 + (letter - '0') : letter == ' ' ? Key.Space : letter == ',' ? Key.OemComma : letter == '.' ? Key.OemPeriod : letter != '\0' ? Key.None : Enum.Parse<Key>(name);
        InputElement To() => FocusManager?.GetFocusedElement() as InputElement ?? this;
        InputElement target = To();
        var down = new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = held, KeySymbol = letter != '\0' ? name : null, Source = target };
        target.RaiseEvent(down);
        if (!down.Handled && letter != '\0' && held is KeyModifiers.None or KeyModifiers.Shift) { target = To(); target.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = name, Source = target }); }
        target = To();
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = key, KeyModifiers = held, Source = target });
    }

    private bool _testSaveThrows;
    private string _steady = "";
    private (double Left, double Bottom) _testBlock;

    private static byte[] ManyPages(int count)
    {
        var text = new System.Text.StringBuilder("%PDF-1.4\n");
        var at = new List<int>();
        void Put(string body) { at.Add(text.Length); text.Append($"{at.Count} 0 obj\n{body}\nendobj\n"); }
        Put("<</Type/Catalog/Pages 2 0 R>>");
        Put($"<</Type/Pages/Count {count}/Kids[{string.Join(" ", Enumerable.Range(0, count).Select(i => $"{4 + i * 2} 0 R"))}]>>");
        Put("<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>");
        for (int i = 0; i < count; i++)
        {
            string content = $"BT /F1 24 Tf 72 700 Td (Hoja {i + 1}) Tj ET";
            Put($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Resources<</Font<</F1 3 0 R>>>>/Contents {5 + i * 2} 0 R>>");
            Put($"<</Length {content.Length}>>stream\n{content}\nendstream");
        }
        int xref = text.Length;
        text.Append($"xref\n0 {at.Count + 1}\n0000000000 65535 f \n");
        foreach (int o in at) text.Append($"{o:D10} 00000 n \n");
        text.Append($"trailer<</Size {at.Count + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF");
        return System.Text.Encoding.ASCII.GetBytes(text.ToString());
    }
}

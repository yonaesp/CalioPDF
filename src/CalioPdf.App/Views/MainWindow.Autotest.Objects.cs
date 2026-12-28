using CalioPdf.Core.Forms;
using Avalonia.VisualTree;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Signing;

namespace CalioPdf.App.Views;

/// <summary>Órdenes del guion para objetos, texto, firmas, exportar e imprimir. Las coordenadas van en puntos desde la
/// esquina superior izquierda de la página tal como se ve.</summary>
public sealed partial class MainWindow
{
    private readonly Pointer _testPointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);

    private async Task MouseAsync(PageView page, IReadOnlyList<Point> path, int clicks = 1, KeyModifiers keys = KeyModifiers.None, bool right = false)
    {
        Point At(Point p) => page.TranslatePoint(new Point(p.X * page.Scale, p.Y * page.Scale), this)!.Value;
        RawInputModifiers button = right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton;
        var down = new PointerPointProperties(button, right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed);
        ulong time = (ulong)Environment.TickCount64;
        void Move(Point p, bool pressed) => page.RaiseEvent(new PointerEventArgs(PointerMovedEvent, page, _testPointer, this, At(p), time += 10,
            pressed ? new PointerPointProperties(button, PointerUpdateKind.Other) : PointerPointProperties.None, keys));
        Move(path[0], false);
        page.RaiseEvent(new PointerPressedEventArgs(page, _testPointer, this, At(path[0]), time += 10, down, keys, clicks));
        await Settle(60);
        for (int i = 1; i < path.Count; i++)
        {
            // Entre dos puntos, varios pasos, como una mano de verdad.
            for (int k = 1; k <= 6; k++) Move(path[i - 1] + (path[i] - path[i - 1]) * (k / 6.0), true);
            await Settle(20);
        }
        if (!right) page.RaiseEvent(new PointerReleasedEventArgs(page, _testPointer, this, At(path[^1]), time + 10,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), keys, MouseButton.Left));
        await Settle(900);
    }

    private static Point ParsePoint(string text)
    {
        double[] v = text.Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        return new Point(v[0], v[1]);
    }

    private void LogItems(Action<string> log)
    {
        log($"  {_items.Count} objetos · elegido: {(_picked?.Overlay?.Label ?? (_picked?.Image is not null ? "imagen de la página" : "nada"))} · {_status.Text}");
        foreach (OverlayItem i in _items)
        {
            Rect r = _pages[i.PageIndex].FromUser(i.Bounds);
            double k = _pages[i.PageIndex].Scale;
            log(string.Create(CultureInfo.InvariantCulture, $"    pág {i.PageIndex + 1} {i.Label} ({i.Subtype}) en {r.X / k:0.0},{r.Y / k:0.0} de {r.Width / k:0.0}×{r.Height / k:0.0}{(i.Contents.Length > 0 ? $" «{i.Contents.Replace("\n", "|")}»" : "")}"));
        }
    }

    private async Task<bool> RunObjectCommandAsync(string command, string arg, Action<string> log)
    {
        string[] words = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (command)
        {
            case "mouse" or "shiftmouse" or "dblclick" or "rightclick":
                // mouse <pág> x,y [x,y …]: un punto es un clic; varios, un arrastre
                await MouseAsync(_pages[int.Parse(words[0]) - 1], words.Skip(1).Select(ParsePoint).ToList(), command == "dblclick" ? 2 : 1,
                    command == "shiftmouse" ? KeyModifiers.Shift : KeyModifiers.None, command == "rightclick");
                log($"  {_status.Text}");
                return true;
            case "place":
            {
                var kind = Enum.Parse<OverlayKind>(words[0]);
                await PlaceAsync(kind, words.Length > 1 ? _prefs.Default(kind) with { Text = arg[(words[0].Length + 1)..] } : null);
                await Settle(200);
                return true;
            }
            case "date": await AddDateAsync(); await Settle(200); return true;
            case "image": await AddImageAsync(arg); await Settle(200); log($"  {_status.Text}"); return true;
            case "type":
                if (_textEditor is null) { log("  FALLO no hay cuadro de texto abierto"); return true; }
                _textEditor.Box.Text = arg;
                await Settle(200);
                return true;
            case "apply":
                bool ok = await CommitAllAsync();
                await Settle(900);
                log($"  aplicado={ok}: {_status.Text}");
                return true;
            case "items": LogItems(log); return true;
            case "expect":
                // expect <texto>: el estado tiene que contenerlo. Con la máquina cargada, un cambio puede tardar unos segundos.
                bool Says() => (_status.Text ?? "").Contains(arg, StringComparison.OrdinalIgnoreCase);
                int waited = 0;
                for (; !Says() && waited < 20000; waited += 200) await Settle(200);
                if (waited > 0) log($"  tras esperar {waited} ms: {_status.Text}");
                if (!Says()) log($"  FALLO se esperaba «{arg}» y el estado dice «{_status.Text}»");
                return true;
            case "style":
            {
                // style color=#RRGGBB;fondo=#RRGGBB;grosor=3;opacidad=50;tamaño=20;familia=…;negrita;texto=…  (sobre lo elegido)
                if (_picked?.Overlay is not { Spec: { } spec } item) { log("  FALLO no hay nada elegido"); return true; }
                foreach (string part in arg.Split(';'))
                {
                    string[] kv = part.Split('=', 2);
                    double Num() => double.Parse(kv[1], CultureInfo.InvariantCulture);
                    spec = kv[0] switch
                    {
                        "color" => spec with { Color = kv[1] }, "fondo" => spec with { Fill = kv[1] }, "grosor" => spec with { Stroke = Num() },
                        "opacidad" => spec with { Opacity = Num() / 100 }, "tamaño" => spec with { Size = Num() }, "familia" => spec with { Family = kv[1] },
                        "negrita" => spec with { Bold = true }, "subrayado" => spec with { Underlined = true }, "texto" => spec with { Text = kv[1] },
                        _ => throw new ArgumentException(kv[0])
                    };
                }
                await RestyleAsync(_picked.Page, item, spec);
                await Settle(900);
                log($"  {_status.Text}");
                return true;
            }
            case "key":
            {
                bool ctrl = arg.StartsWith("Ctrl+"), shift = arg.StartsWith("Shift+");
                Key key = Enum.Parse<Key>(arg[(arg.IndexOf('+') + 1)..]);
                RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = ctrl ? KeyModifiers.Control : shift ? KeyModifiers.Shift : KeyModifiers.None, Source = this });
                await Settle(1200);
                log($"  {_status.Text}");
                return true;
            }
            case "fix": await FixPickedAsync(); await Settle(900); log($"  {_status.Text}"); return true;
            case "markup": await PlaceAsync(Enum.Parse<OverlayKind>(arg)); await Settle(900); log($"  {_status.Text}"); return true;
            case "seltext": log($"  seleccionado: «{SelectedText().Replace("\n", "|")}»"); return true;
            case "find":
                ShowSearch();
                _searchBox.Text = arg;
                await Settle(200);
                await SearchAsync();
                await Settle(600);
                log($"  buscar «{arg}»: {_searchCount.Text} · páginas {string.Join(",", _hits.Select(h => h.Page + 1).Distinct())}");
                return true;
            case "nexthit": StepHit(1); await Settle(400); log($"  {_searchCount.Text}"); return true;
            case "signature":
            {
                // signature draw | signature type <nombre> | signature photo <fichero>
                SavedSignature saved;
                var blank = new OverlaySpec { Kind = OverlayKind.Signature, Color = "#14306E", Stroke = 2 };
                if (words[0] == "type") { var outline = Pictures.TextOutline(arg[5..], Pictures.HandwritingFonts(_editorReady.Result.Fonts.Families)[0])!.Value; saved = SaveSignature(blank with { Path = outline.Path }, outline.Aspect, null); }
                else if (words[0] == "photo")
                {
                    using var photo = Pictures.Load(arg[6..]);
                    using var ink = Pictures.InkOnly(photo);
                    if (ink is null) { log("  FALLO no se distingue la firma"); return true; }
                    log($"  foto de {photo.Width}×{photo.Height} → firma de {ink.Width}×{ink.Height}");
                    saved = SaveSignature(blank, ink.Width / (double)ink.Height, ink);
                }
                else { var drawn = TestSignature().Result()!.Value; saved = SaveSignature(blank with { Strokes = drawn.Strokes }, drawn.Aspect, null); }
                await PlaceSignatureAsync(saved);
                await Settle(200);
                return true;
            }
            case "cert":
            {
                // cert <p12>|<contraseña>|<motivo>|<destino>|<sello: sí/no>[|<casilla>[|<qué se permite: 0-3>]]
                string[] v = arg.Split('|');
                _signTo = v[3];
                var request = new SealRequest(SigningService.FromFile(v[0], v[1]), new SignRequest(v[2], "Madrid")
                {
                    Field = v.Length > 5 && v[5].Length > 0 ? FormService.Read(_session!.Bytes).First(f => f.Name == v[5]) : null, After = v.Length > 6 ? (AfterSigning)int.Parse(v[6]) : AfterSigning.Anything
                }, _prefs.Signatures.FirstOrDefault());
                if (request.How.Field is { } box) { await SignToFileAsync(request, SealOn(box), _signTo); await Settle(1500); log($"  {_status.Text}"); return true; }
                if (v[4] == "no") { await SignToFileAsync(request, null, _signTo); await Settle(1500); log($"  {_status.Text}"); return true; }
                await PlaceAsync(OverlayKind.Seal);
                _seal = request;
                return true;
            }
            case "check":
                foreach (SignatureReport r in SigningService.Check(_session!.Bytes)) log($"  firma de {r.Name}, emitida por {r.Issuer}, {r.When:dd/MM/yyyy}: {r.Summary}{(r.Intact ? "" : " FALLO ")}{r.Error}");
                return true;
            case "update":
                // update <respuesta de GitHub.json> [<instalador>]: como «Buscar actualizaciones», con esa respuesta y ese fichero en vez de internet.
                Updates.Source = (address, _) => Task.FromResult<Stream>(File.OpenRead(address.EndsWith(".exe", StringComparison.Ordinal) ? words[1] : words[0]));
                await CheckUpdatesAsync(asked: true);
                await Settle(400);
                log($"  {_status.Text} · franja: {UpdateBarText()}");
                return true;
            case "fail":
                // fail <mensaje>: un fallo que nadie esperaba, como si lo diera un botón.
                Avalonia.Threading.Dispatcher.UIThread.Post(() => throw new InvalidOperationException(arg, new IOException(arg)));
                await Settle(600);
                log($"  {_status.Text} · franja: {UpdateBarText()}");
                return true;
            case "dialogpress":
            {
                // dialogpress <botón>: pulsa ese botón del diálogo abierto. Si abre una dirección, la dice.
                if (Dialogs.Current is not { } asked) { log("  FALLO no hay diálogo"); return true; }
                Button? wanted = asked.Window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => (string?)b.Content == arg);
                if (wanted is null) { log($"  FALLO el diálogo no tiene «{arg}»"); return true; }
                _launched = "";
                wanted.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Settle(600);
                log($"  {_status.Text} · {_launched.Length} letras: {Uri.UnescapeDataString(_launched).Replace("\r\n", " ⏎ ").Replace("\n", " ⏎ ")}");
                return true;
            }
            case "updatebar":
            {
                // updatebar <botón>: pulsa un botón de la franja de versión nueva y dice qué pone después.
                Button? button = (_updateBar.Child as DockPanel)?.Children.OfType<StackPanel>().First().Children.OfType<Button>().FirstOrDefault(b => (string?)b.Content == arg);
                if (button is null || !_updateBar.IsVisible) { log($"  FALLO la franja no tiene «{arg}»: {UpdateBarText()}"); return true; }
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Settle(1500);
                log($"  {_status.Text} · franja: {UpdateBarText()}");
                return true;
            }
            case "openpw":
                LoadFile(arg.Split('|')[0], arg.Split('|')[1]);
                await Settle(1200);
                log($"  {_status.Text}");
                return true;
            case "props":
                foreach (var (name, value) in DocumentProperties(_session!)) log($"    {name}: {value}");
                return true;
            case "dialog":
                // Abre un diálogo sin esperar a que se cierre: después, dialogshot, dialogok o dialogcancel.
                _ = arg switch
                {
                    "signature" => AskSignatureAsync(), "cert" => SignWithCertificateAsync(), "signatures" => CheckSignaturesAsync(), "stamp" => AddStampAsync(), "report" => ShowReportAsync(), "props" => ShowPropertiesAsync(),
                    "print" => AskPrintAsync(_session!, ["Impresora de prueba", "Otra impresora"], "Impresora de prueba"),
                    "printpage" => AskPrintAsync(_session!, ["Impresora de prueba"], "Impresora de prueba", CurrentPage()),
                    "printview" => AskPrintAsync(_session!, ["Impresora de prueba"], "Impresora de prueba", CurrentPage(), VisiblePart(_pages[CurrentPage()])),
                    _ => (Task)Task.CompletedTask
                };
                for (int i = 0; i < 40 && (i < 4 || Dialogs.Current is null); i++) await Settle(225);
                if (Dialogs.Current is null) log("  FALLO no se abrió el diálogo");
                if (arg == "signature" && _signatureDialog is { } d) { foreach (var stroke in TestStrokes()) d.Pad.Add(stroke); d.Name.Text = "Prueba de Firma"; await Settle(200); }
                return true;
            case "menubar":
            {
                // menubar <Archivo> [> <Nuevo>]: despliega un menú de la barra, para verlo. Sin nada, los cierra.
                Menu bar = this.GetVisualDescendants().OfType<Menu>().First();
                if (arg.Length == 0) { bar.Close(); await Settle(300); return true; }
                ItemsControl level = bar;
                foreach (string name in arg.Split(" > "))
                {
                    if (level.Items.OfType<MenuItem>().FirstOrDefault(i => (i.Header as string)?.Replace("_", "") == name) is not { } next) { log($"  FALLO no hay menú «{name}»"); return true; }
                    next.IsSubMenuOpen = true;
                    level = next;
                    await Settle(300);
                }
                log($"    {string.Join(" | ", level.Items.OfType<MenuItem>().Select(i => ((i.Header as string) ?? "").Replace("_", "") + (i.IsEnabled ? "" : " (desactivado)")))}");
                return true;
            }
            case "menu":
            {
                // menu <texto> [> <texto del submenú>]: pulsa un elemento del último menú abierto. menu ? los enseña.
                if (_openMenu is not { } opened) { log("  FALLO no hay ningún menú abierto"); return true; }
                static string Name(MenuItem i) => i.Header as string ?? "";
                if (arg == "?")
                {
                    foreach (object? o in opened.Items)
                        log(o is MenuItem i ? $"    {Name(i)}{(i.IsEnabled ? "" : " (desactivado)")}{(i.Items.Count > 0 ? " > " + string.Join(" / ", i.Items.OfType<MenuItem>().Select(Name)) : "")}" : "    ———");
                    return true;
                }
                IEnumerable<MenuItem> level = opened.Items.OfType<MenuItem>();
                MenuItem? found = null;
                foreach (string step in arg.Split(" > "))
                {
                    found = level.FirstOrDefault(i => Name(i).TrimEnd('…') == step) ?? level.FirstOrDefault(i => Name(i).StartsWith(step, StringComparison.OrdinalIgnoreCase));
                    if (found is null) break;
                    level = found.Items.OfType<MenuItem>();
                }
                if (found is null || !found.IsEnabled) { log($"  FALLO el menú no tiene «{arg}»{(found is null ? "" : " activado")}"); return true; }
                opened.Close();
                found.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Settle(1500);
                log($"  {_status.Text}");
                return true;
            }
            case "outlines":
                // outlines sí|no: la casilla «Mostrar los recuadros» del panel
                var check = this.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault(c => c.Content as string == "Mostrar los recuadros");
                if (check is null) { log("  FALLO no está la casilla «Mostrar los recuadros»"); return true; }
                check.IsChecked = arg == "sí";
                await Settle(300);
                log($"  recuadros: {PageView.Outlines} · menú: {_outlinesItem?.IsChecked} · guardado: {Preferences.Load().ShowOutlines}");
                return true;
            case "hover":
                _pages[int.Parse(words[0]) - 1].Blocks ??= _session!.GetBlocks(int.Parse(words[0]) - 1);
                UpdateHover(_pages[int.Parse(words[0]) - 1], ParsePoint(words[1]) * _pages[int.Parse(words[0]) - 1].Scale);
                await Settle(200);
                log($"  bajo el ratón: «{_pages[int.Parse(words[0]) - 1].Hover?.Text}»");
                return true;
            case "istool":
                if (_tool.ToString() != arg) log($"  FALLO la herramienta es {_tool} y se esperaba {arg}");
                return true;
            case "presstool":
                // presstool <herramienta>: pulsa su botón de la barra
                _toolButtons[Enum.Parse<Tool>(arg)].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Settle(500);
                log($"  herramienta: {_tool}");
                return true;
            case "textos":
                // textos <página>: cada recuadro, dónde está y cuántos textos tiene encima
                foreach (var b in _session!.GetBlocks(int.Parse(arg) - 1))
                    log($"    {b.Bounds.Left:0},{b.Bounds.Bottom:0}-{b.Bounds.Right:0} «{b.Text.Replace("\n", "|")}»{(b.Over.Count > 0 ? $" con «{string.Join("», «", b.Over.Select(r => r.Text))}» encima" : "")}");
                return true;
            case "unload":
                // unload <página>: como justo después de un cambio, con los recuadros aún sin leer
                _pages[int.Parse(arg) - 1].Blocks = null;
                _pages[int.Parse(arg) - 1].Images = [];
                _pages[int.Parse(arg) - 1].ImagesLoaded = false;
                return true;
            case "rightclicktext":
            {
                // rightclicktext <página> <trozo de texto>: botón derecho sobre ese recuadro
                int at = int.Parse(words[0]) - 1;
                string needle = arg[(words[0].Length + 1)..];
                var block = _session!.GetBlocks(at).FirstOrDefault(b => b.Text.Contains(needle, StringComparison.Ordinal));
                if (block is null) { log($"  FALLO no hay ningún texto con «{needle}»"); return true; }
                _pages[at].Blocks ??= _session.GetBlocks(at);
                Rect box = _pages[at].ToRect(block.Bounds);
                await MouseAsync(_pages[at], [box.Center / _pages[at].Scale], right: true);
                return true;
            }
            case "rightclickimage":
            {
                // rightclickimage <página> <cuál>: botón derecho sobre esa imagen
                int at = int.Parse(words[0]) - 1;
                var images = _session!.GetImages(at);
                if (images.Count < int.Parse(words[1])) { log($"  FALLO la página solo tiene {images.Count} imágenes"); return true; }
                _pages[at].Images = images;
                await MouseAsync(_pages[at], [_pages[at].ToRect(images[int.Parse(words[1]) - 1].Bounds).Center / _pages[at].Scale], right: true);
                return true;
            }
            case "pagemenu":
                // pagemenu <página>: el menú de su miniatura.
                OpenMenu(_thumbs.Children[int.Parse(arg) - 1], null, () => int.Parse(arg) - 1);
                await Settle(700);
                return true;
            case "target": _testTarget = arg; return true;
            case "fonts":
                // fonts [búsqueda]: abre el selector y enseña lo que sale, con lo que dice de cada una.
                if (_fontPicker is null) { log("  FALLO no hay selector de fuentes"); return true; }
                _fontPicker.OpenWith(arg);
                await Settle(700);
                log("  " + string.Join(" · ", _fontPicker.Listed.Take(14).Select(r => r.Header ? $"[{r.Name}]" : r.Name + (r.Tag.Length > 0 ? $" ({r.Tag})" : ""))) + $" … {_fontPicker.Listed.Count(r => !r.Header)}");
                return true;
            case "fontkey": _fontPicker!.Press(Enum.Parse<Key>(arg)); await Settle(400); log($"  el cuadro se ve en {_editorBox?.FontFamily.Name} {_editorBox?.FontWeight}; elegida: {_format.Family ?? "la que tiene"}"); return true;
            case "fontfile": _fontPicker!.Import(arg, this); await Settle(600); log($"  elegida: {_format.Family ?? "la que tiene"}"); return true;
            case "restore":
                if (!_restore.IsEnabled) log("  FALLO el botón Restaurar está desactivado");
                else { _restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(2500); log($"  {_status.Text}"); }
                return true;
            case "canrestore": log($"  Restaurar {(_restore.IsEnabled ? "activado" : "desactivado")} · {ToolTip.GetTip(_restore)}"); if (arg.Length > 0 && _restore.IsEnabled != (arg == "sí")) log($"  FALLO se esperaba {arg}"); return true;
            case "same":
            {
                // same <página> <fichero.pdf>: la página se ve igual que la del fichero.
                using var other = CalioPdf.Core.Rendering.PdfiumDocument.Open(File.ReadAllBytes(words[1]));
                double off = CalioPdf.Core.Pdf.PageCheck.Compare(other, _session!.Render, int.Parse(words[0]) - 1, []).OutsideRatio;
                log(off < 1e-6 ? "  igual que el original" : $"  FALLO cambia un {off:P3} de la página");
                return true;
            }
            case "clipboard":
            {
                // clipboard imagen|pdf: lo que hay de verdad en el portapapeles.
                if (arg == "imagen")
                {
                    using Bitmap? image = await Clipboard!.TryGetBitmapAsync();
                    log(image is null ? "  FALLO no hay ninguna imagen copiada" : $"  imagen copiada: {image.PixelSize.Width}×{image.PixelSize.Height}");
                    return true;
                }
                var copied = await CopiedPdfsAsync();
                if (copied.Count == 0) { log("  FALLO no hay ningún PDF copiado"); return true; }
                using (var pdf = CalioPdf.Core.Rendering.PdfiumDocument.Open(File.ReadAllBytes(copied[0]))) log($"  PDF copiado: {Path.GetFileName(copied[0])}, {pdf.PageCount} pág");
                return true;
            }
            case "pages":
            {
                // pages <n>: comprueba cuántas hay y enseña tamaño, giro y principio del texto de cada una.
                if (_session!.PageCount != int.Parse(arg)) log($"  FALLO hay {_session.PageCount} páginas y se esperaban {arg}");
                log($"  se ve la {CurrentPage() + 1} al {_zoom * 100:0} % · casilla «{_pageBox.Text}» {_pageCount.Text}");
                for (int i = 0; i < Math.Min(12, _session.PageCount); i++)
                {
                    var g = _session.Render.GetGeometry(i);
                    var t = _session.Render.GetText(i);
                    log(string.Create(CultureInfo.InvariantCulture, $"    {i + 1}: {g.Displayed.Width:0}×{g.Displayed.Height:0} giro {g.Rotation * 90} «{(t.Letters.Count == 0 ? "" : t.Copy(0, Math.Min(30, t.Letters.Count - 1)).Replace("\n", " "))}»"));
                }
                return true;
            }
            case "columns": ShowColumns(int.Parse(arg)); await Settle(1200); return true;
            case "fitpage": FitTo(wholePage: true); await Settle(1200); return true;
            case "fullscreen": ToggleFullScreen(); await Settle(1500); log($"  {WindowState}, al {_zoom * 100:0} %, página {CurrentPage() + 1}"); return true;
            case "gopage": FocusPageBox(); _pageBox.Text = arg; _pageBox.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter }); await Settle(900); log($"  página {CurrentPage() + 1}"); return true;
            case "paint":
            {
                // paint <página> <fichero.png> [vista]: lo que saldría por la impresora con el trabajo de esa página.
                int page = int.Parse(words[0]) - 1;
                var job = new PrintJob("", 1, [page], PrintSize.Fit, 1, 150, PrintSides.One, false, true, words.Length > 2 ? VisiblePart(_pages[page]) : null);
                var painted = job.Paint(_session!.Render, page, 150 / 72.0);
                File.WriteAllBytes(words[1], Pictures.Encode(painted, false, 90, 150));
                log(string.Create(CultureInfo.InvariantCulture, $"  {painted.Width}×{painted.Height} px, zona {(job.View is { } v ? $"{v.X:0},{v.Y:0} de {v.Width:0}×{v.Height:0} pt" : "entera")}"));
                return true;
            }
            case "tab": if (_signatureDialog is { } sd) sd.Tabs.SelectedIndex = int.Parse(arg); await Settle(400); return true;
            case "dialogshot":
                if (Dialogs.Current is not { } open) { log("  FALLO no hay diálogo"); return true; }
                using (var bitmap = new RenderTargetBitmap(new PixelSize((int)open.Window.Bounds.Width, (int)open.Window.Bounds.Height), new Vector(96, 96)))
                {
                    bitmap.Render(open.Window);
                    bitmap.Save(arg);
                }
                log($"  captura: {arg}");
                return true;
            case "dialogok": Dialogs.Current?.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(900); log($"  {_status.Text}"); return true;
            case "dialogcancel": Dialogs.Current?.Window.Close(); await Settle(400); return true;
            default: return false;
        }
    }

    private static IEnumerable<List<Point>> TestStrokes()
    {
        yield return [.. Enumerable.Range(0, 60).Select(i => new Point(60 + i * 5, 110 + Math.Sin(i / 4.0) * 45 * (1 - i / 80.0)))];
        yield return [new(70, 150), new(200, 142), new(370, 152)];
    }

    private static SignaturePad TestSignature()
    {
        var pad = new SignaturePad();
        foreach (var stroke in TestStrokes()) pad.Add(stroke);
        return pad;
    }
}

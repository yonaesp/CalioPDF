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

    private async Task MouseAsync(PageView page, IReadOnlyList<Point> path, int clicks = 1, KeyModifiers keys = KeyModifiers.None, bool right = false, Action? middle = null)
    {
        keys = Keyboard.Swap(keys);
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
        if (middle is not null) { middle(); await Settle(60); Move(path[^1] + new Point(3, 3), true); }
        if (!right) page.RaiseEvent(new PointerReleasedEventArgs(page, _testPointer, this, At(path[^1]), time + 10,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), keys, MouseButton.Left));
        await Settle(900);
        // La primera vez, con la máquina cargada, un cambio tarda más de un segundo.
        for (int i = 0; i < 100 && _editGate.CurrentCount == 0; i++) await Settle(i < 99 ? 100 : 0);
        await Settle(100);
    }

    /// <summary>wheelpan &lt;pág|otro&gt; x,y x,y…: arrastra con la rueda pulsada, y mira que la página se haya movido lo mismo. wheelturn &lt;pág&gt; x,y &lt;pasos&gt; [Ctrl|Shift]:
    /// gira la rueda; con Ctrl, mira que lo que había bajo el puntero siga debajo; con Shift, que se haya movido a los lados.</summary>
    private async Task WheelAsync(bool pan, PageView page, string[] words, Action<string> log)
    {
        // Los puntos de la ventana se fijan al empezar: la página se mueve, el ratón no la sigue.
        Point origin = page.TranslatePoint(default, this)!.Value;
        double scale = page.Scale;
        Point At(string p) => origin + ParsePoint(p) * scale;
        ScrollViewer scroll = page.FindAncestorOfType<ScrollViewer>()!;
        Vector before = scroll.Offset;
        ulong time = (ulong)Environment.TickCount64;
        if (pan)
        {
            var held = new PointerPointProperties(RawInputModifiers.MiddleMouseButton, PointerUpdateKind.MiddleButtonPressed);
            page.RaiseEvent(new PointerPressedEventArgs(page, _testPointer, this, At(words[0]), time, held, KeyModifiers.None));
            foreach (string to in words[1..])
            {
                page.RaiseEvent(new PointerEventArgs(PointerMovedEvent, page, _testPointer, this, At(to), time += 10, new PointerPointProperties(RawInputModifiers.MiddleMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
                await Settle(40);
            }
            page.RaiseEvent(new PointerReleasedEventArgs(page, _testPointer, this, At(words[^1]), time + 10, new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.MiddleButtonReleased), KeyModifiers.None, MouseButton.Middle));
            // Ya soltada, el ratón no arrastra nada.
            page.RaiseEvent(new PointerEventArgs(PointerMovedEvent, page, _testPointer, this, At(words[0]), time + 20, PointerPointProperties.None, KeyModifiers.None));
            await Settle(100);
            Vector moved = scroll.Offset - before, wanted = At(words[0]) - At(words[^1]);
            log($"  {(Math.Abs(moved.X - wanted.X) < 1 && Math.Abs(moved.Y - wanted.Y) < 1 && _testPointer.Captured is null ? "bien" : "FALLO")}, se ha movido {moved.X:0},{moved.Y:0} y el ratón {wanted.X:0},{wanted.Y:0}");
            return;
        }
        KeyModifiers keys = words.Length > 2 ? Enum.Parse<KeyModifiers>(words[2] == "Ctrl" ? "Control" : words[2]) : KeyModifiers.None;
        page.RaiseEvent(new PointerWheelEventArgs(page, _testPointer, this, At(words[0]), time, PointerPointProperties.None, Keyboard.Swap(keys), new Vector(0, double.Parse(words[1], CultureInfo.InvariantCulture))));
        await Settle(500);
        if (keys == KeyModifiers.Control)
        {
            Point now = page.TranslatePoint(ParsePoint(words[0]) * page.Scale, this)!.Value;
            log($"  {(page.Scale != scale && Point.Distance(now, At(words[0])) < 1.5 ? "bien" : "FALLO")}, de {scale:0.00} a {page.Scale:0.00}, y lo de debajo del puntero se ha ido {Point.Distance(now, At(words[0])):0.0}");
        }
        else
        {
            Vector moved = scroll.Offset - before;
            log($"  {((keys == KeyModifiers.Shift ? moved.X != 0 && moved.Y == 0 : moved.X == 0 && moved.Y != 0) ? "bien" : "FALLO")}, se ha movido {moved.X:0},{moved.Y:0}");
        }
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

    private async Task OneAsync(string order, string rest, Action<string> log) { if (!await RunObjectCommandAsync(order, rest, log)) await RunToolCommandAsync(order, rest, log); }

    private async Task<bool> RunObjectCommandAsync(string command, string arg, Action<string> log)
    {
        string[] words = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (command)
        {
            case "mouse" or "shiftmouse" or "ctrlmouse" or "altmouse" or "dblclick" or "rightclick":
                // mouse <pág> x,y [x,y …]: un punto es un clic; varios, un arrastre
                await MouseAsync(_pages[int.Parse(words[0]) - 1], words.Skip(1).Select(ParsePoint).ToList(), command == "dblclick" ? 2 : 1,
                    command == "shiftmouse" ? KeyModifiers.Shift : command == "ctrlmouse" ? KeyModifiers.Control : command == "altmouse" ? KeyModifiers.Alt : KeyModifiers.None, command == "rightclick");
                log($"  {_status.Text}");
                return true;
            case "realpan":
            {
                // realpan <pág> x,y x,y: lo mismo que wheelpan, con el ratón del sistema (xdotool). Solo en Linux.
                if (!OperatingSystem.IsLinux()) return true;
                PageView on = _pages[int.Parse(words[0]) - 1];
                PixelPoint[] to = [.. words[1..].Select(w => on.PointToScreen(ParsePoint(w) * on.Scale))];
                Vector was = _scroll.Offset;
                string Go(PixelPoint p) => $"mousemove {p.X} {p.Y} sleep 0.1 ";
                PixelPoint half = new((to[0].X + to[1].X) / 2, (to[0].Y + to[1].Y) / 2);
                using (var mouse = System.Diagnostics.Process.Start("xdotool", Go(to[0]) + "mousedown 2 sleep 0.1 " + Go(half) + Go(to[1]) + "mouseup 2 sleep 0.1 " + Go(to[0]))) await mouse.WaitForExitAsync();
                await Settle(500);
                Vector went = (_scroll.Offset - was) * RenderScaling;
                log($"  {(Math.Abs(went.X - (to[0].X - to[1].X)) < 2 && Math.Abs(went.Y - (to[0].Y - to[1].Y)) < 2 ? "bien" : "FALLO")}, con el ratón de verdad: {went.X:0},{went.Y:0} píxeles, y el ratón {to[0].X - to[1].X},{to[0].Y - to[1].Y}");
                return true;
            }
            case "wheelpan" or "wheelturn":
                await WheelAsync(command == "wheelpan", words[0] == "otro" ? _second!.PageAt(0) : _pages[int.Parse(words[0]) - 1], words[1..], log);
                return true;
            case "dragkey":
            {
                // dragkey <tecla> <pág> x,y x,y…: arrastra y, antes de soltar, pulsa esa tecla
                KeyModifiers with = words[0].StartsWith("Ctrl+", StringComparison.Ordinal) ? KeyModifiers.Control : KeyModifiers.None;
                await MouseAsync(_pages[int.Parse(words[1]) - 1], words.Skip(2).Select(ParsePoint).ToList(), middle: () =>
                    RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Enum.Parse<Key>(words[0].Split('+')[^1]), KeyModifiers = Keyboard.Swap(with), Source = this }));
                log($"  {_status.Text}");
                return true;
            }
            case "start":
                // start <orden>: la echa a andar sin esperar a que acabe; para las que se quedan en una pregunta
                _ = OneAsync(arg.Split(' ')[0], arg.Contains(' ') ? arg[(arg.IndexOf(' ') + 1)..] : "", log);
                await Settle(1500);
                return true;
            case "burst":
            {
                // burst <orden> | <orden> | …: todas seguidas, sin esperar a que acabe la de antes, como quien va deprisa
                var running = new List<Task>();
                foreach (string one in arg.Split(" | "))
                {
                    int space = one.IndexOf(' ');
                    if (one == "undo") Undo(); else if (one == "redo") Redo();
                    else running.Add(OneAsync(space < 0 ? one : one[..space], space < 0 ? "" : one[(space + 1)..], log));
                }
                await Task.WhenAll(running);
                for (int i = 0; i < 100 && _editGate.CurrentCount == 0; i++) await Settle(100);
                await Settle(600);
                return true;
            }
            case "opentab": OpenTab(Core.Documents.DocumentSession.Open(arg), keep: true); await Settle(900); return true;
            case "doc": await SwitchTabAsync(_tabs[int.Parse(arg) - 1]); await Settle(700); return true;
            case "reopen":
                // reopen on | off | close (apunta lo abierto y lo cierra todo) | start (como al arrancar) | add <pdf> (como si hubiera estado abierto)
                if (arg is "on" or "off") { _prefs.Reopen = arg == "on"; RememberOpen(); }
                else if (arg.StartsWith("add ")) _prefs.LeftOpen.Add(new(arg[4..], 0, false));
                else if (arg == "close") { RememberOpen(); CloseAllTabs(); }
                else if (arg == "crash") _prefs.Reopening = true;
                else { await ReopenAsync(); await Settle(900); log($"  {_tabs.Count} pestañas · delante {_session?.DisplayName}, página {CurrentPage() + 1} · {_status.Text}"); }
                log($"  apuntados: {string.Join(" | ", _prefs.LeftOpen.Select(o => $"{Path.GetFileName(o.Path)}→{o.Page + 1}{(o.Front ? " (delante)" : "")}"))}");
                return true;
            case "asks":
            {
                // asks <texto>: lo dice el diálogo que está abierto. asks no: <texto>: no lo dice.
                string said = Dialogs.Current is { } shown ? string.Join(" ", Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(shown.Window).OfType<TextBlock>().Select(t => t.Text)) : "(ninguno)";
                if (arg.StartsWith("no: ")) { log(Dialogs.Current is not null && !said.Contains(arg[4..], StringComparison.OrdinalIgnoreCase) ? $"  bien, el diálogo no dice «{arg[4..]}»" : $"  FALLO el diálogo dice: {said}"); return true; }
                log(said.Contains(arg, StringComparison.OrdinalIgnoreCase) ? $"  bien, el diálogo dice «{arg}»" : $"  FALLO el diálogo dice: {said}");
                return true;
            }
            case "second":
            {
                // second <n> (la pestaña n, al lado) | mismo | no | clic <x,y> | sel <x,y> <x,y> | a <posición> | junto <sí|no> | (nada: dice cómo están)
                string[] w = arg.Split(' ');
                if (arg == "no") { DropSecond(); ArrangeHalves(); }
                else if (arg == "mismo") ShowSecond(_tab!, MainPosition);
                else if (w[0] == "abre") await OpenSecondAsync(w[1]);
                else if (w[0] == "junto") _second!.Linked = w[1] == "sí";
                else if (w[0] == "a") _second!.Position = double.Parse(w[1], System.Globalization.CultureInfo.InvariantCulture);
                else if (w[0] is "clic" or "sel") await MouseAsync(_second!.PageAt(0), w.Skip(1).Select(ParsePoint).ToList(), 1, KeyModifiers.None, false);
                else if (arg.Length > 0) ShowSecond(_tabs[int.Parse(arg) - 1], 0);
                await Settle(900);
                log(_second is null ? $"  uno solo: {_session?.DisplayName}" : $"  {(_secondOnLeft ? "derecha" : "izquierda")}, se edita {_session?.DisplayName} por {MainPosition:0.00} · al lado {_second.Session.DisplayName} por {_second.Position:0.00}{(_second.Linked ? ", unidos" : "")} · seleccionado «{_second.Selected()}»");
                return true;
            }
            case "topos": MainPosition = double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture); await Settle(500); return true;
            case "keeptabs": _keepTabs = true; return true;
            case "arrive":
                // arrive <pdf>: llega un documento recién hecho (escáner, conversión…), sin esperar a que le hagan sitio
                _ = ShowNewAsync(Core.Documents.DocumentSession.Unsaved(await System.IO.File.ReadAllBytesAsync(arg), Path.GetFileName(arg)));
                await Settle(600);
                return true;
            case "closeasking": _ = CloseTabAsync(_tab!); await Settle(900); return true;
            case "docis": log(_session?.DisplayName == arg ? $"  bien, delante está {arg}" : $"  FALLO delante está {_session?.DisplayName}, y se esperaba {arg}"); return true;
            case "noframe": log(_pages.All(p => p.Frame is null) ? "  bien, no queda ningún marco" : "  FALLO queda un marco a medias"); return true;
            case "docs": log(_tabs.Count == int.Parse(arg) ? $"  bien, {arg} documentos" : $"  FALLO {_tabs.Count} documentos, y se esperaban {arg}"); return true;
            case "closewindow": Close(); await Settle(900); return true;
            case "boldtext":
                if (_textEditor is not { } written) { log("  FALLO no hay cuadro de texto abierto"); return true; }
                SetOverlayTextStyle(written.Spec with { Bold = !written.Spec.Bold });
                await Settle(200);
                log(_textEditor?.Box.IsFocused == true ? "  bien, se sigue escribiendo en el cuadro" : "  FALLO el cuadro ha perdido el foco");
                return true;
            case "written": log(_textEditor?.Box.Text == arg ? $"  bien, escrito «{arg}»" : $"  FALLO en el cuadro pone «{_textEditor?.Box.Text}», y se esperaba «{arg}»"); return true;
            case "itemis":
            {
                // itemis <puesto> x,y <ancho>x<alto>: dónde está ese añadido, en puntos desde arriba; «itemis <cuántos>», cuántos hay
                if (words.Length == 1) { log(_items.Count == int.Parse(arg) ? $"  bien, {arg} añadidos" : $"  FALLO {_items.Count} añadidos, y se esperaban {arg}"); return true; }
                OverlayItem? there = _items.ElementAtOrDefault(int.Parse(words[0]));
                if (there is null) { log($"  FALLO solo hay {_items.Count} añadidos"); return true; }
                Rect box = _pages[there.PageIndex].FromUser(there.Bounds);
                double unit = _pages[there.PageIndex].Scale;
                Point size = ParsePoint(words[2].Replace('x', ',')), from = ParsePoint(words[1]);
                bool same = Math.Abs(box.X / unit - from.X) < 2.5 && Math.Abs(box.Y / unit - from.Y) < 2.5 && Math.Abs(box.Width / unit - size.X) < 2.5 && Math.Abs(box.Height / unit - size.Y) < 2.5;
                log(string.Create(CultureInfo.InvariantCulture, $"  {(same ? "bien" : "FALLO")} añadido {words[0]} en {box.X / unit:0.0},{box.Y / unit:0.0} de {box.Width / unit:0.0}x{box.Height / unit:0.0}") + (same ? "" : $", y se esperaba {words[1]} de {words[2]}"));
                return true;
            }
            case "pickframe":
            {
                // Los marcos de lo elegido, contra dónde está cada cosa ahora
                PageView at = _groupPage!;
                var want = PiecesOf(at).Select(x => PieceRect(at, x)).ToList();
                bool fits = at.Picks.Count == want.Count && at.Picks.All(p => want.Any(w => Math.Abs(w.X - p.X) < 4 && Math.Abs(w.Y - p.Y) < 4 && Math.Abs(w.Width - p.Width) < 8));
                log(fits ? $"  bien, {want.Count} marcos en su sitio" : $"  FALLO los marcos no están donde lo elegido: {string.Join(" · ", at.Picks)} y {string.Join(" · ", want)}");
                return true;
            }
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
                // key [Ctrl+][Shift+][Alt+]<tecla>
                string[] parts = arg.Split('+');
                KeyModifiers held = parts[..^1].Aggregate(KeyModifiers.None, (m, k) => m | (k == "Ctrl" ? KeyModifiers.Control : Enum.Parse<KeyModifiers>(k)));
                RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Enum.Parse<Key>(parts[^1]), KeyModifiers = Keyboard.Swap(held), Source = this });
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
                // cert <p12, o «llavero»>|<contraseña>|<motivo>|<destino>|<sello: sí/no>[|<casilla>[|<qué se permite: 0-3>]]
                string[] v = arg.Split('|');
                _signTo = v[3];
                var request = new SealRequest(v[0] == "llavero" ? SigningService.Installed().First(c => c.Name.Contains(v[1])) : SigningService.FromFile(v[0], v[1]), new SignRequest(v[2], "Madrid")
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
                // Contesta con una ventana, que se queda abierta: después, dialogshot, dialogpress o dialogok.
                _ = CheckUpdatesAsync(asked: true);
                for (int i = 0; i < 50 && Dialogs.Current is null; i++) await Settle(200);
                await Settle(200);
                if (Dialogs.Current is not { } reply) { log("  FALLO «Buscar actualizaciones» no contesta con una ventana"); return true; }
                log($"  {_status.Text} · franja: {UpdateBarText()} · ventana: {string.Join(" ", reply.Window.GetVisualDescendants().OfType<TextBlock>().Where(l => l.TemplatedParent is null).Select(l => l.Text)).Replace("\n", " ")} "
                    + string.Concat(reply.Window.GetVisualDescendants().OfType<Button>().Select(b => $"[{b.Content}]")));
                return true;
            case "edition":
                // edition <publicada|propia>: como si esta fuera esa versión.
                _own = arg == "propia";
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
                Button? wanted = asked.Window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content as string == arg || b.Content is TextBlock t && t.Text?.EndsWith(arg, StringComparison.Ordinal) == true);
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
                Button? button = (_updateBar.Child as DockPanel)?.Children.OfType<StackPanel>().First().Children.OfType<Button>().FirstOrDefault(b => b.Content as string == arg || b.Content is TextBlock t && t.Text?.EndsWith(arg, StringComparison.Ordinal) == true);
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
                    "signature" => AskSignatureAsync(), "cert" => SignWithCertificateAsync(), "properties" => ShowPropertiesAsync(), "certs" => SignWithCertificateAsync(many: ["/workspace/bench-out/programa-otono.pdf"]), "signatures" => CheckSignaturesAsync(), "stamp" => AddStampAsync(), "report" => ShowReportAsync(), "props" => ShowPropertiesAsync(),
                    "repeat" => RepeatPickedAsync(), "keep" => KeepPickedAsync(),
                    "print" => AskTestPrint(),
                    "printpage" => AskTestPrint(CurrentPage()),
                    "printview" => AskTestPrint(CurrentPage(), VisiblePart(_pages[CurrentPage()])),
                    _ => (Task)Task.CompletedTask
                };
                for (int i = 0; i < 40 && (i < 4 || Dialogs.Current is null); i++) await Settle(225);
                if (Dialogs.Current is null) log("  FALLO no se abrió el diálogo");
                if (arg == "signature" && _signatureDialog is { } d) { foreach (var stroke in TestStrokes()) d.Pad.Add(stroke); d.Name.Text = "Prueba de Firma"; await Settle(200); }
                return true;
            case "menubar":
            {
                // menubar <Archivo> [> <Nuevo>]: despliega un menú de la barra, para verlo; con un número, ese, en cualquier idioma. Sin nada, los cierra.
                Menu bar = this.GetVisualDescendants().OfType<Menu>().First();
                if (arg.Length == 0) { bar.Close(); await Settle(300); return true; }
                ItemsControl level = bar;
                foreach (string name in arg.Split(" > "))
                {
                    if (level.Items.OfType<MenuItem>().FirstOrDefault(i => (i.Header as string)?.Replace("_", "") == name) is not { } next && (!int.TryParse(name, out int nth) || (next = level.Items.OfType<MenuItem>().ElementAtOrDefault(nth - 1)) is null)) { log($"  FALLO no hay menú «{name}»"); return true; }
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
            case "frameway": _prefs.FrameByDirection = arg == "on"; return true;
            case "pixel":
            {
                // pixel <pág> x,y #RRGGBB: el color que se ve en ese punto (puntos, desde arriba a la izquierda)
                var shown = _session!.Render.Render(int.Parse(words[0]) - 1, 2);
                Point p = ParsePoint(words[1]);
                int o = ((int)(p.Y * 2) * shown.Width + (int)(p.X * 2)) * 4;
                string got = $"#{shown.Bgra[o + 2]:X2}{shown.Bgra[o + 1]:X2}{shown.Bgra[o]:X2}";
                Avalonia.Media.Color a = Avalonia.Media.Color.Parse(got), b = Avalonia.Media.Color.Parse(words[2]);
                bool near = Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 40;
                log(near ? $"  bien, {words[1]} es {got}" : $"  FALLO {words[1]} es {got}, y se esperaba {words[2]}");
                return true;
            }
            case "turn": await TurnPickedAsync(Enum.Parse<Core.Pdf.ImageTurn>(arg)); await Settle(900); log($"  {_status.Text}"); return true;
            case "cropimage": await CropPickedAsync(); await Settle(300); return true;
            case "snapshot": await SnapshotAsync(arg switch { "texto" => SnapshotKind.Text, "tabla" => SnapshotKind.Table, _ => SnapshotKind.Picture }); await Settle(300); return true;
            case "order": await ReorderAsync(arg is "front" or "forward", step: arg is "forward" or "backward"); await Settle(900); log($"  {_status.Text}"); return true;
            case "picks": Pick(_pages[int.Parse(words[0]) - 1], _items.Where(i => i.PageIndex == int.Parse(words[0]) - 1).ElementAt(int.Parse(words[1]))); return true;
            case "textbar":
            {
                // textbar off | on x,y: que esté, y que su borde derecho y su parte de abajo caigan cerca de ese punto de la página que se ve
                bool there = _textBar is { IsVisible: true, Opacity: > 0 };
                string where = "";
                if (words is ["on", var close] && there)
                {
                    PageView on = _pages[CurrentPage()];
                    Point corner = _textBar!.TranslatePoint(new Point(_textBar.Bounds.Width, _textBar.Bounds.Height), on) ?? default;
                    Vector off = corner / on.Scale - ParsePoint(close);
                    if (Math.Abs(off.X) > 30 || Math.Abs(off.Y) > 30) { there = false; where = $" y está a {off.X:0},{off.Y:0} de su sitio"; }
                }
                log(there == (words[0] == "on") ? $"  bien, la barra: {arg}" : $"  FALLO la barra tenía que estar {arg}{where}");
                return true;
            }
            case "view":
            {
                // view <página>: la que se ve ahora
                string have = $"{CurrentPage() + 1}";
                log(have == arg ? $"  bien, se ve la página {have}" : $"  FALLO se ve la página {have}, y se esperaba {arg}");
                return true;
            }
            case "stampimage": log(KeepStampPicture(arg) is { } kept && File.Exists(Path.Combine(Preferences.StampsFolder, kept)) ? "  bien guardado" : "  FALLO no se guarda el sello"); return true;
            case "imageis":
            {
                // imageis <pág> <puesto> x,y <ancho>x<alto>: dónde se ve esa imagen de la página
                var seen = _session!.GetImages(int.Parse(words[0]) - 1).FirstOrDefault(i => i.Order == int.Parse(words[1]));
                PageView on = _pages[int.Parse(words[0]) - 1];
                double[] size = [.. words[3].Split('x').Select(v => double.Parse(v, CultureInfo.InvariantCulture))];
                bool there = seen is not null && ParsePoint(words[2]) is var at && Math.Abs(seen.Bounds.Left - at.X) < 1.5 && Math.Abs(on.Geometry.Height - seen.Bounds.Top - at.Y) < 1.5
                    && Math.Abs(seen.Bounds.Width - size[0]) < 1.5 && Math.Abs(seen.Bounds.Height - size[1]) < 1.5;
                log(string.Create(CultureInfo.InvariantCulture, $"  {(there ? "bien" : "FALLO")} imagen {words[1]}: {seen?.Bounds.Left:0.0},{on.Geometry.Height - seen?.Bounds.Top:0.0} de {seen?.Bounds.Width:0.0}×{seen?.Bounds.Height:0.0}{(there ? "" : $", y se esperaba {arg}")}"));
                return true;
            }
            case "keyup": RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Enum.Parse<Key>(arg) }); await Settle(200); return true;
            case "guide":
            {
                // guide <capítulo|keys|close|practice> [captura.png] [ancho]
                string[] w = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (w[0] == "close") { _guide?.Close(); await Settle(200); return true; }
                if (w[0] == "practice") { await PracticeAsync(GuideChapter.Load()[int.Parse(w[1]) - 1]); await Settle(700); return true; }
                if (w[0] == "keys") ShowKeys(); else ShowGuide(int.Parse(w[0]) - 1);
                foreach (GuideChapter c in GuideChapter.Load()) if (c.Steps.Count == 0 || c.Lead.Length == 0 || c.Icon != "Tools" && Icons.Find(c.Icon) == Icons.Tools) log($"  FALLO capítulo incompleto: {c.Title}");
                if (_guide is not { } guide) { log("  FALLO no se abrió la guía"); return true; }
                if (w.Length > 2) guide.Width = int.Parse(w[2]);
                await Settle(350);
                log(guide.Current >= 0 && guide.Current < guide.Chapters ? $"  bien, guía en el capítulo {guide.Current + 1} de {guide.Chapters}" : "  FALLO la guía no está en ningún capítulo");
                if (w.Length > 1)
                {
                    using var shot = new RenderTargetBitmap(new PixelSize((int)guide.Bounds.Width, (int)guide.Bounds.Height), new Vector(96, 96));
                    shot.Render(guide);
                    shot.Save(w[1]);
                }
                return true;
            }
            case "realshot":
            {
                // realshot <fichero>: lo que se ve de verdad en la pantalla (Xvfb), no lo que Avalonia vuelve a dibujar.
                using var shot = OperatingSystem.IsMacOS() ? System.Diagnostics.Process.Start("screencapture", ["-x", arg]) : System.Diagnostics.Process.Start("import", ["-window", "root", arg]);
                await shot.WaitForExitAsync();
                log(shot.ExitCode == 0 ? $"  captura: {arg}" : "  FALLO no se pudo capturar la pantalla");
                return true;
            }
            case "mac":
                if (OperatingSystem.IsMacOS()) await RunMacCommandAsync(arg, log); else log("  FALLO «mac» solo vale en un Mac");
                return true;
            case "linux":
                if (Brand.Linux) await RunLinuxCommandAsync(arg, log); else log("  FALLO «linux» pide CALIOPDF_SISTEMA=linux");
                return true;
            case "guidecheck":
            {
                // Cada nombre en negrita de la guía tiene que estar en un menú, en una herramienta o en un botón de verdad.
                static string Plain(string s) => s.Replace("_", "").TrimEnd('…', ' ', '\u00a0');
                var names = new HashSet<string>([T("Editar"), T("Tachar"), T("Copiar el formato"), T("Restaurar como estaba"), T("Encajar con dos puntos"), T("Repetir la última en todas las páginas"), T("Según la página"), T("Reducir solo las grandes"), T("Solo lo rellenado"), Plain(T("Repetir en otras páginas…")), Plain(T("Guardar en Mis herramientas…")), T("Mis herramientas"), T("Agrupar"), T("Renumerar sin huecos")]);
                void Collect(ItemsControl menu, string path)
                {
                    foreach (MenuItem item in menu.Items.OfType<MenuItem>())
                        if (item.Header is string h) { names.Add(Plain(h)); names.Add(path + Plain(h)); Collect(item, path + Plain(h) + " › "); }
                }
                Collect(_menuBar, "");
                foreach (ToolEntry tool in ToolEntries()) { names.Add(tool.Name); names.Add(T("Herramientas") + " › " + tool.Name); }
                foreach (var (word, file) in ((string, string)[])[("Copiar el formato", "Objects"), ("Restaurar como estaba", "Objects"), ("Encajar con dos puntos", "Objects"), ("Repetir la última en todas las páginas", "Redact"), ("Según la página", "Print"), ("Reducir solo las grandes", "Print"), ("Solo lo rellenado", "Print"), ("Repetir en otras páginas…", "Repeat"), ("Guardar en Mis herramientas…", "Repeat"), ("Mis herramientas", "Repeat"), ("Agrupar", "Repeat"), ("Renumerar sin huecos", "Repeat")]) if (!File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("CALIOPDF_FUENTES") ?? "/workspace", $"src/CalioPdf.App/Views/MainWindow.{file}.cs")).Contains($"\"{word}\"")) log($"  FALLO ya no existe «{word}»");
                int seen = 0;
                foreach (GuideChapter c in GuideChapter.Load())
                    foreach (string line in c.Steps.Concat(c.Tips))
                        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(line, @"\*\*(.+?)\*\*"))
                            if (names.Contains(m.Groups[1].Value)) seen++;
                            else log($"  FALLO la guía nombra «{m.Groups[1].Value}», y no existe ({c.Title})");
                log($"  bien, {seen} nombres de la guía comprobados");
                return true;
            }
            case "dirtyis": log((_session?.Dirty == true).ToString() == arg ? $"  bien, cambios sin guardar: {arg}" : $"  FALLO cambios sin guardar: {_session?.Dirty}"); return true;
            case "says":
            {
                // says <texto> = <lo que enseña un Mac>
                string[] w = arg.Split(" = ", 2);
                log(Keyboard.Say(w[0]) == w[1] && Keyboard.Say(w[1]) == w[1] ? $"  bien «{w[1]}»" : $"  FALLO «{w[0]}» se enseña como «{Keyboard.Say(w[0])}» y no como «{w[1]}»");
                return true;
            }
            case "shortcuts":
            {
                if (arg.Length > 0) File.WriteAllLines(arg, Shortcuts.Select(s => $"{s.Group}\t{s.Keys}\t{s.What}"));
                var twice = Shortcuts.Where(s => s.Run is not null).GroupBy(s => (s.Key, s.Held)).Where(g => g.Count() > 1).Select(g => g.First().Keys).ToList();
                log(twice.Count == 0 ? $"  bien, {Shortcuts.Length} atajos sin repetir" : $"  FALLO repetidos: {string.Join(", ", twice)}");
                return true;
            }
            case "toolis": log(_tool.ToString() == arg ? $"  bien, herramienta {arg}" : $"  FALLO herramienta {_tool}, y se esperaba {arg}"); return true;
            case "placingis":
            {
                string now = _placing?.ToString() ?? (_zone is { } z ? z.Title : "nada");
                log(now == arg ? $"  bien, colocando: {arg}" : $"  FALLO colocando {now}, y se esperaba {arg}");
                return true;
            }
            case "zoomis": log(Math.Abs(_zoom * 100 - double.Parse(arg, CultureInfo.InvariantCulture)) < 4 ? $"  bien, zoom {_zoom * 100:0}" : $"  FALLO zoom {_zoom * 100:0}, y se esperaba {arg}"); return true;
            case "selis": log(SelectedText() == arg ? $"  bien, seleccionado «{arg}»" : $"  FALLO seleccionado «{SelectedText()}», y se esperaba «{arg}»"); return true;
            case "onpage": log(CurrentPage() + 1 == int.Parse(arg) ? $"  bien, en la página {arg}" : $"  FALLO en la página {CurrentPage() + 1}, y se esperaba la {arg}"); return true;
            case "pagesare": log(_pages.Count == int.Parse(arg) ? $"  bien, {arg} páginas" : $"  FALLO {_pages.Count} páginas, y se esperaban {arg}"); return true;
            case "singlekeys": _prefs.LetterTools = arg == "on"; return true;
            case "shiftup": RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Key.LeftShift }); await Settle(1200); log($"  {_status.Text}"); return true;
            case "last":
            {
                // last <cuántos> <ancho>x<alto>: cuántos añadidos hay y cuánto mide el último, en puntos
                double[] want = [.. words[1].Split('x').Select(v => double.Parse(v, CultureInfo.InvariantCulture))];
                OverlayItem? end = _items.MaxBy(i => (i.PageIndex, i.Index));
                bool fits = _items.Count == int.Parse(words[0]) && end is not null && Math.Abs(end.Bounds.Width - want[0]) < 1.2 && Math.Abs(end.Bounds.Height - want[1]) < 1.2;
                log(string.Create(CultureInfo.InvariantCulture, $"  {(fits ? "bien" : "FALLO")} {_items.Count} añadidos, el último de {end?.Bounds.Width:0.0}×{end?.Bounds.Height:0.0}{(fits ? "" : $", y se esperaba {arg}")}"));
                return true;
            }
            case "group":
            {
                // group <2t 1r 0i 1a>: cuántos textos, recuadros, imágenes y añadidos hay elegidos
                List<Piece> now = _groupPage is { } on ? PiecesOf(on) : _picked is { Field: null } p ? PiecesOf(p.Page) : [];
                string have = $"{now.Count(x => x.Text is not null)}t {now.Count(x => x.Object?.Kind == Core.Pdf.PageObjectKind.Path)}r {now.Count(x => x.Object is { Kind: not Core.Pdf.PageObjectKind.Path })}i {now.Count(x => x.Overlay is not null)}a";
                log(have == arg ? $"  bien elegido: {have}" : $"  FALLO elegido {have}, y se esperaba {arg}");
                return true;
            }
            case "paths" or "pathis":
            {
                // paths <pág>: los recuadros · pathis <pág> <puesto> x,y [#fondo]: dónde tiene que estar uno (puntos, desde arriba a la izquierda), o «no»
                PageView page = _pages[int.Parse(words[0]) - 1];
                var all = _session!.GetPaths(page.PageIndex);
                string Place(Core.Pdf.PageObject o) => string.Create(CultureInfo.InvariantCulture, $"{o.Bounds.Left:0.0},{page.Geometry.Height - o.Bounds.Top:0.0} de {o.Bounds.Width:0.0}×{o.Bounds.Height:0.0} {o.Look?.Fill ?? "sin fondo"} {o.Look?.Stroke ?? "sin borde"}");
                if (command == "paths") { foreach (var o in all) log($"    recuadro {o.Order}: {Place(o)}"); return true; }
                var one = all.FirstOrDefault(o => o.Order == int.Parse(words[1]));
                bool right = words[2] == "no" ? one is null : one is not null && ParsePoint(words[2]) is var at && Math.Abs(one.Bounds.Left - at.X) < 1 && Math.Abs(page.Geometry.Height - one.Bounds.Top - at.Y) < 1
                    && (words.Length < 4 || one.Look?.Fill == words[3]);
                log($"  {(right ? "bien" : "FALLO")} recuadro {words[1]}: {(one is null ? "no está" : Place(one))}{(right ? "" : $", y se esperaba {arg}")}");
                return true;
            }
            case "textis":
            {
                // textis <pág> x,y <texto>: que ese texto empiece ahí (puntos, desde arriba a la izquierda), o «no»
                PageView page = _pages[int.Parse(words[0]) - 1];
                var found = _session!.GetBlocks(page.PageIndex).Where(b => b.Text == words[2]).ToList();
                bool right = words[1] == "no" ? found.Count == 0 : found.Any(b => ParsePoint(words[1]) is var at && Math.Abs(b.Bounds.Left - at.X) < 2.5 && Math.Abs(page.Geometry.Height - b.Bounds.Bottom - at.Y) < 6);
                log($"  {(right ? "bien" : "FALLO")} «{words[2]}»: {string.Join(" · ", found.Select(b => string.Create(CultureInfo.InvariantCulture, $"{b.Bounds.Left:0.0},{page.Geometry.Height - b.Bounds.Bottom:0.0}")))}{(right ? "" : $", y se esperaba {words[1]}")}");
                return true;
            }
            case "arrange": await ArrangeAsync(Enum.Parse<Arrange>(arg)); await Settle(900); log($"  {_status.Text}"); return true;
            case "paintpath":
                if (_picked?.Image is not { Kind: Core.Pdf.PageObjectKind.Path } backing) { log("  FALLO no hay un recuadro elegido"); return true; }
                await PaintPathAsync(backing, l => l with { Fill = arg });
                await Settle(900);
                log($"  {_status.Text}");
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
                // clipboard imagen|pdf|texto <lo que tiene que haber>: lo que hay de verdad en el portapapeles. «|» es un salto de línea.
                if (arg.StartsWith("texto ", StringComparison.Ordinal))
                {
                    string text = (await Clipboard!.TryGetTextAsync() ?? "").Replace("\r\n", "\n").Replace('\n', '|');
                    log(text.Contains(arg[6..], StringComparison.Ordinal) ? $"  bien, copiado «{text}»" : $"  FALLO en el portapapeles hay «{text}», y se esperaba «{arg[6..]}»");
                    return true;
                }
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
                Rect? view = words.Length > 2 ? VisiblePart(_pages[page]) : null;
                var (pw, ph) = _session!.Render.GetGeometry(page).Displayed;
                var area = view is { } seen ? new Core.Printing.PrintBox(seen.X, seen.Y, seen.Width, seen.Height) : new Core.Printing.PrintBox(0, 0, pw, ph);
                using var copy = Core.Rendering.PdfiumDocument.Open(PrintableCopy(_session!));
                var painted = copy.RenderForPrint(page, area, 150 / 72.0);
                File.WriteAllBytes(words[1], Pictures.Encode(painted, false, 90, 150));
                log(string.Create(CultureInfo.InvariantCulture, $"  {painted.Width}×{painted.Height} px, zona {(view is { } v ? $"{v.X:0},{v.Y:0} de {v.Width:0}×{v.Height:0} pt" : "entera")}"));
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

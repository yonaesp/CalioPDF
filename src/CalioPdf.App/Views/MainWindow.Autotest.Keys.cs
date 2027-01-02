using CalioPdf.Core.Editing;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CalioPdf.Core.Documents;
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
                using DocumentSession saved = DocumentSession.Open(_session!.FilePath!);
                bool there = saved.Overlays.Any(o => o.Spec?.Text.Contains(want, StringComparison.Ordinal) == true || o.Contents.Contains(want, StringComparison.Ordinal) || o.Spec?.Item == want)
                    || saved.Fields.Any(x => x.Value == want) || Enumerable.Range(0, saved.PageCount).Any(n => saved.Render.GetText(n).Find(want).Count > 0);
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

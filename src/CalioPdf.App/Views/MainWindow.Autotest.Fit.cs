using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using CalioPdf.Core.Tools;

namespace CalioPdf.App.Views;

/// <summary>Órdenes de guion para probar en pantallas de todos los tamaños: busca controles cortados o fuera de la ventana y diálogos que no caben.</summary>
public sealed partial class MainWindow
{
    /// <summary>resize ancho alto (en DIP; «pantalla» llena la zona útil) · fits &lt;qué&gt; · fitshot &lt;fichero.png&gt; · longstep ms</summary>
    private async Task<bool> RunFitCommandAsync(string command, string arg, Action<string> log)
    {
        switch (command)
        {
            case "memory":
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                log($"  memoria ({arg}): {Environment.WorkingSet / 1048576} MB, {GC.GetTotalMemory(false) / 1048576} de .NET");
                return true;
            case "pan": { double[] by = [.. arg.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture))]; _scroll.Offset += new Vector(by[0], by[1]); await Settle(300); return true; }
            case "sharp": await Settle(700); CheckSharp(arg, log); return true;
            case "scroll": _scroll.Offset = new Vector(_scroll.Offset.X, double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); await Settle(900); return true;
            case "scrollall":
                // Recorre el documento entero, como quien baja con la rueda.
                for (int n = 0; n < _pages.Count; n += int.Parse(arg)) { GoToPage(n); await Settle(60); }
                return true;
            case "resize":
            {
                var (w, h) = UsableSize();
                if (arg != "pantalla") { string[] v = arg.Split(' '); (w, h) = (double.Parse(v[0]), double.Parse(v[1])); }
                (Width, Height) = (Math.Max(MinWidth, w), Math.Max(MinHeight, h));
                Position = default;
                await Settle(500);
                return true;
            }
            case "fits":
            {
                Window window = TopWindow();
                var (w, h) = UsableSize();
                // La barra de título de Windows ocupa unos 32 puntos, y en Xvfb no hay.
                if (window.Bounds.Width > w + 1 || window.Bounds.Height > h - 32 + (window == this ? 32 : 0) + 1)
                    log($"  FALLO no cabe ({arg}): «{window.Title}» mide {window.Bounds.Width:0}×{window.Bounds.Height:0} y hay {w:0}×{h:0}");
                var cut = Cut(window).ToList();
                // Lo que hay encima se sabe por lo último pintado, y una ventana de 3440 tarda en pintarse con la máquina cargada.
                for (int n = 0; n < 8 && cut.Any(c => c.Contains("tapado por", StringComparison.Ordinal)); n++) { await Settle(1000); cut = Cut(window).ToList(); }
                foreach (string what in cut.Take(8)) log($"  FALLO cortado ({arg}): {what}");
                double spare = _barRight.TranslatePoint(default, this)?.X - _barLeft.TranslatePoint(new Point(_barLeft.Bounds.Width, 0), this)?.X ?? 0;
                if (window == this && spare > 260 && _barSteps.SelectMany(p => p).Any(p => !p.IsVisible)) log($"  FALLO la barra esconde botones y le sobran {spare:0} ({arg})");
                // En las propiedades sale el título del documento, que está en el idioma que esté.
                if (Texts.Language != "es" && !Texts.SpanishOnPurpose(arg))
                    foreach (string left in Shown(window).Distinct().Where(t => (arg == "propiedades" ? Texts.LeftInSpanish(t) : InSpanish(t)) && !Texts.SpanishOnPurpose(t)).Take(8)) log($"  FALLO en castellano ({arg}): «{left}»");
                if (cut.Count == 0) log($"  cabe ({arg}): {window.Bounds.Width:0}×{window.Bounds.Height:0} de {w:0}×{h:0}");
                return true;
            }
            case "allforms":
                // Abre el formulario de cada herramienta, mira que quepa y lo cierra.
                foreach (DocumentTool tool in ToolCatalog.All)
                {
                    if (tool.Fields.Count == 0) continue;
                    _ = OpenToolAsync(tool, tool.Defaults());
                    for (int n = 0; n < 30 && TopWindow() == this; n++) await Settle(50);
                    await Settle(120);
                    Window form = TopWindow();
                    if (form == this) { log($"  sin formulario: {tool.Id}"); continue; }
                    await RunFitCommandAsync("fits", tool.Id, text => { if (text.Contains("FALLO")) log(text); });
                    form.Close();
                    for (int n = 0; n < 30 && TopWindow() != this; n++) await Settle(50);
                }
                return true;
            case "fitshot":
            {
                Window window = TopWindow();
                using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96));
                bitmap.Render(window);
                bitmap.Save(arg);
                return true;
            }
            default: return false;
        }
    }

    /// <summary>Los textos de una ventana, sus ayudas y, en la principal, todos sus menús. Lo del documento (marcadores, miniaturas, resultados) no cuenta.</summary>
    private IEnumerable<string> Shown(Window window)
    {
        foreach (Visual v in window.GetVisualDescendants())
        {
            if (v is TextBlock { Text.Length: > 0 } text && text.FindAncestorOfType<TreeView>() is null) yield return text.Text;
            if (v is TextBox { PlaceholderText.Length: > 0 } box) yield return box.PlaceholderText;
            if (v is Control c && ToolTip.GetTip(c) is string { Length: > 0 } tip) yield return tip;
            if (v is ComboBox combo) foreach (string item in combo.Items.OfType<string>()) yield return item;
        }
        if (window != this || _menuBar is null) yield break;
        var menus = new Queue<MenuItem>(_menuBar.Items.OfType<MenuItem>());
        while (menus.TryDequeue(out MenuItem? menu))
        {
            if (menu.Header is string header) yield return header;
            foreach (MenuItem under in menu.Items.OfType<MenuItem>()) menus.Enqueue(under);
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<!-)\b(los|las|está|están|más|también|fichero|ficheros|aquí|ningún|hacer|página|páginas)\b|[¿¡ñ]|ción\b|«[^\u00a0]")]
    private static partial System.Text.RegularExpressions.Regex SpanishWords();

    /// <summary>Un texto del programa que se ha quedado sin traducir: está tal cual en las tablas, o suena a castellano.</summary>
    private static bool InSpanish(string shown) =>
        Texts.LeftInSpanish(shown) || SpanishWords().Matches(shown).Any(m => !(Texts.Language == "pt" && m.Value is "página" or "páginas" or "está") && !shown.Contains(".pdf", StringComparison.OrdinalIgnoreCase) && shown != "Español");

    private Window TopWindow() => _toolForm as Window ?? Dialogs.Current?.Window ?? this;

    private (double Width, double Height) UsableSize()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        double k = RenderScaling > 0 ? RenderScaling : 1;
        // Se descuentan los 48 puntos de la barra de tareas, que Xvfb no tiene.
        return screen is null ? (1280, 720) : (screen.Bounds.Width / k, screen.Bounds.Height / k - 48);
    }

    /// <summary>Los controles que se pulsan o se rellenan y no se ven enteros, y los textos que no caben en su sitio. Lo que queda dentro de una zona que se desplaza no cuenta.</summary>
    private static IEnumerable<string> Cut(Window window)
    {
        foreach (Visual v in window.GetVisualDescendants())
        {
            if (!v.IsEffectivelyVisible || v.Bounds.Width < 1 || v.Bounds.Height < 1) continue;
            bool pressable = v is Button or TextBox or ComboBox or NumericUpDown or CheckBox or RadioButton or Slider or MenuItem or TabItem;
            // Las piezas de dentro de otro control (la flecha de un desplegable) se juzgan con él.
            if (pressable && v is Control { TemplatedParent: Control }) continue;
            if (!pressable && v is not TextBlock) continue;
            if (v is TextBlock text)
            {
                if (text.TextTrimming != Avalonia.Media.TextTrimming.None || text.TextWrapping != Avalonia.Media.TextWrapping.NoWrap || string.IsNullOrWhiteSpace(text.Text)) continue;
                if (text.TextLayout.Width > text.Bounds.Width + 1.5 && !Scrolls(text)) { yield return $"texto «{text.Text}»: pide {text.TextLayout.Width:0} y tiene {text.Bounds.Width:0}"; continue; }
            }
            var area = new Rect(v.Bounds.Size);
            Visual at = v;
            bool scrolls = false;
            while (at.GetVisualParent() is { } parent)
            {
                Rect here = area.Translate(at.Bounds.Position);
                if (parent is ScrollContentPresenter) { scrolls = true; break; }
                if (parent.ClipToBounds || parent == window) here = here.Intersect(new Rect(parent.Bounds.Size));
                area = here;
                at = parent;
                if (parent == window) break;
            }
            if (scrolls) continue;
            if (pressable && Covered(window, v) is { } over) { yield return $"{v.GetType().Name} «{Name(v)}», tapado por «{Name(over)}»"; continue; }
            if (area.Width < v.Bounds.Width - 1.5 || area.Height < v.Bounds.Height - 1.5)
                yield return $"{v.GetType().Name} «{Name(v)}»: se ven {Math.Max(0, area.Width):0}×{Math.Max(0, area.Height):0} de {v.Bounds.Width:0}×{v.Bounds.Height:0}";
        }

        // Otro control pulsable encima de alguno de sus lados: los dos botones se pisan. «Todas las herramientas» tapa a propósito.
        static Visual? Covered(Window window, Visual v)
        {
            foreach (double x in new[] { 3, v.Bounds.Width / 2, v.Bounds.Width - 3 })
            {
                if (v.TranslatePoint(new Point(x, v.Bounds.Height / 2), window) is not { } at || window.InputHitTest(at) is not Visual hit) continue;
                if (hit == v || v.IsVisualAncestorOf(hit) || hit.FindAncestorOfType<ToolsView>(true) is not null) continue;
                Visual? other = hit.GetSelfAndVisualAncestors().FirstOrDefault(a => a is Button or TextBox or ComboBox or NumericUpDown);
                if (other is not null && !other.IsVisualAncestorOf(v)) return other;
            }
            return null;
        }
        static bool Scrolls(Visual v) => v.FindAncestorOfType<ScrollContentPresenter>() is { } p && p.FindAncestorOfType<ScrollViewer>()?.HorizontalScrollBarVisibility is ScrollBarVisibility.Auto or ScrollBarVisibility.Visible or ScrollBarVisibility.Hidden;
        static string Name(Visual v) => v is TextBlock t ? t.Text ?? "" : v is Control c && ToolTip.GetTip(c) is string tip ? tip
            : v is ContentControl { Content: string s } ? s : v is MenuItem { Header: string h } ? h : v.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text ?? "";
    }
}

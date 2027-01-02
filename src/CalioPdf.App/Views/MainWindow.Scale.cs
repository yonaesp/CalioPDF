using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Overlay;
using KillerPdf.Engine.Documents;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Con qué escala se mide en cada sitio. Manda la puesta a mano; si no la hay, la que trae el plano ahí; y si no trae ninguna, la última que se usó, y se dice.</summary>
public sealed partial class MainWindow
{
    private enum ScaleFrom
    {
        /// <summary>El plano no la dice: es la última que se usó.</summary>
        Last,
        /// <summary>De una medida cercana, o puesta a mano para todo el documento: en un detalle puede ser otra.</summary>
        Around,
        /// <summary>La de esa zona, o la puesta a mano para esa página.</summary>
        Here
    }

    private (MeasureScale Scale, ScaleFrom From) ScaleAt(PageView page, Point point)
    {
        if (_tab is not { } tab) return (_prefs.Scale, ScaleFrom.Last);
        // La puesta a mano es la de la página como vino: si se ha encogido para un encabezado, cada punto vale más.
        double size = tab.Own?.SizeOf(page.PageIndex) ?? 1;
        if (page.PageIndex < tab.Session.PageIds.Count && tab.PageScales.TryGetValue(tab.Session.PageIds[page.PageIndex], out MeasureScale? own)) return (own with { PerPoint = own.PerPoint / size }, ScaleFrom.Here);
        if (tab.Scale is { } all) return (all with { PerPoint = all.PerPoint / size }, ScaleFrom.Around);
        if (tab.Own is not { } plan) return (_prefs.Scale, ScaleFrom.Last);
        PdfContentBounds at = page.ToUser(new Rect(point, default(Size)));
        if (plan.At(page.PageIndex, at.Left, at.Bottom) is { } here) return (here, plan.HasZones(page.PageIndex) ? ScaleFrom.Here : ScaleFrom.Around);
        return (plan.Different is [var only] ? only : _prefs.Scale, ScaleFrom.Last);
    }

    /// <summary>La del centro de la página que se está viendo.</summary>
    private MeasureScale ScaleNow => _pages.Count == 0 ? _prefs.Scale : ScaleAt(_pages[CurrentPage()], new Point(_pages[CurrentPage()].Width / 2, _pages[CurrentPage()].Height / 2)).Scale;

    private static string Said(MeasureScale s) => $"1 cm = {(s.PerPoint * 72 / 2.54).ToString("0.####", Culture)} {s.Unit}";

    private static PageScale[] ScalesByPage(DocTab tab) =>
        [.. tab.Session.PageIds.Select((id, i) => tab.PageScales.TryGetValue(id, out MeasureScale? s) ? new PageScale(i, s) : null).OfType<PageScale>()];

    /// <summary>Lee las escalas que trae el plano, si el documento ha cambiado desde la última vez.</summary>
    private async Task ReadScalesAsync()
    {
        if (_tab is not { } tab) return;
        DocumentSession session = tab.Session;
        int version = session.Version;
        if (tab.OwnVersion == version) return;
        PlanScale own = PlanScale.Nothing;
        try { own = await Task.Run(() => PlanScale.Read(session.Engine)); }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); }
        (tab.Own, tab.OwnVersion) = (own, version);
        if (!tab.OldScale) return;
        // La 1.4.1 apuntaba como del documento la primera que traía el plano: con ella no se mirarían las demás.
        if (own.Areas is [{ Zone: true } first, ..] && first.Scale.Same(tab.Scale)) tab.Scale = null;
        tab.OldScale = false;
    }

    /// <summary>Al coger una herramienta de medir: con qué se va a medir, si hay algo que saber.</summary>
    private async Task KnowScaleAsync()
    {
        await ReadScalesAsync();
        if (_tab is not { Own: { } own } tab || _placing is null) return;
        int wrong = _items.Count(i => OtherScale(i, sure: true) is not null);
        if (wrong > 0)
        {
            SetStatus(wrong == 1 ? T("Una medida de este documento está hecha con otra escala que la de su zona. En «Escala» puedes volver a calcularla.")
                : T($"{wrong} medidas de este documento están hechas con otra escala que la de su zona. En «Escala» puedes volver a calcularlas."), Paleta.Warn);
            return;
        }
        if (tab.Scale is not null || tab.PageScales.Count > 0) return;
        if (own.Areas.Count == 0)
        {
            if (_prefs.Scale != MeasureScale.Paper) SetStatus(T($"Se mide con la escala del último plano: {Said(_prefs.Scale)}. Si la de este es otra, cámbiala en «Escala»."), Paleta.Warn);
            else SetStatus(T("Se mide en milímetros del papel. Si es un plano, pon antes su escala en Medir › Escala del plano.") + " " + _status.Text, Paleta.Warn);
            return;
        }
        if (tab.ToldScale) return;
        tab.ToldScale = true;
        if (own.Different is [var only]) SetStatus(T($"El plano trae su escala: {Said(only)}. Se mide con ella.") + " " + _status.Text, Paleta.Good);
        else if (own.Areas.Any(a => a.Zone)) SetStatus(T("Este plano trae varias escalas: cada zona se mide con la suya.") + " " + _status.Text, Paleta.Good);
        else SetStatus(T("Aquí hay medidas con varias escalas: se usa la de la más cercana. Si no es la tuya, cámbiala en «Escala»."), Paleta.Warn);
    }

    /// <summary>Lo que se añade al decir una medida: su escala si hay varias, o por qué puede no ser la buena.</summary>
    private string ScaleNote(PageView page, IReadOnlyList<Point> points)
    {
        if (_tab is not { Own: { } own } tab) return "";
        var (scale, from) = ScaleAt(page, points[0]);
        if (points.Skip(1).Any(p => ScaleAt(page, p) is { From: ScaleFrom.Here } other && !other.Scale.Same(scale)))
            return T($" · Ojo: va de una zona a otra con distinta escala. Se ha medido con {Said(scale)}.");
        if (from == ScaleFrom.Last && own.Areas.Count > 0) return T($" · Aquí el plano no dice su escala: se ha medido con {Said(scale)}.");
        return own.Different.Count > 1 || tab.PageScales.Count > 0 ? $" · {Said(scale)}" : "";
    }

    /// <summary>La escala, en el panel de una medida. Si son milímetros del papel, se dice: quien mide un plano espera metros.</summary>
    private void AddScale(StackPanel panel, PageView page, OverlayItem item)
    {
        bool paper = item.Spec!.Scale is null or { Unit: "mm" } && MeasureScale.Paper.Same(item.Spec.Scale ?? ScaleNow);
        if (paper) panel.Children.Add(Hint(Icons.Ruler, Paleta.Warn, T("Son milímetros del papel. Para medir en metros, pon la escala del plano, como 1:100.")));
        panel.Children.Add(WideButton(Icons.Ruler, paper ? T("Poner la escala del plano…") : T("Cambiar la escala…"), () => _ = AskScaleAsync(item, page)));
    }

    /// <summary>La escala que le toca a una medida por su sitio, si se hizo con otra.</summary>
    /// <param name="sure">Solo si se sabe de esa zona o de esa página. Con la de todo el documento, un detalle a otra escala puede estar bien como está.</param>
    private MeasureScale? OtherScale(OverlayItem item, bool sure)
    {
        if (item.Spec is not { HasScale: true, Scale: { } with, Strokes: [{ Length: >= 4 } s, ..] } || item.PageIndex >= _pages.Count) return null;
        PageView page = _pages[item.PageIndex];
        Rect r = page.FromUser(item.Bounds);
        var (scale, from) = ScaleAt(page, new Point(r.X + s[0] * r.Width, r.Y + s[1] * r.Height));
        return from == ScaleFrom.Last || sure && from != ScaleFrom.Here || scale.Same(with) ? null : scale;
    }

    /// <summary>En el panel de una medida que no va con la escala de su sitio (se pegó desde otro plano, o es de una versión anterior): se dice, y se arregla con un clic.</summary>
    private void AddOtherScale(StackPanel panel, OverlayItem item)
    {
        if (_tab is not { } tab) return;
        if (tab.OwnVersion != tab.Session.Version) { _ = LookAgainAsync(); return; }
        if (OtherScale(item, sure: true) is not { } right) return;
        panel.Children.Add(Muted(T($"Está hecha con {Said(item.Spec!.Scale!)}, y la escala de aquí es {Said(right)}.")));
        panel.Children.Add(WideButton(Icons.Ruler, T("Medir con la escala de aquí"), () => _ = MeasureAgainAsync([item])));

        async Task LookAgainAsync()
        {
            await ReadScalesAsync();
            if (tab == _tab && _picked?.Overlay is { } now && now.Index == item.Index && now.PageIndex == item.PageIndex && OtherScale(now, sure: true) is not null) UpdatePanel();
        }
    }

    /// <summary>Vuelve a calcular esas medidas con la escala de su sitio, en un solo paso de Deshacer.</summary>
    private async Task MeasureAgainAsync(IReadOnlyList<OverlayItem> items)
    {
        var changes = new List<(int Page, int Rotation, PdfContentBounds Box, OverlaySpec Spec, OverlayItem Item)>();
        foreach (OverlayItem item in items)
        {
            if (OtherScale(item, sure: false) is not { } right) continue;
            PageView page = _pages[item.PageIndex];
            if (Restyled(page, item, item.Spec!.Rescaled(right) with { Text = "" }) is { } made) changes.Add((item.PageIndex, page.Geometry.Rotation, page.ToUser(made.Box), made.Spec, made.Item));
        }
        if (changes.Count == 0) return;
        OverlayItem? picked = _picked?.Overlay;
        PageView? where = _picked?.Page;
        if (await RunEditAsync(b => changes.Aggregate(b, (made, c) => Overlays.Add(made, c.Page, c.Rotation, c.Box, c.Spec, null, c.Item.Author, c.Item)),
                changes.Count == 1 ? T($"Medida otra vez: {changes[0].Spec.Text}") : T($"{changes.Count} medidas vueltas a calcular.")) && picked is not null && where is not null && _pages.Contains(where)) RepickLike(where, picked);
    }

    /// <summary>La escala del plano: a mano («1 cm son 1 m») o a partir de una distancia ya medida.</summary>
    private async Task AskScaleAsync(OverlayItem? known = null, PageView? page = null)
    {
        await ReadScalesAsync();
        DocTab? tab = _tab;
        MeasureScale now = known?.Spec?.Scale ?? ScaleNow;
        double paperMm = 0;
        if (known?.Spec is { Kind: OverlayKind.Distance, Strokes: [{ Length: >= 4 } s, ..] })
        {
            Rect r = page!.FromUser(known.Bounds);
            paperMm = Math.Sqrt(Math.Pow((s[2] - s[0]) * r.Width, 2) + Math.Pow((s[3] - s[1]) * r.Height, 2)) / page.Scale * 25.4 / 72;
        }
        int here = page?.PageIndex ?? (_pages.Count > 0 ? CurrentPage() : 0);
        string[] units = ["mm", "cm", "m", "km", "in", "ft"];
        string unit = Array.IndexOf(units, now.Unit) >= 0 ? now.Unit : "m";
        var paper = new NumberBox { Value = 1, Minimum = 0.001m, Maximum = 100000, Increment = 1, FormatString = "0.###", Width = 120, MinHeight = 30 };
        var real = new NumberBox { Value = (decimal)Math.Round(paperMm > 0 ? paperMm * now.PerPoint * 72 / 25.4 : now.PerPoint * 72 / 2.54, 4), Minimum = 0.0001m, Maximum = 10000000, Increment = 1, FormatString = "0.####", Width = 140, MinHeight = 30 };
        var choice = new ComboBox { ItemsSource = units, SelectedItem = unit, MinHeight = 30 };
        var decimals = new NumberBox { Value = now.Decimals, Minimum = 0, Maximum = 4, Increment = 1, FormatString = "0", Width = 120, MinHeight = 30 };
        Label Say(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (paperMm > 0) line.Children.AddRange([Say(T("Esta distancia es, en realidad,")), real, choice]);
        else line.Children.AddRange([paper, Say(T("cm en el papel son")), real, choice]);
        // Las de siempre, de un clic. Al cambiar los números a mano, «Otra».
        int[] usual = [1, 5, 10, 20, 25, 50, 75, 100, 200, 250, 500, 1000, 2000, 2500, 5000, 10000, 25000, 50000];
        var named = new ComboBox { ItemsSource = (string[])[T("Otra"), .. usual.Select(n => $"1:{n}")], MinHeight = 30, MinWidth = 120 };
        double Ratio() => (double)(real.Value ?? 0) * MeasureScale.Size((string)choice.SelectedItem!) / (paperMm > 0 ? paperMm : (double)(paper.Value ?? 1) * 10);
        bool setting = false;
        void Name() { if (setting) return; setting = true; named.SelectedIndex = Array.FindIndex(usual, n => Math.Abs(Ratio() / n - 1) < 1e-4) + 1; setting = false; }
        named.SelectionChanged += (_, _) =>
        {
            if (setting || named.SelectedIndex < 1) return;
            setting = true;
            int n = usual[named.SelectedIndex - 1];
            string measure = n < 20 ? "cm" : "m";
            (paper.Value, choice.SelectedItem, real.Value) = (1, measure, paperMm > 0 ? (decimal)Math.Round(paperMm * n / MeasureScale.Size(measure), 4) : n < 20 ? n : n / 100m);
            // Los milímetros del papel van con un decimal; unos metros con uno solo no sirven.
            if (now.Unit == "mm" && measure == "m" && decimals.Value < 2) decimals.Value = 2;
            setting = false;
        };
        paper.ValueChanged += (_, _) => Name();
        real.ValueChanged += (_, _) => Name();
        choice.SelectionChanged += (_, _) => Name();
        Name();
        var body = new StackPanel { Spacing = 12, Children = { line, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Say(T("Decimales")), decimals } } } };
        body.Children.Insert(0, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Say(T("Escala del plano")), named } });
        body.Children.Insert(1, Muted(paperMm > 0 ? T("Si no sabes la escala, di cuánto mide de verdad lo que acabas de medir:") : T("En un plano a 1:100, 1 cm son 1 m. Si no sabes la escala, mide algo que conozcas y pulsa el botón de la escala en su panel.")));
        // Las que trae el plano se pueden recuperar; y en un juego de láminas, cada una puede llevar la suya.
        bool zones = tab?.Own?.Areas.Any(a => a.Zone) == true, several = tab?.Own?.Different.Count > 1;
        var own = new CheckBox
        {
            Content = Say(several ? T("Usar las que trae el plano, cada zona con la suya") : T("Usar la que trae el plano")), IsVisible = zones && paperMm == 0,
            IsChecked = zones && paperMm == 0 && tab is { Scale: null, PageScales.Count: 0 }
        };
        var one = new CheckBox { Content = Say(T($"Solo en esta página, la {here + 1}")), IsVisible = tab?.Session.PageCount > 1, IsChecked = several || tab?.PageScales.Count > 0 };
        body.Children.Add(one);
        void Whose() => body.IsEnabled = own.IsChecked != true;
        own.IsCheckedChanged += (_, _) => Whose();
        Whose();
        if (!await Dialogs.FormAsync(this, T("Escala del plano"), 560, new StackPanel { Spacing = 12, Children = { own, body } }, T("Aceptar"))) return;
        // Con el diálogo delante puede haber llegado otro documento.
        if (tab != _tab) return;
        double onPaper = paperMm > 0 ? paperMm : (double)(paper.Value ?? 1) * 10;
        string said = (string)choice.SelectedItem!;
        // Elegida de la lista, exacta: los metros de la casilla van redondeados.
        double perPoint = named.SelectedIndex > 0 ? usual[named.SelectedIndex - 1] * 25.4 / 72 / MeasureScale.Size(said) : (double)(real.Value ?? 1) / (onPaper * 72 / 25.4);
        var chosen = new MeasureScale(perPoint, said, (int)(decimals.Value ?? 2));
        bool plan = own.IsChecked == true;
        // Es de este documento, y la que se propone en el siguiente.
        if (!plan) _prefs.Scale = chosen;
        if (tab is not null)
        {
            tab.OldScale = false;
            MeasureScale kept = chosen with { PerPoint = chosen.PerPoint * (tab.Own?.SizeOf(here) ?? 1) };
            if (!plan && one is { IsVisible: true, IsChecked: true } && here < tab.Session.PageIds.Count) tab.PageScales[tab.Session.PageIds[here]] = kept;
            else { tab.PageScales.Clear(); tab.Scale = plan ? null : kept; }
            RememberPlace(tab, save: false);
        }
        _prefs.Save();
        List<OverlayItem> others = [.. _items.Where(i => OtherScale(i, sure: false) is not null && !(known is not null && i.PageIndex == known.PageIndex && i.Index == known.Index))];
        List<OverlayItem> again = known is null ? [] : [known];
        if (others.Count > 0)
        {
            string yes = T("Volver a calcular"), text = others.Count == 1 ? T("Hay una medida hecha con otra escala. ¿La vuelvo a calcular?") : T($"Hay {others.Count} medidas hechas con otra escala. ¿Las vuelvo a calcular?");
            if (await Dialogs.AskAsync(this, T("Medidas con otra escala"), text, yes, T("Dejarlas como están")) == yes) again.AddRange(others);
            if (tab != _tab) return;
        }
        if (again.Count > 0) await MeasureAgainAsync(again);
        SetStatus(plan ? T("Se mide con la escala que trae el plano.") : T($"Escala: {Said(chosen)}."), Paleta.Good);
    }
}

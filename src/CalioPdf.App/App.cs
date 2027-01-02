using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using CalioPdf.App.Views;

namespace CalioPdf.App;

public sealed class App : Application
{
    private Views.MainWindow? Main() => (ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<Views.MainWindow>().FirstOrDefault();

    /// <summary>Un trabajo lanzado sin esperarlo ha fallado y nadie lo ha recogido. Se sabe un poco tarde, pero se dice. Lo cancelado y lo de la red no: no lo ha pedido nadie.</summary>
    internal static void SayLost(AggregateException e)
    {
        if (e.Flatten().InnerExceptions.FirstOrDefault(x => x is not (OperationCanceledException or ObjectDisposedException or System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException)) is not { } real) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => (Current as App)?.Main()?.SayFailure(real));
    }

    public override void Initialize()
    {
        // El nombre que sale en la barra de arriba del Mac.
        Name = CalioPdf.Core.Brand.Name;
        Keyboard.FixTips();
        // Un fallo de la interfaz se apunta y no cierra la app: el documento abierto no se pierde.
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            CrashLog.Write(e.Exception);
            e.Handled = true;
            Main()?.SayFailure(e.Exception);
        };
        Paleta.Set(this, Preferences.Load().Theme);
        ActualThemeVariantChanged += (_, _) => Paleta.Follow(this);
        Styles.Add(new FluentTheme());
        Resources["SystemAccentColor"] = Paleta.Accent;
        Resources["SystemAccentColorLight1"] = Color.Parse("#3B8EEA");
        Resources["SystemAccentColorDark1"] = Color.Parse("#0D66D0");
        // Las tarjetas y filas conservan su fondo y se marcan con un borde o un tono suave, no con el gris de los botones.
        AddHover("card", Paleta.Chrome, Paleta.AccentBrush);
        AddHover("row", Paleta.Hover, null);
        AddHover("accent", Paleta.AccentStrong, null);
        // El menú del botón derecho de los cuadros de texto, que Avalonia trae en inglés.
        Resources["StringTextFlyoutCutText"] = T("Cortar");
        Resources["StringTextFlyoutCopyText"] = T("Copiar");
        Resources["StringTextFlyoutPasteText"] = T("Pegar");
        // Botones de la barra: un botón desactivado se atenúa, sin fondo gris.
        Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
        Resources["ToggleButtonBackgroundDisabled"] = Brushes.Transparent;
        Resources["ButtonForegroundDisabled"] = Paleta.TextOff;
        // El texto de ayuda de un campo vacío: el de Avalonia, en oscuro, casi no se lee. Con «:empty», porque sin un estado la plantilla manda más que el estilo.
        var hint = new Style(x => x.OfType<Avalonia.Controls.TextBox>().Class(":empty").Template().OfType<Avalonia.Controls.TextBlock>().Name("PART_Placeholder"));
        hint.Setters.Add(new Setter(Avalonia.Visual.OpacityProperty, 1.0));
        hint.Setters.Add(new Setter(Avalonia.Controls.TextBlock.ForegroundProperty, Paleta.Hint));
        Styles.Add(hint);
    }

    private void AddHover(string kind, IBrush background, IBrush? border)
    {
        foreach (string state in new[] { ":pointerover", ":pressed" })
        {
            var style = new Style(x => x.OfType<Avalonia.Controls.Button>().Class(kind).Class(state).Template().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Name("PART_ContentPresenter"));
            style.Setters.Add(new Setter(Avalonia.Controls.Presenters.ContentPresenter.BackgroundProperty, background));
            if (border is not null) style.Setters.Add(new Setter(Avalonia.Controls.Presenters.ContentPresenter.BorderBrushProperty, border));
            Styles.Add(style);
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            string? autotest = Environment.GetEnvironmentVariable("CALIOPDF_PRUEBA");
            window.Receive(desktop.Args ?? []);
            if (string.IsNullOrEmpty(autotest)) SingleInstance.Listen(window.Receive);
            // En Mac, un PDF abierto desde el Finder o soltado en el Dock no llega como argumento, sino por este aviso.
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime arrivals)
                arrivals.Activated += (_, e) =>
                {
                    if (e is FileActivatedEventArgs { Files: { Count: > 0 } files }) window.Receive([.. files.Select(f => Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(f)).OfType<string>()]);
                };
            if (!string.IsNullOrEmpty(autotest)) window.RunAutotestOnStart(autotest);
        }
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>Colores de la app: claros y neutros, con un azul de acento. En oscuro, los mismos pinceles cambian de color, y lo que ya está pintado se repinta solo.
/// La página no entra: es papel, y para leerla de noche está el modo noche.</summary>
public static class Paleta
{
    private static readonly List<(SolidColorBrush Brush, Color Light, Color Dark)> All = [];
    private static SolidColorBrush Of(string light, string dark)
    {
        var brush = new SolidColorBrush(Color.Parse(light));
        All.Add((brush, Color.Parse(light), Color.Parse(dark)));
        return brush;
    }

    public static readonly Color Accent = Color.Parse("#1473E6");
    /// <summary>Fondo de botón, borde o icono. Para letra, <see cref="AccentInk"/>.</summary>
    public static readonly IBrush AccentBrush = Of("#1473E6", "#2B7DE9");
    public static readonly IBrush AccentStrong = Of("#0D66D0", "#4A93F0");
    public static readonly IBrush AccentInk = Of("#1473E6", "#7DB8FF");
    public static readonly IBrush AccentSoft = Of("#E5F0FD", "#1F3A5C");
    public static readonly IBrush Chrome = Of("#FFFFFF", "#2B2B2B");
    public static readonly IBrush ChromeAlt = Of("#F5F5F5", "#353535");
    public static readonly IBrush Hover = Of("#EBEBEB", "#424242");
    public static readonly IBrush Workspace = Of("#E4E4E4", "#1C1C1C");
    public static readonly IBrush Divider = Of("#DADADA", "#4A4A4A");
    public static readonly IBrush Field = Of("#FFFFFF", "#1F1F1F");
    public static readonly IBrush Checked = Of("#C9DFFA", "#2A4D7A"), CheckedHover = Of("#B7D3F7", "#335C91");
    public static readonly IBrush TextMain = Of("#2C2C2C", "#E8E8E8");
    public static readonly IBrush TextMuted = Of("#6E6E6E", "#ABABAB");
    public static readonly IBrush TextOff = Of("#B0B0B0", "#6B6B6B");
    public static readonly IBrush Hint = Of("#767676", "#9C9C9C");
    public static readonly IBrush Good = Of("#2D9D78", "#4FCB9F");
    public static readonly IBrush Warn = Of("#E68619", "#F2A650");
    public static readonly IBrush Bad = Of("#D7373F", "#FF8085");
    public static readonly IBrush RulerFill = Of("#E6F2F2F2", "#E6303030"), RulerLine = Of("#777777", "#8A8A8A"), RulerText = Of("#444444", "#CFCFCF");

    private static readonly Dictionary<string, (IBrush Tone, IBrush Soft)> Tones = [];
    /// <summary>Un color propio para un icono, y el mismo muy suave para su fondo. En oscuro, más claro: si no, no se distingue.</summary>
    public static (IBrush Tone, IBrush Soft) Tone(string color)
    {
        if (Tones.TryGetValue(color, out var known)) return known;
        Color c = Color.Parse(color);
        byte Up(byte v) => (byte)(v + (255 - v) * 0.42);
        var light = Color.FromRgb(Up(c.R), Up(c.G), Up(c.B));
        SolidColorBrush tone = Of(color, light.ToString()), soft = Of(new Color(31, c.R, c.G, c.B).ToString(), new Color(46, light.R, light.G, light.B).ToString());
        if (Dark) (tone.Color, soft.Color) = (light, new Color(46, light.R, light.G, light.B));
        return Tones[color] = (tone, soft);
    }

    public static bool Dark { get; private set; }

    /// <summary>Pone los colores del tema que haya ahora.</summary>
    public static void Follow(Application app)
    {
        Dark = app.ActualThemeVariant == ThemeVariant.Dark;
        foreach (var (brush, light, dark) in All) brush.Color = Dark ? dark : light;
    }

    /// <param name="theme">«claro», «oscuro» o «sistema».</param>
    public static void Set(Application app, string theme)
    {
        app.RequestedThemeVariant = theme switch { "oscuro" => ThemeVariant.Dark, "sistema" => ThemeVariant.Default, _ => ThemeVariant.Light };
        Follow(app);
    }
}

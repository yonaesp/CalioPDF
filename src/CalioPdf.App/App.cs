using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using CalioPdf.App.Views;

namespace CalioPdf.App;

public sealed class App : Application
{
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
            (ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<Views.MainWindow>().FirstOrDefault()?.SayFailure(e.Exception);
        };
        RequestedThemeVariant = ThemeVariant.Light;
        Styles.Add(new FluentTheme());
        Resources["SystemAccentColor"] = Paleta.Accent;
        Resources["SystemAccentColorLight1"] = Color.Parse("#3B8EEA");
        Resources["SystemAccentColorDark1"] = Color.Parse("#0D66D0");
        // Las tarjetas y filas conservan su fondo y se marcan con un borde o un tono suave, no con el gris de los botones.
        AddHover("card", Paleta.Chrome, Paleta.AccentBrush);
        AddHover("row", Paleta.Hover, null);
        AddHover("accent", new SolidColorBrush(Color.Parse("#0D66D0")), null);
        // El menú del botón derecho de los cuadros de texto, que Avalonia trae en inglés.
        Resources["StringTextFlyoutCutText"] = "Cortar";
        Resources["StringTextFlyoutCopyText"] = "Copiar";
        Resources["StringTextFlyoutPasteText"] = "Pegar";
        // Botones de la barra: un botón desactivado se atenúa, sin fondo gris.
        Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
        Resources["ToggleButtonBackgroundDisabled"] = Brushes.Transparent;
        Resources["ButtonForegroundDisabled"] = new SolidColorBrush(Color.Parse("#B0B0B0"));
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

/// <summary>Colores de la app: claros y neutros, con un azul de acento.</summary>
public static class Paleta
{
    public static readonly Color Accent = Color.Parse("#1473E6");
    public static readonly IBrush AccentBrush = new SolidColorBrush(Accent);
    public static readonly IBrush AccentSoft = new SolidColorBrush(Color.Parse("#E5F0FD"));
    public static readonly IBrush Chrome = new SolidColorBrush(Color.Parse("#FFFFFF"));
    public static readonly IBrush ChromeAlt = new SolidColorBrush(Color.Parse("#F5F5F5"));
    public static readonly IBrush Hover = new SolidColorBrush(Color.Parse("#EBEBEB"));
    public static readonly IBrush Workspace = new SolidColorBrush(Color.Parse("#E4E4E4"));
    public static readonly IBrush Divider = new SolidColorBrush(Color.Parse("#DADADA"));
    public static readonly IBrush TextMain = new SolidColorBrush(Color.Parse("#2C2C2C"));
    public static readonly IBrush TextMuted = new SolidColorBrush(Color.Parse("#6E6E6E"));
    public static readonly IBrush Good = new SolidColorBrush(Color.Parse("#2D9D78"));
    public static readonly IBrush Warn = new SolidColorBrush(Color.Parse("#E68619"));
    public static readonly IBrush Bad = new SolidColorBrush(Color.Parse("#D7373F"));
}

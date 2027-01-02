using Avalonia;

namespace CalioPdf.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Con permiso de administrador no se escribe nada en la carpeta del usuario, ni al fallar.
        bool printer = args is ["--poner-impresora", ..] or ["--quitar-impresora", ..];
        CrashLog.Off = printer;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(e.ExceptionObject as Exception, crash: true);
        TaskScheduler.UnobservedTaskException += (_, e) => { CrashLog.Write(e.Exception); e.SetObserved(); App.SayLost(e.Exception); };
        if (OperatingSystem.IsMacOS()) Mac.Cocoa.UseRegion();
        Texts.UseRegion();
        // Antes que nada: muchos textos se leen una sola vez.
        Texts.Use(Environment.GetEnvironmentVariable("CALIOPDF_IDIOMA") is { Length: > 0 } asked ? asked : Views.Preferences.ChosenLanguage() is { Length: > 0 } chosen ? chosen
            : Texts.FromSystem(OperatingSystem.IsMacOS() ? Mac.Cocoa.Language() : System.Globalization.CultureInfo.CurrentUICulture.Name is { Length: > 0 } name ? name : Linux.LinuxServices.Language()));
        if (printer) return Windows.VirtualPrinter.RunElevated(args[0] == "--poner-impresora", args.ElementAtOrDefault(1));
        if (CommandLine.Wants(args)) return CommandLine.Run(args);
        // Las pruebas con guion abren cada una su ventana.
        bool testing = Environment.GetEnvironmentVariable("CALIOPDF_PRUEBA") is { Length: > 0 };
        if (!testing && SingleInstance.HandOver(args)) return 0;
        if (OperatingSystem.IsWindows())
        {
            // Con doble clic en un PDF, la carpeta de trabajo es la suya, y Windows busca también ahí programas y bibliotecas: pueden venir en el mismo ZIP.
            args = [.. args.Select(a => !a.StartsWith("--", StringComparison.Ordinal) && File.Exists(a) ? Path.GetFullPath(a) : a)];
            Environment.CurrentDirectory = AppContext.BaseDirectory;
        }
        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception e)
        {
            CrashLog.Write(e, crash: true);
            throw;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder builder = AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
        return OperatingSystem.IsLinux() ? OnLinux(builder) : OperatingSystem.IsMacOS() ? OnMac(builder) : builder;
    }

    /// <summary>En las pruebas con guion, los menús se dibujan dentro de la ventana para que salgan en las capturas. Aparte y sin integrar en quien
    /// lo llama: en Windows, Avalonia.X11 no se instala (tools/Cierre), y nombrarlo en el arranque impide abrir la app.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static AppBuilder OnLinux(AppBuilder builder) => builder.With(new X11PlatformOptions { OverlayPopups = Environment.GetEnvironmentVariable("CALIOPDF_PRUEBA") is { Length: > 0 } });

    /// <summary>Lo mismo en Mac: Avalonia.Native tampoco se instala en Windows.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static AppBuilder OnMac(AppBuilder builder) => builder.With(new AvaloniaNativePlatformOptions { OverlayPopups = Environment.GetEnvironmentVariable("CALIOPDF_PRUEBA") is { Length: > 0 } });
}

/// <summary>Deja el error en la carpeta de datos, en errores.log, para poder mandarlo.</summary>
internal static class CrashLog
{
    public static string Folder => CalioPdf.Core.Brand.DataFolder;

    /// <summary>Está si el programa se cerró de golpe; se quita al volver a abrirlo.</summary>
    private static string Mark => Path.Combine(Folder, "cierre-de-golpe");

    /// <summary>Con permiso de administrador no se escribe en la carpeta del usuario: otro programa suyo podría haberla cambiado por un enlace a un fichero del sistema.</summary>
    public static bool Off { get; set; }

    public static bool TakeCrash()
    {
        try { if (!File.Exists(Mark)) return false; File.Delete(Mark); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void Write(Exception? e, bool crash = false)
    {
        if (e is null || Off) return;
        try
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(Path.Combine(Folder, "errores.log"), string.Create(System.Globalization.CultureInfo.InvariantCulture, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e}\n\n"));
            if (crash) File.WriteAllText(Mark, "");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

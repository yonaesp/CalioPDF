using Avalonia;

namespace CalioPdf.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { CrashLog.Write(e.Exception); e.SetObserved(); };
        if (args is ["--poner-impresora"] or ["--quitar-impresora"]) return Windows.VirtualPrinter.RunElevated(args[0] == "--poner-impresora");
        if (CommandLine.Wants(args)) return CommandLine.Run(args);
        // Las pruebas con guion abren cada una su ventana.
        bool testing = Environment.GetEnvironmentVariable("CALIOPDF_PRUEBA") is { Length: > 0 };
        if (!testing && SingleInstance.HandOver(args)) return 0;
        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
            throw;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder builder = AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
        return OperatingSystem.IsLinux() ? OnLinux(builder) : builder;
    }

    /// <summary>En las pruebas con guion, los menús se dibujan dentro de la ventana para que salgan en las capturas. Aparte y sin integrar en quien
    /// lo llama: en Windows, Avalonia.X11 no se instala (tools/Cierre), y nombrarlo en el arranque impide abrir la app.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static AppBuilder OnLinux(AppBuilder builder) => builder.With(new X11PlatformOptions { OverlayPopups = Environment.GetEnvironmentVariable("CALIOPDF_PRUEBA") is { Length: > 0 } });
}

/// <summary>Deja el error en la carpeta de datos, en errores.log, para poder mandarlo.</summary>
internal static class CrashLog
{
    public static string Folder => CalioPdf.Core.Brand.DataFolder;

    public static void Write(Exception? e)
    {
        if (e is null) return;
        try
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(Path.Combine(Folder, "errores.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e}\n\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

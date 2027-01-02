using System.IO.Pipes;
using System.Text;

namespace CalioPdf.App;

/// <summary>Una sola ventana: el segundo PDF que se abre desde el Explorador va a una pestaña de la que ya está abierta. También junta los
/// ficheros cuando se eligen varios y el Explorador lanza el programa una vez por cada uno.</summary>
internal static class SingleInstance
{
    // La de la Store y la descargada pueden estar las dos: cada una, con su ventana.
    private static string Name => $"{Brand.Id}{(Store.Packaged ? "-tienda" : "")}-{Environment.UserName}-{(OperatingSystem.IsWindows() ? System.Diagnostics.Process.GetCurrentProcess().SessionId : 0)}";
    private static Mutex? _owner;
    private static FileStream? _held;

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);

    /// <summary>Entrega los argumentos a la ventana abierta. False: no la hay, y esta es la primera.</summary>
    public static bool HandOver(string[] args)
    {
        Brand.CloseDataFolder();
        // En Mac no hay más que una, y los ficheros le llegan por un aviso del sistema (App.cs).
        if (OperatingSystem.IsMacOS()) return false;
        bool first;
        // En Linux, compilada a código máquina, el cierre con nombre de .NET solo vale dentro del mismo proceso: se usa un fichero cogido.
        if (Brand.Linux)
        {
            try { _held = new FileStream(Path.Combine(Directory.CreateDirectory(Brand.DataFolder).FullName, "abierta"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); first = true; }
            catch (IOException) { first = false; }
            catch (UnauthorizedAccessException) { first = true; }
        }
        else _owner = new Mutex(true, "Local\\" + Name, out first);
        if (first) return false;
        try
        {
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            // La otra puede estar todavía arrancando.
            pipe.Connect(6000);
            // Sin este permiso, Windows deja la ventana detrás de las demás y solo parpadea en la barra.
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(-1);
            pipe.Write(Encoding.UTF8.GetBytes(string.Join('\0', args.Select(a => a.StartsWith("--", StringComparison.Ordinal) || !File.Exists(a) ? a : Path.GetFullPath(a)))));
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { return false; }
    }

    public static void Listen(Action<string[]> received)
    {
        if (OperatingSystem.IsMacOS()) return;
        static NamedPipeServerStream Open() => new(Name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
        var thread = new Thread(() =>
        {
            NamedPipeServerStream? next = null;
            while (true)
            {
                try
                {
                    using NamedPipeServerStream pipe = next ?? Open();
                    next = null;
                    pipe.WaitForConnection();
                    // El siguiente se abre antes de leer este: al elegir varios ficheros en el Explorador llegan todos a la vez, y sin nadie escuchando se pierde alguno.
                    next = Open();
                    using var reader = new StreamReader(pipe, Encoding.UTF8);
                    received(reader.ReadToEnd().Split('\0', StringSplitOptions.RemoveEmptyEntries));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
            }
        }) { IsBackground = true, Name = "Otra ventana" };
        thread.Start();
    }
}

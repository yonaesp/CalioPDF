using CalioPdf.Core.Documents;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CalioPdf.App.Windows;

public enum ScanSource { Glass, Feeder, FeederBothSides }
public enum ScanColor { Color = 1, Gray = 2, Text = 4 }
public sealed record ScanDevice(string Id, string Name, bool HasFeeder, bool HasDuplex, bool HasGlass);
/// <param name="Width">El papel, en pulgadas; 0, todo el cristal.</param>
public sealed record ScanRequest(ScanDevice Device, ScanSource Source, ScanColor Color, int Dpi, double Width, double Height);
/// <summary>Un motivo ya escrito para quien usa la app.</summary>
public sealed class ScanException(string message) : Exception(message);

public interface IScanner
{
    IReadOnlyList<ScanDevice> Devices();
    /// <summary>Escanea y deja cada hoja en un fichero. Con el alimentador, todas las que haya; con el cristal, una.</summary>
    IReadOnlyList<string> Scan(ScanRequest request, string folder, Action<int> page, CancellationToken cancel);
}

/// <summary>El escáner por WIA, que es lo que traen todos con su controlador de Windows.</summary>
[SupportedOSPlatform("windows")]
public sealed class WiaScanner : IScanner
{
    private const string Jpeg = "{B96B3CAE-0728-11D3-9D7B-0000F81EF32E}", Bmp = "{B96B3CAB-0728-11D3-9D7B-0000F81EF32E}";
    private const int IsScanner = 1, Feeder = 1, Glass = 2, Duplex = 4;
    private const int PaperEmpty = unchecked((int)0x80210003);

    /// <summary>WIA es COM de un solo hilo: todo se hace en uno propio, para no parar la ventana.</summary>
    private static TMade Apart<TMade>(Func<TMade> work)
    {
        TMade result = default!;
        Exception? failure = null;
        var thread = new Thread(() => { try { result = work(); } catch (Exception e) { failure = e; } }) { IsBackground = true, Name = T("Escáner") };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is ScanException or OperationCanceledException) throw failure;
        if (failure is COMException com) throw new ScanException(Explain(com.HResult));
        if (failure is not null) throw new ScanException(T("el escáner no responde como se esperaba: ") + Reason.Of(failure));
        return result;
    }

    private static string Explain(int code) => unchecked((uint)code) switch
    {
        0x80210002 => T("hay un atasco de papel en el alimentador."),
        0x80210003 => T("no hay papel en el alimentador."),
        0x80210004 => T("hay un problema con el papel del alimentador."),
        0x80210005 => T("el escáner está apagado o desconectado."),
        0x80210006 => T("el escáner está ocupado. Prueba dentro de un momento."),
        0x80210007 => T("el escáner se está calentando. Prueba dentro de un momento."),
        0x80210008 => T("el escáner necesita que lo mires: puede tener la tapa abierta."),
        0x8021000A => T("se ha perdido la conexión con el escáner."),
        0x8021000D => T("el escáner está bloqueado: mira si tiene puesto el seguro de transporte."),
        0x80210015 => T("no se encuentra ningún escáner."),
        0x80210016 => T("la tapa del escáner está abierta."),
        _ => T($"el escáner ha dado el error {unchecked((uint)code):X8}.")
    };

    private static Automation Manager() => Automation.Create("WIA.DeviceManager") ?? throw new ScanException(T("este Windows no tiene el servicio de escáneres (WIA)."));

    private static object? Read(Automation properties, int id) { string key = id.ToString(); return properties.Call("Exists", key) is true ? properties.Child("Item", key).Get("Value") : null; }
    /// <summary>No todos los escáneres dejan cambiar todo: lo que no admiten se queda como está.</summary>
    private static bool Write(Automation properties, int id, int value)
    {
        string key = id.ToString();
        try { if (properties.Call("Exists", key) is not true) return false; properties.Child("Item", key).Set("Value", value); return true; }
        catch (Exception e) when (e is COMException or ArgumentException) { return false; }
    }

    private static Automation Transfer(Automation item, string format) => item.Call("Transfer", format) as Automation ?? throw new COMException("Transfer");

    public IReadOnlyList<ScanDevice> Devices() => Apart(() =>
    {
        var found = new List<ScanDevice>();
        using Automation manager = Manager();
        Automation infos = manager.Child("DeviceInfos");
        for (int n = 1; n <= (int)infos.Get("Count")!; n++)
        {
            Automation info = infos.Child("Item", n);
            if ((int)info.Get("Type")! != IsScanner) continue;
            string name = (string)info.Child("Properties").Child("Item", "Name").Get("Value")!;
            int can = Glass;
            try { can = info.Call("Connect") is Automation on && Read(on.Child("Properties"), 3086) is { } c ? Convert.ToInt32(c) : Glass; }
            catch (COMException) { /* Apagado: sale en la lista y al escanear se dice. */ }
            found.Add(new ScanDevice((string)info.Get("DeviceID")!, name, (can & Feeder) != 0, (can & Duplex) != 0, (can & Glass) != 0 || (can & Feeder) == 0));
        }
        return (IReadOnlyList<ScanDevice>)found;
    });

    public IReadOnlyList<string> Scan(ScanRequest request, string folder, Action<int> page, CancellationToken cancel) => Apart(() =>
    {
        using Automation manager = Manager();
        Automation infos = manager.Child("DeviceInfos");
        Automation? device = null;
        for (int n = 1; n <= (int)infos.Get("Count")!; n++) if (infos.Child("Item", n) is var info && (string)info.Get("DeviceID")! == request.Device.Id) device = info.Call("Connect") as Automation;
        if (device is null) throw new ScanException(T("ese escáner ya no está conectado."));
        bool feeds = request.Source != ScanSource.Glass;
        Automation settings = device.Child("Properties");
        Write(settings, 3088, request.Source switch { ScanSource.Glass => Glass, ScanSource.Feeder => Feeder, _ => Feeder | Duplex });
        if (feeds) Write(settings, 3096, 1);
        Automation item = device.Child("Items").Child("Item", 1), picture = item.Child("Properties");
        // El color va antes que los puntos: al cambiarlo, el escáner pone los suyos.
        Write(picture, 6146, (int)request.Color);
        Write(picture, 6147, request.Dpi);
        Write(picture, 6148, request.Dpi);
        if (request.Width > 0)
        {
            Write(picture, 6149, 0);
            Write(picture, 6150, 0);
            Write(picture, 6151, (int)(request.Width * request.Dpi));
            Write(picture, 6152, (int)(request.Height * request.Dpi));
        }
        var made = new List<string>();
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            page(made.Count + 1);
            Automation image;
            try
            {
                try { image = Transfer(item, request.Color == ScanColor.Text ? Bmp : Jpeg); }
                catch (Exception e) when (e is ArgumentException || e is COMException { HResult: unchecked((int)0x80070057) or unchecked((int)0x8021000C) }) { image = Transfer(item, Bmp); }
            }
            // Se ha acabado el papel: así termina el alimentador, no es un fallo.
            catch (COMException e) when (e.HResult == PaperEmpty && made.Count > 0) { break; }
            string path = Path.Combine(folder, $"{DateTime.Now:HHmmssfff}-{made.Count + 1:000}.{((string)image.Get("FileExtension")!).ToLowerInvariant()}");
            image.Call("SaveFile", path);
            // Una hoja en color son 25 MB: no se guardan todas hasta el final.
            image.Dispose();
            made.Add(path);
            if (!feeds) break;
        }
        return (IReadOnlyList<string>)made;
    });
}

/// <summary>Para las pruebas en el servidor: «escanea» las imágenes de una carpeta.</summary>
public sealed class PretendScanner(string images) : IScanner
{
    private int _next;
    public IReadOnlyList<ScanDevice> Devices() => [new("prueba", "Escáner de prueba", true, true, true)];
    public IReadOnlyList<string> Scan(ScanRequest request, string folder, Action<int> page, CancellationToken cancel)
    {
        string[] all = [.. Directory.GetFiles(images).Order()];
        string[] now = request.Source == ScanSource.Glass ? [all[_next++ % all.Length]] : all;
        return [.. now.Select((f, n) => { page(n + 1); string to = Path.Combine(folder, $"{Guid.NewGuid():N}{Path.GetExtension(f)}"); File.Copy(f, to); return to; })];
    }
}

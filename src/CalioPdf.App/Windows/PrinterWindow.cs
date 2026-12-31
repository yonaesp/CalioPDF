using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SDP = System.Drawing.Printing;

namespace CalioPdf.App.Windows;

/// <summary>La ventana de propiedades que trae cada impresora (calidad, grapado, bandejas…). Lo elegido viaja en su DEVMODE, que cada fabricante rellena a su manera: aquí no se toca, solo se guarda y se le devuelve.</summary>
[SupportedOSPlatform("windows")]
internal static class PrinterWindow
{
    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode)] private static extern bool OpenPrinter(string name, out IntPtr printer, IntPtr defaults);
    [DllImport("winspool.drv")] private static extern bool ClosePrinter(IntPtr printer);
    [DllImport("winspool.drv", EntryPoint = "DocumentPropertiesW", CharSet = CharSet.Unicode)] private static extern int DocumentProperties(IntPtr owner, IntPtr printer, string name, IntPtr output, IntPtr input, uint mode);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("gdi32.dll")] public static extern int GetDeviceCaps(IntPtr dc, int index);
    [DllImport("gdi32.dll")] public static extern int SaveDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern bool RestoreDC(IntPtr dc, int saved);
    [DllImport("gdi32.dll")] public static extern int IntersectClipRect(IntPtr dc, int left, int top, int right, int bottom);

    private const uint Out = 2, Prompt = 4, In = 8;

    /// <summary>Enseña la ventana. Nada si se cancela o la impresora no tiene.</summary>
    /// <param name="device">Lo elegido antes.</param>
    public static byte[]? Ask(IntPtr owner, string printer, byte[]? device)
    {
        if (!OpenPrinter(printer, out IntPtr handle, 0)) return null;
        IntPtr before = 0, after = 0;
        try
        {
            int size = DocumentProperties(owner, handle, printer, 0, 0, 0);
            if (size <= 0) return null;
            size = Math.Max(size, device?.Length ?? 0) + 64;
            (before, after) = (Marshal.AllocHGlobal(size), Marshal.AllocHGlobal(size));
            if (device is not null) Marshal.Copy(device, 0, before, device.Length);
            else if (DocumentProperties(owner, handle, printer, before, 0, Out) < 0) return null;
            if (DocumentProperties(owner, handle, printer, after, before, In | Out | Prompt) != 1) return null;
            // dmSize y dmDriverExtra: lo común y lo del fabricante.
            int used = (ushort)Marshal.ReadInt16(after, 68) + (ushort)Marshal.ReadInt16(after, 70);
            if (used < 72 || used > size) return null;
            var chosen = new byte[used];
            Marshal.Copy(after, chosen, 0, used);
            return chosen;
        }
        finally
        {
            if (before != 0) Marshal.FreeHGlobal(before);
            if (after != 0) Marshal.FreeHGlobal(after);
            ClosePrinter(handle);
        }
    }

    /// <summary>Pasa lo elegido a un trabajo de .NET.</summary>
    public static void Put(SDP.PrinterSettings? settings, SDP.PageSettings? page, byte[] device)
    {
        IntPtr handle = GlobalAlloc(0x42, (nuint)device.Length);
        if (handle == 0) return;
        try
        {
            IntPtr at = GlobalLock(handle);
            if (at == 0) return;
            Marshal.Copy(device, 0, at, device.Length);
            GlobalUnlock(handle);
            settings?.SetHdevmode(handle);
            page?.SetHdevmode(handle);
        }
        finally { GlobalFree(handle); }
    }
}

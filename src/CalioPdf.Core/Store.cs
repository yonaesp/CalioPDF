using System.Runtime.InteropServices;

namespace CalioPdf.Core;

/// <summary>Si el programa viene de la Microsoft Store. Dentro de su paquete, Windows desvía a un sitio aparte lo que se escribe en %LOCALAPPDATA% y en
/// %TEMP%, y los demás programas no lo ven: el correo no encontraría el adjunto. Por eso allí se usan las carpetas propias del paquete, que sí son de verdad.</summary>
public static class Store
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetCurrentPackageFamilyName(ref int length, char[]? name);

    private static readonly string? Family = Find();
    public static bool Packaged => Family is not null;
    /// <summary>La carpeta del paquete en este equipo. Se borra al desinstalar. Null si no viene de la Store.</summary>
    internal static string? Folder { get; } = Family is null ? null : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", Family);

    private static string? Find()
    {
        // Para probarlo sin instalar el paquete.
        if (Environment.GetEnvironmentVariable("CALIOPDF_TIENDA") is { Length: > 0 } test) return test;
        if (!OperatingSystem.IsWindows()) return null;
        int length = 0;
        // Sin paquete contesta 15700 (APPMODEL_ERROR_NO_PACKAGE) y deja la longitud a 0.
        GetCurrentPackageFamilyName(ref length, null);
        if (length <= 1) return null;
        var name = new char[length];
        return GetCurrentPackageFamilyName(ref length, name) == 0 ? new string(name, 0, length - 1) : null;
    }
}

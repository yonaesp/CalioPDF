using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace CalioPdf.Core.Documents;

/// <summary>La marca que pone un Mac a lo que llega de internet (el atributo <c>com.apple.quarantine</c>).</summary>
[SupportedOSPlatform("macos")]
internal static class Quarantine
{
    private const string Lib = "/usr/lib/libSystem.dylib", Name = "com.apple.quarantine";
    [DllImport(Lib, SetLastError = true)] private static extern nint getxattr([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, byte[]? value, nint size, uint position, int options);
    [DllImport(Lib, SetLastError = true)] private static extern int setxattr([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, byte[] value, nint size, uint position, int options);

    private const int NotThere = 93; // ENOATTR

    /// <summary>Si no se puede mirar, cuenta como que la tiene.</summary>
    public static bool Has(string path) => getxattr(path, Name, null, 0, 0, 0) >= 0 || Marshal.GetLastPInvokeError() != NotThere;

    public static void Put(string path)
    {
        byte[] value = Encoding.ASCII.GetBytes($"0081;{DateTimeOffset.UtcNow.ToUnixTimeSeconds():x8};{Brand.Name};");
        _ = setxattr(path, Name, value, value.Length, 0, 0); // un disco que no la admite se queda sin ella, como en Windows
    }
}

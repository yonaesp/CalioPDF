using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CalioPdf.App.Mac;

/// <summary>Lo justo para llamar a las bibliotecas del Mac (AppKit y PDFKit) sin otra dependencia. Todo, desde el hilo de la ventana.</summary>
[SupportedOSPlatform("macos")]
internal static class Cocoa
{
    [StructLayout(LayoutKind.Sequential)] public struct Box { public double X, Y, Width, Height; }

    private const string Lib = "/usr/lib/libobjc.A.dylib", Call = "objc_msgSend";
    [DllImport(Lib)] private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Lib)] private static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Lib, EntryPoint = Call)] private static extern IntPtr Msg(IntPtr to, IntPtr what);
    [DllImport(Lib, EntryPoint = Call)] private static extern IntPtr Msg(IntPtr to, IntPtr what, IntPtr a);
    [DllImport(Lib, EntryPoint = Call)] private static extern IntPtr Msg(IntPtr to, IntPtr what, IntPtr a, IntPtr b);
    [DllImport(Lib, EntryPoint = Call)] private static extern IntPtr Msg(IntPtr to, IntPtr what, IntPtr a, nint b, [MarshalAs(UnmanagedType.I1)] bool c);
    [DllImport(Lib, EntryPoint = Call)] private static extern IntPtr Msg(IntPtr to, IntPtr what, [MarshalAs(UnmanagedType.LPUTF8Str)] string a);
    [DllImport(Lib, EntryPoint = Call)] private static extern void MsgBox(IntPtr to, IntPtr what, Box a, nint b);
    [DllImport(Lib, EntryPoint = Call)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool MsgIs(IntPtr to, IntPtr what);
    [DllImport(Lib, EntryPoint = Call)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool MsgIs(IntPtr to, IntPtr what, IntPtr a);

    private static readonly IntPtr AppKit = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
    public static void Need(string framework) => NativeLibrary.Load($"/System/Library/Frameworks/{framework}.framework/{framework}");

    public static IntPtr Class(string name) => objc_getClass(name) is var found && found != IntPtr.Zero ? found : throw new NotSupportedException(T($"este Mac no tiene {name}."));
    public static IntPtr Send(IntPtr to, string what) => Msg(to, sel_registerName(what));
    public static IntPtr Send(IntPtr to, string what, IntPtr a) => Msg(to, sel_registerName(what), a);
    public static IntPtr Send(IntPtr to, string what, IntPtr a, IntPtr b) => Msg(to, sel_registerName(what), a, b);
    public static IntPtr Send(IntPtr to, string what, IntPtr a, nint b, bool c) => Msg(to, sel_registerName(what), a, b, c);
    public static void Send(IntPtr to, string what, Box a, nint b) => MsgBox(to, sel_registerName(what), a, b);
    public static bool Is(IntPtr to, string what) => MsgIs(to, sel_registerName(what));
    public static bool Is(IntPtr to, string what, IntPtr a) => MsgIs(to, sel_registerName(what), a);

    public static IntPtr App => Send(Class("NSApplication"), "sharedApplication");
    public static IntPtr Text(string text) => Msg(Class("NSString"), sel_registerName("stringWithUTF8String:"), text);
    public static IntPtr FileUrl(string path) => Send(Class("NSURL"), "fileURLWithPath:", Text(path));
    public static string? Read(IntPtr text) => text == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Send(text, "UTF8String"));

    /// <summary>El idioma y la región elegidos en el Mac («es_ES»). .NET no los coge, y pondría los números y las fechas a la americana.</summary>
    public static void UseRegion()
    {
        string name = (Read(Send(Send(Class("NSUserDefaults"), "standardUserDefaults"), "stringForKey:", Text("AppleLocale"))) ?? "").Split('@')[0].Replace('_', '-');
        try { if (name.Length > 0) System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(name); }
        catch (System.Globalization.CultureNotFoundException) { }
    }

    /// <summary>El primero de los idiomas elegidos en el Mac («de-AT»). La región puede ser otra.</summary>
    public static string Language()
    {
        IntPtr all = Send(Class("NSLocale"), "preferredLanguages");
        return all == IntPtr.Zero || Send(all, "count") == IntPtr.Zero ? "en" : Read(Send(all, "firstObject")) ?? "en";
    }

    public static IntPtr New(string name) => Send(Send(Class(name), "alloc"), "init");
    /// <summary>Un texto con nombre propio de AppKit, como <c>NSPrintJobSavingURL</c>.</summary>
    public static IntPtr Constant(string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(AppKit, name));
}

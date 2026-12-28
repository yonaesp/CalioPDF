using System.Diagnostics;

namespace CalioPdf.App.Windows;

/// <summary>Enseña una carpeta en el Explorador. Siempre con la ruta entera del programa: solo con su nombre, Windows puede ejecutar antes un «explorer.exe» que venga junto al PDF.</summary>
internal static class Explorer
{
    public static void Open(string folder) => Run($"\"{folder}\"");

    /// <summary>La carpeta del fichero, con él ya marcado.</summary>
    public static void Select(string file) => Run($"/select,\"{file}\"");

    private static void Run(string what)
    {
        string program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        try { using var _ = Process.Start(new ProcessStartInfo(program, what) { UseShellExecute = false }); }
        catch (System.ComponentModel.Win32Exception e) { CrashLog.Write(e); }
    }
}

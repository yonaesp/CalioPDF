using System.ComponentModel;
using System.Diagnostics;

namespace CalioPdf.App.Windows;

/// <summary>Nuestra impresora: lo que se imprima en ella desde cualquier programa se abre aquí. Usa el controlador «Microsoft Print to PDF»
/// que ya trae Windows, con un puerto que escribe siempre en el mismo fichero; la app lo recoge de ahí.</summary>
internal static class VirtualPrinter
{
    public const string Name = Brand.Name;
    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Brand.Id);
    public static string Tray => Environment.GetEnvironmentVariable("CALIOPDF_BANDEJA") is { Length: > 0 } test ? test : Path.Combine(Folder, "impreso.pdf");

    /// <summary>La de la Store no la ofrece: ponerla pide ser administrador, y al desinstalar se quedaría puesta.</summary>
    public static bool Available => !Store.Packaged;

    public static bool Installed
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Print\Printers\{Name}");
            return key is not null;
        }
    }

    private static string InstallScript => $$"""
        $ErrorActionPreference = 'Stop'
        try {
          $folder = '{{Folder}}'; $port = '{{Path.Combine(Folder, "impreso.pdf")}}'; $driver = 'Microsoft Print To PDF'
          New-Item -ItemType Directory -Force -Path $folder | Out-Null
          & icacls.exe $folder /grant '*S-1-5-32-545:(OI)(CI)M' | Out-Null
          if (-not (Get-PrinterDriver -Name $driver -ErrorAction SilentlyContinue)) {
            Enable-WindowsOptionalFeature -Online -FeatureName Printing-PrintToPDFServices-Features -NoRestart | Out-Null
            if (-not (Get-PrinterDriver -Name $driver -ErrorAction SilentlyContinue)) { Add-PrinterDriver -Name $driver }
          }
          if (-not (Get-PrinterPort -Name $port -ErrorAction SilentlyContinue)) { Add-PrinterPort -Name $port }
          if (-not (Get-Printer -Name '{{Name}}' -ErrorAction SilentlyContinue)) { Add-Printer -Name '{{Name}}' -DriverName $driver -PortName $port }
          exit 0
        } catch { [Console]::Error.WriteLine($_.ToString()); exit 3 }
        """;

    private static string RemoveScript => $$"""
        Remove-Printer -Name '{{Name}}' -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 500
        Remove-PrinterPort -Name '{{Path.Combine(Folder, "impreso.pdf")}}' -ErrorAction SilentlyContinue
        exit 0
        """;

    /// <summary>Pide permiso de administrador una vez. Devuelve el motivo si no se ha podido.</summary>
    public static async Task<string?> ChangeAsync(bool install)
    {
        try
        {
            // El permiso lo pide esta misma app, con su nombre: un PowerShell oculto y codificado que pide ser administrador es lo que un antivirus para.
            using Process? run = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, install ? "--poner-impresora" : "--quitar-impresora") { UseShellExecute = true, Verb = "runas" });
            if (run is null) return "Windows no ha dejado ponerla.";
            await run.WaitForExitAsync();
            return Installed == install ? null : install ? "Windows no ha podido crear la impresora. Mira que «Microsoft Print to PDF» esté en tus impresoras." : "Windows no ha podido quitarla. Quítala desde Configuración, Impresoras.";
        }
        catch (Win32Exception) { return "Hace falta permiso de administrador, y no se ha dado."; }
    }

    /// <summary>La parte que ya va como administrador: <c>--poner-impresora</c> o <c>--quitar-impresora</c>. El motivo de un fallo queda en errores.log.</summary>
    public static int RunElevated(bool install)
    {
        if (!OperatingSystem.IsWindows()) return 2;
        try
        {
            string shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            using Process run = Process.Start(new ProcessStartInfo(shell, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"& ([ScriptBlock]::Create([Console]::In.ReadToEnd()))\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
            })!;
            run.StandardInput.Write(install ? InstallScript : RemoveScript);
            run.StandardInput.Close();
            string error = run.StandardError.ReadToEnd();
            run.WaitForExit();
            if (run.ExitCode != 0) CrashLog.Write(new InvalidOperationException($"Impresora «{Name}», código {run.ExitCode}: {error}"));
            return run.ExitCode;
        }
        catch (Exception e) when (e is Win32Exception or IOException) { CrashLog.Write(e); return 3; }
    }

    /// <summary>Si hay algo impreso y ya está entero, lo saca de la bandeja.</summary>
    public static byte[]? Take()
    {
        string tray = Tray;
        try
        {
            if (!File.Exists(tray) || new FileInfo(tray).Length < 100) return null;
            byte[] data;
            // Mientras Windows sigue escribiendo, el fichero no se deja abrir en exclusiva.
            using (var file = new FileStream(tray, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                data = new byte[file.Length];
                file.ReadExactly(data);
            }
            if (data.AsSpan(Math.Max(0, data.Length - 1024)).IndexOf("%%EOF"u8) < 0) return null;
            File.Delete(tray);
            return data;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

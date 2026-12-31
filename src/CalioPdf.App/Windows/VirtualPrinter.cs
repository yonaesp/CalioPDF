using System.ComponentModel;
using System.Diagnostics;

namespace CalioPdf.App.Windows;

/// <summary>Un documento que llega de la impresora.</summary>
/// <param name="Data">Nada, si no hay manera de recogerlo.</param>
/// <param name="Finish">Lo quita de la cola de Windows. Se llama cuando ya está guardado o a la vista: si algo falla antes, sigue ahí.</param>
internal sealed record Printed(byte[]? Data, string Document, Action Finish);

/// <summary>Nuestra impresora: lo que se imprima en ella desde cualquier programa se abre aquí. Usa el controlador «Microsoft Print to PDF»
/// que ya trae Windows, con un puerto que escribe siempre en el mismo fichero; la app lo recoge de ahí. Dos seguidos se pisan en ese fichero: por eso la cola
/// conserva lo impreso, y los que se hayan pisado se vuelven a imprimir de uno en uno.</summary>
internal static class VirtualPrinter
{
    public static string Name => Brand.Name;
    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Brand.Id);
    public static string Tray => Environment.GetEnvironmentVariable("CALIOPDF_BANDEJA") is { Length: > 0 } test ? test : Path.Combine(Folder, "impreso.pdf");

    /// <summary>La de la Store no la ofrece: ponerla pide ser administrador, y al desinstalar se quedaría puesta.</summary>
    public static bool Available => !Store.Packaged && !OperatingSystem.IsMacOS() && !Brand.Linux;

    public static bool Installed
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Print\Printers\{Name}");
            return key is not null;
        }
    }

    /// <summary>La cola conserva lo impreso hasta que la app lo recoge. Las que puso la 1.1.0 y anteriores, no.</summary>
    public static bool KeepsJobs
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Print\Printers\{Name}");
            return key?.GetValue("Attributes") is int attributes && (attributes & 0x100) != 0;
        }
    }

    /// <summary>Hay una bandeja que atender: la impresora está puesta, o es una prueba.</summary>
    public static bool Attended => Installed || Environment.GetEnvironmentVariable("CALIOPDF_BANDEJA") is { Length: > 0 };

    /// <summary>Solo los módulos de Windows: el usuario tiene los suyos en Documentos, y aquí se va como administrador.</summary>
    private const string OnlyWindows = "$env:PSModulePath = \"$PSHOME\\Modules\"\n";

    /// <param name="user">El identificador de quien la pone. La bandeja es solo suya: lo que imprime no lo puede leer otra cuenta del equipo.</param>
    private static string InstallScript(string user) => OnlyWindows + $$"""
        $ErrorActionPreference = 'Stop'
        try {
          $folder = '{{Folder}}'; $port = '{{Path.Combine(Folder, "impreso.pdf")}}'; $driver = 'Microsoft Print To PDF'
          $icacls = "$env:SystemRoot\System32\icacls.exe"
          # Si la carpeta ya estaba, solo vale si es de Windows o de un administrador: otra cuenta podría haberla puesto antes para leer lo que se imprime.
          if (Test-Path $folder) {
            $owner = (New-Object Security.Principal.NTAccount((Get-Acl $folder).Owner)).Translate([Security.Principal.SecurityIdentifier]).Value
            if ($owner -notin 'S-1-5-32-544', 'S-1-5-18', '{{user}}') { throw "$folder es de otra cuenta ($owner)" }
          }
          New-Item -ItemType Directory -Force -Path $folder | Out-Null
          if ((Get-Item -Force $folder).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "$folder es un enlace a otra carpeta" }
          & $icacls $folder /setowner '*S-1-5-32-544' | Out-Null
          # Los permisos se ponen nuevos y enteros: si una versión de antes, u otra cuenta, había dejado alguno, se va.
          $acl = New-Object Security.AccessControl.DirectorySecurity
          $acl.SetAccessRuleProtection($true, $false)
          foreach ($one in 'S-1-5-18=FullControl', 'S-1-5-32-544=FullControl', '{{user}}=Modify') {
            $who, $what = $one.Split('=')
            $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule((New-Object Security.Principal.SecurityIdentifier($who)), $what, 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
          }
          [IO.Directory]::SetAccessControl($folder, $acl)
          # Y lo que ya hubiera dentro, con esos mismos.
          & $icacls "$folder\*" /reset /T /C /Q 2>&1 | Out-Null
          if (-not (Get-PrinterDriver -Name $driver -ErrorAction SilentlyContinue)) {
            Enable-WindowsOptionalFeature -Online -FeatureName Printing-PrintToPDFServices-Features -NoRestart | Out-Null
            if (-not (Get-PrinterDriver -Name $driver -ErrorAction SilentlyContinue)) { Add-PrinterDriver -Name $driver }
          }
          if (-not (Get-PrinterPort -Name $port -ErrorAction SilentlyContinue)) { Add-PrinterPort -Name $port }
          if (-not (Get-Printer -Name '{{Name}}' -ErrorAction SilentlyContinue)) { Add-Printer -Name '{{Name}}' -DriverName $driver -PortName $port }
          Set-Printer -Name '{{Name}}' -KeepPrintedJobs $true
          exit 0
        } catch { [Console]::Error.WriteLine($_.ToString()); exit 3 }
        """;

    private static string RemoveScript => OnlyWindows + $$"""
        Get-PrintJob -PrinterName '{{Name}}' -ErrorAction SilentlyContinue | Remove-PrintJob -ErrorAction SilentlyContinue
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
            if (!OperatingSystem.IsWindows()) return T("Solo se puede en Windows.");
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            using Process? run = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, install ? $"--poner-impresora {me.User}" : "--quitar-impresora") { UseShellExecute = true, Verb = "runas" });
            if (run is null) return T("Windows no ha dejado ponerla.");
            await run.WaitForExitAsync();
            if (Installed != install) CrashLog.Write(new InvalidOperationException(T($"Impresora «{Name}»: código {run.ExitCode}")));
            return Installed == install ? null : install ? T("Windows no ha podido crear la impresora. Mira que «Microsoft Print to PDF» esté en tus impresoras.") : T("Windows no ha podido quitarla. Quítala desde Configuración, Impresoras.");
        }
        catch (Win32Exception) { return T("Hace falta permiso de administrador, y no se ha dado."); }
    }

    /// <summary>La parte que ya va como administrador: <c>--poner-impresora</c> o <c>--quitar-impresora</c>. El código de un fallo lo apunta quien la lanza.</summary>
    public static int RunElevated(bool install, string? user)
    {
        if (!OperatingSystem.IsWindows()) return 2;
        if (install && (user is null || !System.Text.RegularExpressions.Regex.IsMatch(user, @"\AS-1-[0-9]+(-[0-9]+){1,14}\z"))) return 4;
        try
        {
            string shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var start = new ProcessStartInfo(shell, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"& ([ScriptBlock]::Create([Console]::In.ReadToEnd()))\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
            };
            // Con permiso de administrador, nada de lo que el usuario (o un programa suyo) haya dejado en sus variables: con COR_PROFILER, por ejemplo, PowerShell cargaría una biblioteca cualquiera.
            foreach (string name in start.Environment.Keys.Where(k => k.StartsWith("COR", StringComparison.OrdinalIgnoreCase) || k.StartsWith("COMPLUS", StringComparison.OrdinalIgnoreCase) || k.StartsWith("DOTNET", StringComparison.OrdinalIgnoreCase) || k.StartsWith("PS", StringComparison.OrdinalIgnoreCase)).ToList()) start.Environment.Remove(name);
            start.Environment["PATH"] = $"{Environment.SystemDirectory};{Environment.GetFolderPath(Environment.SpecialFolder.Windows)};{Path.Combine(Environment.SystemDirectory, "Wbem")}";
            using Process run = Process.Start(start)!;
            run.StandardInput.Write(install ? InstallScript(user!) : RemoveScript);
            run.StandardInput.Close();
            run.StandardError.ReadToEnd();
            run.WaitForExit();
            return run.ExitCode;
        }
        catch (Exception e) when (e is Win32Exception or IOException) { return 3; }
    }

    // Al abrir la app se mira la cola aunque la bandeja esté vacía: pudo quedar algo de la vez anterior.
    private static bool _more = true;
    private static readonly HashSet<string> Left = [];
    private static readonly Dictionary<string, int> Tries = [];

    /// <summary>Puede haber algo que recoger. Es barato: se pregunta tres veces por segundo.</summary>
    public static bool Waiting => _more || File.Exists(Tray);

    /// <summary>Lo siguiente que se haya impreso, o nada si no hay o la cola está trabajando.</summary>
    public static async Task<Printed?> NextAsync()
    {
        if (!KeepsJobs || PrintQueue.Jobs(Name) is not { } jobs)
        {
            _more = false;
            return Take() is { } only ? new(only, "", () => { }) : null;
        }
        List<PrintJob> mine = [.. jobs.Where(j => (j.Done || j.Stuck) && !Left.Contains(j.Key) && string.Equals(j.Owner, Environment.UserName, StringComparison.OrdinalIgnoreCase))];
        bool busy = jobs.Any(j => j.Busy);
        _more = busy || mine.Count > 0;
        if (busy) return null;
        // La bandeja puede tener lo que ha impreso otra cuenta del equipo: eso no se enseña.
        if (mine.Count == 0 && jobs.Any(j => (j.Done || j.Stuck) && !string.Equals(j.Owner, Environment.UserName, StringComparison.OrdinalIgnoreCase))) return null;
        if (mine.Count == 0) return Take() is { } loose ? new(loose, "", () => { }) : null;

        PrintJob job = mine[0];
        HashSet<string> known = [.. jobs.Select(j => j.Key)];
        // Con uno solo, lo de la bandeja es suyo. Con más, no se sabe de cuál es: se vuelve a imprimir el primero.
        byte[]? data = job.Done && jobs.Count(j => j.Done) == 1 ? Take() : null;
        data ??= await AgainAsync(job);
        if (data is null)
        {
            if ((Tries[job.Key] = Tries.GetValueOrDefault(job.Key) + 1) < 3) return null;
            Left.Add(job.Key);
            CrashLog.Write(new InvalidOperationException(T($"Impresora: un trabajo no se deja recoger (estado {job.Status:X})")));
            return new(null, job.Document, () => { });
        }
        // Si entretanto se ha impreso otro, lo recogido podría ser suyo. Los dos siguen en la cola: a la siguiente.
        if (PrintQueue.Jobs(Name) is not { } now || now.Any(j => j.Busy || !known.Contains(j.Key))) return null;
        return new(data, job.Document, () => { if (!PrintQueue.Remove(Name, job.Id)) Left.Add(job.Key); });
    }

    private static async Task<byte[]?> AgainAsync(PrintJob job)
    {
        try { File.Delete(Tray); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        if (!PrintQueue.Restart(Name, job.Id)) return null;
        var clock = Stopwatch.StartNew();
        TimeSpan stuck = default;
        while (clock.Elapsed.TotalMinutes < 10)
        {
            await Task.Delay(150);
            if (Take() is { } data) return data;
            if (PrintQueue.Jobs(Name)?.Find(j => j.Key == job.Key) is not { } now) return null;
            // Acabado o parado, y sin fichero en 15 segundos: no va a llegar.
            if (now.Busy) stuck = clock.Elapsed; else if ((clock.Elapsed - stuck).TotalSeconds > 15) return null;
        }
        return null;
    }

    /// <summary>Si hay algo impreso y ya está entero, lo saca de la bandeja.</summary>
    private static byte[]? Take()
    {
        string tray = Tray;
        try
        {
            if (!File.Exists(tray) || new FileInfo(tray).Length is < 100 or > 1_500_000_000) return null;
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

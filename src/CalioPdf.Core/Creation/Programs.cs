using System.Diagnostics;
using System.Reflection;

namespace CalioPdf.Core.Creation;

/// <summary>Los programas del equipo que pasan a PDF mejor que nosotros: Office o LibreOffice los suyos, y Edge o Chrome las páginas web.</summary>
public static class Programs
{
    public static readonly string[] Word = [".docx", ".doc", ".docm", ".dotx", ".rtf", ".odt"], Excel = [".xlsx", ".xls", ".xlsm", ".xlsb", ".ods"], Slides = [".pptx", ".ppt", ".pptm", ".ppsx", ".pps", ".odp"], Web = [".html", ".htm", ".mht", ".mhtml", ".svg", ".xhtml"];

    /// <summary>Convierte con el Office del equipo y, si no hay, con LibreOffice. Null si no hay ninguno de los dos.</summary>
    public static byte[]? Office(string path, CancellationToken cancel)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        Exception? why = null;
        if (OperatingSystem.IsWindows())
            try { if (Automate(path, ext) is { } made) return made; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { why = (ex as TargetInvocationException)?.InnerException ?? ex; }
        if (LibreOffice() is { } office) return Convert(office, path, cancel);
        return why is null ? null : throw new NotSupportedException($"Office no ha podido abrirlo: {why.Message}");
    }

    private static byte[]? Automate(string path, string ext)
    {
        if (!OperatingSystem.IsWindows()) return null;
        string id = Word.Contains(ext) ? "Word.Application" : Excel.Contains(ext) ? "Excel.Application" : "PowerPoint.Application";
        if (Type.GetTypeFromProgID(id) is not { } type) return null;
        string made = Path.Combine(Path.GetTempPath(), $"{Brand.Id}-{Guid.NewGuid():N}.pdf");
        Exception? failed = null;
        // Office pide un hilo de los de ventana (STA).
        var thread = new Thread(() => { try { Work(type, id, path, made); } catch (Exception ex) { failed = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        try
        {
            if (failed is not null) throw failed;
            return File.ReadAllBytes(made);
        }
        finally { try { File.Delete(made); } catch (IOException) { } }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Work(Type type, string id, string path, string made)
    {
        object app = Activator.CreateInstance(type) ?? throw new NotSupportedException("Office no arranca.");
        bool power = id == "PowerPoint.Application";
        try
        {
            // Las macros del documento no se ejecutan (3 = desactivadas a la fuerza).
            Try(() => Set(app, "AutomationSecurity", 3));
            if (id == "Word.Application")
            {
                Set(app, "Visible", false);
                Set(app, "DisplayAlerts", 0);
                object doc = Call(Get(app, "Documents"), "Open", path, false, true, false)!;
                try { Call(doc, "ExportAsFixedFormat", made, 17); } finally { Try(() => Call(doc, "Close", 0)); }
            }
            else if (!power)
            {
                Set(app, "DisplayAlerts", false);
                object book = Call(Get(app, "Workbooks"), "Open", path, 0, true)!;
                try { Call(book, "ExportAsFixedFormat", 0, made); } finally { Try(() => Call(book, "Close", false)); }
            }
            else
            {
                object show = Call(Get(app, "Presentations"), "Open", path, -1, 0, 0)!;
                try { Call(show, "SaveAs", made, 32); } finally { Try(() => Call(show, "Close")); }
            }
        }
        finally
        {
            // PowerPoint comparte su proceso: si el usuario tiene algo abierto, no se cierra.
            if (!power || Get(Get(app, "Presentations"), "Count") is 0) Try(() => Call(app, "Quit"));
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(app);
        }

        static object Get(object o, string name) => o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null)!;
        static void Set(object o, string name, object value) => o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, [value]);
        static object? Call(object o, string name, params object[] args) => o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args);
        static void Try(Action action) { try { action(); } catch (Exception ex) when (ex is TargetInvocationException or System.Runtime.InteropServices.COMException or MissingMemberException) { } }
    }

    private static string? LibreOffice() => OperatingSystem.IsWindows()
        ? Installed(@"LibreOffice\program\soffice.exe")
        : new[] { "/usr/bin/soffice", "/usr/lib/libreoffice/program/soffice" }.FirstOrDefault(File.Exists);

    private static string? Installed(string tail) => new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData }
        .Select(f => Path.Combine(Environment.GetFolderPath(f), tail)).FirstOrDefault(File.Exists);

    private static byte[] Convert(string office, string path, CancellationToken cancel)
    {
        string folder = Directory.CreateTempSubdirectory(Brand.Id + "-").FullName;
        try
        {
            // Con su propio perfil, para no chocar con un LibreOffice que ya esté abierto.
            Launch(office, [$"-env:UserInstallation={new Uri(Path.Combine(folder, "perfil")).AbsoluteUri}", "--headless", "--norestore", "--convert-to", "pdf", "--outdir", folder, path], 180, cancel);
            return File.ReadAllBytes(Directory.GetFiles(folder, "*.pdf").FirstOrDefault() ?? throw new NotSupportedException("LibreOffice no ha podido convertirlo."));
        }
        finally { Clean(folder); }
    }

    public static string? Browser() => OperatingSystem.IsWindows()
        ? Installed(@"Microsoft\Edge\Application\msedge.exe") ?? Installed(@"Google\Chrome\Application\chrome.exe")
        : new[] { "/usr/bin/chromium", "/usr/bin/google-chrome" }.FirstOrDefault(File.Exists);

    /// <summary>Una página web, o un HTML del disco, en PDF: la imprime el navegador del equipo, sin abrir ventana.</summary>
    public static byte[] Page(string address, CancellationToken cancel)
    {
        string browser = Browser() ?? throw new NotSupportedException("hace falta Microsoft Edge o Google Chrome para convertir páginas web.");
        if (!Uri.TryCreate(File.Exists(address) ? Path.GetFullPath(address) : address.Contains("://") ? address : "https://" + address, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https" or "file"))
            throw new NotSupportedException("esa dirección no es de una página web.");
        string folder = Directory.CreateTempSubdirectory(Brand.Id + "-").FullName, made = Path.Combine(folder, "pagina.pdf");
        try
        {
            Launch(browser, ["--headless=new", "--disable-gpu", "--no-first-run", "--disable-extensions", $"--user-data-dir={Path.Combine(folder, "perfil")}", "--no-pdf-header-footer", "--virtual-time-budget=10000", $"--print-to-pdf={made}", uri.AbsoluteUri], 90, cancel);
            // En Windows el proceso que se lanza puede acabar antes que el que imprime.
            for (int i = 0; i < 100 && !(File.Exists(made) && new FileInfo(made).Length > 0); i++) { cancel.ThrowIfCancellationRequested(); Thread.Sleep(200); }
            return File.Exists(made) ? File.ReadAllBytes(made) : throw new NotSupportedException("el navegador no ha podido abrir la página. Mira si hay conexión.");
        }
        finally { Clean(folder); }
    }

    private static void Launch(string program, string[] args, int seconds, CancellationToken cancel)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (string a in args) info.ArgumentList.Add(a);
        using Process p = Process.Start(info) ?? throw new NotSupportedException("no arranca el programa que convierte.");
        // Se lee lo que escriba: con el tubo lleno, el programa se quedaría parado.
        p.OutputDataReceived += static (_, _) => { };
        p.ErrorDataReceived += static (_, _) => { };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        for (int i = 0; !p.WaitForExit(200); i++)
        {
            if (!cancel.IsCancellationRequested && i < seconds * 5) continue;
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            cancel.ThrowIfCancellationRequested();
            throw new NotSupportedException("ha tardado demasiado en convertirlo.");
        }
    }

    private static void Clean(string folder)
    {
        for (int i = 0; i < 5; i++)
            try { Directory.Delete(folder, true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
    }
}

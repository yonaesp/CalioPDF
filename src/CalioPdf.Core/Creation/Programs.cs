using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Xml;
using System.IO.Compression;
using System.Diagnostics;
using System.Reflection;

namespace CalioPdf.Core.Creation;

/// <summary>Los programas del equipo que pasan a PDF mejor que nosotros: Office o LibreOffice los suyos, y Edge o Chrome las páginas web.</summary>
public static class Programs
{
    public static readonly string[] Word = [".docx", ".doc", ".docm", ".dotx", ".rtf", ".odt"], Excel = [".xlsx", ".xls", ".xlsm", ".xlsb", ".ods"], Slides = [".pptx", ".ppt", ".pptm", ".ppsx", ".pps", ".odp"], Web = [".html", ".htm", ".mht", ".mhtml", ".svg", ".xhtml"];

    /// <summary>Convierte con el Office del equipo y, si no hay, con LibreOffice. Null si no hay ninguno de los dos.</summary>
    /// <param name="cut">Se han dejado fuera imágenes o datos que el documento toma de otro sitio.</param>
    public static byte[]? Office(string path, CancellationToken cancel, out bool cut)
    {
        cut = false;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        Exception? why = null;
        if (OperatingSystem.IsWindows())
            try { if (Automate(path, ext, cancel, out cut) is { } made) return made; }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { why = (ex as TargetInvocationException)?.InnerException ?? ex; }
        if (LibreOffice() is { } office) return Convert(office, path, cancel, out cut);
        return why is null ? null : throw new NotSupportedException(T($"Office no ha podido abrirlo: {Documents.Reason.Of(why)}"));
    }

    /// <summary>Una copia del documento que no llama a nadie: las plantillas, las imágenes y los datos enlazados de fuera dejan de tener dirección. Los enlaces
    /// del texto se quedan. Null si es de un formato antiguo, que no se puede mirar por dentro. Manda lo que hay dentro y no la extensión, que es en lo
    /// que se fija también Office.</summary>
    public static string? Quiet(string path, string folder, out bool cut)
    {
        cut = false;
        bool modern = Modern.Contains(Path.GetExtension(path).ToLowerInvariant());
        Span<byte> start = stackalloc byte[4];
        using (FileStream file = File.OpenRead(path)) file.ReadAtLeast(start, 4, throwOnEndOfStream: false);
        if (!start.SequenceEqual("PK\x03\x04"u8))
            return !modern ? null : throw new NotSupportedException(start.SequenceEqual((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0])
                ? T("tiene contraseña, o es de un formato antiguo con otro nombre. Ábrelo con Office, guárdalo sin contraseña y vuelve a probar.") : T("está dañado o no es de ese tipo."));
        // Con su nombre de verdad: puede salir escrito en el pie de página.
        string copy = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "copia")).FullName, Path.GetFileName(path));
        if (copy.Length > 200) copy = Path.Combine(folder, "documento" + Path.GetExtension(path));
        File.Copy(path, copy);
        File.SetAttributes(copy, FileAttributes.Normal);
        using ZipArchive zip = ZipFile.Open(copy, ZipArchiveMode.Update);
        // Se mira ahora: después de abrir una pieza ya no se puede preguntar lo que ocupa.
        if (zip.Entries.Any(e => e.Length > 300_000_000 && (e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || e.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))) throw new NotSupportedException(T("el documento es demasiado grande."));
        // Los de LibreOffice también van en un ZIP, pero por dentro son de otra manera.
        if (zip.GetEntry("[Content_Types].xml") is not { } types) return modern ? throw new NotSupportedException(T("está dañado o no es de ese tipo.")) : null;
        // Las hojas de macros antiguas no las para el ajuste de las macros. Se conocen por su tipo: la carpeta puede llamarse como sea.
        if (zip.Entries.Any(e => e.FullName.Contains("macrosheet", StringComparison.OrdinalIgnoreCase)) || Load(types).Descendants().Any(t => ((string?)t.Attribute("ContentType"))?.Contains("macrosheet", StringComparison.OrdinalIgnoreCase) == true)) throw new NotSupportedException(T("lleva macros de las antiguas (Excel 4.0), y no se abre."));
        foreach (ZipArchiveEntry entry in zip.Entries.Where(e => e.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            XDocument links = Load(entry);
            bool changed = false;
            foreach (XElement link in links.Root?.Elements() ?? [])
                if ((string?)link.Attribute("TargetMode") == "External" && (string?)link.Attribute("Type") is { } kind && !kind.EndsWith("/hyperlink", StringComparison.OrdinalIgnoreCase))
                {
                    // Es lo que escribe el propio Office cuando se pierde lo enlazado.
                    link.SetAttributeValue("Target", "NULL");
                    changed = cut = true;
                }
                // Otro documento metido dentro (una web, un RTF), que Word lee al abrir con todo lo que enlace: se queda vacío.
                else if ((string?)link.Attribute("Type") is { } type && type.EndsWith("/aFChunk", StringComparison.OrdinalIgnoreCase) && (string?)link.Attribute("Target") is { } part)
                {
                    string owner = entry.FullName[..entry.FullName.LastIndexOf("_rels/", StringComparison.OrdinalIgnoreCase)];
                    string whole = part.StartsWith('/') ? part[1..] : new Uri(new Uri("zip://x/" + owner), part).AbsolutePath[1..];
                    if (zip.Entries.FirstOrDefault(e => e.FullName.Equals(Uri.UnescapeDataString(whole), StringComparison.OrdinalIgnoreCase)) is not { } inner) throw new NotSupportedException(T("lleva otro documento dentro, y no se ha podido mirar."));
                    string kept = inner.FullName;
                    inner.Delete();
                    using (var empty = new StreamWriter(zip.CreateEntry(kept).Open())) empty.Write(kept.EndsWith(".rtf", StringComparison.OrdinalIgnoreCase) ? "{\\rtf1 }" : "<html><body></body></html>");
                    cut = true;
                }
            if (changed) Replace(entry, links);
        }
        // Los datos que una hoja pide a una base de datos o a una web.
        foreach (ZipArchiveEntry connections in Parts("connections+xml"))
        {
            XDocument data = Load(connections);
            foreach (XAttribute a in data.Descendants().Attributes().ToList())
                if (a.Name.LocalName is "refreshOnLoad" or "interval") a.Remove();
                else if (a.Name.LocalName is "connection" or "url" or "command" or "sourceFile" or "odcFile") a.Value = "";
            Replace(connections, data);
        }
        // Los campos de Word que meten una imagen, un texto o una hoja de otro sitio: se queda lo último que trajeron.
        foreach (ZipArchiveEntry part in Parts("wordprocessingml").Where(CallsField))
        {
            XDocument text = Load(part);
            foreach (XElement whole in text.Descendants().Where(e => e.Name.LocalName == "fldSimple"))
                foreach (XAttribute code in whole.Attributes().Where(a => a.Name.LocalName == "instr" && Outside.IsMatch(a.Value))) code.Value = "";
            var open = new Stack<List<XElement>>([[]]);
            foreach (XElement e in text.Descendants())
                if (e.Name.LocalName == "instrText") open.Peek().Add(e);
                else if (e.Name.LocalName == "fldChar")
                {
                    if (Outside.IsMatch(string.Concat(open.Peek().Select(p => p.Value)))) foreach (XElement piece in open.Peek()) piece.Value = "";
                    string? kind = (string?)e.Attributes().FirstOrDefault(a => a.Name.LocalName == "fldCharType");
                    if (kind == "begin") open.Push([]);
                    else if (kind == "end" && open.Count > 1) open.Pop();
                }
            Replace(part, text);
            cut = true;
        }
        return copy;

        // Por su tipo, que es en lo que se fija Office: la carpeta y el nombre pueden ser otros.
        List<ZipArchiveEntry> Parts(string kind)
        {
            HashSet<string> names = new(Load(zip.GetEntry("[Content_Types].xml")!).Descendants().Where(t => ((string?)t.Attribute("ContentType"))?.Contains(kind, StringComparison.OrdinalIgnoreCase) == true)
                .Select(t => ((string?)t.Attribute("PartName"))?.TrimStart('/') ?? ""), StringComparer.OrdinalIgnoreCase);
            return [.. zip.Entries.Where(e => names.Contains(e.FullName))];
        }

        // Sin cargarlo entero: el texto de un documento largo ocupa mucho.
        static bool CallsField(ZipArchiveEntry entry)
        {
            var codes = new StringBuilder();
            using Stream s = entry.Open();
            using var reader = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            bool code = false;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    code = reader.LocalName == "instrText" && !reader.IsEmptyElement;
                    if (reader.LocalName == "fldChar") codes.Append('\n');
                    if (reader.LocalName == "fldSimple" && reader.MoveToFirstAttribute())
                        do { if (reader.LocalName == "instr") codes.Append('\n').Append(reader.Value).Append('\n'); } while (reader.MoveToNextAttribute());
                }
                else if (reader.NodeType == XmlNodeType.EndElement) code = false;
                else if (code) codes.Append(reader.Value);
            }
            return Outside.IsMatch(codes.ToString());
        }

        XDocument Load(ZipArchiveEntry entry)
        {
            using Stream s = entry.Open();
            using var reader = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 40_000_000 });
            try { return XDocument.Load(reader); }
            catch (XmlException) { throw new NotSupportedException(T("está dañado, o es demasiado grande.")); }
        }

        void Replace(ZipArchiveEntry entry, XDocument with)
        {
            string name = entry.FullName;
            entry.Delete();
            using Stream made = zip.CreateEntry(name).Open();
            with.Save(made);
        }
    }

    private static readonly Regex Outside = new(@"\b(?:INCLUDEPICTURE|INCLUDETEXT|INCLUDE|IMPORT|LINK|DDE|DDEAUTO|DATABASE|RD)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Lo que pone una página del disco, con sus letras escritas a la llana: «file:» también se puede poner en clave.</summary>
    private static string Plain(string path)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var all = new char[4_000_000];
        string text = new(all, 0, reader.ReadBlock(all, 0, all.Length));
        text = WebUtility.HtmlDecode(WebUtility.HtmlDecode(text)).Replace("\0", "");
        text = Regex.Replace(text, @"\\([0-9A-Fa-f]{1,6})\s?", m => System.Convert.ToInt32(m.Groups[1].Value, 16) is > 0 and < 0xD800 and var c ? ((char)c).ToString() : "");
        return Regex.Replace(text, "[\t\r\n]", "");
    }

    /// <summary>Una página del disco que pide algo a otro equipo de la red: con solo pintarla, Windows se identificaría allí con la cuenta del usuario.</summary>
    private static bool CallsOthers(string path)
    {
        try { string text = Plain(path); return Regex.IsMatch(text, @"file:(?![/\\]{3}[A-Za-z][:|])", RegexOptions.IgnoreCase) || Regex.IsMatch(text, @"[""'=(,]\s*[/\\]{2}[\w\[]"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or RegexMatchTimeoutException) { return true; }
    }

    /// <summary>Una página del disco con imágenes o estilos de internet, que se quedan fuera.</summary>
    public static bool UsesInternet(string path)
    {
        try { return Regex.IsMatch(Plain(path), @"<(?:img|link|source|iframe|image)\b[^>]*https?://|url\(\s*[""']?https?://", RegexOptions.IgnoreCase); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or RegexMatchTimeoutException) { return false; }
    }

    public static string TrustMessage => T("puede llamar a otros equipos al abrirse. Si te fías de él, ábrelo con «Archivo › Abrir», que te lo pregunta. Si es de Office, también puedes guardarlo antes como .docx, .xlsx o .pptx.");

    /// <summary>Un documento de Office de los de antes (.doc, .xls, .rtf…) con la marca de Windows de haber llegado de internet: por dentro puede llamar a otros sitios
    /// al abrirse, y no se sabe quitárselo como a los nuevos (<see cref="Quiet"/>).</summary>
    public static bool NeedsTrust(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (Web.Contains(ext)) return CallsOthers(path);
        if (Modern.Contains(ext) || !Word.Contains(ext) && !Excel.Contains(ext) && !Slides.Contains(ext)) return false;
        if (OperatingSystem.IsMacOS()) return Documents.Quarantine.Has(path);
        // Linux no apunta de dónde ha llegado un fichero: se pregunta siempre.
        if (Brand.Linux) return true;
        try
        {
            using var mark = new StreamReader(path + ":Zone.Identifier");
            var head = new char[4096];
            string text = new(head, 0, mark.ReadBlock(head, 0, head.Length));
            int at = text.IndexOf("ZoneId=", StringComparison.OrdinalIgnoreCase);
            return at >= 0 && at + 7 < text.Length && text[at + 7] is '3' or '4';
        }
        // Sin marca: es del propio equipo.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return false; }
    }

    private static readonly string[] Modern = [".docx", ".docm", ".dotx", ".xlsx", ".xlsm", ".xlsb", ".pptx", ".pptm", ".ppsx"];

    private static HashSet<int> Running(string name)
    {
        Process[] all = Process.GetProcessesByName(name);
        try { return [.. all.Select(p => p.Id)]; }
        finally { foreach (Process p in all) p.Dispose(); }
    }

    /// <summary>Cierra el Office que se abrió para esto y no contesta. Uno con ventana es del usuario: no se toca.</summary>
    private static void Close(string name, HashSet<int> before)
    {
        foreach (Process p in Process.GetProcessesByName(name))
            using (p)
                try { if (!before.Contains(p.Id) && p.MainWindowTitle.Length == 0) p.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Los documentos pasan por Office de uno en uno: al parar uno se cierra su Office, y se llevaría por delante el del siguiente.</summary>
    private static readonly SemaphoreSlim Turn = new(1, 1);

    private static byte[]? Automate(string path, string ext, CancellationToken cancel, out bool cut)
    {
        cut = false;
        if (!OperatingSystem.IsWindows()) return null;
        string id = Word.Contains(ext) ? "Word.Application" : Excel.Contains(ext) ? "Excel.Application" : "PowerPoint.Application";
        if (!Automation.Exists(id)) return null;
        string folder = Brand.NewTempFolder(), made = Path.Combine(folder, "hecho.pdf"), program = id[0] switch { 'W' => "WINWORD", 'E' => "EXCEL", _ => "POWERPNT" };
        try { path = Quiet(path, folder, out cut) ?? path; Turn.Wait(cancel); }
        catch { Clean(folder); throw; }
        HashSet<int> before = Running(program);
        Exception? failed = null;
        // Office pide un hilo de los de ventana (STA).
        var thread = new Thread(() => { try { Work(id, path, made); } catch (Exception ex) { failed = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        try
        {
            for (int i = 0; !thread.Join(200); i++)
            {
                if (!cancel.IsCancellationRequested && i < 180 * 5) continue;
                Close(program, before);
                thread.Join(3000);
                cancel.ThrowIfCancellationRequested();
                throw new NotSupportedException(T("ha tardado demasiado en convertirlo."));
            }
            if (failed is not null) throw failed;
            return File.ReadAllBytes(made);
        }
        finally { Turn.Release(); Clean(folder); }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Work(string id, string path, string made)
    {
        using Automation app = Automation.Create(id) ?? throw new NotSupportedException(T("Office no arranca."));
        bool power = id == "PowerPoint.Application";
        object? links = null;
        try
        {
            // Las macros del documento no se ejecutan (3 = desactivadas a la fuerza). Si no se puede asegurar, no se abre.
            app.Set("AutomationSecurity", 3);
            if (app.Get("AutomationSecurity") is not 3) throw new NotSupportedException(T("no deja desactivar las macros."));
            if (id == "Word.Application")
            {
                app.Set("Visible", false);
                app.Set("DisplayAlerts", 0);
                // Es un ajuste del Word del usuario, que lo guarda al salir: se le devuelve como estaba.
                Try(() => { object? kept = app.Child("Options").Get("UpdateLinksAtOpen"); app.Child("Options").Set("UpdateLinksAtOpen", false); links = kept; });
                // Con una contraseña cualquiera, uno protegido falla en vez de quedarse preguntando en una ventana que no se ve.
                Automation doc = Opened(app.Child("Documents").Call("Open", path, false, true, false, "?"));
                try { doc.Call("ExportAsFixedFormat", made, 17); } finally { Try(() => doc.Call("Close", 0)); }
            }
            else if (!power)
            {
                app.Set("DisplayAlerts", false);
                Automation book = Opened(app.Child("Workbooks").Call("Open", path, 0, true, Automation.Missing.Value, "?"));
                try { book.Call("ExportAsFixedFormat", 0, made); } finally { Try(() => book.Call("Close", false)); }
            }
            else
            {
                Automation show = Opened(app.Child("Presentations").Call("Open", path, -1, 0, 0));
                try { show.Call("SaveAs", made, 32); } finally { Try(() => show.Call("Close")); }
            }
        }
        finally
        {
            if (links is not null) Try(() => app.Child("Options").Set("UpdateLinksAtOpen", links));
            // PowerPoint comparte su proceso: si el usuario tiene algo abierto, no se cierra.
            Try(() => { if (!power || app.Child("Presentations").Get("Count") is 0) app.Call("Quit"); });
        }

        static Automation Opened(object? made) => made as Automation ?? throw new NotSupportedException(T("no ha podido abrirlo."));
        static void Try(Action action) { try { action(); } catch (System.Runtime.InteropServices.COMException) { } }
    }

    private static string? LibreOffice() => OperatingSystem.IsWindows()
        ? Installed(@"LibreOffice\program\soffice.exe")
        : OperatingSystem.IsMacOS() ? InApplications("LibreOffice.app/Contents/MacOS/soffice")
        : new[] { "/usr/bin/soffice", "/usr/bin/libreoffice", "/usr/lib/libreoffice/program/soffice", "/usr/lib64/libreoffice/program/soffice" }.FirstOrDefault(File.Exists)
            // El que se baja de su web va aquí, con la versión en el nombre.
            ?? (Directory.Exists("/opt") ? Directory.GetDirectories("/opt", "libreoffice*").OrderDescending().Select(d => Path.Combine(d, "program/soffice")).FirstOrDefault(File.Exists) : null);

    private static string? Installed(string tail) => new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData }
        .Select(f => Path.Combine(Environment.GetFolderPath(f), tail)).FirstOrDefault(File.Exists);

    /// <summary>En Mac, en la carpeta de todos o en la del usuario.</summary>
    private static string? InApplications(string tail) => new[] { "/Applications", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications") }
        .Select(f => Path.Combine(f, tail)).FirstOrDefault(File.Exists);

    private static byte[] Convert(string office, string path, CancellationToken cancel, out bool cut)
    {
        string folder = Brand.NewTempFolder();
        try
        {
            path = Quiet(path, folder, out cut) ?? path;
            // Con su propio perfil, para no chocar con un LibreOffice que ya esté abierto.
            Launch(office, [$"-env:UserInstallation={new Uri(Path.Combine(folder, "perfil")).AbsoluteUri}", "--headless", "--norestore", "--convert-to", "pdf", "--outdir", folder, path], 180, cancel);
            return File.ReadAllBytes(Directory.GetFiles(folder, "*.pdf").FirstOrDefault() ?? throw new NotSupportedException(T("LibreOffice no ha podido convertirlo.")));
        }
        finally { Clean(folder); }
    }

    public static string? Browser() => OperatingSystem.IsWindows()
        ? Installed(@"Microsoft\Edge\Application\msedge.exe") ?? Installed(@"Google\Chrome\Application\chrome.exe")
        : OperatingSystem.IsMacOS() ? InApplications("Google Chrome.app/Contents/MacOS/Google Chrome") ?? InApplications("Microsoft Edge.app/Contents/MacOS/Microsoft Edge")
        : new[] { "/usr/bin/chromium", "/usr/bin/google-chrome", "/usr/bin/google-chrome-stable", "/usr/bin/microsoft-edge", "/usr/bin/brave-browser", "/usr/bin/chromium-browser" }
            // En Ubuntu, «chromium-browser» lanza el de Snap, que no puede leer fuera de su caja.
            .FirstOrDefault(p => File.Exists(p) && !(p.EndsWith("-browser", StringComparison.Ordinal) && p.Contains("chromium") && File.Exists("/snap/bin/chromium")));

    /// <summary>Una página web, o un HTML del disco, en PDF: la imprime el navegador del equipo, sin abrir ventana.</summary>
    public static byte[] Page(string address, CancellationToken cancel)
    {
        string browser = Browser() ?? throw new NotSupportedException(T("hace falta Microsoft Edge o Google Chrome para convertir páginas web."));
        if (!Uri.TryCreate(File.Exists(address) ? Path.GetFullPath(address) : address.Contains("://") ? address : "https://" + address, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https" or "file"))
            throw new NotSupportedException(T("esa dirección no es de una página web."));
        string folder = Brand.NewTempFolder(), made = Path.Combine(folder, "pagina.pdf");
        try
        {
            // Ni ejecuta el código que lleve dentro. Se dice en los ajustes del perfil: con «--blink-settings=scriptEnabled=false» el navegador apaga también el suyo, y acaba sin hacer el PDF ni dar error.
            if (uri.IsFile) File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "perfil", "Default")).FullName, "Preferences"), """{"profile":{"default_content_setting_values":{"javascript":2}}}""");
            Launch(browser, ["--headless=new", "--disable-gpu", "--no-first-run", "--disable-extensions", $"--user-data-dir={Path.Combine(folder, "perfil")}", "--no-pdf-header-footer", "--virtual-time-budget=10000", $"--print-to-pdf={made}",
                // Una página del disco se imprime sin red: no puede avisar a nadie de que se ha abierto ni mandar nada.
                .. uri.IsFile ? ["--host-resolver-rules=MAP * ~NOTFOUND", "--disable-background-networking"] : Array.Empty<string>(),
                // En un Mac, un perfil nuevo pide una clave en el llavero, y sin nadie que conteste se queda esperando.
                .. OperatingSystem.IsMacOS() ? ["--use-mock-keychain", "--no-default-browser-check", "--disable-component-update"] : Array.Empty<string>(), uri.AbsoluteUri], 90, cancel, () => Whole(made));
            // En Windows el proceso que se lanza puede acabar antes que el que imprime.
            for (int i = 0; i < (OperatingSystem.IsWindows() ? 100 : 10) && !(File.Exists(made) && new FileInfo(made).Length > 0); i++) { cancel.ThrowIfCancellationRequested(); Thread.Sleep(200); }
            return File.Exists(made) ? File.ReadAllBytes(made) : throw new NotSupportedException(T("el navegador no ha podido abrir la página. Mira si hay conexión."));
        }
        finally { Clean(folder); }
    }

    /// <summary>¿Está el PDF escrito hasta el final?</summary>
    private static bool Whole(string pdf)
    {
        try
        {
            using var file = new FileStream(pdf, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> tail = stackalloc byte[(int)Math.Min(64, file.Length)];
            file.Seek(-tail.Length, SeekOrigin.End);
            file.ReadExactly(tail);
            return tail.IndexOf("%%EOF"u8) >= 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <param name="ready">Si lo que se le pide ya está hecho: hay navegadores que lo escriben y luego no se cierran.</param>
    private static void Launch(string program, string[] args, int seconds, CancellationToken cancel, Func<bool>? ready = null)
    {
        int done = 0;
        var info = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (string a in args) info.ArgumentList.Add(a);
        using Process p = Process.Start(info) ?? throw new NotSupportedException(T("no arranca el programa que convierte."));
        // Se lee lo que escriba: con el tubo lleno, el programa se quedaría parado.
        p.OutputDataReceived += static (_, _) => { };
        p.ErrorDataReceived += static (_, _) => { };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        for (int i = 0; !p.WaitForExit(200); i++)
        {
            // Hecho, y tres segundos para que se cierre solo.
            if (ready is not null && i % 5 == 0 && ready()) done++;
            if (!cancel.IsCancellationRequested && done < 4 && i < seconds * 5) continue;
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (done >= 4 && !cancel.IsCancellationRequested) return;
            cancel.ThrowIfCancellationRequested();
            throw new NotSupportedException(T("ha tardado demasiado en convertirlo."));
        }
    }

    private static void Clean(string folder)
    {
        for (int i = 0; i < 5; i++)
            try { Directory.Delete(folder, true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
    }
}

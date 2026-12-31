using System.Diagnostics;
using System.Runtime.Versioning;
using KillerPdf.Engine.Documents;

namespace CalioPdf.App.Mac;

/// <summary>Lo que en Windows hacen SAPI, MAPI y el Explorador, con lo que trae cualquier Mac.</summary>
[SupportedOSPlatform("macos")]
internal static class MacServices
{
    /// <summary>Imprime con el diálogo del propio Mac, que ya trae la vista previa, las páginas, las copias y «Guardar como PDF». False: se ha cancelado.</summary>
    /// <param name="only">Solo esta página.</param>
    /// <param name="part">De esa página, solo esta zona, en las coordenadas del PDF.</param>
    /// <param name="to">Para las pruebas: a este fichero, sin preguntar.</param>
    public static bool Print(string path, string name, int? only = null, PdfContentBounds? part = null, string? to = null)
    {
        Cocoa.Need("PDFKit");
        IntPtr document = Cocoa.Send(Cocoa.Send(Cocoa.Class("PDFDocument"), "alloc"), "initWithURL:", Cocoa.FileUrl(path));
        if (document == IntPtr.Zero) throw new NotSupportedException(T("el Mac no ha podido leer el documento para imprimirlo."));
        if (only is { } index)
        {
            IntPtr page = Cocoa.Send(document, "pageAtIndex:", index), one = Cocoa.New("PDFDocument");
            if (part is { } p) Cocoa.Send(page, "setBounds:forBox:", new Cocoa.Box { X = p.Left, Y = p.Bottom, Width = p.Right - p.Left, Height = p.Top - p.Bottom }, 1); // 1: la zona visible (CropBox)
            Cocoa.Send(one, "insertPage:atIndex:", page, IntPtr.Zero);
            document = one;
        }
        // Una copia: lo que se elija aquí no cambia lo de los demás documentos.
        IntPtr info = Cocoa.Send(Cocoa.Send(Cocoa.Class("NSPrintInfo"), "sharedPrintInfo"), "copy");
        if (to is not null)
        {
            Cocoa.Send(info, "setJobDisposition:", Cocoa.Constant("NSPrintSaveJob"));
            Cocoa.Send(Cocoa.Send(info, "dictionary"), "setObject:forKey:", Cocoa.FileUrl(to), Cocoa.Constant("NSPrintJobSavingURL"));
        }
        // 2: se encoge si no cabe, y no se agranda.
        IntPtr job = Cocoa.Send(document, "printOperationForPrintInfo:scalingMode:autoRotate:", info, 2, true);
        if (job == IntPtr.Zero) throw new NotSupportedException(T("el Mac no ha podido preparar la impresión."));
        Cocoa.Send(job, "setJobTitle:", Cocoa.Text(name));
        if (to is not null) { Cocoa.Send(job, "setShowsPrintPanel:", IntPtr.Zero); Cocoa.Send(job, "setShowsProgressPanel:", IntPtr.Zero); }
        return Cocoa.Is(job, "runOperation");
    }

    /// <summary>Un mensaje nuevo con el fichero adjunto, en el programa de correo del usuario. False: no lo admite.</summary>
    public static bool Mail(string path, string subject)
    {
        IntPtr service = Cocoa.Send(Cocoa.Class("NSSharingService"), "sharingServiceNamed:", Cocoa.Constant("NSSharingServiceNameComposeEmail"));
        IntPtr items = Cocoa.Send(Cocoa.Class("NSArray"), "arrayWithObject:", Cocoa.FileUrl(path));
        if (service == IntPtr.Zero || !Cocoa.Is(service, "canPerformWithItems:", items)) return false;
        Cocoa.Send(service, "retain");
        Cocoa.Send(service, "setSubject:", Cocoa.Text(subject));
        Cocoa.Send(service, "performWithItems:", items);
        return true;
    }

    /// <summary>El fichero, ya marcado en el Finder.</summary>
    public static void Show(string file) => Open("-R", file);
    public static void OpenFolder(string folder) => Open(folder);
    /// <summary>«Captura de Imagen», el programa del Mac para escanear.</summary>
    public static bool OpenScanner() => Open("-b", "com.apple.Image_Capture");

    private static bool Open(params string[] what)
    {
        try { using Process? run = Process.Start("/usr/bin/open", what); run?.WaitForExit(5000); return run is { HasExited: true, ExitCode: 0 }; }
        catch (System.ComponentModel.Win32Exception e) { CrashLog.Write(e); return false; }
    }

    /// <summary>Una voz en español de las instaladas: mejor de España. Null si no hay ninguna.</summary>
    public static string? Voice()
    {
        try
        {
            var info = new ProcessStartInfo("/usr/bin/say", ["-v", "?"]) { RedirectStandardOutput = true, UseShellExecute = false };
            using Process? run = Process.Start(info);
            if (run is null) return null;
            string[] lines = run.StandardOutput.ReadToEnd().Split('\n');
            run.WaitForExit();
            // «Mónica              es_ES    # ¡Hola! Me llamo Mónica.»: el nombre puede llevar espacios.
            foreach (string language in Texts.Language switch { "es" => (string[])[" es_ES ", " es_MX ", " es_"], "en" => [" en_US ", " en_GB ", " en_"], "pt" => [" pt_BR ", " pt_"], var other => [$" {other}_{other.ToUpperInvariant()} ", $" {other}_"] })
                if (lines.FirstOrDefault(l => l.Contains(language)) is { } line) return line[..line.IndexOf(language, StringComparison.Ordinal)].Trim();
        }
        catch (System.ComponentModel.Win32Exception) { }
        return null;
    }

    /// <param name="rate">De −10 (lenta) a 10 (rápida), como en Windows.</param>
    public static void Speak(string voice, string text, int rate, CancellationToken cancel)
    {
        var info = new ProcessStartInfo("/usr/bin/say", ["-v", voice, "-r", $"{Math.Clamp(175 + rate * 12, 60, 320)}", "-f", "-"]) { RedirectStandardInput = true, UseShellExecute = false };
        using Process? run = Process.Start(info);
        if (run is null) return;
        try { run.StandardInput.Write(text); run.StandardInput.Close(); }
        catch (IOException) { }
        while (!run.WaitForExit(100))
            if (cancel.IsCancellationRequested) { try { run.Kill(); } catch (InvalidOperationException) { } return; }
    }
}

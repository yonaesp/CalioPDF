namespace CalioPdf.Core.Documents;

/// <summary>Un fichero que venía dentro de un PDF: su nombre y su contenido los pone quien hizo el PDF.</summary>
public static class ForeignFile
{
    /// <summary>Lo que Windows, Mac o Linux ejecutan, o abren con algo que ejecuta, al hacer doble clic.</summary>
    private static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".msi", ".msp", ".msix", ".msixbundle", ".appx", ".appinstaller", ".application",
        ".lnk", ".url", ".website", ".library-ms", ".search-ms", ".settingcontent-ms", ".scf", ".inf", ".reg", ".cpl", ".msc", ".dll", ".jar", ".jnlp", ".chm", ".hlp", ".iso", ".img", ".vhd", ".vhdx", ".diagcab", ".rdp", ".gadget", ".py", ".pyw",
        ".docm", ".dotm", ".xlsm", ".xltm", ".xlam", ".xll", ".pptm", ".potm", ".ppam", ".ppsm", ".sldm", ".xlsb", ".one",
        ".appref-ms", ".wsc", ".sct", ".ws", ".xbap", ".vb", ".msu", ".mst", ".theme", ".themepack", ".deskthemepack", ".ps1xml", ".psd1", ".iqy", ".rqy", ".oqy", ".odc", ".slk", ".udl", ".mdb", ".accdb", ".accde", ".ade", ".adp", ".prf", ".xps", ".cab",
        ".command", ".tool", ".app", ".dmg", ".pkg", ".mpkg", ".workflow", ".terminal", ".scpt", ".scptd", ".applescript", ".action", ".webloc", ".inetloc", ".fileloc", ".mobileconfig",
        ".desktop", ".sh", ".bash", ".zsh", ".run", ".bin", ".deb", ".rpm", ".appimage", ".flatpak", ".flatpakref", ".snap", ".so", ".pl", ".rb"
    };

    public static bool CanRun(string name) => Programs.Contains(Path.GetExtension(name.TrimEnd('.', ' ')));

    /// <summary>Sin carpetas, sin signos que Windows no admita y sin los que cambian el sentido de la escritura, con los que «cod‮fdp.exe» se lee «codexe.pdf».</summary>
    public static string SafeName(string name)
    {
        string only = name.Replace('\\', '/').Split('/')[^1];
        only = string.Concat(only.Where(c => char.GetUnicodeCategory(c) is not System.Globalization.UnicodeCategory.Format).Select(c => char.IsControl(c) || "<>:\"|?*".Contains(c) ? '_' : c)).Trim().TrimEnd('.', ' ');
        string stem = only.Split('.')[0].TrimEnd().ToUpperInvariant();
        // Los nombres de los aparatos (CON, NUL, COM1…) no son ficheros en Windows, tampoco con extensión.
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && !char.IsLetter(stem[3])) only = "_" + only;
        if (only.Length > 150) only = only[..100] + Path.GetExtension(only) is { Length: < 140 } cut ? cut : only[..100];
        return only.Length == 0 ? "adjunto" : only;
    }

    /// <summary>La marca que pone un navegador al descargar: con ella, Windows avisa antes de ejecutarlo y Office lo abre en vista protegida. En Mac es otra, y sirve para lo mismo.</summary>
    public static void Mark(string path)
    {
        if (OperatingSystem.IsMacOS()) { Quarantine.Put(path); return; }
        if (!OperatingSystem.IsWindows()) return;
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { } // un disco que no la admite, como un USB en FAT
    }
}

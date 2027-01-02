using CalioPdf.Core;

namespace CalioPdf.App;

/// <summary>Si los PDF se abren con este programa al pulsarlos dos veces, y cómo ponerlo. Windows y macOS solo dejan que lo elija la persona; en Linux se puede hacer desde aquí.</summary>
internal static class DefaultProgram
{
    private const string Pdf = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.pdf\";

    /// <summary>Null si no se puede saber.</summary>
    public static bool? IsOurs()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // El segundo es donde lo apunta Windows 11 desde 2025; si está, manda.
                string? chosen = Read(Pdf + @"UserChoiceLatest\ProgId") ?? Read(Pdf + "UserChoice");
                if (chosen is null) return false;
                if (chosen.Equals(Brand.Id + ".Documento", StringComparison.OrdinalIgnoreCase) || chosen.Equals($@"Applications\{Brand.Id}.exe", StringComparison.OrdinalIgnoreCase)) return true;
                // Lo instalado desde la Store lleva un nombre que pone Windows: se mira de qué paquete es.
                using var owner = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(chosen + @"\Application");
                return Store.Packaged && owner?.GetValue("AppUserModelID") is string id && id.Contains(Brand.Id, StringComparison.OrdinalIgnoreCase);
            }
            if (Brand.Linux) return Linux.LinuxServices.OpensPdf();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return null;

        static string? Read(string path)
        {
            if (!OperatingSystem.IsWindows()) return null;
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(path);
            return key?.GetValue("ProgId") as string;
        }
    }

    /// <summary>Windows 11 abre la página de este programa; el 10, la general.</summary>
    public static bool OwnPage => !OperatingSystem.IsWindows() || Environment.OSVersion.Version.Build >= 22000;

    public static string SettingsPage => !OwnPage || Store.Packaged ? "ms-settings:defaultapps" : "ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(Brand.Name);
}

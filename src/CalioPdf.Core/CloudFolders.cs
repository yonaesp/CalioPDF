using System.Text.Json;

namespace CalioPdf.Core;

/// <summary>Una carpeta de la nube que ya está sincronizada en este equipo.</summary>
public sealed record CloudFolder(string Name, string Path);

/// <summary>Las carpetas de OneDrive, Google Drive, iCloud y Dropbox que haya en el equipo. Solo mira dónde están: no se conecta a ninguna cuenta ni lee los ficheros que tienen dentro.</summary>
public static class CloudFolders
{
    /// <summary>Lo que se mira del equipo. Aparte, para probar cada sistema sin tenerlo.</summary>
    public sealed record Place(string Home, string Roaming, string Local, Func<string, string?> Variable, Func<IEnumerable<string>> GoogleDrives);

    // La carpeta de Google Drive cuando se guarda entera en el equipo: se llama según el idioma.
    private static readonly string[] MyDrive = ["Mi unidad", "My Drive", "Mon Drive", "Meine Ablage", "Il mio Drive", "Meu Drive", "O meu disco"];

    public static IReadOnlyList<CloudFolder> Find() => Find(new Place(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetEnvironmentVariable, GoogleDrives));

    public static IReadOnlyList<CloudFolder> Find(Place at)
    {
        var found = new List<CloudFolder>();
        void Add(string name, string? path)
        {
            if (path is not { Length: > 0 }) return;
            try
            {
                path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (Directory.Exists(path) && !found.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))) found.Add(new(name, path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        if (at.Home.Length == 0) return found;

        // En el Mac, ~/OneDrive es un enlace a la que se mira abajo. Entrar en ella haría que el sistema pidiera permiso al abrir el programa, sin que nadie haya tocado nada.
        bool mac = Directory.Exists(Path.Combine(at.Home, "Library", "CloudStorage"));
        // La del trabajo se llama «OneDrive - Empresa»: con las dos puestas, el nombre de la carpeta las distingue.
        foreach (string? path in new[] { at.Variable("OneDriveConsumer"), at.Variable("OneDrive"), at.Variable("OneDriveCommercial"), mac ? null : Path.Combine(at.Home, "OneDrive") })
            if (Used(path)) Add(path is { Length: > 0 } ? Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : "OneDrive" : "", path);
        foreach (string drive in at.GoogleDrives()) Add("Google Drive", drive);
        if (!found.Any(f => f.Name == "Google Drive")) Add("Google Drive", MyDrive.Select(n => Path.Combine(at.Home, n)).FirstOrDefault(Directory.Exists));
        Add("iCloud Drive", Path.Combine(at.Home, "iCloudDrive"));
        Add("iCloud Drive", Path.Combine(at.Home, "Library", "Mobile Documents", "com~apple~CloudDocs"));
        foreach (string info in new[] { Path.Combine(at.Roaming, "Dropbox", "info.json"), Path.Combine(at.Local, "Dropbox", "info.json"), Path.Combine(at.Home, ".dropbox", "info.json") })
            foreach (string path in Dropbox(info)) Add("Dropbox", path);

        // En el Mac, las tres están aquí, con la cuenta en el nombre: «GoogleDrive-» y su correo. La cuenta no se enseña.
        try
        {
            string storage = Path.Combine(at.Home, "Library", "CloudStorage");
            if (Directory.Exists(storage))
                foreach (string path in Directory.EnumerateDirectories(storage).Order(StringComparer.Ordinal))
                {
                    string name = Path.GetFileName(path);
                    if (name.StartsWith("OneDrive", StringComparison.Ordinal)) Add("OneDrive", path);
                    else if (name.StartsWith("GoogleDrive", StringComparison.Ordinal)) Add("Google Drive", path);
                    else if (name.StartsWith("Dropbox", StringComparison.Ordinal)) Add("Dropbox", path);
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found;
    }

    /// <summary>Windows crea la carpeta de OneDrive en casi todos los equipos, se use o no: vacía no se ofrece.</summary>
    private static bool Used(string? path)
    {
        try { return path is { Length: > 0 } && Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any(e => Path.GetFileName(e) is var n && n[0] != '.' && !n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    private static List<string> Dropbox(string info)
    {
        var paths = new List<string>();
        try
        {
            if (!File.Exists(info) || new FileInfo(info).Length > 100_000) return paths;
            using JsonDocument json = JsonDocument.Parse(File.ReadAllBytes(info));
            if (json.RootElement.ValueKind != JsonValueKind.Object) return paths;
            foreach (JsonProperty account in json.RootElement.EnumerateObject())
                if (account.Value.ValueKind == JsonValueKind.Object && account.Value.TryGetProperty("path", out JsonElement path) && path.ValueKind == JsonValueKind.String) paths.Add(path.GetString()!);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return paths;
    }

    /// <summary>En Windows, Google Drive es una unidad más. Solo se pregunta a los discos del equipo: uno de red apagado tardaría medio minuto en contestar.</summary>
    private static IEnumerable<string> GoogleDrives()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            bool google = false;
            try { google = drive.DriveType == DriveType.Fixed && drive.IsReady && drive.VolumeLabel.StartsWith("Google Drive", StringComparison.OrdinalIgnoreCase); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (google) yield return drive.RootDirectory.FullName;
        }
    }
}

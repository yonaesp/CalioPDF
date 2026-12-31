namespace CalioPdf.Core;

/// <summary>El nombre del programa, en un solo sitio. packaging/empaquetar.sh lo lee de aquí para el instalador.
/// La clave «EditorPDF» que se guarda dentro de los PDF (OverlayService, PageMarks) no es el nombre: es la del formato, y si cambia, los objetos
/// de los PDF ya hechos dejan de poder editarse.</summary>
public static class Brand
{
    /// <remarks>No es const a propósito: el compilador juntaría T($"Acerca de {Brand.Name}") en un solo texto, que no está en las tablas.</remarks>
    public static string Name => "Calio PDF";
    /// <summary>El nombre sin espacio: ejecutable, carpetas y registro.</summary>
    public const string Id = "CalioPDF";
    public const string Site = "https://caliopdf.com";
    public const string Source = "https://github.com/yonaesp/CalioPDF";
    /// <summary>Adonde llegan las sugerencias y los informes de fallo. Es un reenvío: no hay buzón.</summary>
    public static string Mail => "soporte@caliopdf.com";
    /// <summary>Su ficha en la Microsoft Store: apps.microsoft.com/detail/…</summary>
    public const string StoreId = "9PCQ2HDPR5WT";

    /// <summary>Cómo se llama al sistema en un aviso: «Windows no ha podido abrir el enlace».</summary>
    public static string System => OperatingSystem.IsMacOS() ? T("El Mac") : Linux ? T("El sistema") : "Windows";

    /// <summary>En un Linux de verdad. Las pruebas de siempre corren en Linux haciendo de Windows, con CALIOPDF_SISTEMA=windows.</summary>
    public static bool Linux { get; } = OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CALIOPDF_SISTEMA") != "windows";

    /// <summary>Donde se guardan los ajustes, las firmas y los idiomas descargados. No sale del equipo.</summary>
    public static string DataFolder => Store.Folder is { } own ? Path.Combine(own, "LocalState") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Id);
    /// <summary>Ficheros de paso, que Windows puede borrar.</summary>
    public static string TempFolder => Store.Folder is { } own ? Path.Combine(own, "TempState") : Linux ? Path.Combine(Cache, Id) : Path.Combine(Path.GetTempPath(), Id);

    // En Linux, /tmp es de todos los usuarios del equipo: otro podría leer los documentos o adelantarse a crear la carpeta.
    private static string Cache => Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } own && Path.IsPathRooted(own) ? own : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
    /// <summary>Una carpeta vacía dentro de la de paso.</summary>
    public static DirectoryInfo PrivateFolder(string folder) => OperatingSystem.IsWindows() ? Directory.CreateDirectory(folder) : Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

    /// <summary>La carpeta de los ajustes, solo para su dueño: ahí van los nombres de los documentos y lo que se rellena en los formularios.</summary>
    public static void CloseDataFolder()
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(PrivateFolder(DataFolder).FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static string NewTempFolder()
    {
        string folder = Path.Combine(TempFolder, Guid.NewGuid().ToString("N")[..8]);
        return PrivateFolder(folder).FullName;
    }
}

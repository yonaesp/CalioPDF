using System.Globalization;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Rendering;

namespace CalioPdf.Core.Documents;

/// <summary>Guardar sin preguntar: el nombre se hace con una plantilla, y nunca se pisa un fichero.</summary>
public static class AutoSave
{
    /// <summary>Lo que se puede poner en la plantilla.</summary>
    public static IReadOnlyList<string> Marks { get; } = [T("{título}"), T("{fecha}"), T("{hora}"), T("{número}")];

    /// <summary>El nombre, sin «.pdf». Lo que no vale en un nombre de fichero se cambia por «_».</summary>
    public static string Name(string pattern, string title, DateTime now, int number)
    {
        string name = Texts.Marks(pattern)
            .Replace("{título}", title.Trim().Length > 0 ? title.Trim() : T("Impreso"), StringComparison.OrdinalIgnoreCase)
            .Replace("{fecha}", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{hora}", now.ToString("HH.mm.ss", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{número}", number.ToString("000", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        // Un título puede traer una barra («Acta 12/2026»): aquí no separa carpetas.
        name = ForeignFile.SafeName(name.Replace('/', '-').Replace('\\', '-').Trim() + ".pdf");
        name = Path.GetFileNameWithoutExtension(name).TrimEnd(' ', '.');
        return name.Length > 0 ? name : T("Impreso");
    }

    /// <summary>Escribe el PDF en la carpeta. Si <paramref name="join"/> da por bueno el que ya hay con ese nombre, se añade al final de él; si no, va con otro nombre.</summary>
    /// <returns>Dónde ha quedado, y si se ha juntado.</returns>
    public static (string Path, bool Joined) Write(string folder, string name, byte[] pdf, Func<string, bool>? join = null)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name + ".pdf");
        if (join is not null && File.Exists(path) && join(path) && Joined(path, pdf) is { } both)
        {
            // Entero en otro fichero y después el cambio: si se va la luz, queda el de antes.
            string part = path + ".parte";
            File.WriteAllBytes(part, both);
            File.Move(part, path, overwrite: true);
            return (path, true);
        }
        for (int n = 2; ; n++)
        {
            // «CreateNew» falla si ya está: otro programa puede haberlo escrito entre medias.
            try { using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write); file.Write(pdf); return (path, false); }
            catch (IOException) when (File.Exists(path) && n < 10000) { path = Path.Combine(folder, $"{name} ({n}).pdf"); }
        }
    }

    private static byte[]? Joined(string path, byte[] pdf)
    {
        try
        {
            byte[] old = File.ReadAllBytes(path);
            using PdfiumDocument there = PdfiumDocument.Open(old);
            return PageOperations.InsertDocument(old, there.PageCount, pdf);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException || TextEditService.IsEngineRefusal(e)) { return null; }
    }
}

/// <summary>Mira una carpeta y dice qué ficheros han llegado y están ya enteros. No hace nada con ellos.</summary>
/// <param name="done">Lo que ya se hizo: la ruta, con su tamaño y su fecha. Si un fichero cambia, vuelve a tocar.</param>
public sealed class FolderWatch(string folder, Dictionary<string, string> done)
{
    private Dictionary<string, string> _before = [];

    public string Folder => folder;
    public Dictionary<string, string> Done => done;

    /// <summary>Los que toca hacer. Si la carpeta no se puede mirar, falla: no es lo mismo que no haya nada.</summary>
    public IReadOnlyList<string> Ready()
    {
        var now = new Dictionary<string, string>();
        foreach (FileInfo file in Files()) now[file.FullName] = Stamp(file);
        // Entero: no ha cambiado desde la vez anterior y nadie lo está escribiendo.
        List<string> ready = [.. now.Where(f => _before.GetValueOrDefault(f.Key) == f.Value && done.GetValueOrDefault(f.Key)?.TrimStart(Started) != f.Value && Free(f.Key)).Select(f => f.Key).Order(StringComparer.CurrentCultureIgnoreCase)];
        _before = now;
        return ready;
    }

    private IEnumerable<FileInfo> Files() => new DirectoryInfo(folder).EnumerateFiles().Where(f => f.Length > 0 && f.Name[0] is not ('.' or '~') && (f.Attributes & FileAttributes.Hidden) == 0
        && (f.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) || Creation.Importer.Knows(f.Name)));

    public int Count() => Files().Count();

    /// <summary>Lo que hay ahora se da por hecho.</summary>
    public void Skip() { foreach (FileInfo file in Files()) done[file.FullName] = Stamp(file); }

    private const char Started = '!';

    /// <summary>Se empieza con él. Se apunta antes: si se lleva por delante el programa, al volver a abrirlo no se intenta otra vez.</summary>
    public void Start(string path) { if (_before.TryGetValue(path, out string? stamp)) done[path] = Started + stamp; }

    /// <summary>No se ha podido por algo que no es suyo, como que falte la carpeta de salida: se volverá a probar.</summary>
    public void Again(string path) => done.Remove(path);

    /// <summary>Los que se quedaron a medias la última vez. Se dan por hechos.</summary>
    public IReadOnlyList<string> Broken()
    {
        string[] left = [.. done.Where(d => d.Value.StartsWith(Started)).Select(d => d.Key)];
        foreach (string path in left) done[path] = done[path].TrimStart(Started);
        return left;
    }

    public void Finish(string path)
    {
        if (_before.TryGetValue(path, out string? stamp)) done[path] = stamp;
        // Los que ya no están se olvidan, para que la lista no crezca siempre.
        if (_before.Count > 0 && done.Count > 2 * _before.Count + 100) foreach (string gone in done.Keys.Where(k => !_before.ContainsKey(k)).ToList()) done.Remove(gone);
    }

    private static string Stamp(FileInfo file) => $"{file.Length}|{file.LastWriteTimeUtc.Ticks}";

    private static bool Free(string path)
    {
        try { using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

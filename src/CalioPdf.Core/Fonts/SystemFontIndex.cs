using System.Collections.Concurrent;
using System.Reflection;
using KillerPdf.Engine.Fonts;

namespace CalioPdf.Core.Fonts;

/// <summary>Una fuente disponible para escribir texto nuevo: un fichero del sistema (o una cara de una colección).</summary>
public sealed record SystemFontFace(string Path, int Index, SfntInfo Info)
{
    public string Key => FontNames.Normalize(Info.PostScriptName.Length > 0 ? Info.PostScriptName : Info.FullName);
    public string FamilyKey => FontNames.Normalize(Info.Family);
}

/// <summary>Índice de las fuentes instaladas: carpetas de Windows (sistema y del usuario), de Mac o de Linux.
/// Se construye una vez, en segundo plano, leyendo solo las cabeceras.</summary>
public sealed class SystemFontIndex
{
    private List<SystemFontFace> _faces = [];
    private readonly ConcurrentDictionary<(string, int), TrueTypeFont?> _loaded = new();

    public IReadOnlyList<SystemFontFace> Faces => _faces;

    public static IEnumerable<string> DefaultFolders()
    {
        if (OperatingSystem.IsWindows())
        {
            yield return Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            yield return System.IO.Path.Combine(local, "Microsoft", "Windows", "Fonts");
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return "/System/Library/Fonts";
            yield return "/Library/Fonts";
            yield return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Fonts");
        }
        else
        {
            yield return "/usr/share/fonts";
            yield return "/usr/local/share/fonts";
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return System.IO.Path.Combine(home, ".fonts");
            yield return System.IO.Path.Combine(home, ".local", "share", "fonts");
        }
    }

    /// <summary>Recorre las carpetas de fuentes. Con <paramref name="cachePath"/>, las cabeceras ya leídas se toman de
    /// ese fichero mientras el tamaño y la fecha del fichero de fuente no cambien: del segundo arranque en adelante no se
    /// abre ninguna fuente (en Windows, abrir cientos de ficheros con el antivirus delante cuesta segundos).</summary>
    public static SystemFontIndex Build(IEnumerable<string>? folders = null, string? cachePath = null)
    {
        var index = new SystemFontIndex();
        Dictionary<string, CacheEntry> cache = LoadCache(cachePath);
        var seen = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);
        bool changed = false;
        foreach (string folder in folders ?? DefaultFolders())
        {
            if (!Directory.Exists(folder)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }); }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { continue; }
            foreach (string file in files)
            {
                string ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
                if (ext is not (".ttf" or ".otf" or ".ttc")) continue;
                try
                {
                    var info = new FileInfo(file);
                    long length = info.Length, ticks = info.LastWriteTimeUtc.Ticks;
                    if (!cache.TryGetValue(file, out CacheEntry? entry) || entry.Length != length || entry.Ticks != ticks)
                    {
                        entry = new CacheEntry(length, ticks, SfntInfo.ReadFile(file).Select(f => new CachedFace(f.Index, f.Info)).ToList());
                        changed = true;
                    }
                    seen[file] = entry;
                    foreach (CachedFace face in entry.Faces) index._faces.Add(new SystemFontFace(file, face.Index, face.Info));
                }
                // Una fuente rota no puede dejar sin las demás: esto se lee en cada arranque, y sin fuentes no se edita.
                catch (Exception e) when (e is not OutOfMemoryException) { }
            }
        }
        if (cachePath is not null && (changed || seen.Count != cache.Count)) SaveCache(cachePath, seen);
        return index;
    }

    /// <summary>Añade las fuentes de un fichero que no estaba. Devuelve las caras nuevas.</summary>
    public IReadOnlyList<SystemFontFace> Add(string file)
    {
        var added = SfntInfo.ReadFile(file).Select(f => new SystemFontFace(file, f.Index, f.Info)).ToList();
        _faces = [.. _faces.Where(f => f.Path != file), .. added];
        return added;
    }

    internal sealed record CachedFace(int Index, SfntInfo Info);
    internal sealed record CacheEntry(long Length, long Ticks, List<CachedFace> Faces);
    internal sealed record CacheFile(int Version, Dictionary<string, CacheEntry> Files);
    private const int CacheVersion = 2;

    private static Dictionary<string, CacheEntry> LoadCache(string? path)
    {
        if (path is null || !File.Exists(path)) return new(StringComparer.Ordinal);
        try
        {
            CacheFile? file = System.Text.Json.JsonSerializer.Deserialize(File.ReadAllBytes(path), CoreJson.Default.CacheFile);
            if (file is { Version: CacheVersion, Files: not null }) return new(file.Files, StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
            or NotSupportedException) { }
        return new(StringComparer.Ordinal);
    }

    private static void SaveCache(string path, Dictionary<string, CacheEntry> files)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            File.WriteAllBytes(temp, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new CacheFile(CacheVersion, files), CoreJson.Default.CacheFile));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Carga una cara como fuente del motor (null si el motor no la admite, p. ej. CFF2 o sin permiso de incrustar).</summary>
    public TrueTypeFont? Load(SystemFontFace face) => _loaded.GetOrAdd((face.Path, face.Index), _ =>
    {
        try
        {
            byte[] data = File.ReadAllBytes(face.Path);
            if (face.Index > 0 || SfntInfo.Count(data) > 1) data = SfntInfo.Extract(data, face.Index);
            return TrueTypeFont.Load(data);
        }
        catch (Exception e) when (e is IOException or FormatException or NotSupportedException or ArgumentException
            or InvalidDataException or IndexOutOfRangeException or UnauthorizedAccessException or OverflowException)
        {
            return null;
        }
    });

    /// <summary>Las Liberation que trae el motor dentro (licencia OFL): el último recurso, siempre disponibles.</summary>
    public static TrueTypeFont? BundledLiberation(string kind, bool bold, bool italic)
    {
        string style = (bold, italic) switch
        {
            (true, true) => "BoldItalic",
            (true, false) => "Bold",
            (false, true) => "Italic",
            _ => "Regular"
        };
        string resource = $"KillerPdf.Engine.Fonts.Liberation{kind}-{style}.ttf";
        Assembly engine = typeof(TrueTypeFont).Assembly;
        using Stream? stream = engine.GetManifestResourceStream(resource);
        if (stream is null) return null;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return TrueTypeFont.Load(memory.ToArray());
    }
}

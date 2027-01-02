namespace CalioPdf.Core.Documents;

/// <summary>Escribir un fichero de manera que, si se va la luz, quede entero el de antes o entero el nuevo.</summary>
public static class SafeFile
{
    /// <summary>Primero en otro fichero, hasta el disco de verdad, y después el cambio de nombre. Sin lo segundo, Windows puede apuntar el nombre nuevo antes que su contenido: tras un apagón queda
    /// un fichero del tamaño justo y lleno de ceros.</summary>
    public static void Write(string path, byte[] bytes)
    {
        path = RealPath(path);
        string part = path + ".tmp";
        try
        {
            using (var file = new FileStream(part, FileMode.Create, FileAccess.Write)) { file.Write(bytes); file.Flush(flushToDisk: true); }
            Replace(part, path);
        }
        catch
        {
            try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Pone un fichero en el sitio de otro. Si ese otro lo tiene abierto un programa, Windows contesta que no hay permiso; lo que tiene arreglo es decir que está abierto, y eso lo dice al intentar abrirlo.</summary>
    internal static void Replace(string from, string to)
    {
        try { File.Move(from, to, overwrite: true); }
        catch (UnauthorizedAccessException) when (File.Exists(to))
        {
            using (new FileStream(to, FileMode.Open, FileAccess.Write, FileShare.None)) { }
            throw;
        }
    }

    /// <summary>Un enlace a un fichero de otro sitio sigue siendo un enlace: se escribe en el de verdad.</summary>
    internal static string RealPath(string path)
    {
        try { return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path; }
        // Roto, en círculo, o en un disco que no sabe de enlaces: se guarda donde se ha pedido.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return path; }
    }

    public static Task WriteAsync(string path, byte[] bytes) => Task.Run(() => Write(path, bytes));

    /// <summary>Si dos rutas llevan al mismo fichero. En Linux «Plano.pdf» y «plano.pdf» son dos.</summary>
    public static bool Same(string? a, string? b) => string.Equals(a, b, Brand.Linux ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
}

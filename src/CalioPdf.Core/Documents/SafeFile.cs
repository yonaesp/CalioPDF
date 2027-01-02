namespace CalioPdf.Core.Documents;

/// <summary>Escribir un fichero de manera que, si se va la luz, quede entero el de antes o entero el nuevo.</summary>
public static class SafeFile
{
    /// <summary>Primero en otro fichero, hasta el disco de verdad, y después el cambio de nombre. Sin lo segundo, Windows puede apuntar el nombre nuevo antes que su contenido: tras un apagón queda
    /// un fichero del tamaño justo y lleno de ceros.</summary>
    public static void Write(string path, byte[] bytes)
    {
        string part = path + ".tmp";
        using (var file = new FileStream(part, FileMode.Create, FileAccess.Write)) { file.Write(bytes); file.Flush(flushToDisk: true); }
        File.Move(part, path, overwrite: true);
    }
}

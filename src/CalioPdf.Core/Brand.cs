namespace CalioPdf.Core;

/// <summary>El nombre del programa, en un solo sitio. packaging/empaquetar.sh lo lee de aquí para el instalador.
/// La clave «EditorPDF» que se guarda dentro de los PDF (OverlayService, PageMarks) no es el nombre: es la del formato, y si cambia, los objetos
/// de los PDF ya hechos dejan de poder editarse.</summary>
public static class Brand
{
    public const string Name = "Calio PDF";
    /// <summary>El nombre sin espacio: ejecutable, carpetas y registro.</summary>
    public const string Id = "CalioPDF";
    public const string Site = "https://caliopdf.com";
    public const string Source = "https://github.com/yonaesp/CalioPDF";

    /// <summary>Donde se guardan los ajustes, las firmas y los idiomas descargados. No sale del equipo.</summary>
    public static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Id);
    /// <summary>Ficheros de paso, que Windows puede borrar.</summary>
    public static string TempFolder => Path.Combine(Path.GetTempPath(), Id);
}

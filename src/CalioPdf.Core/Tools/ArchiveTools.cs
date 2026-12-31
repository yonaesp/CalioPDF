using CalioPdf.Core.Archive;

namespace CalioPdf.Core.Tools;

public static class ArchiveTools
{
    public static IEnumerable<DocumentTool> All() =>
    [
        new("pdfa", T("Convertir"), T("Guardar como PDF/A"), "Archive", T("El formato para archivar y para presentar en la Administración: lleva dentro todo lo que hace falta para verse siempre igual"), Run)
        {
            Words = T("pdf/a archivo conservar largo plazo administración sede electrónica registro iso 19005"), Accept = T("Convertir"),
            Fields = [new("adjuntos", T("Conservar los ficheros adjuntos"), FieldKind.Check, "sí") { Hint = T("Con adjuntos sale PDF/A-3; sin ellos, PDF/A-2") }]
        }
    ];

    private static ToolResult Run(ToolInput i)
    {
        if (i.Bytes.AsSpan().IndexOf("/ByteRange"u8) >= 0) throw new ToolError(T("este documento está firmado, y al convertirlo la firma dejaría de valer. Convierte el original y fírmalo después."));
        string stem = Path.GetFileNameWithoutExtension(i.Name);
        ArchiveOutcome made = PdfAConverter.Convert(i.Bytes, i.Fonts, stem, i.On("adjuntos"), i.Cancel, i.Progress);
        var notes = new List<string>();
        if (made.Fonts > 0) notes.Add(made.Fonts == 1 ? T("se ha metido dentro la fuente que faltaba") : T($"se han metido dentro las {made.Fonts} fuentes que faltaban"));
        if (made.Pictures.Count > 0) notes.Add(made.Pictures.Count == 1 ? T($"la página {made.Pictures[0] + 1} va como imagen, con su texto detrás") : T($"{made.Pictures.Count} páginas van como imagen, con su texto detrás"));
        if (made.Hidden > 0) notes.Add(made.Hidden == 1 ? T("se ha quitado una anotación oculta o un fichero pegado") : T($"se han quitado {made.Hidden} anotaciones ocultas o ficheros pegados"));
        if (made.Shown > 0) notes.Add(made.Shown == 1 ? T("1 casilla que estaba oculta ahora se ve: mira que no diga nada que sobre") : T($"{made.Shown} casillas que estaban ocultas ahora se ven: mira que no digan nada que sobre"));
        if (made.Code) notes.Add(T("se ha quitado el código (JavaScript y acciones), que no se admite"));
        if (made.Attachments > 0) notes.Add(made.Attachments == 1 ? T("lleva 1 adjunto") : T($"lleva {made.Attachments} adjuntos"));
        return new ToolResult(null, T($"PDF/A-{made.Part}b{(notes.Count > 0 ? ": " + string.Join("; ", notes) : "")}.")) { Files = [($"{stem}-PDFA.pdf", made.Document)] };
    }
}

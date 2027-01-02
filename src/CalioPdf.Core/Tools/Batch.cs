using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;

namespace CalioPdf.Core.Tools;

/// <summary>Un paso de una acción: una herramienta con sus datos ya puestos.</summary>
public sealed record BatchStep(string Tool, Dictionary<string, string> Values)
{
    public string Name => ToolCatalog.Find(Tool)?.Name ?? Tool;
}

public sealed record BatchOutcome(string File, IReadOnlyList<string> Made, string Message, bool Ok)
{
    /// <summary>Se ha hecho, pero un paso no ha encontrado nada que cambiar: hay que mirarlo antes de darlo por bueno.</summary>
    public bool Look { get; init; }
    /// <summary>Lo que hay que mirar es que un paso no ha encontrado nada que hacer.</summary>
    public bool Nothing { get; init; }
}

/// <summary>Varias herramientas seguidas sobre varios ficheros. Nunca toca los originales: lo que sale va a la carpeta que se diga.</summary>
public static class Batch
{
    /// <summary>Las que valen para un lote: las que cambian el documento o lo convierten en ficheros.</summary>
    public static IEnumerable<DocumentTool> Steps => ToolCatalog.All.Where(t => !t.Creates && t.Id is not ("propiedades" or "reemplazar" or "comparar" or "superponer" or "accesibilidad" or "analizar" or "imprenta"));

    public static IReadOnlyList<BatchOutcome> Run(IReadOnlyList<string> files, IReadOnlyList<BatchStep> steps, string folder, FontResolver fonts, Action<string>? progress = null, CancellationToken cancel = default, bool alone = false)
    {
        Directory.CreateDirectory(folder);
        var done = new List<BatchOutcome>();
        for (int n = 0; n < files.Count; n++)
        {
            cancel.ThrowIfCancellationRequested();
            string file = files[n], name = Path.GetFileName(file), stem = Path.GetFileNameWithoutExtension(file);
            void Tell(string what) => progress?.Invoke(files.Count > 1 ? T($"{n + 1} de {files.Count} · {name}: {what}") : $"{name}: {what}");
            var made = new List<string>();
            try
            {
                Tell(T("abriendo"));
                // Con límites de su autor y sin su contraseña, un lote no puede devolverlo sin ellos.
                bool limited = false, copies = true;
                byte[] raw = Importer.Knows(file) ? [] : File.ReadAllBytes(file);
                if (raw.Length > 0 && DocumentSession.IsProtected(raw))
                    using (var closed = Rendering.PdfiumDocument.Open(raw)) (limited, copies) = (!closed.AllAllowed, (closed.Permissions & 16) != 0);
                byte[] bytes = Importer.Knows(file) ? Importer.ToPdf(file, fonts, new ImportOptions { Alone = alone }, cancel).Pdf : DocumentSession.Readable(raw);
                bool changed = Importer.Knows(file);
                var said = new List<string>();
                bool look = false, nothing = false;
                void Clean()
                {
                    (bytes, string? why) = DocumentSession.Cleaned(bytes);
                    if (why is null) return;
                    look = true;
                    said.Add(T($"No se ha podido rehacer el fichero limpio ({why}): lo que se ha borrado o cambiado sigue dentro, aunque no se vea."));
                }
                foreach (BatchStep step in steps)
                {
                    DocumentTool tool = ToolCatalog.Find(step.Tool) ?? throw new ToolError(T($"no existe la herramienta «{step.Tool}»."));
                    Tell(Inside(tool.Name));
                    if (tool.Id == "desproteger") limited = false;
                    else if (limited && !(copies && tool.Group == T("Convertir"))) throw new ToolError(T("su autor le puso límites, y aquí se perderían. Quítaselos antes con «Quitar la contraseña»."));
                    // La contraseña se pone a lo ya limpio: después no se podría.
                    if (tool.Id == "proteger" && changed) Clean();
                    var values = tool.Defaults();
                    foreach (var (key, value) in step.Values) values[key] = value;
                    ToolResult result = ToolCatalog.Run(tool, new ToolInput(bytes, stem + ".pdf", values, fonts) { Cancel = cancel, Progress = Tell });
                    foreach (var (fileName, data) in result.Files)
                    {
                        bool pdf = Path.GetExtension(fileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
                        (byte[] part, string? why) = pdf ? DocumentSession.Cleaned(data) : (data, null);
                        if (why is not null) { look = true; said.Add($"{fileName}: {T($"No se ha podido rehacer el fichero limpio ({why}): lo que se ha borrado o cambiado sigue dentro, aunque no se vea.")}"); }
                        made.Add(Write(folder, fileName, part, file));
                    }
                    if (result.Document is { } next) (bytes, changed) = (next, true);
                    if (result.Message.Length > 0) said.Add(steps.Count > 1 ? $"{tool.Name}: {result.Message}" : result.Message);
                    look |= result.NothingDone || result.LookAgain;
                    nothing |= result.NothingDone;
                }
                if (changed) { Clean(); made.Add(Write(folder, stem + ".pdf", bytes, file)); }
                done.Add(new(file, made, string.Join("\n", said), true) { Look = look, Nothing = nothing });
            }
            catch (OperationCanceledException) { throw; }
            catch (UnauthorizedAccessException e) when (Documents.Reason.IsOurs(e)) { done.Add(new(file, made, T("Tiene contraseña para abrirlo. Quítasela antes."), false)); }
            // Uno mal hecho no puede parar a los demás.
            catch (Exception e) { done.Add(new(file, made, Reason.Sentence(e), false)); }
        }
        return done;
    }

    /// <summary>Escribe sin pisar nada: ni el original ni lo que ya hubiera con ese nombre.</summary>
    private static string Write(string folder, string name, byte[] data, string original)
    {
        string stem = Path.GetFileNameWithoutExtension(name), extension = Path.GetExtension(name), path = Path.Combine(folder, name);
        for (int n = 2; File.Exists(path) || string.Equals(Path.GetFullPath(path), Path.GetFullPath(original), StringComparison.OrdinalIgnoreCase); n++) path = Path.Combine(folder, $"{stem} ({n}){extension}");
        File.WriteAllBytes(path, data);
        return path;
    }
}

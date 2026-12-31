using CalioPdf.Core.Documents;
using CalioPdf.Core.Rendering;

namespace CalioPdf.Core.Tools;

/// <summary>Todas las herramientas que trabajan con el documento entero.</summary>
public static partial class ToolCatalog
{
    public static IReadOnlyList<DocumentTool> All { get; } = Gather();

    private static List<DocumentTool> Gather()
    {
        List<DocumentTool> all = [.. ProtectTools.All(), .. CreateTools.All(), .. JoinTools.All(), .. TemplateTools.All(), .. CodeTools.All(), .. OcrTools.All(), .. CompareTools.All(), .. AccessTools.All(), .. AnalyzeTools.All(), .. ArchiveTools.All(), .. ConvertTools.All(), .. PageTools.All(), .. MarkTools.All(), .. FormTools.All(), .. InfoTools.All()];
        AddMore(all);
        return all;
    }

    /// <summary>Para quien compile su propia versión: con esta parte escrita en otro fichero se añaden herramientas sin tocar los de aquí.</summary>
    static partial void AddMore(List<DocumentTool> all);

    /// <summary>La aplica. Si el fichero viene mal hecho y el motor no puede con él, lo rehace PDFium, se arregla lo que PDFium copia tal cual y se prueba otra vez.</summary>
    public static ToolResult Run(DocumentTool tool, ToolInput input)
    {
        try { return tool.Run(input); }
        catch (Exception first) when (!tool.Creates && first is not (ToolError or OperationCanceledException or IOException or UnauthorizedAccessException))
        {
            try
            {
                // Rehacerlo lo dejaría sin contraseña ni límites, y sin avisar.
                if (DocumentSession.IsProtected(input.Bytes)) throw new ToolError(T($"está protegido, y así no se puede: {Reason.Of(first)} Quítale antes la contraseña."));
                using PdfiumDocument render = PdfiumDocument.Open(input.Bytes);
                return tool.Run(input.With(DocumentRepair.Fix(DocumentRepair.DropDangling(render.SaveCopy(removeSecurity: true)))));
            }
            catch (Exception second) when (second is not (ToolError or OperationCanceledException))
            {
                throw new ToolError(T($"este PDF no se deja: {Reason.Of(second is NotSupportedException ? second : first)}"));
            }
        }
    }

    public static DocumentTool? Find(string id) => All.FirstOrDefault(t => t.Id == id);
}

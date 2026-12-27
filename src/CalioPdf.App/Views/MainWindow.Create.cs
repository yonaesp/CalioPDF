using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;

namespace CalioPdf.App.Views;

/// <summary>Abrir lo que no es un PDF: se convierte y queda como un documento nuevo, sin tocar el original.</summary>
public sealed partial class MainWindow
{
    private CancellationTokenSource? _importing;

    private Task ImportAsync(string path) => ImportAsync(Path.GetFileName(path), Path.GetFileNameWithoutExtension(path), async cancel =>
    {
        var fonts = (await _editorReady).Fonts;
        return await Task.Run(() => Importer.ToPdf(path, fonts, new ImportOptions(), cancel), cancel);
    });

    private async Task ImportAsync(string what, string title, Func<CancellationToken, Task<(byte[] Pdf, string? Note)>> make)
    {
        _importing?.Cancel();
        CancellationTokenSource mine = _importing = new CancellationTokenSource();
        SetStatus($"Convirtiendo «{what}» en PDF…");
        try
        {
            (byte[] pdf, string? note) = await make(mine.Token);
            if (mine.IsCancellationRequested) return;
            OpenTab(DocumentSession.Unsaved(pdf, title + ".pdf"), keep: true);
            if (_tool is Tool.EditText or Tool.Organize) SetTool(Tool.Select);
            SetStatus(note is null ? $"«{what}» convertido en PDF. Guárdalo con Ctrl+S." : $"{note} Guárdalo con Ctrl+S.", note is null ? Paleta.Good : Paleta.Warn);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is NotSupportedException or IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
        {
            SetStatus($"No se ha podido convertir «{what}»: {(e is NotSupportedException or IOException or UnauthorizedAccessException ? Reason.Of(e) : "está dañado o no es de ese tipo.")}", Paleta.Bad);
        }
    }

    /// <summary>Lo último copiado: unos ficheros, una imagen (una captura) o un texto.</summary>
    private async Task NewFromClipboardAsync()
    {
        if (Clipboard is not { } clipboard) return;
        try
        {
            string[] files = [.. (await clipboard.TryGetFilesAsync() ?? []).Select(f => Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(f)).OfType<string>().Where(p => Importer.Knows(p) || Path.GetExtension(p).Equals(".pdf", StringComparison.OrdinalIgnoreCase))];
            if (files.Length > 0) { foreach (string f in files) LoadFile(f); return; }
            using (Bitmap? image = await clipboard.TryGetBitmapAsync())
                if (image is not null)
                {
                    using var png = new MemoryStream();
                    image.Save(png);
                    byte[] data = png.ToArray();
                    await ImportAsync("la imagen copiada", "Imagen copiada", _ => Task.Run(() => (Importer.Pictures(PictureReader.Read(data), new ImportOptions("imagen")), (string?)null)));
                    return;
                }
            if (await clipboard.TryGetTextAsync() is { } text && text.Trim().Length > 0)
            {
                var fonts = (await _editorReady).Fonts;
                await ImportAsync("el texto copiado", "Texto copiado", cancel => Task.Run(() => (Importer.Written(text, false, null, fonts, new ImportOptions(), "Texto copiado", cancel), (string?)null), cancel));
                return;
            }
            SetStatus("No hay nada copiado que se pueda pasar a PDF.");
        }
        catch (Exception e) when (e is not OutOfMemoryException) { SetStatus("El portapapeles no responde: prueba otra vez.", Paleta.Bad); }
    }
}

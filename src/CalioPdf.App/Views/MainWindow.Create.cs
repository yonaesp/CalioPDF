using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;

namespace CalioPdf.App.Views;

/// <summary>Abrir lo que no es un PDF: se convierte y queda como un documento nuevo, sin tocar el original.</summary>
public sealed partial class MainWindow
{
    /// <summary>Se convierte de uno en uno: al elegir varios, cada uno espera su turno.</summary>
    private readonly SemaphoreSlim _importing = new(1, 1);

    private async Task ImportAsync(string path)
    {
        bool asks = Programs.NeedsTrust(path);
        if (asks && !await YesAsync(T("¿Te fías de este documento?"), T($"«{ForeignFile.SafeName(Path.GetFileName(path))}» puede llamar a otros equipos al abrirse, y para convertirlo hay que abrirlo con {(Programs.Web.Contains(Path.GetExtension(path).ToLowerInvariant()) ? T("el navegador") : T("Office"))}. Hazlo solo si te fías de quien te lo ha mandado."),
            T("Convertirlo"), T("Cancelar"))) return;
        await ImportAsync(Path.GetFileName(path), Path.GetFileNameWithoutExtension(path), async cancel =>
        {
            var fonts = (await _editorReady).Fonts;
            return await Task.Run(() => Importer.ToPdf(path, fonts, new ImportOptions(Trusted: asks), cancel), cancel);
        });
    }

    private async Task ImportAsync(string what, string title, Func<CancellationToken, Task<(byte[] Pdf, string? Note)>> make)
    {
        await _importing.WaitAsync();
        SetStatus(T($"Convirtiendo «{what}» en PDF… Esc para parar."));
        using var stop = new CancellationTokenSource();
        _job = stop;
        try
        {
            (byte[] pdf, string? note) = await make(stop.Token);
            if (await ShowNewAsync(DocumentSession.Unsaved(pdf, title + ".pdf")) && _tool is Tool.EditText or Tool.Organize) SetTool(Tool.Select);
            SetStatus(note is null ? T($"«{what}» convertido en PDF. Guárdalo con Ctrl+S.") : T($"{note} Guárdalo con Ctrl+S."), note is null ? Paleta.Good : Paleta.Warn);
        }
        catch (OperationCanceledException) { SetStatus(T("Parado.")); }
        catch (Exception e)
        {
            if (e is OutOfMemoryException) GC.Collect();
            if (e is not (OutOfMemoryException or NotSupportedException or IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException or System.Text.RegularExpressions.RegexMatchTimeoutException)) CrashLog.Write(e);
            SetStatus(T($"No se ha podido convertir «{what}»: {(e is NotSupportedException or IOException or UnauthorizedAccessException or System.Text.RegularExpressions.RegexMatchTimeoutException ? Reason.Of(e) : T("está dañado o no es de ese tipo."))}"), Paleta.Bad);
        }
        finally { _job = null; _importing.Release(); }
    }

    /// <summary>Lo que se está convirtiendo o pasando por un lote, para poder pararlo con Esc.</summary>
    private CancellationTokenSource? _job;

    /// <summary>Lo último copiado: unos ficheros, una imagen (una captura) o un texto.</summary>
    private async Task NewFromClipboardAsync()
    {
        if (Clipboard is not { } clipboard) return;
        try
        {
            string[] files = [.. (await clipboard.TryGetFilesAsync() ?? []).Select(f => Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(f)).OfType<string>().Where(p => Importer.Knows(p) || Path.GetExtension(p).Equals(".pdf", StringComparison.OrdinalIgnoreCase))];
            if (files.Length > 0) { foreach (string f in files) await OpenFileAsync(f); return; }
            using (Bitmap? image = await clipboard.TryGetBitmapAsync())
                if (image is not null)
                {
                    using var png = new MemoryStream();
                    image.Save(png);
                    byte[] data = png.ToArray();
                    await ImportAsync(T("la imagen copiada"), T("Imagen copiada"), _ => Task.Run(() => (Importer.Pictures(PictureReader.Read(data), new ImportOptions("imagen")), (string?)null)));
                    return;
                }
            if (await clipboard.TryGetTextAsync() is { } text && text.Trim().Length > 0)
            {
                var fonts = (await _editorReady).Fonts;
                await ImportAsync(T("el texto copiado"), T("Texto copiado"), cancel => Task.Run(() => (Importer.Written(text, false, null, fonts, new ImportOptions(), T("Texto copiado"), cancel), (string?)null), cancel));
                return;
            }
            SetStatus(T("No hay nada copiado que se pueda pasar a PDF."));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { SetStatus(T("El portapapeles no responde: prueba otra vez."), Paleta.Bad); }
    }
}

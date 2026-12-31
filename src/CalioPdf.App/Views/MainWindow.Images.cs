using CalioPdf.Core.Documents;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using CalioPdf.Core.Access;
using CalioPdf.Core.Conversion;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using SkiaSharp;

namespace CalioPdf.App.Views;

/// <summary>Lo que se hace con una imagen de la página desde su menú.</summary>
public partial class MainWindow
{
    private IEnumerable<Control> ImageItems(PageView page, PageObject image)
    {
        if (image.Kind == PageObjectKind.Image)
        {
            yield return Item(T("Cambiar por otra…"), "", () => _ = SwapImageAsync(image));
            yield return Item(T("Copiar la imagen"), "", () => _ = CopyImageAsync(image));
            yield return Item(T("Guardar la imagen…"), "", () => _ = SaveImageAsync(image));
        }
        if (image.Kind != PageObjectKind.Path)
        {
            yield return MenuGroup(T("Girar y recortar"), [.. TurnItems()]);
            yield return Item(T("Describir imagen…"), "", () => _ = DescribeImageAsync(image));
            yield return new Separator();
        }
        yield return Item(image.Kind switch { PageObjectKind.Image => T("Eliminar la imagen"), PageObjectKind.Path => T("Eliminar el recuadro"), _ => T("Eliminar el dibujo") }, "Delete", () => _ = DeletePickedAsync());
    }

    private async Task SwapImageAsync(PageObject image, string? path = null)
    {
        if (!await CommitAllAsync()) return;
        if (path is null && _testing) path = _testTarget;
        if (path is null)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Imagen nueva"), FileTypeFilter = [ImageFiles] });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } chosen) return;
            path = chosen;
        }
        SKBitmap picture;
        byte[]? jpeg = null;
        try
        {
            picture = await Task.Run(() => Pictures.Load(path));
            using SKCodec? codec = SKCodec.Create(path);
            if (codec is { EncodedFormat: SKEncodedImageFormat.Jpeg, EncodedOrigin: SKEncodedOrigin.TopLeft }) jpeg = Core.Tools.JpegInfo.WithoutPrivate(await File.ReadAllBytesAsync(path));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { SetStatus(T($"No se puede abrir esa imagen: {Reason.Of(e)}"), Paleta.Bad); return; }
        Pick(null);
        // No se libera al terminar: «Restaurar» puede repetir el cambio.
        await RunEditAsync(b => ImageSwap.Replace(b, image, picture, jpeg), T("Imagen cambiada."));
    }

    private async Task DescribeImageAsync(PageObject image)
    {
        if (_session is not { } session || !await CommitAllAsync()) return;
        string? old;
        try { old = await Task.Run(() => ImageDescription.Read(session.Bytes, image)); }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); old = null; }
        string? text = _testing ? _testTarget : await Dialogs.AskTextAsync(this, T("Describir imagen"), T("Qué se ve. Lo lee en voz alta el lector de pantalla de quien no puede verla."), value: old ?? "");
        if (text is null || text.Trim() == (old ?? "")) return;
        await RunEditAsync(b => ImageDescription.Write(b, image, text), text.Trim().Length == 0 ? T("Descripción quitada.") : T($"Descripción puesta: «{Short(text.Trim())}»."));
    }

    private async Task<PdfiumImage?> ReadImageAsync(PageObject image)
    {
        if (_session is not { } session) return null;
        if (!session.CanCopy) { SetStatus(T("El autor de este PDF no permite copiar su contenido."), Paleta.Bad); return null; }
        PdfiumImage? read = await Task.Run(() => session.Render.GetImage(image.PageIndex, image.Order));
        if (read is null) SetStatus(T("No se puede leer esta imagen."), Paleta.Bad);
        return read;
    }

    private async Task SaveImageAsync(PageObject image)
    {
        if (await ReadImageAsync(image) is not { } read) return;
        string name = T($"{Path.GetFileNameWithoutExtension(_session!.DisplayName)}_imagen");
        bool original = read.Jpeg is not null;
        if (await PickSaveAsync(T("Guardar la imagen"), name + (original ? ".jpg" : ".png"), original ? [(T("Imagen JPG"), "jpg"), (T("Imagen PNG"), "png")] : [(T("Imagen PNG"), "png"), (T("Imagen JPG"), "jpg")]) is not { } path) return;
        bool jpg = Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg";
        try
        {
            await Task.Run(() => File.WriteAllBytes(path, jpg && original ? read.Jpeg! : !jpg && read.Pixels is { } p ? PageLayout.Png(p) : Convert(read, jpg)));
            SetStatus(T($"Imagen guardada en {path}"), Paleta.Good);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); SetStatus(T($"No se pudo guardar: {Reason.Of(e)}"), Paleta.Bad); }

        static byte[] Convert(PdfiumImage read, bool jpg)
        {
            using SKBitmap bitmap = Decode(read);
            // El JPG no tiene transparencia: el fondo, blanco.
            using var flat = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(flat)) { canvas.Clear(SKColors.White); canvas.DrawBitmap(bitmap, 0, 0); }
            return Core.Tools.Raster.Encode(flat, jpg, 95);
        }
    }

    private static SKBitmap Decode(PdfiumImage read)
    {
        using SKData data = SKData.CreateCopy(read.Pixels is { } p ? PageLayout.Png(p) : read.Jpeg!);
        using SKCodec codec = SKCodec.Create(data) ?? throw new InvalidDataException(T("la imagen está dañada."));
        // El tamaño lo dice la cabecera, y puede ser mentira: se mira antes de pedir la memoria.
        if ((long)codec.Info.Width * codec.Info.Height > Pictures.MaxPixels) throw new InvalidDataException(T("la imagen es demasiado grande."));
        return SKBitmap.Decode(codec) ?? throw new InvalidDataException(T("la imagen está dañada."));
    }

    private async Task CopyImageAsync(PageObject image)
    {
        if (await ReadImageAsync(image) is not { } read) return;
        try
        {
            using SKBitmap bitmap = await Task.Run(() => Decode(read));
            using SKBitmap plain = bitmap.Copy(SKColorType.Bgra8888);
            var pixels = new PageBitmap(plain.Width, plain.Height, plain.GetPixelSpan().ToArray());
            if (await ToClipboardAsync(pixels, AlphaFormat.Premul)) SetStatus(T($"Imagen copiada ({pixels.Width} × {pixels.Height})."), Paleta.Good);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); SetStatus(T($"No se pudo copiar: {Reason.Of(e)}"), Paleta.Bad); }
    }

    private async Task<bool> ToClipboardAsync(PageBitmap pixels, AlphaFormat alpha)
    {
        if (Clipboard is not { } clipboard) return false;
        var image = new WriteableBitmap(new PixelSize(pixels.Width, pixels.Height), new Vector(96, 96), PixelFormat.Bgra8888, alpha);
        using (ILockedFramebuffer buffer = image.Lock())
            for (int y = 0; y < pixels.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(pixels.Bgra, y * pixels.Stride, buffer.Address + y * buffer.RowBytes, pixels.Width * 4);
        await clipboard.SetBitmapAsync(image);
        await clipboard.FlushAsync();
        _copiedImage?.Dispose();
        _copiedImage = image;
        return true;
    }
}

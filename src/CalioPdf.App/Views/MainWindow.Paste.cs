using Avalonia;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;
using SkiaSharp;

namespace CalioPdf.App.Views;

/// <summary>Copiar y pegar en la página: lo de este documento, lo de otro que esté abierto y lo que venga de otros programas (un texto, una captura, una foto, un PDF).</summary>
public sealed partial class MainWindow
{
    /// <summary>Lo copiado, con los bytes de donde salió: se puede pegar aunque el original se borre o su documento se cierre.</summary>
    private sealed record CopiedObjects(IReadOnlyList<OverlayItem> Items, byte[] Bytes, DocumentSession From, bool MayLeave, string Token, PageGeometry Page);

    /// <summary>Marca en el portapapeles de que lo último copiado es esto. Si luego se copia algo en otro programa, manda lo otro.</summary>
    private static readonly DataFormat<string> CopiedMark = DataFormat.CreateStringApplicationFormat("calio-pdf-object");
    private const int MostPastedText = 20_000;
    private CopiedObjects? _copied;

    private async Task CopyPickedAsync()
    {
        List<OverlayItem> items = _picked?.Overlay is { } one ? [one] : [.. _group.Select(p => p.Overlay).OfType<OverlayItem>()];
        if (items.Count == 0 || _session is not { } session || (_groupPage ?? _picked?.Page) is not { } from) return;
        _copied = new CopiedObjects(items, session.Bytes, session, session.CanCopy, Guid.NewGuid().ToString("N"), from.Geometry.Turned(-from.Turn));
        SetStatus(items.Count == 1 ? T($"{items[0].Label}: copiado. Ctrl+V lo pega, también en otro documento.") : T($"{items.Count} objetos copiados. Ctrl+V los pega, también en otro documento."));
        if (Clipboard is not { } clipboard) return;
        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(CopiedMark, _copied.Token));
            string text = string.Join('\n', items.Select(i => i.Spec?.Text).Where(t => !string.IsNullOrEmpty(t)));
            if (text.Length > 0 && session.CanCopy) data.Add(DataTransferItem.CreateText(text));
            await clipboard.SetDataAsync(data);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { } // Otro programa tiene cogido el portapapeles: dentro de la app se pega igual.
    }

    private async Task CutPickedAsync()
    {
        await CopyPickedAsync();
        await DeletePickedAsync();
    }

    /// <summary>Pega lo último copiado. Con el botón derecho, donde se pulsó; con el teclado, en medio de lo que se ve.</summary>
    private async Task PasteAsync(PageView? page = null, Point? at = null)
    {
        if (_session is not { } session) return;
        if (!session.CanModify) { SetStatus(LockedMessage, Paleta.Bad); return; }
        page ??= _pages[CurrentPage()];
        if (ViewTurn != 0)
        {
            var under = at is { } spot ? page.Geometry.ToUser(spot.X, spot.Y, page.Scale) : ((double, double)?)null;
            Straighten();
            if (under is (double ux, double uy) && page.Geometry.ToDevice(ux, uy, page.Scale) is var (px, py)) at = new Point(px, py);
        }
        string? token = null, text = null;
        SKBitmap? picture = null;
        string[] files = [];
        try
        {
            if (Clipboard is { } clipboard && await clipboard.TryGetDataAsync().WaitAsync(TimeSpan.FromSeconds(4)) is { } data)
            {
                token = await data.TryGetValueAsync(CopiedMark);
                if (token is null || token != _copied?.Token)
                {
                    files = [.. (await clipboard.TryGetFilesAsync() ?? []).Select(f => Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(f)).OfType<string>().Where(File.Exists)];
                    if (files.Length == 0) text = await clipboard.TryGetTextAsync();
                    // Word y Excel dejan el texto y, además, su foto: se quiere el texto.
                    if (files.Length == 0 && string.IsNullOrWhiteSpace(text) && await clipboard.TryGetBitmapAsync() is { } image)
                        using (image)
                        {
                            using var png = new MemoryStream();
                            image.Save(png);
                            picture = Pictures.Decode(png.ToArray());
                        }
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); }
        if (session != _session || !_pages.Contains(page)) { picture?.Dispose(); return; }
        using (picture)
        {
            bool outside = files.Length > 0 || !string.IsNullOrWhiteSpace(text) || picture is not null;
            if (_copied is { } copied && (token == copied.Token || !outside)) { await PasteObjectsAsync(page, copied, at); return; }
            if (picture is not null) { await PastePictureAsync(page, Pictures.ForPdf(picture), picture.Width * 0.75, picture.Height * 0.75, at); return; }
            if (!string.IsNullOrWhiteSpace(text)) { await PasteTextAsync(page, text, at); return; }
        }
        string[] pdfs = [.. files.Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))];
        if (pdfs.Length > 0) { await PasteFilesAsync(pdfs, page.PageIndex + 1); return; }
        if (files.FirstOrDefault(f => PictureReader.Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())) is { } photo)
        {
            try
            {
                var (image, aspect) = await Task.Run(() => Pictures.ForPdf(photo));
                if (session == _session && _pages.Contains(page)) await PastePictureAsync(page, image, 300, 300 / aspect, at);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException) { SetStatus(T($"No se pudo abrir la imagen: {Reason.Of(e)}"), Paleta.Bad); }
            return;
        }
        SetStatus(files.Length > 0 ? T("Eso no se puede pegar en la página. Se pueden pegar textos, imágenes y PDF.") : T("No hay nada copiado."));
    }

    /// <param name="same">En el mismo sitio de la página del que se copió, aunque quede encima.</param>
    private async Task PasteObjectsAsync(PageView page, CopiedObjects copied, Point? at, bool same = false)
    {
        bool here = copied.From == _session;
        if (!here && !copied.MayLeave) { SetStatus(T("El autor de este PDF no permite copiar su contenido."), Paleta.Bad); return; }
        PageGeometry from = copied.Page, to = page.Geometry;
        var box = OverlayService.SeenBox(copied.Items, from);
        double s = page.Scale;
        var (wide, high) = to.Displayed;
        double dx = 0, dy = 0;
        if (same) (dx, dy) = OverlayService.SamePlace(box, from, to);
        else if (at is { } point) (dx, dy) = (point.X / s - box.Left, point.Y / s - box.Top);
        // Encima del original no se vería.
        else if (here && _items.Any(i => i.PageIndex == page.PageIndex && Math.Abs(i.Bounds.Left - copied.Items[0].Bounds.Left) < 1 && Math.Abs(i.Bounds.Top - copied.Items[0].Bounds.Top) < 1)) (dx, dy) = (12, 12);
        // En una página más pequeña, dentro.
        dx += Math.Max(0, -(box.Left + dx)) - Math.Max(0, box.Right + dx - wide);
        dy += Math.Max(0, -(box.Top + dy)) - Math.Max(0, box.Bottom + dy - high);
        int index = page.PageIndex, count = copied.Items.Count;
        // En su documento se reaprovechan sus fuentes e imágenes; si el original ya no está, se trae de la copia.
        bool all = here && copied.Items.All(c => _items.Any(i => i.ObjectNumber == c.ObjectNumber && i.PageIndex == c.PageIndex));
        string done = count == 1 ? T($"{copied.Items[0].Label}: pegado.") : T($"{count} objetos pegados."), seed = Guid.NewGuid().ToString("N")[..8];
        var shift = OverlayService.Shift(from, to, dx, dy);
        if (!await RunEditAsync(b => all && shift is var (x, y) ? copied.Items.Aggregate(b, (made, i) => OverlayService.Duplicate(made, i, index, x, y, seed)) : OverlayService.Bring(b, copied.Bytes, copied.Items, index, from, to, dx, dy, seed), done) || index >= _pages.Count) return;
        PickLast(index, count);
        SetStatus(done, Paleta.Good);
    }

    /// <summary>Un hueco de ese tamaño (en puntos) en medio de lo que se ve de la página, o desde donde se pulsó, sin salirse.</summary>
    private Rect SpotFor(PageView page, double width, double height, Point? at)
    {
        double s = page.Scale;
        var whole = new Rect(0, 0, page.Width, page.Height);
        Rect seen = VisiblePart(page) is { } v ? new Rect(v.X * s, v.Y * s, v.Width * s, v.Height * s) : whole;
        double k = Math.Min(1, Math.Min(whole.Width * 0.9 / (width * s), whole.Height * 0.9 / (height * s)));
        var size = new Size(width * k * s, height * k * s);
        Point from = at ?? new Point(seen.Center.X - size.Width / 2, seen.Center.Y - size.Height / 2);
        return new Rect(new Point(Math.Clamp(from.X, 0, Math.Max(0, whole.Width - size.Width)), Math.Clamp(from.Y, 0, Math.Max(0, whole.Height - size.Height))), size);
    }

    private async Task PastePictureAsync(PageView page, KillerPdf.Engine.Authoring.PdfImage image, double width, double height, Point? at)
    {
        if (!await CommitAllAsync() || !_pages.Contains(page)) return;
        if (_tool != Tool.Select && _tool != Tool.EditText) SetTool(Tool.Select);
        await PutOverlayAsync(page, SpotFor(page, width, height, at), new OverlaySpec { Kind = OverlayKind.Image }, image, null, T("Imagen pegada. Arrástrala para moverla; Supr la borra."));
    }

    private async Task PasteTextAsync(PageView page, string text, Point? at)
    {
        if (!await CommitAllAsync() || !_pages.Contains(page)) return;
        text = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ").Trim('\n');
        bool cut = text.Length > MostPastedText;
        OverlaySpec spec = _prefs.Default(OverlayKind.Text) with { Text = cut ? text[..MostPastedText] : text };
        double most = page.Width / page.Scale * 0.8;
        var (w, h) = Overlays.Measure(spec);
        // Un párrafo largo, en varias líneas; una frase corta, como venía.
        if (w > most) (w, h) = Overlays.Measure(spec, most);
        await PutOverlayAsync(page, SpotFor(page, w, h, at), spec, null, null, cut ? T($"Texto pegado, solo las primeras {MostPastedText} letras.") : T("Texto pegado. Doble clic para cambiarlo."));
    }
}

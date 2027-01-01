using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform;
using CalioPdf.Core.Conversion;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Ocr;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

namespace CalioPdf.App.Views;

/// <summary>Girar, voltear y recortar imágenes, copiar una zona como imagen, y el orden y el formato de lo añadido.</summary>
public partial class MainWindow
{
    private IEnumerable<Control> TurnItems()
    {
        yield return IconItem(Icons.RotateLeft, T("Girar a la izquierda"), () => _ = TurnPickedAsync(ImageTurn.Left));
        yield return IconItem(Icons.RotateRight, T("Girar a la derecha"), () => _ = TurnPickedAsync(ImageTurn.Right));
        yield return IconItem(Icons.FlipAcross, T("Voltear a lo ancho"), () => _ = TurnPickedAsync(ImageTurn.Across));
        yield return IconItem(Icons.FlipDown, T("Voltear a lo alto"), () => _ = TurnPickedAsync(ImageTurn.Down));
        yield return IconItem(Icons.Crop, T("Recortar…"), () => _ = CropPickedAsync());
    }

    private StackPanel TurnRow()
    {
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 4 };
        void Add(string icon, string tip, Func<Task> run)
        {
            var b = new Button { Content = Icons.Make(icon, 16), Padding = new Thickness(7), Background = Paleta.ChromeAlt };
            ToolTip.SetTip(b, tip);
            Avalonia.Automation.AutomationProperties.SetName(b, tip);
            b.Click += (_, _) => _ = run();
            row.Children.Add(b);
        }
        Add(Icons.RotateLeft, T("Girar a la izquierda"), () => TurnPickedAsync(ImageTurn.Left));
        Add(Icons.RotateRight, T("Girar a la derecha"), () => TurnPickedAsync(ImageTurn.Right));
        Add(Icons.FlipAcross, T("Voltear a lo ancho"), () => TurnPickedAsync(ImageTurn.Across));
        Add(Icons.FlipDown, T("Voltear a lo alto"), () => TurnPickedAsync(ImageTurn.Down));
        Add(Icons.Crop, T("Recortar"), CropPickedAsync);
        return row;
    }

    private async Task TurnPickedAsync(ImageTurn how)
    {
        if (_picked is not { Field: null } picked) return;
        PageView page = picked.Page;
        PageGeometry g = page.Geometry;
        string done = how is ImageTurn.Left or ImageTurn.Right ? T("Girada.") : T("Volteada.");
        // Con la página de lado, lo ancho de la vista es lo alto del PDF.
        if (g.Rotation % 2 != 0) how = how switch { ImageTurn.Across => ImageTurn.Down, ImageTurn.Down => ImageTurn.Across, _ => how };
        if (picked.Image is { Kind: not PageObjectKind.Path } image)
        {
            if (await RunEditAsync(b => PageSurgeon.Turn(b, image, how, g.Width, g.Height), done)) await RepickImageAsync(page, image);
        }
        else if (picked.Overlay is { Spec: { Kind: OverlayKind.Image or OverlayKind.Signature } } item)
        {
            var area = new PdfContentBounds(g.CropLeft, g.CropBottom, g.CropRight, g.CropTop);
            if (await RunEditAsync(b => OverlayService.Turn(b, item, how, area), done)) RepickLike(page, item);
        }
    }

    private async Task CropPickedAsync()
    {
        if (_picked is not { Field: null } picked || picked.Image is { Kind: PageObjectKind.Path }) return;
        PageView page = picked.Page;
        Tool before = _tool;
        await StartZoneAsync(new ZoneMode(T("Recortar la imagen"), T("Arrastra sobre la imagen la parte que quieres conservar."), T("Recortar"))
        {
            Immediate = true, DimOutside = true,
            Run = async zones =>
            {
                if (zones[0].Page != page.PageIndex) { SetStatus(T("Marca la zona sobre la imagen.")); return false; }
                PdfContentBounds keep = zones[0].Area;
                if (picked.Image is { } image)
                {
                    PdfContentBounds own = InEngine(page, keep);
                    if (!await RunEditAsync(b => PageSurgeon.Crop(b, image, own), T("Recortada."))) return false;
                    StopZone();
                    if (before == Tool.EditText) SetTool(Tool.EditText);
                    await RepickImageAsync(page, image);
                }
                else if (picked.Overlay is { } item)
                {
                    if (!await RunEditAsync(b => OverlayService.Crop(b, item, keep), T("Recortada."))) return false;
                    StopZone();
                    RepickLike(page, item);
                }
                return true;
            }
        });
    }

    private enum SnapshotKind { Picture, Text, Table }

    /// <summary>Lo que copia la instantánea: la imagen de la zona, su texto o la tabla que hay en ella. Dura mientras la app está abierta.</summary>
    private SnapshotKind _snapshotKind;
    /// <summary>La última tabla copiada, por si se quiere guardar en un fichero.</summary>
    private SheetBlock? _copiedTable;

    /// <summary>Copia una parte de la página, tal como se ve, para pegarla en un correo o en un documento; o el texto que hay en ella.</summary>
    private Task SnapshotAsync(SnapshotKind? kind = null)
    {
        if (_session is { CanCopy: false }) return Refuse(T("El autor de este PDF no permite copiar su contenido."));
        _snapshotKind = kind ?? _snapshotKind;
        _copiedTable = null;
        return StartZoneAsync(new ZoneMode(T("Instantánea"), T("Arrastra sobre lo que quieras copiar. Esc para terminar."), T("Copiar"))
        {
            Immediate = true, OnlyLooks = true,
            Options = panel =>
            {
                void Choice(string text, SnapshotKind kind)
                {
                    var one = new RadioButton { Content = new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, IsChecked = _snapshotKind == kind, GroupName = "instantánea" };
                    one.IsCheckedChanged += (_, _) => { if (one.IsChecked == true) _snapshotKind = kind; };
                    panel.Children.Add(one);
                }
                Choice(T("Como imagen"), SnapshotKind.Picture);
                Choice(T("Como texto, también de un escaneo"), SnapshotKind.Text);
                Choice(T("Como tabla, para pegarla en Excel"), SnapshotKind.Table);
                if (_copiedTable is not null) panel.Children.Add(WideButton(Icons.Save, T("Guardar la tabla en Excel…"), () => _ = SaveTableAsync()));
            },
            Run = async zones =>
            {
                if (_session is not { } session || zones.Count == 0) return false;
                ZoneMode? mode = _zone;
                var (index, area) = zones[^1];
                PageView page = _pages[index];
                int turn = page.Turn;
                Rect box = page.FromUser(area);
                var zone = (Left: box.Left / page.Width, Top: box.Top / page.Height, Right: box.Right / page.Width, Bottom: box.Bottom / page.Height);
                try
                {
                    if (_snapshotKind == SnapshotKind.Text) await CopyZoneTextAsync(session, index, area, PartOf(page, area));
                    else if (_snapshotKind == SnapshotKind.Table) await CopyTableAsync(session, index, area);
                    else
                    {
                        // A 200 ppp, más nítida que la pantalla.
                        PageBitmap part = await Task.Run(() => session.View.Render(index, 200.0 / 72, turn: turn).Crop(zone.Left, zone.Top, zone.Right, zone.Bottom));
                        if (await ToClipboardAsync(part, AlphaFormat.Opaque)) SetStatus(T($"Zona copiada como imagen ({part.Width} × {part.Height}). Marca otra, o Esc para terminar."), Paleta.Good);
                    }
                }
                catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); SetStatus(T($"No se pudo copiar: {Reason.Of(e)}"), Paleta.Bad); }
                if (mode is not null && _zone == mode) { mode.Zones.Clear(); ShowZones(); }
                return false;
            }
        });
    }

    /// <summary>La tabla de una zona, con tabuladores: al pegarla en Excel cada dato cae en su celda.</summary>
    private async Task CopyTableAsync(DocumentSession session, int index, PdfContentBounds area)
    {
        SetStatus(T("Leyendo la tabla…"));
        PageGeometry g = session.Render.GetGeometry(index);
        var zone = new PdfContentBounds(area.Left - g.CropLeft, area.Bottom - g.CropBottom, area.Right - g.CropLeft, area.Top - g.CropBottom);
        SheetBlock? table = await Task.Run(() => { lock (session.EngineLock) return SheetWriter.Zone(PageLayout.Read(session.Engine, session.Render, index), zone); });
        if (table is null) { SetStatus(T("Ahí no hay texto. Si es un escaneo, pasa antes «Reconocer texto»."), Paleta.Bad); return; }
        _copiedTable = table;
        await CopyToClipboardAsync(SheetWriter.Tabbed(table), session);
        SetStatus(T($"Copiado: {Plural(table.Rows.Count, T("fila"), T("filas"))} y {Plural(table.Widths.Count, T("columna"), T("columnas"))}. Ya se puede pegar en Excel."), Paleta.Good);
        if (_zone is not null) UpdatePanel();
    }

    private async Task SaveTableAsync()
    {
        if (_copiedTable is not { } table || _session is not { } session) return;
        await SaveForeignAsync(Path.GetFileNameWithoutExtension(session.DisplayName) + T(" - tabla") + ".xlsx", SheetWriter.Excel([(T("Tabla"), [table])]));
    }

    /// <summary>La tabla que coge el texto seleccionado.</summary>
    private async Task CopySelectionAsTableAsync()
    {
        if (_session is not { } session || !HasTextSelection || SelectedRanges().ToList() is not [var range, ..]) return;
        var boxes = session.Render.GetText(range.Page).Boxes(range.From, range.To);
        if (boxes.Count > 0) await CopyTableAsync(session, range.Page, new(boxes.Min(b => b.Left) - 1, boxes.Min(b => b.Bottom) - 1, boxes.Max(b => b.Right) + 1, boxes.Max(b => b.Top) + 1));
    }

    /// <summary>El texto de la zona o, si es la imagen de un escaneo, el que se lea en ella con los idiomas elegidos en «Reconocer texto».</summary>
    private async Task CopyZoneTextAsync(DocumentSession session, int index, PdfContentBounds area, (double Left, double Top, double Right, double Bottom) zone)
    {
        string text = await Task.Run(() => session.Render.GetText(index).Copy(area));
        bool read = text.Length == 0;
        if (read)
        {
            SetStatus(T("Leyendo el texto de la imagen…"));
            string[] languages = ReadingLanguages();
            text = await Task.Run(() => OcrService.ReadArea(session.Render, index, zone, languages, CancellationToken.None));
        }
        if (text.Length == 0) { SetStatus(T("En esa zona no hay texto que copiar."), Paleta.Bad); return; }
        if (Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(OperatingSystem.IsWindows() ? text.Replace("\n", "\r\n") : text);
        string start = text.Length > 60 ? text[..60].TrimEnd() + "…" : text;
        start = start.Replace('\n', ' ');
        SetStatus(read ? T($"Texto leído de la imagen y copiado; repásalo al pegarlo: «{start}»") : T($"Texto copiado: «{start}»"), Paleta.Good);
    }

    private Task Refuse(string why) { SetStatus(why, Paleta.Bad); return Task.CompletedTask; }

    // ───────────────────────── Orden y formato ─────────────────────────

    private MenuItem OrderMenu() => MenuGroup(T("Orden"),
        Item(T("Traer al frente"), "", () => _ = ReorderAsync(true)), Item(T("Un paso adelante"), "", () => _ = ReorderAsync(true, step: true)),
        Item(T("Un paso atrás"), "", () => _ = ReorderAsync(false, step: true)), Item(T("Enviar atrás"), "", () => _ = ReorderAsync(false)));

    /// <summary>Con <paramref name="step"/>, un paso: por encima, o por debajo, de lo siguiente que toca. Pasar por encima de algo que está en otra parte no se vería.</summary>
    private async Task ReorderAsync(bool front, bool step = false)
    {
        PageView? page = _groupPage ?? _picked?.Page;
        if (page is null) return;
        List<OverlayItem> items = [.. PiecesOf(page).Where(p => p.Overlay is not null).Select(p => p.Overlay!).OrderBy(i => i.Index)];
        if (items.Count == 0) return;
        OverlayItem? beside = null;
        if (step)
        {
            List<Rect> own = [.. items.Select(i => page.FromUser(i.Bounds))];
            IEnumerable<OverlayItem> met = _items.Where(i => i.PageIndex == page.PageIndex && items.All(o => o.ObjectNumber != i.ObjectNumber) && own.Any(r => PageView.Touches(r, page.FromUser(i.Bounds))));
            beside = front ? met.Where(i => i.Index > items[^1].Index).MinBy(i => i.Index) : met.Where(i => i.Index < items[0].Index).MaxBy(i => i.Index);
            if (beside is null) { SetStatus(front ? T("Ya está delante de todo lo que toca.") : T("Ya está detrás de todo lo que toca.")); return; }
        }
        string done = step ? front ? T("Un paso adelante.") : T("Un paso atrás.") : front ? T("Delante de lo demás.") : T("Detrás de lo demás.");
        if (!await RunEditAsync(b => OverlayService.Reorder(b, items, front, beside), done)) return;
        string said = _status.Text ?? "";
        SetGroup(page, _items.Where(i => items.Any(o => o.ObjectNumber == i.ObjectNumber)).Select(i => new Piece(Overlay: i)));
        SetStatus(said, Paleta.Good);
    }

    private OverlaySpec? _dress;

    private void CopyFormat()
    {
        OverlaySpec? from = _picked?.Overlay?.Spec ?? _group.Select(p => p.Overlay?.Spec).FirstOrDefault(s => s is not null);
        if (from is null) return;
        _dress = from;
        SetStatus(T("Formato copiado. Elige otro añadido y pulsa Ctrl+Mayús+V."));
    }

    /// <summary>De un añadido a otro pasa lo que los dos entienden: el color siempre; la letra, solo entre textos.</summary>
    private static OverlaySpec Dress(OverlaySpec spec, OverlaySpec like)
    {
        static bool Written(OverlaySpec s) => s.Kind is OverlayKind.Text or OverlayKind.Callout or OverlayKind.Stamp;
        static bool Filled(OverlaySpec s) => s.Kind is OverlayKind.Text or OverlayKind.Callout or OverlayKind.Rectangle or OverlayKind.Ellipse or OverlayKind.Polygon or OverlayKind.Cloud or OverlayKind.Area;
        spec = spec with { Color = like.Color, Opacity = like.Opacity };
        if (Written(spec) && Written(like)) spec = spec with { Family = like.Family, Bold = like.Bold, Italic = like.Italic, Underlined = like.Underlined, Size = like.Size, Align = like.Align, Leading = like.Leading };
        if (!Written(spec) && !Written(like)) spec = spec with { Stroke = like.Stroke };
        if (spec.HasDash && like.HasDash) spec = spec with { Dash = like.Dash };
        if (spec.HasHatch && like.HasHatch) spec = spec with { Hatch = like.Hatch };
        if (spec.HasEnds && like.HasEnds) spec = spec with { Tail = like.Ends.Tail is LineEnd.None ? null : like.Ends.Tail, Head = like.Ends.Head };
        return Filled(spec) && Filled(like) ? spec with { Fill = like.Fill } : spec;
    }

    private async Task PasteFormatAsync()
    {
        PageView? page = _groupPage ?? _picked?.Page;
        if (_dress is not { } like || page is null) return;
        List<OverlayItem> items = [.. PiecesOf(page).Where(p => p.Overlay?.Spec is { Stretches: false, Kind: not OverlayKind.Seal }).Select(p => p.Overlay!)];
        if (items.Count == 0) { SetStatus(T("Elige antes algo que hayas añadido: un texto, una marca, una forma…")); return; }
        var next = items.Select(i => Restyled(page, i, Dress(i.Spec!, like))).OfType<(OverlayItem Item, Rect Box, OverlaySpec Spec)>()
            .Select(r => (r.Item, r.Spec, To: page.ToUser(r.Box))).ToList();
        int index = page.PageIndex, rotation = page.Geometry.Rotation;
        if (!await RunEditAsync(b => next.Aggregate(b, (bytes, r) => Overlays.Add(bytes, index, rotation, r.To, r.Spec, null, AuthorName, r.Item)), T("Formato pegado."))) return;
        SetGroup(page, _items.Where(i => i.PageIndex == page.PageIndex && items.Any(o => o.Index == i.Index)).Select(i => new Piece(Overlay: i)));
        SetStatus(items.Count == 1 ? T("Formato pegado.") : T($"Formato pegado en {items.Count}."), Paleta.Good);
    }
}

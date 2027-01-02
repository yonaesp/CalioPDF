using CalioPdf.Core.Fonts;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Signing;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Signing;
using SkiaSharp;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Las dos firmas: la manuscrita (un dibujo que se fija al guardar) y la de certificado, que es la que acredita
/// quién firma y que el documento no ha cambiado.</summary>
public sealed partial class MainWindow
{
    // ───────────────────────── Manuscrita ─────────────────────────

    private static readonly FilePickerFileType ImageFiles = new(T("Imágenes")) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif", "*.heic", "*.heif"], MimeTypes = ["image/*"] };

    private async Task PlaceSignatureAsync(SavedSignature saved)
    {
        try { await PlaceAsync(OverlayKind.Signature, saved.Spec, LoadSignatureImage(saved), saved.Aspect); if (_placing == OverlayKind.Signature) _ghost = SignatureThumb(saved, 0, 0); }
        catch (Exception e) when (e is IOException or InvalidDataException) { SetStatus(T($"No se pudo abrir la firma guardada: {Reason.Of(e)}"), Paleta.Bad); }
    }

    private static PdfImage? LoadSignatureImage(SavedSignature saved)
    {
        if (!saved.HasImage) return null;
        using SKBitmap bitmap = Pictures.Load(saved.ImagePath);
        return Pictures.ForPdf(bitmap);
    }

    private SavedSignature SaveSignature(OverlaySpec spec, double aspect, SKBitmap? image)
    {
        var saved = new SavedSignature(Guid.NewGuid().ToString("N")[..12], spec, aspect, image is not null);
        if (image is not null) Pictures.SavePng(image, saved.ImagePath);
        _prefs.Signatures.Insert(0, saved);
        _prefs.Save();
        return saved;
    }

    private void DeleteSignature(SavedSignature saved)
    {
        _prefs.Signatures.RemoveAll(s => s.Id == saved.Id);
        _prefs.Save();
        try { if (saved.HasImage) File.Delete(saved.ImagePath); } catch (IOException) { }
        UpdatePanel();
    }

    private async Task NewSignatureAsync()
    {
        SavedSignature? saved = await AskSignatureAsync();
        if (saved is null) return;
        UpdatePanel();
        if (_session is not null) await PlaceSignatureAsync(saved);
    }

    /// <summary>Crear una firma: dibujarla, escribir el nombre o sacarla de una foto.</summary>
    private async Task<SavedSignature?> AskSignatureAsync()
    {
        SavedSignature? result = null;
        string color = "#14306E";
        var pad = new SignaturePad { Height = 190 };
        pad.SetInk(color, 2.5);

        // Escribir
        var fonts = Pictures.HandwritingFonts(_editorReady.Result.Fonts.Families);
        var name = new TextBox { PlaceholderText = T("Escribe tu nombre"), FontSize = 15 };
        var samples = new ListBox { Height = 150, SelectionMode = SelectionMode.Single };
        void ShowSamples()
        {
            int keep = Math.Max(0, samples.SelectedIndex);
            samples.Items.Clear();
            string text = string.IsNullOrWhiteSpace(name.Text) ? T("Tu nombre") : name.Text.Trim();
            foreach (string family in fonts)
                samples.Items.Add(new ListBoxItem { Tag = family, Content = new Label { Text = text, FontFamily = new FontFamily(FontNames.Plain(family)), FontStyle = FontStyle.Italic, FontSize = 26, Foreground = BrushOf(color) } });
            samples.SelectedIndex = Math.Min(keep, samples.Items.Count - 1);
        }
        name.TextChanged += (_, _) => ShowSamples();
        ShowSamples();

        // Foto
        SKBitmap? photo = null, ink = null;
        var picture = new Image { Height = 150, Stretch = Stretch.Uniform };
        var clean = new CheckBox { Content = T("Quitar el fondo del papel"), IsChecked = true, IsEnabled = false };
        var photoNote = Muted(T("Haz una foto de tu firma en un papel blanco. Se queda solo la tinta."));
        void ShowPhoto()
        {
            if (photo is null) return;
            ink?.Dispose();
            ink = clean.IsChecked == true ? Pictures.InkOnly(photo) : photo.Copy();
            if (ink is null) { photoNote.Text = T("No se distingue la firma del papel: prueba con más luz, o desmarca «Quitar el fondo»."); picture.Source = null; return; }
            using SKData data = ink.Encode(SKEncodedImageFormat.Png, 90);
            using var stream = new MemoryStream(data.ToArray());
            picture.Source = new Bitmap(stream);
            photoNote.Text = T("Así quedará.");
        }
        clean.IsCheckedChanged += (_, _) => ShowPhoto();
        var choose = new Button { Content = T("Elegir una imagen…"), Padding = new Thickness(12, 6) };
        choose.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Foto de la firma"), FileTypeFilter = [ImageFiles] });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
            try { photo?.Dispose(); photo = Pictures.Load(path, 2400); clean.IsEnabled = true; ShowPhoto(); }
            catch (Exception e) when (e is IOException or InvalidDataException) { photoNote.Text = T($"No se pudo abrir: {Reason.Of(e)}"); }
        };

        var inkColor = FormatControls.ColorButton(color, false, T("Color de la tinta"), c => { color = c ?? color; pad.SetInk(color, 2.5); ShowSamples(); });
        var erase = new Button { Content = T("Borrar y repetir"), Padding = new Thickness(12, 5) };
        erase.Click += (_, _) => pad.Clear();
        var tabs = new TabControl
        {
            Items =
            {
                new TabItem { Header = T("Dibujar"), FontSize = 15, Content = new StackPanel { Spacing = 8, Children = { pad, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { erase, Muted(T("Firma con el ratón, un lápiz o el dedo.")) } } } } },
                new TabItem { Header = T("Escribir"), FontSize = 15, Content = new StackPanel { Spacing = 8, Children = { name, samples } } },
                new TabItem { Header = T("Foto"), FontSize = 15, Content = new StackPanel { Spacing = 8, Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { choose, clean } }, picture, photoNote } } }
            }
        };
        var body = new StackPanel { Spacing = 10, Children = { tabs, FormatControls.Row(T("Color de la tinta"), inkColor), Muted(T("Se guarda en este equipo para usarla otras veces.")) } };
        _signatureDialog = (pad, tabs, name);
        foreach (TabItem tab in tabs.Items.OfType<TabItem>()) ((Control)tab.Content!).MinHeight = 234;
        tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, tabs) && tabs.SelectedIndex == 1) Dispatcher.UIThread.Post(() => name.Focus(), DispatcherPriority.Background); };
        string? problem = null;
        var note = Hint(Icons.Warning, Paleta.Bad, T("Firma primero en el recuadro."));
        note.IsVisible = false;
        body.Children.Add(note);
        bool ok = await Dialogs.FormAsync(this, T("Nueva firma"), 560, body, T("Usar esta firma"), () =>
        {
            problem = null;
            var spec = new OverlaySpec { Kind = OverlayKind.Signature, Color = color, Stroke = 2 };
            switch (tabs.SelectedIndex)
            {
                case 0:
                    if (pad.Result() is { } drawn) result = SaveSignature(spec with { Strokes = drawn.Strokes }, drawn.Aspect, null);
                    else problem = T("Firma primero en el recuadro.");
                    break;
                case 1:
                    string text = (name.Text ?? "").Trim();
                    if (text.Length > 0 && samples.SelectedItem is ListBoxItem { Tag: string family } && Pictures.TextOutline(text, family) is { } outline)
                        result = SaveSignature(spec with { Path = outline.Path }, outline.Aspect, null);
                    else problem = T("Escribe primero tu nombre.");
                    break;
                default:
                    if (ink is not null) result = SaveSignature(spec, ink.Width / (double)ink.Height, ink);
                    else problem = T("Elige primero una foto.");
                    break;
            }
            if (problem is not null && note is DockPanel { Children: [_, Label message] }) { message.Text = problem; note.IsVisible = true; }
            return problem is null;
        });
        _signatureDialog = null;
        photo?.Dispose();
        ink?.Dispose();
        return ok ? result : null;
    }

    private (SignaturePad Pad, TabControl Tabs, TextBox Name)? _signatureDialog;

    // ───────────────────────── Certificado ─────────────────────────

    private sealed record SealRequest(SigningCertificate Certificate, SignRequest How, SavedSignature? Handwritten);
    private SealRequest? _seal;

    /// <param name="field">La casilla de firma en la que se ha hecho clic.</param>
    /// <param name="many">Firmar varios ficheros de una vez, sin abrirlos: los que ya vienen elegidos.</param>
    private async Task SignWithCertificateAsync(FormField? field = null, IReadOnlyList<string>? many = null)
    {
        DocumentSession? session = many is null ? _session : null;
        if (session is null && many is null) { SetStatus(T("Abre antes un PDF.")); return; }
        // Firmado iría sin los límites que le puso su autor.
        if (session is { CanModify: false }) { SetStatus(LockedMessage, Paleta.Bad); return; }
        if (!await CommitOutAsync()) return;
        SetStatus(T("Buscando certificados…"));
        IReadOnlyList<SigningCertificate> installed = await Task.Run(SigningService.Installed);
        SetStatus("");
        var list = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = installed.Count == 0 ? T("No hay ninguno instalado en este equipo") : T("Elige un certificado") };
        var certificates = installed.ToList();
        void Fill(int select)
        {
            list.Items.Clear();
            foreach (SigningCertificate c in certificates) list.Items.Add(new ComboBoxItem { Content = new Label { Text = c.Label, TextTrimming = TextTrimming.CharacterEllipsis } });
            list.SelectedIndex = select;
        }
        Fill(certificates.Count > 0 ? 0 : -1);
        var note = new Label { Foreground = Paleta.Bad, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var fromFile = new Button { Content = T("Usar un fichero .p12 o .pfx…"), Padding = new Thickness(12, 6) };
        fromFile.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = T("Certificado en fichero"), FileTypeFilter = [new FilePickerFileType(T("Certificados")) { Patterns = ["*.p12", "*.pfx"] }]
            });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
            string? password = await Dialogs.AskTextAsync(this, T("Contraseña del certificado"), T($"Escribe la contraseña de «{Path.GetFileName(path)}». No se guarda."), secret: true);
            if (password is null) return;
            try { certificates.Insert(0, SigningService.FromFile(path, password)); Fill(0); note.IsVisible = false; }
            catch (Exception e) when (e is CryptographicException or IOException) { note.Text = T("No se pudo abrir: la contraseña no es correcta o el fichero no trae la clave privada."); note.IsVisible = true; }
        };
        var reason = new TextBox { PlaceholderText = T("Motivo (opcional): Conforme, Aprobado…") };
        var place = new TextBox { PlaceholderText = T("Lugar (opcional)") };
        var visible = new CheckBox { Content = T("Poner un sello visible en la página"), IsChecked = true };
        var hand = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        hand.Items.Add(new ComboBoxItem { Content = T("Sello solo con los datos") });
        foreach (SavedSignature s in _prefs.Signatures) hand.Items.Add(new ComboBoxItem { Tag = s, Content = SignatureThumb(s, 170, 44) });
        hand.SelectedIndex = _prefs.Signatures.Count > 0 ? 1 : 0;
        visible.IsCheckedChanged += (_, _) => hand.IsVisible = visible.IsChecked == true;

        // Las casillas de firma que trae el documento sin firmar.
        FormField[] empty = field is not null ? [field] : session is null ? [] : [.. await Task.Run(() => { lock (session.EngineLock) return FormService.Read(session.Engine); }).ContinueWith(t => t.IsCompletedSuccessfully ? t.Result.Where(f => f is { Kind: FormKind.Signature, Value: "" }) : [])];
        var where = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, IsVisible = empty.Length > 0 && field is null };
        where.Items.Add(new ComboBoxItem { Content = T("Donde yo haga clic") });
        foreach (FormField f in empty) where.Items.Add(new ComboBoxItem { Content = T($"En la casilla «{f.Label}», página {f.Page + 1}") });
        where.SelectedIndex = empty.Length > 0 ? 1 : 0;

        Dictionary<string, string> last = _prefs.Tools.GetValueOrDefault("firmar") ?? [];
        var time = new CheckBox { Content = T("Añadir la hora oficial (sello de tiempo)"), IsChecked = last.GetValueOrDefault("hora") == "sí" };
        var server = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (_, name) in TimeServers.All) server.Items.Add(new ComboBoxItem { Content = name });
        server.SelectedIndex = Math.Max(0, TimeServers.All.ToList().FindIndex(a => a.Url == last.GetValueOrDefault("servidor")));
        var longTerm = new CheckBox { Content = T("Que se pueda comprobar cuando el certificado caduque"), IsChecked = last.GetValueOrDefault("largo") == "sí" };
        var after = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = session is not { IsSigned: true } };
        foreach (string choice in new[] { T("Nada en especial: es una firma normal"), T("Ningún cambio: el documento queda cerrado"), T("Rellenar casillas y volver a firmar"), T("Rellenar, firmar y comentar") }) after.Items.Add(new ComboBoxItem { Content = choice });
        after.SelectedIndex = 0;
        var serverRow = FormatControls.Row(T("Quién da la hora"), server);
        serverRow.IsVisible = time.IsChecked == true;
        time.IsCheckedChanged += (_, _) => serverRow.IsVisible = time.IsChecked == true;
        var more = new Expander
        {
            Header = T("Más opciones"), HorizontalAlignment = HorizontalAlignment.Stretch, IsExpanded = time.IsChecked == true || longTerm.IsChecked == true,
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    time, serverRow, longTerm, Muted(T("Las dos necesitan internet. Solo se envía un resumen de la firma, nunca el documento.")),
                    FormatControls.Row(T("Después se permite"), after)
                }
            }
        };
        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Muted(T("Esta firma acredita quién firma y avisa si alguien cambia el PDF después. ") + (OperatingSystem.IsMacOS() ? T("Sirve el certificado de la FNMT instalado en el llavero del Mac, o un fichero .p12.") : Brand.Linux ? T("Elige el fichero .p12 o .pfx de tu certificado. El de la FNMT se exporta desde el navegador donde lo pediste.") : T("Sirve el certificado de la FNMT instalado en Windows o el DNIe en el lector."))),
                list, fromFile, note, reason, place, where, visible, hand, more,
                Muted(T("El PDF firmado se guarda en un fichero nuevo. Firma al final: cualquier cambio posterior invalida la firma."))
            }
        };
        IReadOnlyList<string> files = many ?? [];
        var sheet = new ComboBox { ItemsSource = new[] { T("Última página"), T("Primera página") }, SelectedIndex = last.GetValueOrDefault("hoja") == "primera" ? 1 : 0, MinWidth = 150 };
        var corner = new ComboBox { ItemsSource = new[] { T("Abajo a la derecha"), T("Abajo a la izquierda"), T("Arriba a la derecha"), T("Arriba a la izquierda") }, SelectedIndex = Math.Clamp(int.TryParse(last.GetValueOrDefault("esquina"), out int c0) ? c0 : 0, 0, 3), MinWidth = 180 };
        var spot = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { sheet, corner } };
        if (many is not null)
        {
            visible.IsCheckedChanged += (_, _) => spot.IsVisible = visible.IsChecked == true;
            body.Children.Insert(1, ToolForm.FileList(this, T("PDF que se firman"), ["pdf"], many, chosen => files = chosen));
            body.Children.Insert(body.Children.IndexOf(hand), spot);
            body.Children[^1] = Muted(T("Cada PDF firmado se guarda en un fichero nuevo. Si tiene una casilla de firma vacía, el sello va en ella. Con el DNIe, Windows puede pedir el PIN en cada uno."));
        }
        bool ok = await Dialogs.FormAsync(this, many is null ? T("Firmar con certificado") : T("Firmar varios PDF"), 520, body, many is null ? T("Continuar") : T("Firmar"), () =>
        {
            if (list.SelectedIndex >= 0 && (many is null || files.Count > 0)) return true;
            note.Text = list.SelectedIndex < 0 ? T("Elige antes un certificado.") : T("Añade antes los PDF que quieras firmar.");
            note.IsVisible = true;
            return false;
        });
        if (!ok) return;
        _prefs.Tools["firmar"] = new() { ["hora"] = time.IsChecked == true ? "sí" : "no", ["servidor"] = TimeServers.All[server.SelectedIndex].Url, ["largo"] = longTerm.IsChecked == true ? "sí" : "no", ["hoja"] = sheet.SelectedIndex == 1 ? "primera" : "última", ["esquina"] = $"{corner.SelectedIndex}" };
        _prefs.Save();
        FormField? target = field ?? (where.SelectedIndex > 0 ? empty[where.SelectedIndex - 1] : null);
        var request = new SealRequest(certificates[list.SelectedIndex], new SignRequest((reason.Text ?? "").Trim(), (place.Text ?? "").Trim())
        {
            Field = target, After = (AfterSigning)Math.Max(0, after.SelectedIndex), TimeServer = time.IsChecked == true ? TimeServers.All[server.SelectedIndex].Url : "", LongTerm = longTerm.IsChecked == true
        }, (hand.SelectedItem as ComboBoxItem)?.Tag as SavedSignature);
        if (many is not null)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Carpeta para los PDF firmados") });
            if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } folder) { SetStatus(T("Firma cancelada.")); return; }
            await SignManyAsync(request, files, folder, visible.IsChecked == true ? (sheet.SelectedIndex == 1, corner.SelectedIndex) : null);
            return;
        }
        if (visible.IsChecked != true) { await SignToFileAsync(request, null); return; }
        if (target is not null) { await SignToFileAsync(request, SealOn(target)); return; }
        await PlaceAsync(OverlayKind.Seal);
        _seal = request;
        SetStatus(T("Haz clic donde quieras el sello, o arrastra para darle tamaño. Esc cancela."));
    }

    /// <summary>El sello, del tamaño de la casilla de firma.</summary>
    private (PageView, Rect)? SealOn(FormField field) => field.Bounds is { Width: > 4, Height: > 4 } && field.Page < _pages.Count ? (_pages[field.Page], _pages[field.Page].FromUser(field.Bounds)) : null;

    private async Task SignToFileAsync(SealRequest request, (PageView Page, Rect Rect)? seal, string? toPath = null)
    {
        if (_session is not { } session) return;
        DocTab? tab = _tab;
        // Un PDF con contraseña no se firma: se firma lo que se ve, y ponérsela después rompería la firma.
        if ((session.LosesPassword || session.Protection is not null) && !Silent
            && !await YesAsync(T("El firmado irá sin contraseña"), T("El PDF firmado no puede llevar contraseña: cualquiera que lo reciba podrá abrirlo."), T("Firmar sin contraseña"), T("Cancelar"))) { SetStatus(T("Firma cancelada.")); return; }
        if (toPath is null)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = T("Guardar el PDF firmado"), SuggestedFileName = Path.GetFileNameWithoutExtension(session.DisplayName) + T("-firmado.pdf"),
                DefaultExtension = "pdf", ShowOverwritePrompt = true, FileTypeChoices = [new FilePickerFileType(T("Documento PDF")) { Patterns = ["*.pdf"] }]
            });
            toPath = file?.TryGetLocalPath();
            if (toPath is null) { SetStatus(T("Firma cancelada.")); return; }
        }
        SetStatus(T("Firmando…"));
        // Mientras se firma no cambia nada: ni el documento ni cuál está delante.
        await _editGate.WaitAsync();
        bool held = true;
        try
        {
            int version = session.Version;
            SealOptions? options = seal is not { } s ? null : new SealOptions(s.Page.PageIndex, s.Page.Geometry.Rotation, s.Page.ToUser(s.Rect),
                request.Handwritten?.Spec, request.Handwritten is null ? null : LoadSignatureImage(request.Handwritten));
            byte[] source = await Task.Run(() => session.BytesForSigning());
            if (!await StillInsideAsync(session, T("Firmar así"))) { SetStatus(T("Firma cancelada.")); return; }
            (byte[] signed, string? warning) = await Task.Run(() => Signed(source, request, options));
            await SafeFile.WriteAsync(toPath, signed);
            _closingConfirmed = false;
            _editGate.Release();
            held = false;
            // El firmado ocupa el sitio del original, que ya va dentro; si se estaba escribiendo algo más, no: eso sigue sin guardar.
            bool same = await CommitAllAsync() && session.Version == version;
            foreach (DocTab old in _tabs.Where(t => t == tab ? same : IsAt(t.Session, toPath) && !t.Session.Dirty).ToList()) CloseTabNow(old);
            await OpenFileAsync(toPath);
            SetStatus(T($"Firmado como {request.Certificate.Name} en {Path.GetFileName(toPath)}. Si lo cambias ahora, la firma deja de valer.") + (warning is null ? "" : " " + warning), warning is null ? Paleta.Good : Paleta.Warn);
        }
        catch (PdfTimestampException e) { SetStatus(T($"No se firmó: {(e.InnerException?.Message == TimeServers.NoTimeServer || e.Message == TimeServers.NoTimeServer ? TimeServers.NoTimeServer : T("el servidor de la hora no ha contestado bien"))}. Prueba otro, o firma sin la hora oficial."), Paleta.Bad); }
        catch (CryptographicException e) { SetStatus(T($"No se firmó: el certificado o su tarjeta no respondieron, o se canceló el PIN ({e.Message})."), Paleta.Bad); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se firmó: {Reason.Of(e)}"), Paleta.Bad); }
        finally { if (held) _editGate.Release(); }
    }

    private (byte[] Document, string? Warning) Signed(byte[] source, SealRequest request, SealOptions? options)
    {
        (byte[] result, string? missing) = new SigningService(Overlays).Sign(source, request.Certificate, request.How, options);
        // No se entrega una firma que no se pueda comprobar.
        if (SigningService.Check(result) is not { Count: > 0 } checks || !checks[^1].Intact || !(checks[^1].CoversAll || request.How.LongTerm))
            throw new InvalidDataException(T("la firma recién hecha no pasa la comprobación."));
        return (result, missing);
    }

    /// <summary>Firma cada fichero en uno nuevo de esa carpeta. Lo que no se puede firmar se dice, y se sigue con los demás.</summary>
    private async Task SignManyAsync(SealRequest request, IReadOnlyList<string> files, string folder, (bool First, int Corner)? spot)
    {
        var rows = new List<(string Name, string Value)>();
        int good = 0;
        PdfImage? picture = request.Handwritten is null ? null : LoadSignatureImage(request.Handwritten);
        for (int n = 0; n < files.Count; n++)
        {
            string file = files[n], name = Path.GetFileName(file);
            SetStatus(T($"Firmando {n + 1} de {files.Count}: {name}"));
            try
            {
                var (made, warning) = await Task.Run(() =>
                {
                    using DocumentSession one = DocumentSession.Open(file);
                    if (one.HasPassword) throw new ToolError(T("lleva contraseña, y firmado la perdería. Ábrelo y fírmalo aparte."));
                    FormField? box = null;
                    try { box = FormService.Read(one.Engine).FirstOrDefault(f => f is { Kind: FormKind.Signature, Value: "" }); }
                    catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { }
                    SealRequest own = request with { How = request.How with { Field = box } };
                    SealOptions? seal = null;
                    if (spot is { } s)
                    {
                        int page = box?.Page ?? (s.First ? 0 : one.PageCount - 1);
                        PageGeometry g = one.Render.GetGeometry(page);
                        PdfContentBounds where = box is { Bounds: { Width: > 4, Height: > 4 } b } ? b : CornerOf(g, s.Corner);
                        seal = new SealOptions(page, g.Rotation, where, request.Handwritten?.Spec, picture);
                    }
                    (byte[] signed, string? missing) = Signed(one.BytesForSigning(), own, seal);
                    string to = Free(Path.Combine(folder, Path.GetFileNameWithoutExtension(file) + T("-firmado.pdf")));
                    File.WriteAllBytes(to, signed);
                    return (to, missing);
                });
                good++;
                rows.Add((name, Path.GetFileName(made) + (warning is null ? "" : "\n" + warning)));
            }
            catch (PdfTimestampException) { rows.Add((name, T("Sin firmar: el servidor de la hora no ha respondido."))); }
            // Un PIN cancelado o una tarjeta que no contesta vale para todos: no se vuelve a pedir por cada fichero.
            catch (CryptographicException e)
            {
                rows.Add((name, T($"El certificado o su tarjeta no respondieron, o se canceló el PIN ({e.Message}).")));
                rows.AddRange(files.Skip(n + 1).Select(f => (Path.GetFileName(f), T("Sin firmar."))));
                break;
            }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is IOException or UnauthorizedAccessException) { rows.Add((name, T($"Sin firmar: {Reason.Of(e)}"))); }
        }
        SetStatus(good == files.Count ? T($"Firmados {Plural(good, T("fichero"), T("ficheros"))} como {request.Certificate.Name}, en {folder}.") : T($"Firmados {good} de {files.Count}. Mira el informe."), good == files.Count ? Paleta.Good : Paleta.Warn);
        LastReport = rows;
        if (!_testing) await ShowRowsAsync(T("Firmar varios PDF"), rows);
    }

    /// <summary>El sello en una esquina de la página tal como se ve, a un dedo del borde.</summary>
    private static PdfContentBounds CornerOf(PageGeometry g, int corner)
    {
        (double w, double h) = g.Displayed;
        double width = Math.Min(200, w * 0.45), height = width * 0.32, gap = Math.Min(28, w * 0.05);
        double x = corner is 0 or 2 ? w - gap - width : gap, y = corner is 0 or 1 ? h - gap - height : gap;
        var (x0, y0) = g.ToUser(x, y, 1);
        var (x1, y1) = g.ToUser(x + width, y + height, 1);
        return new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
    }

    private async Task CheckSignaturesAsync()
    {
        if (_session is not { } session) return;
        if (!session.IsSigned) { await Dialogs.AskAsync(this, T("Firmas del documento"), T("Este PDF no lleva ninguna firma con certificado."), T("Cerrar")); return; }
        SetStatus(T("Comprobando firmas…"));
        try
        {
            var reports = await Task.Run(() => SigningService.Check(session.Bytes, online: true));
            SetStatus("");
            var list = new StackPanel { Spacing = 14 };
            if (reports.Count == 0) list.Children.Add(Muted(T("No se ha encontrado ninguna firma hecha con certificado.")));
            foreach (SignatureReport r in reports)
            {
                var title = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children =
                    {
                        Icons.Make(r.Clean && r.Trusted ? Icons.Check : r.Good ? Icons.Info : Icons.Warning, 18, r.Clean && r.Trusted ? Paleta.Good : r.Good ? Paleta.Warn : Paleta.Bad),
                        new Label { Text = r.IsTimeOnly ? T($"Sello de tiempo de {r.Name}") : r.Name, FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxWidth = 470 }
                    }
                };
                var block = new StackPanel { Spacing = 2, Children = { title, Rows(r.Details) } };
                if (r is { Intact: true, CoversAll: false, SignedLength: > 0 } && r.SignedLength < session.Bytes.Length)
                {
                    var see = new Button { Content = T("Ver el documento tal como se firmó"), Padding = new Thickness(12, 5), Margin = new Thickness(0, 4, 0, 0) };
                    see.Click += (_, _) => { Dialogs.Current?.Window.Close(); _ = ShowNewAsync(DocumentSession.Unsaved(session.Bytes[..(int)r.SignedLength], Path.GetFileNameWithoutExtension(session.DisplayName) + T(" (como se firmó).pdf"), asIs: true)); };
                    block.Children.Add(see);
                }
                list.Children.Add(block);
            }
            await Dialogs.FormAsync(this, T("Firmas del documento"), 560, new ScrollViewer { MaxHeight = Dialogs.Room(this, 520), Padding = new Thickness(0, 0, 14, 0), Content = list }, T("Cerrar"));
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is CryptographicException) { SetStatus(T($"No se pudieron comprobar: {Reason.Of(e)}"), Paleta.Bad); }
    }

    private static Control SignatureThumb(SavedSignature s, double width, double height)
    {
        if (!s.HasImage) return new SignaturePreview(s.Spec, s.Aspect) { Width = width, Height = height };
        try { return new Image { Source = new Bitmap(s.ImagePath), Width = width, Height = height, Stretch = Stretch.Uniform }; }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException) { return Muted(T("(imagen no disponible)")); }
    }
}

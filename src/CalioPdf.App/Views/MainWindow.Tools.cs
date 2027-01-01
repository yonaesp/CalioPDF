using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Tools;

namespace CalioPdf.App.Views;

/// <summary>«Todas las herramientas» y las que trabajan con el documento entero (<see cref="ToolCatalog"/>).</summary>
public sealed partial class MainWindow
{
    private readonly ToolsView _toolsView = new();

    private void ShowTools()
    {
        if (_toolsView.IsVisible) { HideTools(); return; }
        _toolsView.Open(ToolEntries());
    }

    private void HideTools()
    {
        _toolsView.IsVisible = false;
        _scroll.Focus();
    }

    /// <summary>Lo que se hace con el ratón y lo que se hace con el documento entero, en la misma lista.</summary>
    private IReadOnlyList<ToolEntry> ToolEntries()
    {
        void Need(Action action) { if (_session is null) SetStatus(T("Abre antes un PDF.")); else action(); }
        ToolEntry Mine(string group, string name, string icon, string description, Action run, string words = "") => new(group, name, icon, description, () => Need(run), words);
        List<ToolEntry> own =
        [
            Mine(T("Editar"), T("Editar texto e imágenes"), Icons.EditText, T("Cambia el texto de la página conservando su letra"), () => SetTool(Tool.EditText), T("modificar corregir")),
            Mine(T("Editar"), T("Buscar y reemplazar"), Icons.Replace, T("Cambia una palabra en todo el documento"), () => ShowReplace(true), T("sustituir")),
            Mine(T("Editar"), T("Añadir texto"), Icons.Text, T("Escribe donde quieras"), () => _ = PlaceAsync(OverlayKind.Text), T("escribir rellenar")),
            Mine(T("Editar"), T("Añadir una imagen"), Icons.Image, T("Una foto, un logotipo o una captura"), () => _ = AddImageAsync(), T("foto logotipo insertar")),
            Mine(T("Editar"), T("Sello"), Icons.Stamp, T("PAGADO, REVISADO… o el tuyo"), () => _ = AddStampAsync(), T("tampón aprobado pagado")),
            Mine(T("Comentar"), T("Resaltar"), Icons.Highlight, T("Marca el texto con color"), () => _ = PlaceAsync(OverlayKind.Highlight), T("subrayador fluorescente")),
            Mine(T("Comentar"), T("Nota"), Icons.Note, T("Un comentario pegado a la página"), () => _ = PlaceAsync(OverlayKind.Note), T("comentario anotar")),
            Mine(T("Comentar"), T("Subrayado ondulado"), Icons.Squiggle, T("Para lo que haya que revisar"), () => _ = PlaceAsync(OverlayKind.Squiggly)),
            Mine(T("Comentar"), T("Llamada"), Icons.Callout, T("Un texto con una flecha que señala"), () => _ = PlaceAsync(OverlayKind.Callout), T("globo bocadillo")),
            Mine(T("Comentar"), T("Nube"), Icons.Cloud, T("Rodea una zona, como en los planos"), () => _ = PlaceAsync(OverlayKind.Cloud), T("revisión")),
            Mine(T("Comentar"), T("Polígono"), Icons.Polygon, T("Una forma cerrada de varios puntos"), () => _ = PlaceAsync(OverlayKind.Polygon), T("forma")),
            Mine(T("Comentar"), T("Línea quebrada"), Icons.PolyLine, T("Una línea de varios puntos"), () => _ = PlaceAsync(OverlayKind.PolyLine), T("polilínea")),
            Mine(T("Comentar"), T("Marca numerada"), Icons.Number, T("1, 2, 3… o A, B, C: cada clic pone la siguiente"), () => _ = PlaceAsync(OverlayKind.Number), T("globo número fotos incidencias remates")),
            Mine(T("Comentar"), T("Traer herramientas"), Icons.Import, T("Las marcas guardadas por otra persona, de un fichero"), () => _ = ImportKeptAsync(), T("mis herramientas importar json")),
            Mine(T("Comentar"), T("Adjuntar un fichero en la página"), Icons.Attach, T("Un clip que lo guarda dentro del PDF"), () => _ = AttachHereAsync(), T("clip")),
            Mine(T("Comentar"), T("Goma"), Icons.Eraser, T("Borra trozos de un dibujo a mano"), () => _ = StartErasingAsync(), T("borrador")),
            Mine(T("Comentar"), T("Añadir comentarios de otra copia"), Icons.Import, T("De un XFDF o de otro PDF comentado"), () => _ = ImportCommentsAsync(), T("importar xfdf")),
            Mine(T("Comentar"), T("Resumen de los comentarios"), Icons.Note, T("Un PDF con la lista de todos, para leerla o imprimirla"), () => _ = SummarizeCommentsAsync(), T("imprimir listado informe")),
            Mine(T("Comentar"), T("Exportar los comentarios"), Icons.Download, T("En XFDF, para añadirlos a otra copia"), () => _ = ExportCommentsAsync(), T("xfdf")),
            Mine(T("Medir"), T("Distancia"), Icons.Ruler, T("Con la escala del plano"), () => _ = PlaceAsync(OverlayKind.Distance), T("medir cota")),
            Mine(T("Medir"), T("Perímetro"), Icons.PolyLine, T("La suma de varios tramos"), () => _ = PlaceAsync(OverlayKind.Perimeter), T("medir longitud")),
            Mine(T("Medir"), T("Área"), Icons.Polygon, T("La superficie de una zona"), () => _ = PlaceAsync(OverlayKind.Area), T("medir superficie")),
            Mine(T("Medir"), T("Círculo"), Icons.Circle, T("Su superficie, su radio y su contorno"), () => _ = PlaceAsync(OverlayKind.Circle), T("medir diámetro radio")),
            Mine(T("Medir"), T("Contar"), Icons.Count, T("Puertas, enchufes, luminarias… con un clic en cada uno"), () => _ = PlaceAsync(OverlayKind.Count), T("recuento unidades símbolos")),
            Mine(T("Medir"), T("Lista de medidas"), Icons.Ruler, T("Todas, por partidas y con sus totales"), () => ShowMeasures(), T("medición presupuesto partida")),
            Mine(T("Medir"), T("Ángulo"), Icons.Angle, T("Los grados entre dos lados"), () => _ = PlaceAsync(OverlayKind.Angle), T("medir grados")),
            Mine(T("Medir"), T("Escala"), Icons.Tools, T("Cuánto es en realidad 1 cm del papel"), () => _ = AskScaleAsync(), T("plano 1:100")),
            Mine(T("Medir"), T("Exportar las medidas"), Icons.Download, T("Una tabla para Excel, con los totales"), () => _ = ExportMeasuresAsync(), T("csv medición presupuesto")),
            Mine(T("Comentar"), T("Dibujar a mano"), Icons.Ink, T("Traza con el ratón o el lápiz"), () => _ = PlaceAsync(OverlayKind.Ink), T("lápiz garabato")),
            Mine(T("Documento"), T("Marcador nuevo"), Icons.Bookmark, T("Para volver a esta parte desde el panel izquierdo"), () => _ = AddBookmarkAsync(), T("índice favorito")),
            Mine(T("Documento"), T("Enlace nuevo"), Icons.Link, T("Una zona que lleva a una web o a otra página"), () => _ = AddLinkAsync(), T("url hipervínculo")),
            Mine(T("Formularios"), T("Preparar formulario"), Icons.Form, T("Poner, mover y cambiar casillas"), () => _ = PrepareFormAsync(), T("crear casillas campos botones desplegable")),
            Mine(T("Firmar"), T("Firma manuscrita"), Icons.Signature, T("Dibujada, escrita o desde una foto"), () => _ = NewSignatureAsync(), T("firmar rúbrica")),
            Mine(T("Firmar"), T("Firmar con certificado"), Icons.Certificate, T("FNMT, DNIe u otro: con valor legal"), () => _ = SignWithCertificateAsync(), T("digital electrónica fnmt dnie pades")),
            new(T("Firmar"), T("Firmar varios PDF"), Icons.Certificate, T("El mismo certificado en muchos ficheros de una vez"), () => _ = SignWithCertificateAsync(many: []), T("lote masivo digital fnmt dnie carpeta")),
            Mine(T("Firmar"), T("Comprobar las firmas"), Icons.Info, T("Quién firmó y si se ha cambiado algo después"), () => _ = CheckSignaturesAsync(), T("validar verificar")),
            Mine(T("Páginas"), T("Organizar páginas"), Icons.Pages, T("Mover, girar, borrar, insertar y extraer"), () => SetTool(Tool.Organize), T("ordenar rotar eliminar")),
            Mine(T("Páginas"), T("Etiquetas desde el cajetín"), Icons.PageNumbers, T("Lee el número de cada plano y se lo pone a su página"), () => _ = LabelsFromSheetsAsync(), T("planos numerar cajetín rótulo")),
            Mine(T("Páginas"), T("Sustituir hojas revisadas"), Icons.Replace, T("Cambia los planos por su última revisión, con sus marcas"), () => _ = ReplaceSheetsAsync(), T("planos revisión reemplazar cambiar juego anulado")),
            Mine(T("Proteger"), T("Tachar zonas"), Icons.Redact, T("Marca lo que sobra y se borra de verdad"), () => _ = RedactZonesAsync(), T("censurar ocultar redactar negro dni")),
            Mine(T("Páginas"), T("Recortar a mano"), Icons.Crop, T("Marca con el ratón la parte que se queda"), () => _ = CropByHandAsync(), T("cortar márgenes")),
            Mine(T("Documento"), T("Buscar en varios PDF"), Icons.Search, T("Un texto en todos los PDF de una carpeta"), () => _ = SearchFolderAsync(), T("carpeta")),
            new(T("Documento"), T("Imprimir varios PDF"), Icons.Print, T("Uno detrás de otro, con los mismos ajustes"), () => _ = PrintManyAsync(), T("impresora lote masivo cola planos juego")),
            new(T("Convertir"), T("Varias acciones seguidas"), Icons.Magic, T("Unas cuantas herramientas sobre muchos ficheros de una vez"), () => _ = RunBatchAsync(), T("lote masivo automático acción asistente carpeta")),
            new(T("Convertir"), T("Carpeta vigilada"), Icons.Open, T("Lo que dejes en una carpeta se convierte, se reconoce o se comprime solo"), () => _ = WatchFormAsync(), T("automático vigilar entrada solo hot folder")),
            new(T("Crear"), T("Escanear"), Icons.Scan, T("Desde el escáner, con el texto ya reconocido"), () => _ = ScanAsync(), T("escáner digitalizar alimentador wia papel")),
            Mine(T("Documento"), T("Enviar por correo"), Icons.Letter, T("Un mensaje nuevo con el PDF adjunto"), () => _ = SendByMailAsync(), T("email mandar outlook adjuntar")),
            .. (CalioPdf.App.Windows.VirtualPrinter.Available ? new ToolEntry[] { new(T("Crear"), T($"Impresora «{Brand.Name}»"), Icons.Print, T("Para abrir aquí lo que imprimas desde cualquier programa"), () => _ = SetPrinterAsync(), T("virtual imprimir a pdf controlador")) } : []),
            new(T("Crear"), T("Crear desde lo copiado"), Icons.Paste, T("El texto o la imagen del portapapeles, en un PDF"), () => _ = NewFromClipboardAsync(), T("pegar captura portapapeles nuevo")),
            Mine(T("Documento"), T("Leer en voz alta"), Icons.Voice, OperatingSystem.IsMacOS() ? T("Con la voz del Mac, desde esta página") : Brand.Linux ? T("Con la voz del sistema, desde esta página") : T("Con la voz de Windows, desde esta página"), () => _ = ReadAloudAsync(), T("voz audio escuchar")),
        ];
        string[] order = [T("Editar"), T("Comentar"), T("Firmar"), T("Páginas"), T("Marcas y numeración"), T("Proteger"), T("Optimizar"), T("Documento"), T("Formularios"), T("Escaneos y OCR"), T("Convertir"), T("Crear"), T("Comprobar")];
        var tools = ToolCatalog.All.Select(t => new ToolEntry(t.Group, t.Name, Icons.Find(t.Icon), t.Description, () => { if (t.Creates) _ = OpenToolAsync(t); else Need(() => _ = OpenToolAsync(t)); }, t.Words));
        return [.. own.Concat(tools).OrderBy(e => { int at = Array.IndexOf(order, e.Group); return at < 0 ? order.Length : at; })];
    }

    /// <summary>Abre el formulario de una herramienta, o la aplica ya si no pregunta nada.</summary>
    private async Task OpenToolAsync(DocumentTool tool, IReadOnlyDictionary<string, string>? start = null)
    {
        if (_session is null && !tool.Creates || !await CommitAllAsync()) return;
        DocumentSession? session = _session;
        FontResolver fonts = (await _editorReady).Fonts;
        if (tool.Fields.Count == 0 && !tool.Preview)
        {
            SetStatus(T("Trabajando…"));
            if (await RunToolAsync(tool, new Dictionary<string, string>(), text => Avalonia.Threading.Dispatcher.UIThread.Post(() => SetStatus(text)), CancellationToken.None, session) is { } problem) SetStatus(T($"No se pudo: {problem}"), Paleta.Bad);
            if (_afterTool is { } then) { _afterTool = null; await then(); }
            return;
        }
        IReadOnlyDictionary<string, string>? first = start ?? await StartValuesAsync(tool);
        // Entretanto ha podido llegar otro documento: la herramienta se pidió para el de antes.
        if (session != _session && !tool.Creates) return;
        var form = new ToolForm(tool, _session, Math.Min(CurrentPage(), Math.Max(0, (_session?.PageCount ?? 1) - 1)), fonts, first, (values, say, cancel) => tool.Id == "tachar-datos" && session is { CanModify: true } ? ReviewFirstAsync(tool, values, say, cancel, session) : RunToolAsync(tool, values, say, cancel, session), this);
        Dialogs.Current = (form, form.OkButton);
        _toolForm = form;
        await form.ShowDialog(this);
        _toolForm = null;
        Dialogs.Current = null;
        if (form.Accepted && tool.Id is not ("propiedades" or "adjuntar" or "casilla")) Remember(tool, form.Values);
        if (_afterTool is { } after) { _afterTool = null; await after(); }
        // Recién combinado, lo siguiente es ver si las páginas están en su orden: ahí se arrastran, se giran y se quitan.
        if (form.Accepted && tool.Id == "combinar" && _session is { FilePath: null, CanModify: true }) SetTool(Tool.Organize);
    }

    /// <summary>Con el documento abierto, antes de tachar se enseña lo encontrado. En los lotes y en la línea de órdenes se tacha directamente.</summary>
    private async Task<string?> ReviewFirstAsync(DocumentTool tool, IReadOnlyDictionary<string, string> values, Action<string> say, CancellationToken cancel, DocumentSession session)
    {
        try
        {
            say(T("Buscando…"));
            var fonts = (await _editorReady).Fonts;
            int found = await Task.Run(() => ProtectTools.Find(new ToolInput(session.Bytes, session.DisplayName, new Dictionary<string, string>(values), fonts) { Cancel = cancel }).Count, cancel);
            // Sin nada en las páginas, lo de siempre: tapa lo que haya en las propiedades y cuenta lo que no ha podido mirar.
            if (found == 0) return await RunToolAsync(tool, values, say, cancel, session);
            var kept = new Dictionary<string, string>(values);
            _afterTool = () => ReviewStrikesAsync(session, kept);
            return null;
        }
        catch (OperationCanceledException) { return T("Cancelado."); }
        catch (ToolError e) { return Reason.Sentence(e); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return Reason.Sentence(e); }
    }

    private ToolForm? _toolForm;
    /// <summary>Lo que hay que enseñar cuando ya se ha cerrado el formulario: un informe, o elegir dónde se guardan los ficheros.</summary>
    private Func<Task>? _afterTool;
    /// <summary>El último informe, para las pruebas con guion.</summary>
    private IReadOnlyList<(string Name, string Value)> LastReport { get; set; } = [];

    /// <summary>Lo último que se usó en cada herramienta. Nunca las contraseñas, los ficheros ni las páginas.</summary>
    private async Task<Dictionary<string, string>?> StartValuesAsync(DocumentTool tool)
    {
        if (tool.Start is { } start) return start(Remembered(tool) ?? tool.Defaults());
        if (tool.Id != "propiedades" || _session is not { } session) return Remembered(tool);
        return await Task.Run(() => { lock (session.EngineLock) return InfoTools.Current(session.Engine); });
    }

    private Dictionary<string, string>? Remembered(DocumentTool tool) => _prefs.Tools.GetValueOrDefault(tool.Id);

    private void Remember(DocumentTool tool, Dictionary<string, string> values)
    {
        _prefs.Tools[tool.Id] = tool.Fields.Where(f => f.Keep || f.Kind is not (FieldKind.Password or FieldKind.File or FieldKind.Files or FieldKind.Pages) && !(tool.Creates && f.Kind is FieldKind.Lines or FieldKind.Table) && !(tool.Id == "tachar-datos" && f.Kind == FieldKind.Lines)).ToDictionary(f => f.Key, f => values[f.Key]);
        _prefs.Save();
    }

    /// <summary>Aplica una herramienta. Devuelve el motivo si no se ha podido, o null.</summary>
    private async Task<string?> RunToolAsync(DocumentTool tool, IReadOnlyDictionary<string, string> values, Action<string> say, CancellationToken cancel, DocumentSession? asked = null)
    {
        DocumentSession? session = _session, fresh = null;
        if (!tool.Creates)
        {
            if (asked is not null && asked != session) return T("El documento ha cambiado mientras tanto.");
            if (session is null) return T("Abre antes un PDF.");
            // Convertir no cambia el documento: lo que hace falta es poder copiar.
            bool converts = tool.Group == T("Convertir");
            if (converts && !session.CanCopy) return T("El autor de este PDF no permite copiar ni exportar su contenido.");
            if (!converts && !session.CanModify && tool.Id != "desproteger") return LockedMessage;
            if (!converts && !await SignedChangeAcceptedAsync()) return T("Sin cambios: el documento está firmado.");
        }
        var clean = new Dictionary<string, string>(values);
        await _editGate.WaitAsync(cancel);
        try
        {
            FontResolver fonts = (await _editorReady).Fonts;
            // La contraseña no cambia el documento abierto: se pone al guardarlo, y se puede seguir editando.
            if (tool.Id == "proteger")
            {
                session!.Protect(ProtectTools.Options(new ToolInput([], "", clean, fonts)));
                // La copia de rescate va sin contraseña: se borra ya.
                _ = SaveRescueAsync();
                SetStatus(T("Listo: la contraseña se pone al guardar el documento."), Paleta.Good);
                return null;
            }
            // Con lo que deja hacer el autor no basta: quitar sus límites pide su contraseña.
            bool limited = tool.Id == "desproteger" && session!.CanModify && !session.AllAllowed;
            if (tool.Id == "desproteger" && session!.CanModify && !limited)
            {
                session.Protect(null);
                _unprotectAccepted = true;
                SetStatus(T("Al guardarlo quedará sin contraseña ni límites."), Paleta.Good);
                return null;
            }
            byte[] source = limited && session!.FilePath is { } original && File.Exists(original) ? await File.ReadAllBytesAsync(original, cancel) : session?.Bytes ?? [];
            string name = session?.DisplayName ?? "";
            ToolInput Input(byte[] bytes, CancellationToken token, Action<string>? progress) => new(bytes, name, clean, fonts) { Cancel = token, Progress = progress };
            ToolResult result = await Task.Run(() => ToolCatalog.Run(tool, Input(source, cancel, say)), cancel);
            if (session != _session) return T("El documento ha cambiado mientras tanto.");
            if (tool.Id == "desproteger" && result.Document is { } open)
            {
                fresh = DocumentSession.Unsaved(open, name);
                SetStatus(T("Abierta una copia sin contraseña. Guárdala con Ctrl+S."), Paleta.Good);
                return null;
            }
            if (result.Document is { } made && (result.OpensNew || tool.Creates))
            {
                fresh = DocumentSession.Unsaved(made, result.Title is { } title ? title + ".pdf" : tool.Creates ? $"{tool.Name}.pdf" : $"{Path.GetFileNameWithoutExtension(name)} ({tool.Name.ToLowerInvariant()}).pdf");
                if (!tool.Creates) fresh.From(session);
            }
            else if (result.Document is { } changed)
                session!.Push(changed, new OtherChange(bytes => ToolCatalog.Run(tool, Input(bytes, CancellationToken.None, null)).Document ?? bytes) { MovesPages = tool.MovesPages });
            SetStatus(result.Message, result.Document is not null || result.Files.Count > 0 ? Paleta.Good : null);
            if (result.Files.Count > 0) _afterTool = () => SavePartsAsync(tool.Creates ? null : session, result.Files, result.Message);
            LastReport = result.Report;
            if (result.Files.Count == 0 && result.Report.Count > 0) _afterTool = () => ShowRowsAsync(tool.Name, result.Report);
            return null;
        }
        catch (OperationCanceledException) { SetStatus(T("Cancelado.")); return T("Cancelado."); }
        catch (ToolError e) { return Reason.Sentence(e); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is IOException or UnauthorizedAccessException or InvalidDataException) { return Reason.Sentence(e); }
        finally
        {
            _editGate.Release();
            // Con el formulario abierto no hay nada a medio escribir. Sin él, se espera a que no lo haya.
            if (fresh is not null)
            {
                if (_toolForm is not null || _testing) OpenTab(fresh, keep: tool.Id != "desproteger"); else await ShowNewAsync(fresh);
                if (_tool is Tool.EditText or Tool.Organize) SetTool(Tool.Select);
            }
        }
    }

    /// <summary>Los PDF que salen de un documento con contraseña llevan la suya, o se avisa de que irán sin ella.</summary>
    private async Task SavePartsAsync(DocumentSession? session, IReadOnlyList<(string Name, byte[] Data)> files, string message)
    {
        static bool IsPdf(string name) => Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        if (session is not null && files.Any(f => IsPdf(f.Name)))
        {
            if (!await UnprotectedOutAsync(session, files.Count == 1 ? T("lo que se guarda") : T("cada parte"))) { SetStatus(T("Sin guardar.")); return; }
            // Una parte sale con todo lo que llevaba el documento, también lo borrado: se rehace antes de darla.
            string? left = null;
            files = await Task.Run(() => files.Select(f =>
            {
                if (!IsPdf(f.Name)) return f;
                var (bytes, why) = DocumentSession.Cleaned(f.Data);
                left ??= why;
                return (f.Name, session.Locked(bytes));
            }).ToList());
            if (left is not null && !_testing && !await YesAsync(T("Lo borrado sigue dentro"), T($"No se ha podido rehacer el fichero limpio ({left}), así que lo que has borrado o cambiado sigue dentro, aunque no se vea."), T("Guardar de todos modos"), T("Cancelar"))) { SetStatus(T("Sin guardar.")); return; }
        }
        await SaveFilesAsync(files, message);
    }

    /// <summary>Uno solo se guarda donde se diga; varios, en una carpeta. Nunca se pisa un fichero que ya esté.</summary>
    private async Task<bool> SaveFilesAsync(IReadOnlyList<(string Name, byte[] Data)> files, string message, bool foreign = false)
    {
        string? folder = _testing ? _filesFolder : null;
        try
        {
            if (files.Count == 1 && folder is null)
            {
                string extension = Path.GetExtension(files[0].Name).TrimStart('.');
                var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = T("Guardar"), SuggestedFileName = files[0].Name, DefaultExtension = extension, ShowOverwritePrompt = true });
                if (target?.TryGetLocalPath() is not { } path) { SetStatus(T("Sin guardar.")); return false; }
                await File.WriteAllBytesAsync(path, files[0].Data);
                if (foreign) ForeignFile.Mark(path);
                SetStatus(T($"{message} Guardado en {Path.GetFileName(path)}."), Paleta.Good);
                return true;
            }
            if (folder is null)
            {
                var chosen = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T($"Carpeta para los {files.Count} ficheros") });
                if (chosen.Count == 0 || (folder = chosen[0].TryGetLocalPath()) is null) { SetStatus(T("Sin guardar.")); return false; }
            }
            await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                foreach (var (name, data) in files) File.WriteAllBytes(Free(Path.Combine(folder, name)), data);
            });
            SetStatus(T($"{message} Guardados en «{Path.GetFileName(folder)}»."), Paleta.Good);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SetStatus(T($"No se pudo guardar: {Reason.Of(e)}"), Paleta.Bad); return false; }
    }

    private string? _filesFolder;

    private static string Free(string path)
    {
        string stem = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path)), extension = Path.GetExtension(path);
        for (int n = 2; File.Exists(path); n++) path = $"{stem} ({n}){extension}";
        return path;
    }

    // ───────────────────────── Pruebas con guion ─────────────────────────

    /// <summary>tools [buscar] · form id|clave=valor|… (deja el formulario abierto) · runtool id|clave=valor|… · opentab · nexttab · closetab</summary>
    private async Task<bool> RunToolCommandAsync(string command, string arg, Action<string> log)
    {
        switch (command)
        {
            case "tools":
                if (!_toolsView.IsVisible) ShowTools();
                if (arg.Length > 0) _toolsView.Search(arg);
                await Settle(400);
                return true;
            case "form" or "runtool":
            {
                string[] parts = arg.Split('|');
                if (ToolCatalog.Find(parts[0]) is not { } tool) { log($"  FALLO no hay herramienta «{parts[0]}»"); return true; }
                var values = tool.Defaults();
                foreach (string pair in parts.Skip(1)) if (pair.Split('=', 2) is [var key, var value]) values[key] = value.Replace("\\n", "\n").Replace("¬", "\t");
                if (command == "form")
                {
                    _ = OpenToolAsync(tool, values);
                    for (int n = 0; n < 60 && _toolForm is null or { Settled: false }; n++) await Settle(100);
                    await Settle(300);
                    return true;
                }
                string? problem = await RunToolAsync(tool, values, _ => { }, CancellationToken.None);
                if (_afterTool is { } after) { _afterTool = null; if (_filesFolder is not null) await after(); }
                await Settle(500);
                log($"  {tool.Name}: {problem ?? _status.Text}");
                if (problem is null) foreach (var (name, value) in LastReport) log($"    {name}: {value.Replace("\n", " | ")}");
                return true;
            }
            case "redact": await RedactZonesAsync(); await Settle(200); return true;
            case "crop": await CropByHandAsync(); await Settle(200); return true;
            case "applyzones": for (Task run = ApplyZonesAsync(); !run.IsCompleted && Dialogs.Current is null;) await Settle(100); await Settle(600); log($"  {_status.Text}"); return true;
            case "batch":
            {
                // batch <carpeta>|<ficheros con *>|<herramienta clave=valor;clave=valor>|…
                string[] parts = arg.Split('|');
                var steps = parts.Skip(2).Select(t => t.Split(' ', 2)).Select(t => new BatchStep(t[0], t.Length > 1 ? t[1].Split(';').Select(v => v.Split('=', 2)).ToDictionary(v => v[0], v => v[1]) : [])).ToList();
                foreach (BatchOutcome r in await DoBatchAsync(parts[1].Split('*'), steps, parts[0])) log($"  {(r.Ok ? "bien" : "no")} {Path.GetFileName(r.File)}: {r.Message} → {string.Join(", ", r.Made.Select(Path.GetFileName))}");
                return true;
            }
            case "scan":
            {
                // scan <carpeta con imágenes>|<cristal, alimentador>|<limpiar leer añadir>
                string[] v = arg.Split('|');
                _scanner = new CalioPdf.App.Windows.PretendScanner(v[0]);
                var ask = new CalioPdf.App.Windows.ScanRequest(_scanner.Devices()[0], v[1] == "cristal" ? CalioPdf.App.Windows.ScanSource.Glass : CalioPdf.App.Windows.ScanSource.Feeder, CalioPdf.App.Windows.ScanColor.Color, 200, 8.27, 11.69);
                Task run = ScanPagesAsync(_scanner, ask, v[2].Contains("limpiar"), v[2].Contains("leer"), v[2].Contains("añadir"));
                for (int more = v[1] == "cristal" ? 1 : 0; !run.IsCompleted; await Settle(200))
                    if (Dialogs.Current is { } d) { if (more-- > 0) d.Ok.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); else d.Window.Close(); await Settle(200); }
                log($"  {_status.Text} · {_session?.PageCount} páginas · «{_session?.DisplayName}»");
                return true;
            }
            case "scanform": if (arg.Length > 0) _scanner = new CalioPdf.App.Windows.PretendScanner(arg); _ = ScanAsync(); await Settle(700); return true;
            case "mail": await SendByMailAsync(); log($"  {_status.Text}"); return true;
            case "prefs": _ = ShowPreferencesAsync(); await Settle(500); return true;
            case "systemphoto":
            {
                // systemphoto <imagen>: la abre el lector de fotos del sistema, el de las HEIC, y tiene que dar los mismos píxeles que el nuestro.
                byte[] data = File.ReadAllBytes(arg);
                try
                {
                    using SkiaSharp.SKBitmap theirs = Core.Creation.PhonePhoto.Read(data), ours = SkiaSharp.SKBitmap.Decode(data);
                    int worst = 0;
                    for (int y = 0; y < Math.Min(ours.Height, theirs.Height); y += 3)
                        for (int x = 0; x < Math.Min(ours.Width, theirs.Width); x += 3)
                        {
                            SkiaSharp.SKColor a = ours.GetPixel(x, y), b = theirs.GetPixel(x, y);
                            worst = Math.Max(worst, Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue))));
                        }
                    bool same = ours.Width == theirs.Width && ours.Height == theirs.Height && worst < 12;
                    log($"  {(same ? "bien" : "FALLO")}, el lector del sistema: {theirs.Width}×{theirs.Height}, el nuestro {ours.Width}×{ours.Height}, diferencia máxima {worst}");
                }
                catch (NotSupportedException e) { log($"  {(OperatingSystem.IsLinux() ? "bien" : "FALLO")}, sin lector del sistema: {e.Message}"); }
                return true;
            }
            case "theme": Paleta.Set(Avalonia.Application.Current!, arg); await Settle(400); return true;
            case "printsave":
            {
                // printsave no | <carpeta>|<nombre>|<junto>
                string[] w = arg.Split('|');
                _prefs.Printed = w.Length < 3 ? new() : new() { On = true, Folder = w[0], Name = w[1], Join = w[2] == "sí" };
                WatchTray();
                return true;
            }
            case "watch":
            {
                // watch no | <carpeta>|<salida>|<herramienta o nada>|<también lo que hay>
                string[] w = arg.Split('|');
                if (w.Length < 4) await SetWatchAsync(false, "", "", "", [], false); else await SetWatchAsync(true, w[0], w[1], w[2], w[2].Length > 0 ? [new(w[2], [])] : [], w[3] == "sí");
                log($"  {_status.Text}");
                return true;
            }
            case "watchform": _ = WatchFormAsync(); await Settle(500); return true;
            case "watched": log($"  {_watched.Count}: {string.Join(" / ", _watched.Select(x => x.What[8..] + " → " + x.Said.Replace("\n", ", ")))}{(_watchTrouble is null ? "" : " · NO SE PUEDE: " + _watchTrouble)} · {_status.Text}"); return true;
            case "put": { string[] w = arg.Split('|'); Directory.CreateDirectory(Path.GetDirectoryName(w[1])!); File.Copy(w[0], w[1], true); return true; }
            case "files":
            {
                // files <carpeta>|<lo que tiene que haber: «a.pdf 3, b.pdf 1», con sus páginas>. Lo espera hasta 30 s: en un Mac, el correo tarda 5.
                string[] w = arg.Split('|');
                string There() => !Directory.Exists(w[0]) ? T("no está") : string.Join(", ", Directory.GetFiles(w[0]).Order(StringComparer.Ordinal).Select(f =>
                {
                    try { using var d = CalioPdf.Core.Rendering.PdfiumDocument.Open(File.ReadAllBytes(f)); return $"{Path.GetFileName(f)} {d.PageCount}"; }
                    catch (Exception) { return Path.GetFileName(f); }
                }));
                string there = There();
                for (int i = 0; i < 60 && there != w[1].Trim(); i++) { await Settle(500); there = There(); }
                log(there == w[1].Trim() ? $"  bien, en la carpeta: {there}" : $"  FALLO en la carpeta hay: {there}");
                return true;
            }
            case "nofolder": if (Directory.Exists(arg)) Directory.Delete(arg, true); return true;
            case "printerform": _ = SetPrinterAsync(); await Settle(500); return true;
            case "tray": File.Copy(arg, CalioPdf.App.Windows.VirtualPrinter.Tray, true); WatchTray(); await Settle(2500); log($"  {_status.Text} · «{_session?.DisplayName}» · queda en la bandeja: {File.Exists(CalioPdf.App.Windows.VirtualPrinter.Tray)}"); return true;
            case "batchform": _ = RunBatchAsync(null, [new("comprimir", []), new("números", [])]); await Settle(800); return true;
            case "receive": Receive(arg.Split('|')); await Settle(2500); return true;
            case "side": ShowSide(Enum.Parse<Side>(arg)); await Settle(300); return true;
            case "nav": await LoadNavAsync(); await Settle(200); log($"  marcadores: {string.Join(" | ", _nav.Bookmarks.Select(b => new string('>', b.Level) + b.Title + "→" + (b.PageIndex + 1)))} · adjuntos: {(_nav.HasFiles ? ReadFiles(_session!).Count : 0)} · capas: {_nav.Layers.Count} · enlaces: {_nav.Links.Sum(l => l.Value.Count)}"); return true;
            case "bookmark": await AddBookmarkAsync(arg); await Settle(400); return true;
            case "gobookmark": GoToBookmark(int.Parse(arg)); await Settle(400); log($"  página {CurrentPage() + 1} · desplazamiento {_scroll.Offset.Y:0}"); return true;
            case "bookmarkmenu":
            {
                string[] w = arg.Split(' ', 2);
                foreach (MenuItem item in BookmarkMenu(int.Parse(w[0])).Items.OfType<MenuItem>().Where(m => (m.Header as string) == w[1] && m.IsEnabled)) item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                await Settle(700);
                return true;
            }
            case "replaceone" or "replaceall" or "replacehurry":
            {
                // replaceone / replaceall / replacehurry <buscar>|<por>[|palabra]
                string[] w = arg.Split('|');
                ShowReplace(true);
                _wholeWord.IsChecked = w.Length > 2;
                _searchBox.Text = w[0];
                _replaceBox.Text = w[1];
                // Con prisas: se pulsa «Reemplazar» con la búsqueda a medias y, además, la que sale sola al escribir la corta.
                if (command == "replacehurry") { _ = SearchAsync(); Avalonia.Threading.DispatcherTimer.RunOnce(() => _ = SearchAsync(), TimeSpan.FromMilliseconds(15)); }
                else await SearchAsync();
                await ReplaceAsync(command == "replaceall");
                await Settle(700);
                log($"  {_status.Text} · quedan {_hits.Count}");
                return true;
            }
            case "aids": SetAids(arg.Contains("grid"), arg.Contains("rulers")); return true;
            case "loupe": SetLoupe(arg == "sí"); return true;
            case "searchfolder":
            {
                // searchfolder <carpeta>|<texto>[|<csv en el que se guarda la lista>]
                string[] w = arg.Split('|');
                _prefs.SearchFolder = w[0];
                _searchBox.Text = w[1];
                await SearchFolderAsync();
                await Settle(300);
                Dialogs.Current?.Ok.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 150 && Dialogs.Current is { Ok.Content: "Parar" }; i++) await Settle(200);
                foreach (FolderHit h in _folderHits.OrderBy(h => h.File, StringComparer.Ordinal).ThenBy(h => h.Page).Take(12)) log($"    {Path.GetFileName(h.File)} · {h.Page + 1} · {h.Count} · {h.Text}");
                if (w.Length > 2) { File.WriteAllBytes(w[2], HitList(_folderHits)); log($"  lista: {File.ReadAllLines(w[2]).Length} filas · {File.ReadAllLines(w[2])[0]}"); }
                return true;
            }
            case "erase": await StartErasingAsync(); return true;
            case "attachhere": await AttachHereAsync(arg); return true;
            case "reply": if (_picked?.Overlay is { } asked) await ReplyAsync(_picked.Page, asked, arg, null); await Settle(300); log($"  {_status.Text} · respuestas {_picked?.Overlay?.Replies.Count}"); return true;
            case "review": if (_picked?.Overlay is { } judged) await ReplyAsync(_picked.Page, judged, "", Enum.Parse<ReviewState>(arg)); await Settle(300); log($"  {_status.Text} · {_picked?.Overlay?.State}"); return true;
            case "pickitem": { OverlayItem[] all = [.. _items]; int n = int.Parse(arg); Pick(_pages[all[n].PageIndex], all[n]); await Settle(200); log($"  {all[n].Label}"); return true; }
            case "notetext": if (_picked is { Overlay: { Spec: { } noted } it } where) await RestyleAsync(where.Page, it, noted with { Text = arg }); await Settle(500); return true;
            case "scale": { string[] w = arg.Split(' '); _prefs.Scale = new MeasureScale(double.Parse(w[0], System.Globalization.CultureInfo.InvariantCulture) * 2.54 / 72, w[1]); if (_tab is { } measured) { measured.Scale = _prefs.Scale; measured.PageScales.Clear(); measured.OldScale = false; } return true; }
            case "commentsummary": await SummarizeCommentsAsync(); await Settle(700); log($"  {_status.Text} · «{_session?.DisplayName}»"); return true;
            case "exportmeasures": await ExportMeasuresAsync(arg); log($"  {_status.Text}"); return true;
            case "exportcomments": await ExportCommentsAsync(arg); log($"  {_status.Text}"); return true;
            case "importcomments": await ImportCommentsAsync(arg); await Settle(500); log($"  {_status.Text}"); return true;
            case "night": SetNight(arg == "sí"); await Settle(900); return true;
            case "com" when OperatingSystem.IsWindows():
            {
                // com <carpeta>: lo que sabe hacer Automation, con un servicio que hay en todos los Windows.
                using Automation files = Automation.Create("Scripting.FileSystemObject")!;
                string path = Path.Combine(arg, "com.txt");
                Automation made = (Automation)files.Call("CreateTextFile", path, true, Automation.Missing.Value)!;
                made.Call("Write", "ñ€ 1");
                made.Call("Close");
                object? size = files.Child("GetFolder", arg).Child("Files").Child("Item", "com.txt").Get("Size");
                log(size is int and > 0 && files.Call("FileExists", path) is true ? $"  bien, COM: un fichero de {size} bytes" : $"  FALLO COM: tamaño {size}");
                try { files.Call("GetFile", path + "-no"); log("  FALLO COM: no avisa de lo que falla"); }
                catch (System.Runtime.InteropServices.COMException e) { log($"  bien, COM avisa: {e.HResult:X8} {e.Message}"); }
                return true;
            }
            case "speak": _spoken.Clear(); await ReadAloudAsync(); log($"  leído: {string.Join(" ¦ ", _spoken)}"); return true;
            case "rescue":
                await SaveRescueAsync();
                log($"  copias: {_rescued.Count} · en disco: {(Directory.Exists(RescueFolder) ? Directory.GetFiles(RescueFolder, "*.pdf").Length : 0)}");
                if (arg.Length > 0) { foreach (string f in Directory.GetFiles(RescueFolder)) File.Move(f, Path.Combine(RescueFolder, "999999-" + Path.GetFileName(f).Split('-', 2)[1])); _rescued.Clear(); _ = OfferRescueAsync(); await Settle(800); }
                return true;
            case "link": await AddLinkAsync(arg); await Settle(200); return true;
            case "folder": _filesFolder = arg.Length > 0 ? arg : null; return true;
            case "opentab": OpenTab(DocumentSession.Open(arg), keep: true); await Settle(900); log($"  {_tabs.Count} pestañas · {_session!.DisplayName}"); return true;
            case "nexttab": StepTab(+1); await Settle(700); log($"  pestaña: {_session?.DisplayName} · página {CurrentPage() + 1} · {_zoom * 100:0} %"); return true;
            case "closetab": if (_tab is not null) CloseTabNow(_tab); await Settle(500); log($"  {_tabs.Count} pestañas · {_session?.DisplayName ?? "ninguna"}"); return true;
            default: return false;
        }
    }
}

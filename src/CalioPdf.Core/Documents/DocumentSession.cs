using System.Collections.Immutable;
using System.Text;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Security;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Core.Documents;

/// <summary>Un documento abierto: sus bytes actuales, el historial para deshacer y los dos motores (PDFium para pintar,
/// KillerPdf.Engine para editar). Cada edición produce bytes nuevos; se vuelven a abrir los dos motores.</summary>
public sealed class DocumentSession : IDisposable
{
    private readonly Stack<DocumentVersion> _undo = new(), _redo = new();
    private DocumentVersion _current = null!;
    private PdfDocument? _engine;
    private EmbeddedFonts? _fonts;

    /// <summary>Todo acceso al motor de edición pasa por aquí: no se sabe si es seguro entre hilos.</summary>
    public object EngineLock { get; } = new();

    public string? FilePath { get; private set; }
    private string? _suggestedName;
    public string DisplayName => FilePath is null ? _suggestedName ?? T("Sin título.pdf") : Path.GetFileName(FilePath);
    public byte[] Bytes { get => _current.Bytes; private set => _current.Bytes = value; }
    public PdfiumDocument Render { get; private set; }
    public int Version { get; private set; }
    public bool Dirty { get => field && !(Practice && FilePath is null); private set; }

    /// <summary>El PDF de prácticas de la guía: se cierra sin preguntar, mientras no se haya guardado.</summary>
    public bool Practice { get; init; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int PageCount => Render.PageCount;

    public event Action? Changed;

    /// <summary>La versión anterior, mientras se guarda en trozos (lo esperan las pruebas).</summary>
    public Task Packing { get; private set; } = Task.CompletedTask;

    private const int MostPages = 50_000;

    // Cómo estaba el fichero al abrirlo o al guardarlo: la hora y el tamaño avisan, y la huella confirma. Hay programas que tocan la hora sin cambiar nada.
    private (DateTime When, long Length)? _stamp;
    private Task<byte[]>? _print;

    private static (DateTime, long)? StampOf(string? path)
    {
        try { return path is not null && new FileInfo(path) is { Exists: true } f ? (f.LastWriteTimeUtc, f.Length) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private void Remember(byte[] onDisk)
    {
        _stamp = StampOf(FilePath);
        _print = Task.Run(() => System.Security.Cryptography.SHA256.HashData(onDisk));
    }

    /// <summary>Si otro programa, u otra persona en una carpeta compartida, ha guardado algo distinto en el fichero desde que se abrió. Lee el disco: fuera de la interfaz.</summary>
    public bool ChangedOutside()
    {
        if (_stamp is not { } was || _print is not { } print || StampOf(FilePath) is not { } now || now == was) return false;
        try
        {
            using var file = new FileStream(FilePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!System.Security.Cryptography.SHA256.HashData(file).AsSpan().SequenceEqual(print.Result)) return true;
            _stamp = now;
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private DocumentSession(byte[] bytes, string? path, string? password = null)
    {
        FilePath = path;
        Render = PdfiumDocument.Open(bytes, password);
        if (path is not null) Remember(bytes);
        // Cada página lleva su vista: un fichero pequeño puede decir que tiene millones.
        if (Render.PageCount > MostPages) { Render.Dispose(); throw new InvalidDataException(T($"tiene más de {MostPages:N0} páginas, y no caben en la memoria.")); }
        _saved = _current = new DocumentVersion(bytes, [], [.. Enumerable.Range(0, Render.PageCount)]);
        _nextPageId = Render.PageCount;
        if (!IsProtected(bytes)) return;
        // Con contraseña: se trabaja sobre una copia sin cifrar en memoria. El fichero no se toca.
        WasProtected = true;
        uint allowed = Render.Permissions;
        (CanPrint, CanModify, CanCopy) = ((allowed & 4) != 0, (allowed & 8) != 0, (allowed & 16) != 0);
        CanFill = CanModify || (allowed & (32 | 256)) != 0;
        AllAllowed = Render.AllAllowed;
        (_password, _allowed) = (password ?? "", allowed);
        // Si también se abre sin ninguna, la que se ha escrito es la de permisos.
        if (_password.Length > 0)
            try { using PdfiumDocument plain = PdfiumDocument.Open(bytes); _freely = plain.Permissions; }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // La de permisos abre, pero puede haber otra solo para abrirlo, y esa no se sabe cuál es.
                try { var check = PdfDocument.Open(bytes); check.Authenticate(_password); OtherMayOpen = check.PasswordAuthenticationRole != KillerPdf.Engine.Security.PdfPasswordAuthenticationRole.User; }
                catch (Exception x) when (x is not OutOfMemoryException) { OtherMayOpen = true; }
            }
        // El autor no deja modificarlo y no se ha abierto con la contraseña de permisos: solo se ve. Si deja rellenarlo, las casillas hay que
        // poder leerlas y escribirlas: va también sin cifrar, y lo que salga lleva sus mismos límites (Limited).
        if (!CanFill) return;
        if (!AllAllowed) _sealed = bytes;
        Bytes = Render.SaveCopy(removeSecurity: true);
        Render.Dispose();
        Render = PdfiumDocument.Open(Bytes);
        _saved = _current;
    }

    public bool CanPrint { get; private set; } = true;
    /// <summary>Sin ningún límite: no estaba protegido, o se ha abierto con la contraseña de permisos.</summary>
    public bool AllAllowed { get; private set; } = true;
    private string _password = "";
    private uint _allowed;
    private uint? _freely;
    /// <summary>La de abrirlo, cuando se sabe y no es la de permisos.</summary>
    private string? _opening;
    /// <summary>El fichero como venía, mientras tenga límites: con él se comprueba la contraseña de permisos, aunque entretanto se haya guardado encima.</summary>
    private byte[]? _sealed;
    /// <summary>Con qué protección se guardó la última vez.</summary>
    private PdfPasswordEncryptionOptions? _savedWith;

    /// <summary>Se ha abierto con la de permisos, y puede que tuviera otra solo para abrirlo: esa no se puede conservar.</summary>
    public bool OtherMayOpen { get; private set; }

    /// <summary>Con la contraseña de permisos deja de tener límites sin volver a abrirlo, y lo rellenado se queda. False si no es esa.</summary>
    public bool Unlock(string password)
    {
        if (_sealed is null) return false;
        try { using PdfiumDocument open = PdfiumDocument.Open(_sealed, password); if (!open.AllAllowed) return false; }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        // Quien no la sepa sigue como estaba: con la de abrirlo, si la había, y con los mismos límites.
        (_opening, _freely, _password, _allowed, _sealed) = (_password, _allowed, password, uint.MaxValue, null);
        CanPrint = CanModify = CanFill = CanCopy = AllAllowed = true;
        // Lo que se guardó con límites lleva una contraseña de permisos al azar: al guardarlo otra vez vuelve a llevar la buena.
        if (_savedWith is not null) _protectionChanged = Dirty = true;
        Protection = null;
        Changed?.Invoke();
        return true;
    }
    public bool CanModify { get; private set; } = true;
    /// <summary>Su autor deja rellenar las casillas, aunque no deje cambiar lo demás.</summary>
    public bool CanFill { get; private set; } = true;
    public bool CanCopy { get; private set; } = true;

    /// <summary>El fichero venía cifrado: al guardarlo queda sin contraseña, y hay que decirlo.</summary>
    public bool WasProtected { get; private set; }

    /// <summary>Venía con contraseña o con límites. Hay PDF cifrados sin ninguna de las dos cosas: se abren solos y dejan hacerlo todo, y ahí no hay nada que perder ni que preguntar.</summary>
    public bool HasPassword => WasProtected && !(_password.Length == 0 && AllAllowed);

    /// <summary>Lo que salga de aquí irá sin la contraseña que traía.</summary>
    public bool LosesPassword => HasPassword && CanFill && Protection is null;

    /// <summary>La contraseña y los permisos que se ponen al guardar; null, sin protección. En memoria se trabaja siempre sin cifrar.</summary>
    public PdfPasswordEncryptionOptions? Protection { get; private set; }

    /// <summary>Su autor deja cambiarlo o rellenarlo, pero no todo, y no se ha dado su contraseña: lo que se guarde tiene que llevar los mismos límites.</summary>
    public bool Limited => LosesPassword && !AllAllowed;

    /// <summary>Le deja puestos los límites y la contraseña que traía. La de permisos no se sabe: va una al azar, y con la de antes ya no se podrán quitar en este fichero.</summary>
    public void KeepLimits()
    {
        if (!Limited) return;
        bool May(int bit) => (_allowed & 1u << bit - 1) != 0;
        Protection = new PdfPasswordEncryptionOptions
        {
            UserPassword = _password, OwnerPassword = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)), Algorithm = PdfPasswordEncryptionAlgorithm.Aes256Cbc,
            AllowLowQualityPrinting = May(3), AllowHighQualityPrinting = May(3) && May(12), AllowDocumentModification = May(4), AllowContentCopying = May(5),
            AllowAnnotationModification = May(6), AllowFormFilling = May(6) || May(9), AllowDocumentAssembly = May(4) || May(11)
        };
    }

    /// <summary>Al guardarlo sigue con la contraseña con la que se abrió, y con los límites que tuviera quien no la sabe.</summary>
    public void KeepPassword()
    {
        if (Limited) { KeepLimits(); return; }
        if (!LosesPassword) return;
        uint allowed = _freely ?? uint.MaxValue;
        bool May(int bit) => (allowed & 1u << bit - 1) != 0;
        Protection = new PdfPasswordEncryptionOptions
        {
            UserPassword = _opening ?? (_freely is null ? _password : ""), OwnerPassword = _password, Algorithm = PdfPasswordEncryptionAlgorithm.Aes256Cbc,
            AllowLowQualityPrinting = May(3), AllowHighQualityPrinting = May(3) && May(12), AllowDocumentModification = May(4), AllowContentCopying = May(5),
            AllowAnnotationModification = May(6), AllowFormFilling = May(6) || May(9), AllowDocumentAssembly = May(4) || May(11)
        };
    }

    /// <summary>Este documento ha salido de otro: con su contraseña y sus límites, o sabiendo que los pierde.</summary>
    public DocumentSession From(DocumentSession? other)
    {
        if (other is null) return this;
        Protection = other.Protection;
        if (other.LosesPassword) (WasProtected, AllAllowed, _password, _allowed, _freely, _opening, OtherMayOpen) = (true, other.AllAllowed, other._password, other._allowed, other._freely, other._opening, other.OtherMayOpen);
        return this;
    }

    public void Protect(PdfPasswordEncryptionOptions? options)
    {
        Protection = options;
        _protectionChanged = Dirty = true;
        Changed?.Invoke();
    }

    internal static bool IsProtected(byte[] bytes)
    {
        if (!ContainsAscii(bytes, "/Encrypt")) return false;
        try { return TextEditService.OpenDocument(bytes).IsEncrypted; }
        catch (Exception) { return true; }
    }

    /// <summary>Si el PDF tiene defectos de estructura que el motor solo salva «reparando», el motor no puede escribir encima:
    /// se cambia por una copia reescrita por PDFium. Con firma no se toca, porque la rompería.</summary>
    public static byte[] Repair(byte[] bytes)
    {
        // Abrir no basta: el motor lee los objetos cuando hacen falta, y una clave repetida en la raíz salta al recorrer las páginas.
        try { PdfAccess.Pages(PdfDocument.Open(bytes)); return bytes; }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e.GetType().Name.Contains("Syntax"))
        {
            if (ContainsAscii(bytes, "/ByteRange")) return bytes;
            try
            {
                using PdfiumDocument render = PdfiumDocument.Open(bytes);
                byte[] clean = render.SaveCopy();
                PdfAccess.Pages(PdfDocument.Open(clean));
                using PdfiumDocument check = PdfiumDocument.Open(clean);
                return check.PageCount == render.PageCount ? clean : bytes;
            }
            catch (Exception) { return bytes; }
        }
    }

    /// <summary>Otro PDF que se va a usar con el abierto (insertar, combinar, comparar), arreglado igual que si se abriera.</summary>
    public static byte[] Readable(byte[] bytes) => ContainsAscii(bytes, "/Encrypt") ? bytes : DocumentRepair.Fix(Repair(bytes));

    public static DocumentSession Open(string path, string? password = null) => new(File.ReadAllBytes(path), path, password);
    public static DocumentSession FromBytes(byte[] bytes, string? path = null) => new(bytes, path);

    /// <summary>Un documento nuevo que aún no está en el disco (p. ej. al combinar): cuenta como cambiado, así que al
    /// cerrarlo se pregunta, y al guardarlo se propone <paramref name="suggestedName"/>. Puede traer dentro lo que se cambió en
    /// el documento del que sale, así que al guardarlo se rehace limpio.</summary>
    /// <param name="asIs">Tiene que quedar byte a byte como está: lo que se firmó, o un adjunto.</param>
    public static DocumentSession Unsaved(byte[] bytes, string suggestedName, bool practice = false, bool asIs = false) =>
        new(bytes, null) { _suggestedName = suggestedName, _saved = null, Dirty = true, Practice = practice, _dirtyInside = !asIs };

    /// <summary>Lo recuperado tras un cierre inesperado: trae dentro las versiones de antes, así que al guardarlo se limpia aunque no se cambie nada más.</summary>
    public static DocumentSession Rescued(byte[] bytes, string suggestedName) => new(bytes, null) { _suggestedName = suggestedName, _saved = null, Dirty = true, _dirtyInside = true };
    private bool _dirtyInside;

    /// <summary>Desde cuántas páginas se leen sus medidas del fichero. Con 32 planos de obra (22 MB), 140 ms en vez de 220; con 8, al revés.</summary>
    private const int ManyPages = 20;

    /// <summary>Con varias páginas, sus medidas se leen del fichero y no pidiéndole a PDFium que abra cada una.</summary>
    public void MeasurePages()
    {
        if (PageCount < ManyPages || Render.Measured) return;
        try
        {
            PdfDocument document;
            lock (EngineLock) document = Engine;
            Render.Measure(PageBoxes.Read(document));
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is InvalidDataException) { Render.Measure([]); }
    }

    // ───────────────────────── Capas a la vista ─────────────────────────

    /// <summary>Las capas que se han encendido o apagado solo para mirar: por su orden y su nombre, que no cambian al guardar. El documento no se toca.</summary>
    private readonly Dictionary<(int Index, string Name), bool> _layers = [];
    private readonly Lock _viewLock = new();
    private (PdfiumDocument Document, int Version)? _view;

    public IReadOnlyDictionary<(int Index, string Name), bool> LayersShown => _layers;
    /// <summary>Cambia cada vez que se mira de otra manera: lo que se estaba pintando ya no vale.</summary>
    public int Look { get; private set; }

    /// <summary>El documento tal como se está mirando. Es <see cref="Render"/>, salvo que haya capas encendidas o apagadas a mano. Solo para pintar.</summary>
    public PdfiumDocument View
    {
        get
        {
            lock (_viewLock)
            {
                if (_layers.Count == 0) return Render;
                if (_view is { } ready && ready.Version == Version) return ready.Document;
                int version = Version;
                byte[] bytes = WithLayers(null);
                _view?.Document.Dispose();
                _view = null;
                if (ReferenceEquals(bytes, Bytes)) return Render;
                _view = (PdfiumDocument.Open(bytes), version);
                return _view.Value.Document;
            }
        }
    }

    /// <summary>Con las capas como se están mirando, para imprimir. Sin <paramref name="bytes"/>, este documento.</summary>
    public byte[] WithLayers(byte[]? bytes)
    {
        if (_layers.Count == 0) return bytes ?? Bytes;
        PdfDocument Document() => bytes is null ? Engine : TextEditService.OpenDocument(bytes);
        try
        {
            lock (EngineLock)
            {
                PdfDocument document = Document();
                Dictionary<int, bool> wanted = LayerView.Read(document).Where(l => _layers.ContainsKey((l.Index, l.Name))).ToDictionary(l => l.Number, l => _layers[(l.Index, l.Name)]);
                return wanted.Count == 0 ? bytes ?? Bytes : LayerView.Show(document, wanted, printToo: true);
            }
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return bytes ?? Bytes; }
    }

    public void ShowLayers(IEnumerable<(LayerInfo Layer, bool Visible)> wanted)
    {
        lock (_viewLock)
        {
            foreach (var (layer, visible) in wanted)
                if (visible == layer.Visible) _layers.Remove((layer.Index, layer.Name)); else _layers[(layer.Index, layer.Name)] = visible;
            Look++;
            _view?.Document.Dispose();
            _view = null;
        }
    }

    public PdfDocument Engine
    {
        get
        {
            lock (EngineLock)
            {
                if (_engine is not null) return _engine;
                if (_undo.Count == 0 && _redo.Count == 0)
                {
                    byte[] whole = Repair(Bytes);
                    byte[] made = DocumentRepair.Fix(whole, out bool guessed);
                    // Lo que se edita y se firma tiene que ser lo que se ve: si al reparar se ha leído otra cosa que lo pintado, no se repara.
                    Bytes = guessed && !LooksTheSame(made) ? whole : made;
                }
                return _engine = TextEditService.OpenDocument(Bytes);
            }
        }
    }

    public EmbeddedFonts Fonts
    {
        get
        {
            lock (EngineLock) return _fonts ??= new EmbeddedFonts(Engine);
        }
    }

    private bool LooksTheSame(byte[] made)
    {
        try
        {
            using PdfiumDocument check = PdfiumDocument.Open(made);
            if (check.PageCount != PageCount) return false;
            // En un documento enorme no se tiene a nadie esperando: sin mirarlo entero, no se da por igual.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < PageCount; i++)
                if (clock.ElapsedMilliseconds > 10_000 || !check.Render(i, 0.4).Bgra.AsSpan().SequenceEqual(Render.Render(i, 0.4).Bgra)) return false;
            return true;
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is InvalidDataException) { return false; }
    }

    private DocumentFonts? _documentFonts;
    private int _fontsLearnt = -1;

    /// <summary>Las fuentes que ha llevado el documento desde que se abrió. Siguen saliendo aunque ningún texto las use ya.</summary>
    public DocumentFonts DocumentFonts(FontResolver fonts)
    {
        lock (EngineLock)
        {
            _documentFonts ??= new DocumentFonts(fonts, EngineLock);
            if (_fontsLearnt != Version) _documentFonts.Learn(Fonts);
            _fontsLearnt = Version;
            return _documentFonts;
        }
    }

    public IReadOnlyList<EditableBlock> GetBlocks(int pageIndex)
    {
        lock (EngineLock) return _current.Blocks(pageIndex, Engine);
    }

    public PageText? TextIfLoaded(int pageIndex) => Render.TextIfLoaded(pageIndex);

    private readonly Dictionary<int, IReadOnlyList<PageObject>> _images = [];
    private readonly Dictionary<int, IReadOnlyList<PageObject>> _paths = [];
    private IReadOnlyList<OverlayItem>? _overlays;

    /// <summary>Los trazos de una página: recuadros de fondo, líneas y rellenos.</summary>
    public IReadOnlyList<PageObject> GetPaths(int pageIndex)
    {
        lock (EngineLock)
        {
            if (!_paths.TryGetValue(pageIndex, out var found)) _paths[pageIndex] = found = PageSurgeon.FindPaths(Render, pageIndex);
            return found;
        }
    }

    /// <summary>Las imágenes y grupos de una página que se pueden elegir para moverlos.</summary>
    public IReadOnlyList<PageObject> GetImages(int pageIndex)
    {
        lock (EngineLock)
        {
            if (!_images.TryGetValue(pageIndex, out var found)) _images[pageIndex] = found = PageSurgeon.FindImages(Render, pageIndex);
            return found;
        }
    }

    /// <summary>Los objetos añadidos y comentarios de todo el documento.</summary>
    public IReadOnlyList<OverlayItem> Overlays
    {
        get
        {
            lock (EngineLock)
            {
                if (_overlays is not null) return _overlays;
                if (!CanModify) return _overlays = [];
                try { return _overlays = OverlayService.Read(Engine); }
                catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return _overlays = []; }
            }
        }
    }

    private IReadOnlyList<Forms.FormField>? _fields;
    /// <summary>Las casillas del formulario, si lo hay, también las escondidas.</summary>
    public IReadOnlyList<Forms.FormField> Fields
    {
        get
        {
            lock (EngineLock)
            {
                if (_fields is not null) return _fields;
                try { return _fields = Forms.FormService.Read(Engine, hidden: true); }
                catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return _fields = []; }
            }
        }
    }

    /// <summary>Pone unos bytes nuevos como estado actual (tras una edición) y guarda el anterior para deshacer.
    /// <paramref name="change"/> sabe repetirse: hace falta para restaurar un texto sin perder lo que se hizo después.</summary>
    public void Push(byte[] bytes, DocumentChange change) =>
        Push(TextHistory.Next(_current, change, bytes, change.MovesPages ? FollowPages(_current, bytes) : _current.PageIds));

    private void Push(DocumentVersion next)
    {
        _undo.Push(_current);
        _redo.Clear();
        Replace(next);
    }

    /// <summary>La versión que hay en el disco y su contraseña: si deshaciendo se vuelve a ella, no queda nada que guardar.</summary>
    private DocumentVersion? _saved;
    private bool _protectionChanged;

    private int _nextPageId;

    /// <summary>Qué página es cada una después de moverlas: conservan su número de objeto dentro del fichero.</summary>
    private int[] FollowPages(DocumentVersion before, byte[] after)
    {
        try
        {
            var old = PdfAccess.Pages(TextEditService.OpenDocument(before.Bytes)).Select(p => p.Reference.ObjectNumber).ToList();
            return [.. PdfAccess.Pages(TextEditService.OpenDocument(after)).Select(p => old.IndexOf(p.Reference.ObjectNumber))
                .Select(i => i >= 0 && i < before.PageIds.Length ? before.PageIds[i] : _nextPageId++)];
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return []; }
    }

    /// <summary>Los cambios que ha tenido un texto desde que se abrió el PDF, o null si está como venía.</summary>
    public TextHistory? HistoryOf(EditableBlock block)
    {
        DocumentVersion now = _current;
        try { return now.Log.Any(c => c is TextChange or GroupMove) ? TextHistory.Of(now, block) : null; }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return null; }
    }

    /// <summary>Prepara (tarda: va en segundo plano) la versión con ese texto como estaba, o solo con su fuente de antes y
    /// <paramref name="then"/> aplicado encima. Se pone con <see cref="Restore"/>.</summary>
    public static DocumentVersion BuildRestored(TextHistory history, bool onlyFont = false, TextEdit? then = null) => history.Rebuild(onlyFont, then);

    /// <summary>Pone una versión preparada. False si el documento ha cambiado mientras tanto.</summary>
    public bool Restore(TextHistory history, DocumentVersion restored)
    {
        if (!ReferenceEquals(history.Version, _current)) return false;
        Push(restored);
        return true;
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        _redo.Push(_current);
        Replace(_undo.Pop(), back: true);
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        _undo.Push(_current);
        Replace(_redo.Pop(), back: true);
        return true;
    }

    private void Replace(DocumentVersion version, bool back = false)
    {
        version.Use();
        PdfiumDocument next = PdfiumDocument.Open(version.Bytes);
        PdfiumDocument old = Render;
        DocumentVersion left = _current;
        lock (EngineLock)
        {
            _current = version;
            Dirty = !back || !ReferenceEquals(version, _saved) || _protectionChanged;
            Render = next;
            _engine = null;
            _fonts = null;
            _images.Clear();
            _paths.Clear();
            _overlays = null;
            _fields = null;
            Version++;
        }
        old.Dispose();
        if (left != version) Packing = left.Leave();
        Changed?.Invoke();
    }

    /// <summary>True si el PDF lleva firmas: entonces se guarda añadiendo al final, sin reescribir, para no romperlas.</summary>
    /// <remarks>El campo de firma se pide a PDFium: «/ByteRange» también sale en un PDF firmado que vaya adjunto dentro de este.</remarks>
    public bool IsSigned => ContainsAscii(Bytes, "/ByteRange") && (Render.SignatureFields > 0 || ContainsAscii(Bytes, "/UR3"));

    /// <summary>Si la firma ya no puede valer: el documento no empieza por los bytes que se firmaron, porque una herramienta lo ha rehecho entero (tachar,
    /// organizar páginas). Entonces no hay nada que proteger, y se guarda limpio.</summary>
    private bool SignatureBroken => _undo.Count > 0 && _undo.Last().Bytes is var first && !(Bytes.Length >= first.Length && Bytes.AsSpan(0, first.Length).SequenceEqual(first))
        // Un documento recuperado no tiene con qué compararse: se mira si le queda alguna firma que valga.
        || _dirtyInside && !StillSigned;

    private bool StillSigned
    {
        get
        {
            try { return Signing.SigningService.Check(Bytes).Any(r => r.Intact); }
            // Una firma que no se entiende puede valer en otro programa: no se toca.
            catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is System.Security.Cryptography.CryptographicException) { return true; }
        }
    }

    /// <summary>Los bytes que se guardan. Si el documento no está firmado, se reescribe entero y limpio: las versiones
    /// anteriores (el texto que se cambió o se tachó) desaparecen del fichero. Si algo falla, se guarda tal cual.</summary>
    public (byte[] Bytes, bool Clean) BuildSaveBytes()
    {
        NotCleanBecause = null;
        if (_undo.Count == 0 && !_dirtyInside) return (Bytes, false);
        if (IsSigned && !SignatureBroken)
        {
            NotCleanBecause = KeepsSignature;
            return (Bytes, false);
        }
        try
        {
            byte[] clean;
            lock (EngineLock)
            {
                PdfDocument doc = Engine;
                clean = PdfOptimizer.CreatePlan(doc, PdfOptimizationOptions.ForDocument(doc) with { AllowSignatureInvalidation = true }).Apply().Data.ToArray();
            }
            using PdfiumDocument check = PdfiumDocument.Open(clean);
            if (check.PageCount == PageCount) return (clean, true);
            if (CleanWithPdfium() is { } other) return (other, true);
            NotCleanBecause = T("al rehacerlo cambiaba el número de páginas");
            return (Bytes, false);
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is InvalidDataException)
        {
            // El motor no reescribe un PDF con referencias rotas de origen (1 de cada 8 del corpus). PDFium sí.
            if (CleanWithPdfium() is { } clean) return (clean, true);
            NotCleanBecause = Reason.Of(e);
            return (Bytes, false);
        }
    }

    /// <summary>Unos bytes sueltos, lo que sale de un lote o de una herramienta, sin lo que se borró o se cambió. Si llevan una firma que sigue valiendo, o no se puede, van tal cual y se dice por qué.</summary>
    public static (byte[] Bytes, string? Why) Cleaned(byte[] bytes)
    {
        if (IsProtected(bytes)) return (bytes, null);
        using DocumentSession one = Unsaved(bytes, "");
        var (made, clean) = one.BuildSaveBytes();
        return (made, clean ? null : one.NotCleanBecause);
    }

    /// <summary>La reescritura limpia hecha por PDFium. Solo vale si cada página se ve igual que ahora; si no, null.</summary>
    private byte[]? CleanWithPdfium()
    {
        try
        {
            byte[] clean = Render.SaveCopy();
            PdfAccess.Pages(PdfDocument.Open(clean));
            using PdfiumDocument check = PdfiumDocument.Open(clean);
            if (check.PageCount != PageCount) return null;
            for (int i = 0; i < PageCount; i++)
                if (!check.Render(i, 0.5).Bgra.AsSpan().SequenceEqual(Render.Render(i, 0.5).Bgra)) return null;
            return clean;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Lo cambiado se añade detrás de lo firmado, que tiene que quedar byte a byte como estaba.</summary>
    public static string KeepsSignature => T("está firmado, y rehacerlo rompería la firma");

    /// <summary>Por qué lo último que se guardó, firmó o envió lleva dentro todavía lo que se borró o cambió. Null si no es así.</summary>
    public string? NotCleanBecause { get; private set; }

    /// <summary>Las firmas manuscritas se fijan a la página al guardar: quien reciba el PDF no puede moverlas ni quitarlas con
    /// un clic.</summary>
    private void FixSignatures()
    {
        if (!CanModify) return;
        var signatures = Overlays.Where(o => o.Spec is { Kind: OverlayKind.Signature }).ToList();
        if (signatures.Count == 0) return;
        try { Push(OverlayService.Flatten(Bytes, signatures), new OtherChange(b => OverlayService.Flatten(b, signatures))); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e))
        {
            // Una mal hecha, que venía en el PDF, no puede impedir guardar: se fijan las demás, y de una vez.
            var good = OverlayService.WithDrawing(Bytes, signatures);
            if (good.Count == 0) return;
            try { Push(OverlayService.Flatten(Bytes, good), new OtherChange(b => OverlayService.Flatten(b, good))); }
            catch (Exception bad) when (TextEditService.IsEngineRefusal(bad)) { }
        }
    }

    /// <summary>Lo que se firma con certificado: lo mismo que se guardaría.</summary>
    public byte[] BytesForSigning()
    {
        FixSignatures();
        return BuildSaveBytes().Bytes;
    }

    /// <summary>El documento con la firma dibujada ya fija en la página, para sacar páginas de él. Suelta, quien reciba el PDF podría cogerla y ponerla en otro. Aquí no cambia nada.</summary>
    public byte[] BytesToShare()
    {
        byte[] bytes = Bytes;
        if (!CanModify) return bytes;
        var signatures = OverlayService.WithDrawing(bytes, [.. Overlays.Where(o => o.Spec is { Kind: OverlayKind.Signature })]);
        if (signatures.Count == 0) return bytes;
        try { return OverlayService.Flatten(bytes, signatures); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return bytes; }
    }

    /// <summary>Lo que sale del programa sin pasar por Guardar, como el correo: con su contraseña, si se le ha puesto una.</summary>
    public byte[] BytesForSending()
    {
        FixSignatures();
        return Locked(BuildSaveBytes().Bytes);
    }

    /// <summary>Qué página es cada una. Cambia al quitar, poner u ordenar páginas.</summary>
    public IReadOnlyList<int> PageIds => _current.PageIds;

    /// <summary>Le pone a unos bytes la contraseña de este documento, si tiene una puesta: para las partes que se sacan de él.</summary>
    public byte[] Locked(byte[] bytes)
    {
        // Lo normal es que ya se haya preguntado. Si alguien no lo ha hecho, los límites del autor van igual.
        KeepLimits();
        // Si venía con contraseña, su firma ya no vale desde que se le quitó para abrirlo: negarse a guardarlo por ella no salvaba nada.
        return Protection is null ? bytes : PdfDocumentEncryptionWriter.EncryptWithPasswordsWithReport(PdfDocument.Open(bytes), Protection, allowSignatureInvalidation: WasProtected, replaceDanglingReferences: true).Data.ToArray();
    }

    public bool Save(string path)
    {
        FixSignatures();
        // Lo que se guarda es esto: si mientras se escribe cambia algo, eso sigue sin guardar.
        DocumentVersion saving = _current;
        KeepLimits();
        PdfPasswordEncryptionOptions? protection = Protection;
        var (bytes, clean) = BuildSaveBytes();
        bytes = Locked(bytes);
        // Primero entero a un fichero de paso, que se crea nuevo: ni se deja a medias el bueno ni se escribe encima de otra cosa.
        // Un enlace a un fichero de otro sitio sigue siendo un enlace: se guarda en el de verdad.
        string target = SafeFile.RealPath(path);
        string temp = $"{target}.{Guid.NewGuid().ToString("N")[..8]}.guardando";
        try
        {
            // Con los permisos que tenía el de antes: uno que solo podía leer su dueño no puede acabar a la vista de todos.
            var how = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows() && File.Exists(target)) how.UnixCreateMode = File.GetUnixFileMode(target) | UnixFileMode.UserWrite;
            // Hasta el disco de verdad antes de quitar el bueno: si no, un apagón puede dejar en su sitio un fichero de ceros.
            using (var file = new FileStream(temp, how)) { file.Write(bytes); file.Flush(flushToDisk: true); }
            if (OperatingSystem.IsWindows()) KeepAccess(target, temp);
            SafeFile.Replace(temp, target);
        }
        catch { try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } throw; }
        FilePath = path;
        Remember(bytes);
        (_saved, _savedWith) = (saving, protection);
        _protectionChanged = !ReferenceEquals(Protection, protection);
        Dirty = _protectionChanged || !ReferenceEquals(_current, saving);
        Changed?.Invoke();
        return clean;
    }

    /// <summary>En Windows, los permisos propios del fichero. Los que solo hereda de su carpeta ya los tiene el nuevo.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void KeepAccess(string from, string to)
    {
        try
        {
            if (!File.Exists(from)) return;
            var access = new FileInfo(from).GetAccessControl(System.Security.AccessControl.AccessControlSections.Access);
            if (!access.AreAccessRulesProtected && access.GetAccessRules(true, false, typeof(System.Security.Principal.SecurityIdentifier)).Count == 0) return;
            var same = new System.Security.AccessControl.FileSecurity();
            same.SetSecurityDescriptorSddlForm(access.GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access), System.Security.AccessControl.AccessControlSections.Access);
            new FileInfo(to).SetAccessControl(same);
        }
        // Un disco sin permisos, como un USB, o una carpeta de red que no los deja leer.
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or NotSupportedException or PlatformNotSupportedException or InvalidOperationException or ArgumentException or SystemException) { }
    }

    private static bool ContainsAscii(byte[] data, string text) =>
        data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) >= 0;

    public void Dispose() { lock (_viewLock) { _view?.Document.Dispose(); _view = null; } Render.Dispose(); }
}

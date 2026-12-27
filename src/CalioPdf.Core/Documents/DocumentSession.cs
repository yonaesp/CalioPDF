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
    public string DisplayName => FilePath is null ? _suggestedName ?? "Sin título.pdf" : Path.GetFileName(FilePath);
    public byte[] Bytes { get => _current.Bytes; private set => _current.Bytes = value; }
    public PdfiumDocument Render { get; private set; }
    public int Version { get; private set; }
    public bool Dirty { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int PageCount => Render.PageCount;

    public event Action? Changed;

    /// <summary>La versión anterior, mientras se guarda en trozos (lo esperan las pruebas).</summary>
    public Task Packing { get; private set; } = Task.CompletedTask;

    private DocumentSession(byte[] bytes, string? path, string? password = null)
    {
        FilePath = path;
        Render = PdfiumDocument.Open(bytes, password);
        _current = new DocumentVersion(bytes, [], [.. Enumerable.Range(0, Render.PageCount)]);
        _nextPageId = Render.PageCount;
        if (!IsProtected(bytes)) return;
        // Con contraseña: se trabaja sobre una copia sin cifrar en memoria. El fichero no se toca.
        WasProtected = true;
        uint allowed = Render.Permissions;
        (CanPrint, CanModify, CanCopy) = ((allowed & 4) != 0, (allowed & 8) != 0, (allowed & 16) != 0);
        CanFill = CanModify || (allowed & (32 | 256)) != 0;
        // El autor no deja modificarlo y no se ha abierto con la contraseña de permisos: solo se ve.
        if (!CanModify) return;
        Bytes = Render.SaveCopy(removeSecurity: true);
        Render.Dispose();
        Render = PdfiumDocument.Open(Bytes);
    }

    public bool CanPrint { get; } = true;
    public bool CanModify { get; } = true;
    /// <summary>Su autor deja rellenar las casillas, aunque no deje cambiar lo demás.</summary>
    public bool CanFill { get; } = true;
    public bool CanCopy { get; } = true;

    /// <summary>El fichero venía cifrado: al guardarlo queda sin contraseña, y hay que decirlo.</summary>
    public bool WasProtected { get; }

    /// <summary>La contraseña y los permisos que se ponen al guardar; null, sin protección. En memoria se trabaja siempre sin cifrar.</summary>
    public PdfPasswordEncryptionOptions? Protection { get; private set; }

    public void Protect(PdfPasswordEncryptionOptions? options)
    {
        Protection = options;
        Dirty = true;
        Changed?.Invoke();
    }

    private static bool IsProtected(byte[] bytes)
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
    /// cerrarlo se pregunta, y al guardarlo se propone <paramref name="suggestedName"/>.</summary>
    public static DocumentSession Unsaved(byte[] bytes, string suggestedName) =>
        new(bytes, null) { _suggestedName = suggestedName, Dirty = true };

    public PdfDocument Engine
    {
        get
        {
            lock (EngineLock)
            {
                if (_engine is not null) return _engine;
                if (_undo.Count == 0 && _redo.Count == 0) Bytes = DocumentRepair.Fix(Repair(Bytes));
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
    private IReadOnlyList<OverlayItem>? _overlays;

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
    /// <summary>Las casillas del formulario, si lo hay.</summary>
    public IReadOnlyList<Forms.FormField> Fields
    {
        get
        {
            lock (EngineLock)
            {
                if (_fields is not null) return _fields;
                try { return _fields = Forms.FormService.Read(Engine); }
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
        Dirty = true;
    }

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
        try { return now.Log.Any(c => c is TextChange) ? TextHistory.Of(now, block) : null; }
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
        Replace(_undo.Pop());
        Dirty = true;
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        _undo.Push(_current);
        Replace(_redo.Pop());
        Dirty = true;
        return true;
    }

    private void Replace(DocumentVersion version)
    {
        version.Use();
        PdfiumDocument next = PdfiumDocument.Open(version.Bytes);
        PdfiumDocument old = Render;
        DocumentVersion left = _current;
        lock (EngineLock)
        {
            _current = version;
            Render = next;
            _engine = null;
            _fonts = null;
            _images.Clear();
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
    private bool SignatureBroken => _undo.Count > 0 && _undo.Last().Bytes is var first && !(Bytes.Length >= first.Length && Bytes.AsSpan(0, first.Length).SequenceEqual(first));

    /// <summary>Los bytes que se guardan. Si el documento no está firmado, se reescribe entero y limpio: las versiones
    /// anteriores (el texto que se cambió o se tachó) desaparecen del fichero. Si algo falla, se guarda tal cual.</summary>
    public (byte[] Bytes, bool Clean) BuildSaveBytes()
    {
        NotCleanBecause = null;
        if (_undo.Count == 0 || IsSigned && !SignatureBroken) return (Bytes, false);
        try
        {
            byte[] clean;
            lock (EngineLock)
            {
                PdfDocument doc = Engine;
                clean = PdfOptimizer.CreatePlan(doc, PdfOptimizationOptions.ForDocument(doc) with { AllowSignatureInvalidation = true }).Apply().Data.ToArray();
            }
            using PdfiumDocument check = PdfiumDocument.Open(clean);
            if (check.PageCount != PageCount) return (Bytes, false);
            return (clean, true);
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is InvalidDataException)
        {
            // El motor no reescribe un PDF con referencias rotas de origen (1 de cada 8 del corpus). PDFium sí.
            if (CleanWithPdfium() is { } clean) return (clean, true);
            NotCleanBecause = Reason.Of(e);
            return (Bytes, false);
        }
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

    /// <summary>Por qué el último guardado no se pudo reescribir limpio (lo apuntan las pruebas).</summary>
    public string? NotCleanBecause { get; private set; }

    /// <summary>Las firmas manuscritas se fijan a la página al guardar: quien reciba el PDF no puede moverlas ni quitarlas con
    /// un clic.</summary>
    private void FixSignatures()
    {
        if (!CanModify) return;
        var signatures = Overlays.Where(o => o.Spec is { Kind: OverlayKind.Signature }).ToList();
        if (signatures.Count > 0) Push(OverlayService.Flatten(Bytes, signatures), new OtherChange(b => OverlayService.Flatten(b, signatures)));
    }

    /// <summary>Lo que se firma con certificado: lo mismo que se guardaría.</summary>
    public byte[] BytesForSigning()
    {
        FixSignatures();
        return BuildSaveBytes().Bytes;
    }

    public bool Save(string path)
    {
        FixSignatures();
        var (bytes, clean) = BuildSaveBytes();
        if (Protection is not null) bytes = PdfDocumentEncryptionWriter.EncryptWithPasswords(PdfDocument.Open(bytes), Protection);
        string temp = path + ".guardando";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
        FilePath = path;
        Dirty = false;
        Changed?.Invoke();
        return clean;
    }

    private static bool ContainsAscii(byte[] data, string text) =>
        data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) >= 0;

    public void Dispose() => Render.Dispose();
}

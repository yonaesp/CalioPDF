using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace CalioPdf.Core.Ocr;

/// <summary>Una palabra leída de una imagen, en píxeles desde la esquina de arriba a la izquierda.</summary>
public sealed record OcrWord(string Text, double Confidence, int Left, int Top, int Right, int Bottom);

/// <summary>Tesseract: lee el texto de un mapa de bits en gris. Cada objeto es para un solo hilo; se pueden tener varios a la vez.</summary>
public sealed unsafe class OcrEngine : IDisposable
{
    private const string Lib = "caliopdf-ocr";
    [DllImport(Lib)] private static extern IntPtr TessBaseAPICreate();
    [DllImport(Lib)] private static extern void TessBaseAPIDelete(IntPtr api);
    [DllImport(Lib)] private static extern int CalioOcrInit(IntPtr api, byte* languages, delegate* unmanaged[Cdecl]<byte*, byte*, int, int> reader);
    [DllImport(Lib)] private static extern int TessBaseAPISetVariable(IntPtr api, [MarshalAs(UnmanagedType.LPStr)] string name, [MarshalAs(UnmanagedType.LPStr)] string value);
    [DllImport(Lib)] private static extern void TessBaseAPISetPageSegMode(IntPtr api, int mode);
    [DllImport(Lib)] private static extern void TessBaseAPISetImage(IntPtr api, byte* data, int width, int height, int bytesPerPixel, int bytesPerLine);
    [DllImport(Lib)] private static extern void TessBaseAPISetSourceResolution(IntPtr api, int dpi);
    [DllImport(Lib)] private static extern int TessBaseAPIRecognize(IntPtr api, IntPtr monitor);
    [DllImport(Lib)] private static extern IntPtr TessBaseAPIGetIterator(IntPtr api);
    [DllImport(Lib)] private static extern void TessBaseAPIClear(IntPtr api);
    [DllImport(Lib)] private static extern IntPtr TessResultIteratorGetPageIterator(IntPtr results);
    [DllImport(Lib)] private static extern int TessResultIteratorNext(IntPtr results, int level);
    [DllImport(Lib)] private static extern IntPtr TessResultIteratorGetUTF8Text(IntPtr results, int level);
    [DllImport(Lib)] private static extern float TessResultIteratorConfidence(IntPtr results, int level);
    [DllImport(Lib)] private static extern void TessResultIteratorDelete(IntPtr results);
    [DllImport(Lib)] private static extern int TessPageIteratorBoundingBox(IntPtr page, int level, out int left, out int top, out int right, out int bottom);
    [DllImport(Lib)] private static extern void TessDeleteText(IntPtr text);
    [DllImport(Lib)] private static extern IntPtr TessMonitorCreate();
    [DllImport(Lib)] private static extern void TessMonitorDelete(IntPtr monitor);
    [DllImport(Lib)] private static extern void TessMonitorSetCancelFunc(IntPtr monitor, delegate* unmanaged[Cdecl]<IntPtr, int, byte> cancel);
    [DllImport(Lib)] private static extern void TessMonitorSetCancelThis(IntPtr monitor, IntPtr target);

    private const int WordLevel = 3;
    private static readonly Lock Loading = new();
    private static Dictionary<string, byte[]> _models = [];
    private IntPtr _api;

    /// <param name="languages">Los idiomas y sus modelos ya leídos, el principal primero: spa, eng, cat…</param>
    public OcrEngine(IReadOnlyList<(string Code, byte[] Model)> languages)
    {
        lock (Loading)
        {
            _models = languages.ToDictionary(l => l.Code, l => l.Model);
            _api = TessBaseAPICreate();
            fixed (byte* codes = Encoding.ASCII.GetBytes(string.Join('+', languages.Select(l => l.Code)) + "\0"))
                if (CalioOcrInit(_api, codes, &Read) != 0) { Dispose(); throw new NotSupportedException(T("no se han podido cargar los idiomas del reconocimiento de texto.")); }
        }
        // Las palabras se quedan como están en la página: sin separar lo invertido (letra blanca) ni juntar por diccionario.
        TessBaseAPISetVariable(_api, "debug_file", OperatingSystem.IsWindows() ? "NUL" : "/dev/null");
    }

    /// <summary>Tesseract pide un idioma por su ruta («…/spa.traineddata»): primero el tamaño y después los datos.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Read(byte* name, byte* data, int size)
    {
        string path = Marshal.PtrToStringUTF8((IntPtr)name) ?? "";
        string file = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
        if (!file.EndsWith(".traineddata", StringComparison.Ordinal) || !_models.TryGetValue(file[..^12], out byte[]? model)) return 0;
        if (data is null) return model.Length;
        model.AsSpan(0, Math.Min(size, model.Length)).CopyTo(new Span<byte>(data, size));
        return model.Length;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte Cancelled(IntPtr target, int words) => GCHandle.FromIntPtr(target).Target is CancellationTokenSource { IsCancellationRequested: true } ? (byte)1 : (byte)0;

    /// <param name="sparse">Texto suelto, sin orden de página: para planos, etiquetas o carteles.</param>
    public List<OcrWord> Recognize(byte[] gray, int width, int height, int dpi, bool sparse, CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(_api == IntPtr.Zero, this);
        cancel.ThrowIfCancellationRequested();
        var words = new List<OcrWord>();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        GCHandle handle = GCHandle.Alloc(linked);
        IntPtr monitor = TessMonitorCreate(), results = IntPtr.Zero;
        try
        {
            TessMonitorSetCancelThis(monitor, GCHandle.ToIntPtr(handle));
            TessMonitorSetCancelFunc(monitor, &Cancelled);
            TessBaseAPISetPageSegMode(_api, sparse ? 11 : 3);
            fixed (byte* pixels = gray)
            {
                TessBaseAPISetImage(_api, pixels, width, height, 1, width);
                TessBaseAPISetSourceResolution(_api, dpi);
                int failed = TessBaseAPIRecognize(_api, monitor);
                cancel.ThrowIfCancellationRequested();
                if (failed != 0) return words;
                results = TessBaseAPIGetIterator(_api);
                if (results == IntPtr.Zero) return words;
                do
                {
                    IntPtr text = TessResultIteratorGetUTF8Text(results, WordLevel);
                    if (text == IntPtr.Zero) continue;
                    string word = (Marshal.PtrToStringUTF8(text) ?? "").Trim();
                    TessDeleteText(text);
                    IntPtr place = TessResultIteratorGetPageIterator(results);
                    if (word.Length == 0 || TessPageIteratorBoundingBox(place, WordLevel, out int l, out int t, out int r, out int b) == 0 || r <= l || b <= t) continue;
                    words.Add(new OcrWord(word, Math.Clamp(TessResultIteratorConfidence(results, WordLevel) / 100, 0, 1), l, t, r, b));
                }
                while (TessResultIteratorNext(results, WordLevel) != 0);
            }
            return words;
        }
        finally
        {
            if (results != IntPtr.Zero) TessResultIteratorDelete(results);
            TessBaseAPIClear(_api);
            TessMonitorDelete(monitor);
            handle.Free();
        }
    }

    public void Dispose()
    {
        if (_api != IntPtr.Zero) TessBaseAPIDelete(_api);
        _api = IntPtr.Zero;
    }
}

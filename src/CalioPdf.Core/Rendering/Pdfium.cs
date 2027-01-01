using System.Runtime.InteropServices;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Rendering;

/// <summary>Enlace mínimo con PDFium (binarios de bblanchon/pdfium-binaries). PDFium no es seguro entre hilos:
/// toda llamada pasa por <see cref="Lock"/>.</summary>
internal static partial class Native
{
    private const string Lib = "pdfium";

    [StructLayout(LayoutKind.Sequential)]
    public struct SizeF { public float Width; public float Height; }

    [DllImport(Lib)] public static extern void FPDF_InitLibrary();
    [DllImport(Lib)] public static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, nuint size, [MarshalAs(UnmanagedType.LPStr)] string? password);
    [DllImport(Lib)] public static extern uint FPDF_GetLastError();
    [DllImport(Lib)] public static extern void FPDF_CloseDocument(IntPtr document);
    [DllImport(Lib)] public static extern int FPDF_GetPageBoundingBox(IntPtr page, out RectF box);
    [DllImport(Lib)] public static extern uint FPDF_GetDocPermissions(IntPtr document);
    [DllImport(Lib)] public static extern int FPDF_GetSecurityHandlerRevision(IntPtr document);
    [DllImport(Lib)] public static extern int FPDF_GetPageCount(IntPtr document);
    [DllImport(Lib)] public static extern int FPDF_GetFormType(IntPtr document);
    [DllImport(Lib)] public static extern IntPtr FPDFDOC_InitFormFillEnvironment(IntPtr document, IntPtr info);
    [DllImport(Lib)] public static extern void FPDFDOC_ExitFormFillEnvironment(IntPtr form);
    [DllImport(Lib)] public static extern void FPDF_SetFormFieldHighlightAlpha(IntPtr form, byte alpha);
    [DllImport(Lib)] public static extern void FORM_OnBeforeClosePage(IntPtr page, IntPtr form);
    [DllImport(Lib)] public static extern void FPDF_FFLDraw(IntPtr form, IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
    [DllImport(Lib)] public static extern int FPDF_GetSignatureCount(IntPtr document);
    [DllImport(Lib)] public static extern int FPDF_GetPageSizeByIndexF(IntPtr document, int index, out SizeF size);
    [DllImport(Lib)] public static extern IntPtr FPDF_LoadPage(IntPtr document, int index);
    [DllImport(Lib)] public static extern void FPDF_ClosePage(IntPtr page);
    [DllImport(Lib)] public static extern int FPDFPage_GetRotation(IntPtr page);
    [DllImport(Lib)] public static extern int FPDFPage_GetCropBox(IntPtr page, out float left, out float bottom, out float right, out float top);
    [DllImport(Lib)] public static extern int FPDFPage_GetMediaBox(IntPtr page, out float left, out float bottom, out float right, out float top);
    [DllImport(Lib)] public static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr firstScan, int stride);
    [DllImport(Lib)] public static extern int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);
    [DllImport(Lib)] public static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    [DllImport(Lib)] public static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    [StructLayout(LayoutKind.Sequential)]
    public struct RectF { public float Left; public float Top; public float Right; public float Bottom; }

    [DllImport(Lib)] public static extern IntPtr FPDFText_LoadPage(IntPtr page);
    [DllImport(Lib)] public static extern void FPDFText_ClosePage(IntPtr textPage);
    [DllImport(Lib)] public static extern int FPDFText_CountChars(IntPtr textPage);
    [DllImport(Lib)] public static extern uint FPDFText_GetUnicode(IntPtr textPage, int index);
    [DllImport(Lib)] public static extern int FPDFText_GetLooseCharBox(IntPtr textPage, int index, out RectF rect);
    [DllImport(Lib)] public static extern int FPDFText_GetCharBox(IntPtr textPage, int index, out double left, out double right, out double bottom, out double top);
    [DllImport(Lib)] public static extern double FPDFText_GetFontSize(IntPtr textPage, int index);
    [DllImport(Lib)] public static extern int FPDFText_IsGenerated(IntPtr textPage, int index);

    [DllImport(Lib)] public static extern int FPDFText_GetFillColor(IntPtr textPage, int index, out uint r, out uint g, out uint b, out uint a);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int WriteBlock(IntPtr self, IntPtr data, uint size);
    [StructLayout(LayoutKind.Sequential)] public struct FileWrite { public int Version; public IntPtr Write; }
    [DllImport(Lib, CharSet = CharSet.Ansi)] public static extern int FPDF_ImportPages(IntPtr target, IntPtr source, string? range, int index);
    [DllImport(Lib)] public static extern int FPDF_SaveAsCopy(IntPtr document, ref FileWrite writer, uint flags);
    [DllImport(Lib)] public static extern int FPDFPage_CountObjects(IntPtr page);
    [DllImport(Lib)] public static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetType(IntPtr obj);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetBounds(IntPtr obj, out float left, out float bottom, out float right, out float top);
    [StructLayout(LayoutKind.Sequential)]
    public struct MatrixF { public float A, B, C, D, E, F; }
    [DllImport(Lib)] public static extern int FPDFPageObj_GetMatrix(IntPtr obj, out MatrixF matrix);
    [DllImport(Lib)] public static extern int FPDFImageObj_GetImagePixelSize(IntPtr obj, out uint width, out uint height);
    [DllImport(Lib)] public static extern IntPtr FPDFImageObj_GetBitmap(IntPtr obj);
    [DllImport(Lib)] public static extern IntPtr FPDFImageObj_GetRenderedBitmap(IntPtr document, IntPtr page, IntPtr obj);
    [DllImport(Lib)] public static extern uint FPDFImageObj_GetImageDataRaw(IntPtr obj, IntPtr buffer, uint length);
    [DllImport(Lib)] public static extern int FPDFImageObj_GetImageFilterCount(IntPtr obj);
    [DllImport(Lib)] public static extern uint FPDFImageObj_GetImageFilter(IntPtr obj, int index, IntPtr buffer, uint length);
    [DllImport(Lib)] public static extern int FPDFBitmap_GetFormat(IntPtr bitmap);
    [DllImport(Lib)] public static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);
    [DllImport(Lib)] public static extern int FPDFBitmap_GetWidth(IntPtr bitmap);
    [DllImport(Lib)] public static extern int FPDFBitmap_GetHeight(IntPtr bitmap);
    [DllImport(Lib)] public static extern int FPDFBitmap_GetStride(IntPtr bitmap);
    [DllImport(Lib)] public static extern int FPDFPath_CountSegments(IntPtr path);
    [DllImport(Lib)] public static extern IntPtr FPDFPath_GetPathSegment(IntPtr path, int index);
    [DllImport(Lib)] public static extern int FPDFPath_GetDrawMode(IntPtr path, out int fill, out int stroke);
    [DllImport(Lib)] public static extern int FPDFPathSegment_GetPoint(IntPtr segment, out float x, out float y);
    [DllImport(Lib)] public static extern int FPDFPathSegment_GetType(IntPtr segment);
    [DllImport(Lib)] public static extern int FPDFPathSegment_GetClose(IntPtr segment);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetFillColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetStrokeColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetStrokeWidth(IntPtr obj, out float width);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetDashCount(IntPtr obj);
    [DllImport(Lib)] public static extern int FPDFPageObj_GetDashArray(IntPtr obj, [Out] float[] dashes, nuint count);
    [DllImport(Lib)] public static extern IntPtr FPDFPageObj_GetClipPath(IntPtr obj);
    [DllImport(Lib)] public static extern int FPDFClipPath_CountPaths(IntPtr clip);
    [DllImport(Lib)] public static extern int FPDFClipPath_CountPathSegments(IntPtr clip, int path);
    [DllImport(Lib)] public static extern IntPtr FPDFClipPath_GetPathSegment(IntPtr clip, int path, int segment);
    [DllImport(Lib)] public static extern int FPDFPage_RemoveObject(IntPtr page, IntPtr obj);
    [DllImport(Lib)] public static extern void FPDFPageObj_Destroy(IntPtr obj);
    [DllImport(Lib)] public static extern int FPDFText_GetCharOrigin(IntPtr textPage, int index, out double x, out double y);
    [DllImport(Lib)] public static extern int FPDFFormObj_CountObjects(IntPtr form);
    [DllImport(Lib)] public static extern IntPtr FPDFFormObj_GetObject(IntPtr form, uint index);

    public const int BitmapBgra = 4;
    public const int FlagAnnotations = 0x01, FlagLcdText = 0x02, FlagNoNativeText = 0x04, FlagPrinting = 0x800;

    public static readonly object Lock = new();
    private static bool _ready;

    public static void EnsureInit()
    {
        lock (Lock)
        {
            if (_ready) return;
            FPDF_InitLibrary();
            _ready = true;
        }
    }
}

/// <summary>Un mapa de bits BGRA premultiplicado, fila a fila sin relleno.</summary>
public sealed record PageBitmap(int Width, int Height, byte[] Bgra)
{
    public int Stride => Width * 4;

    /// <summary>Un trozo, dado en fracciones (0 a 1) del ancho y del alto.</summary>
    public PageBitmap Crop(double left, double top, double right, double bottom)
    {
        int x0 = Math.Clamp((int)Math.Round(left * Width), 0, Width - 1), y0 = Math.Clamp((int)Math.Round(top * Height), 0, Height - 1);
        int w = Math.Clamp((int)Math.Round(right * Width) - x0, 1, Width - x0), h = Math.Clamp((int)Math.Round(bottom * Height) - y0, 1, Height - y0);
        var part = new byte[w * h * 4];
        for (int y = 0; y < h; y++) Buffer.BlockCopy(Bgra, (y0 + y) * Stride + x0 * 4, part, y * w * 4, w * 4);
        return new PageBitmap(w, h, part);
    }

    /// <summary>Girado un cuarto de vuelta a la derecha.</summary>
    public PageBitmap TurnedRight()
    {
        var turned = new byte[Bgra.Length];
        Span<uint> to = MemoryMarshal.Cast<byte, uint>(turned.AsSpan());
        ReadOnlySpan<uint> from = MemoryMarshal.Cast<byte, uint>(Bgra.AsSpan());
        for (int y = 0; y < Height; y++)
            for (int x = 0, row = y * Width; x < Width; x++) to[x * Height + Height - 1 - y] = from[row + x];
        return new PageBitmap(Height, Width, turned);
    }
}

/// <summary>Una letra dibujada, con su caja en el espacio de usuario PDF (sin restar el origen de la caja visible).</summary>
public readonly record struct PdfiumChar(char Char, double Left, double Bottom, double Right, double Top, double FontSize)
{
    public double CenterX => (Left + Right) / 2;
    public double CenterY => (Bottom + Top) / 2;
}

/// <summary>Un objeto dibujado directamente en la página, en su orden: 1 texto, 2 trazo, 3 imagen, 4 degradado, 5 grupo.
/// Cajas y origen, en el espacio de usuario PDF.</summary>
/// <summary>Una imagen sacada del PDF. Con <c>Depth</c> mayor que 0 va dentro de un grupo y su caja no es la de la página.</summary>
public sealed record PdfiumImage(int Depth, double Left, double Bottom, double Right, double Top, PageBitmap? Pixels, byte[]? Jpeg)
{
    /// <summary>En la página se ve tal cual, sin girar ni voltear.</summary>
    public bool Upright { get; init; } = true;
    /// <summary>Solo se ve una parte.</summary>
    public bool Cut { get; init; }
}
/// <summary>Un dibujo de la página: un trazo o una imagen, con la matriz que lo coloca.</summary>
public sealed record VectorShape(string Matrix)
{
    /// <summary>La raya se ve gorda: puede tapar un texto entero.</summary>
    public bool Thick { get; init; }
    public string Path { get; init; } = "";
    public string? Fill { get; init; }
    public string? Stroke { get; init; }
    public double Width { get; init; }
    public double FillOpacity { get; init; } = 1;
    public double StrokeOpacity { get; init; } = 1;
    public bool EvenOdd { get; init; }
    public IReadOnlyList<float> Dashes { get; init; } = [];
    /// <summary>Los recortes que lleva, ya en las coordenadas de la página.</summary>
    public IReadOnlyList<string> Clips { get; init; } = [];
    public PdfiumImage? Image { get; init; }
    /// <summary>La caja de cada trazo suelto, en las coordenadas de la página.</summary>
    public IReadOnlyList<PdfContentBounds> Parts { get; init; } = [];
    internal (double Left, double Bottom, double Right, double Top)? Shade { get; init; }
}
public readonly record struct PdfiumObject(int Type, double Left, double Bottom, double Right, double Top, double OriginX, double OriginY)
{
    /// <summary>Lo que se ve de él si la página lo recorta (izquierda, abajo, derecha, arriba). Solo en imágenes, grupos y trazos.</summary>
    public (double Left, double Bottom, double Right, double Top)? Seen { get; init; }

    /// <summary>La parte visible, contada desde la esquina de la página, o <c>null</c> si no se ve nada.</summary>
    public KillerPdf.Engine.Documents.PdfContentBounds? Shown(PageGeometry g)
    {
        var (l, b, r, t) = Seen ?? (Left, Bottom, Right, Top);
        (l, b, r, t) = (Math.Max(0, l - g.CropLeft), Math.Max(0, b - g.CropBottom), Math.Min(g.Width, r - g.CropLeft), Math.Min(g.Height, t - g.CropBottom));
        return r < l || t < b ? null : new(l, b, r, t);
    }
}

/// <summary>Geometría de una página tal como la ve PDFium: caja visible y giro.</summary>
public readonly record struct PageGeometry(double CropLeft, double CropBottom, double CropRight, double CropTop, int Rotation)
{
    public double Width => CropRight - CropLeft;
    public double Height => CropTop - CropBottom;
    /// <summary>Ancho y alto en puntos tal como se ve la página (con el giro aplicado).</summary>
    /// <summary>La misma página, vista con más cuartos de vuelta a la derecha.</summary>
    public PageGeometry Turned(int quarters) => this with { Rotation = (Rotation + quarters) & 3 };

    public (double Width, double Height) Displayed => Rotation % 2 == 0 ? (Width, Height) : (Height, Width);

    /// <summary>Pasa un punto del espacio de usuario PDF a píxeles de pantalla con la escala dada (puntos → px).</summary>
    public (double X, double Y) ToDevice(double userX, double userY, double scale)
    {
        double x0 = (userX - CropLeft) * scale, y0 = (CropTop - userY) * scale;
        double w = Width * scale, h = Height * scale;
        return Rotation switch
        {
            1 => (h - y0, x0),
            2 => (w - x0, h - y0),
            3 => (y0, w - x0),
            _ => (x0, y0)
        };
    }

    /// <summary>Lo contrario de <see cref="ToDevice"/>.</summary>
    public (double X, double Y) ToUser(double deviceX, double deviceY, double scale)
    {
        double w = Width * scale, h = Height * scale;
        (double x0, double y0) = Rotation switch
        {
            1 => (deviceY, h - deviceX),
            2 => (w - deviceX, h - deviceY),
            3 => (w - deviceY, deviceX),
            _ => (deviceX, deviceY)
        };
        return (x0 / scale + CropLeft, CropTop - y0 / scale);
    }
}

/// <summary>Un documento abierto en PDFium a partir de bytes en memoria. Solo lee y pinta: las ediciones las hace
/// KillerPdf.Engine y se vuelve a abrir el resultado.</summary>
public sealed partial class PdfiumDocument : IDisposable
{
    private IntPtr _doc;
    private IntPtr _buffer;
    private readonly PageGeometry?[] _geometry;
    private readonly Dictionary<int, PageText> _texts = [];

    public int PageCount { get; }

    private PdfiumDocument(IntPtr doc, IntPtr buffer, int pages)
    {
        _doc = doc;
        _buffer = buffer;
        PageCount = pages;
        _geometry = new PageGeometry?[pages];
    }

    public static PdfiumDocument Open(ReadOnlySpan<byte> data, string? password = null)
    {
        Native.EnsureInit();
        IntPtr buffer = Marshal.AllocHGlobal(data.Length);
        unsafe { data.CopyTo(new Span<byte>((void*)buffer, data.Length)); }
        lock (Native.Lock)
        {
            IntPtr doc = Native.FPDF_LoadMemDocument64(buffer, (nuint)data.Length, password);
            if (doc == IntPtr.Zero)
            {
                uint error = Native.FPDF_GetLastError();
                Marshal.FreeHGlobal(buffer);
                throw error == 4
                    ? new UnauthorizedAccessException(T("El documento está protegido con contraseña."))
                    : new InvalidDataException(T($"está dañado o no es un PDF (error {error})."));
            }
            int pages = Native.FPDF_GetPageCount(doc);
            if (pages > 0) return new PdfiumDocument(doc, buffer, pages);
            Native.FPDF_CloseDocument(doc);
            Marshal.FreeHGlobal(buffer);
            throw new InvalidDataException(T("está dañado: no le queda ninguna página que se pueda leer."));
        }
    }

    /// <summary>Cuántos campos de firma tiene, firmados o no.</summary>
    public int SignatureFields { get { lock (Native.Lock) return _signatureFields ??= Math.Max(0, Native.FPDF_GetSignatureCount(Check())); } }
    private int? _signatureFields;

    /// <summary>Las medidas ya leídas por otro lado. Pedírselas a PDFium una a una le hace leer el dibujo entero de cada página, y con miles se nota. Solo valen las que casan con lo que mide él.</summary>
    public void Measure(IReadOnlyList<PageGeometry?> known)
    {
        Measured = true;
        if (known.Count != _geometry.Length) return;
        lock (Native.Lock)
        {
            IntPtr document = Check();
            for (int i = 0; i < known.Count; i++)
                if (_geometry[i] is null && known[i] is { } g && Native.FPDF_GetPageSizeByIndexF(document, i, out Native.SizeF size) != 0
                    && Math.Abs(size.Width - g.Displayed.Width) < 0.01 && Math.Abs(size.Height - g.Displayed.Height) < 0.01) _geometry[i] = g;
        }
    }

    public bool Measured { get; private set; }

    public PageGeometry GetGeometry(int index)
    {
        if (_geometry[index] is { } known) return known;
        lock (Native.Lock)
        {
            IntPtr page = Load(index);
            // Una página dañada no impide ver las demás: ocupa su sitio, en A4, con un aviso.
            if (page == IntPtr.Zero)
            {
                var blank = new PageGeometry(0, 0, 595, 842, 0);
                _geometry[index] = blank;
                return blank;
            }
            try
            {
                // La caja que PDFium pinta de verdad: el recorte sin salirse del papel, y heredado si la página no lo trae. Con otra, todo caería fuera de sitio.
                if (Native.FPDF_GetPageBoundingBox(page, out Native.RectF box) == 0) box = new Native.RectF { Right = 595, Top = 842 };
                var (l, r) = (Math.Min(box.Left, box.Right), Math.Max(box.Left, box.Right));
                var (b, t) = (Math.Min(box.Bottom, box.Top), Math.Max(box.Bottom, box.Top));
                // Una página que dice medir kilómetros: el papel más grande que admite un PDF son 200 pulgadas.
                if (!(Math.Abs(l) < 1e7 && Math.Abs(b) < 1e7 && r - l is > 0 and < 200_000 && t - b is > 0 and < 200_000)) (l, b, r, t) = (0, 0, 595, 842);
                var geometry = new PageGeometry(l, b, r, t, Native.FPDFPage_GetRotation(page) & 3);
                _geometry[index] = geometry;
                return geometry;
            }
            finally { Native.FPDF_ClosePage(page); }
        }
    }

    private IntPtr _form, _formInfo;
    private bool _formAsked;

    /// <summary>El entorno que PDFium necesita para pintar las casillas. Cero si el documento no tiene formulario.</summary>
    private IntPtr Form()
    {
        if (_formAsked) return _form;
        _formAsked = true;
        if (Native.FPDF_GetFormType(Check()) == 0) return _form;
        // FPDF_FORMFILLINFO: solo la versión. Las llamadas de vuelta van a cero porque aquí no se escribe con PDFium, solo se pinta.
        const int size = 1024;
        _formInfo = Marshal.AllocHGlobal(size);
        unsafe { new Span<byte>((void*)_formInfo, size).Clear(); }
        Marshal.WriteInt32(_formInfo, 1);
        _form = Native.FPDFDOC_InitFormFillEnvironment(_doc, _formInfo);
        if (_form != IntPtr.Zero) Native.FPDF_SetFormFieldHighlightAlpha(_form, 0);
        return _form;
    }

    private static PageBitmap DamagedPage(int width, int height, byte[] pixels, double scale)
    {
        using var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(width, height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul));
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
        using (var font = new SkiaSharp.SKFont(SkiaSharp.SKTypeface.Default, (float)(16 * scale)))
        using (var paint = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(0x8A, 0x8A, 0x8A), IsAntialias = true })
        {
            canvas.Clear(SkiaSharp.SKColors.White);
            canvas.DrawText(T("Esta página está dañada y no se puede mostrar."), width / 2f, height / 2f, SkiaSharp.SKTextAlign.Center, font, paint);
        }
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, pixels.Length);
        return new PageBitmap(width, height, pixels);
    }

    /// <summary>Tope de seguridad: una página enorme a mucho zoom no debe agotar la memoria. Para ver una parte a su medida, <see cref="RenderPart"/>.</summary>
    public const long MostPixels = 60_000_000;

    /// <summary>Lo que mide una página entera a esa escala, en píxeles.</summary>
    public static (int Width, int Height) SizeAt(PageGeometry geometry, double scale)
    {
        (double w, double h) = geometry.Displayed;
        return ((int)Math.Clamp(Math.Round(w * scale), 1, int.MaxValue / 8), (int)Math.Clamp(Math.Round(h * scale), 1, int.MaxValue / 8));
    }

    /// <summary>Pinta una página. <paramref name="scale"/> son píxeles por punto (1 = 72 ppp).</summary>
    /// <param name="turn">Cuartos de vuelta de más, a la derecha: la página se ve girada, pero el documento no cambia.</param>
    public PageBitmap Render(int index, double scale, bool annotations = true, int turn = 0)
    {
        (int width, int height) = SizeAt(GetGeometry(index).Turned(turn), scale);
        if ((long)width * height > MostPixels)
        {
            double shrink = Math.Sqrt(MostPixels / ((double)width * height));
            width = Math.Max(1, (int)(width * shrink));
            height = Math.Max(1, (int)(height * shrink));
            // Una página larguísima y muy estrecha: el lado corto se queda en 1 y el largo seguiría pasándose.
            (width, height) = ((int)Math.Min(width, MostPixels / height), (int)Math.Min(height, MostPixels / width));
        }
        return Paint(index, scale, width, height, 0, 0, width, height, annotations, turn);
    }

    /// <summary>Pinta solo un trozo de la página, con los mismos píxeles que tendría entera a esa escala. Es lo que deja ver un plano nítido a mucho zoom.</summary>
    public PageBitmap RenderPart(int index, double scale, int left, int top, int width, int height, bool annotations = true, int turn = 0)
    {
        (int all, int high) = SizeAt(GetGeometry(index).Turned(turn), scale);
        left = Math.Clamp(left, 0, all - 1);
        top = Math.Clamp(top, 0, high - 1);
        width = Math.Clamp(width, 1, all - left);
        height = Math.Clamp(height, 1, high - top);
        if ((long)width * height > MostPixels) throw new ArgumentOutOfRangeException(nameof(width));
        return Paint(index, scale, all, high, left, top, width, height, annotations, turn);
    }

    private PageBitmap Paint(int index, double scale, int all, int high, int left, int top, int width, int height, bool annotations, int turn)
    {
        byte[] pixels = new byte[width * height * 4];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            lock (Native.Lock)
            {
                IntPtr page = Load(index);
                if (page == IntPtr.Zero) return DamagedPage(width, height, pixels, scale);
                IntPtr bitmap = Native.FPDFBitmap_CreateEx(width, height, Native.BitmapBgra, handle.AddrOfPinnedObject(), width * 4);
                try
                {
                    Native.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                    int flags = Native.FlagLcdText | (annotations ? Native.FlagAnnotations : 0);
                    Native.FPDF_RenderPageBitmap(bitmap, page, -left, -top, all, high, turn & 3, flags);
                    // Las casillas de un formulario no van con las demás anotaciones: sin esto, uno relleno se ve en blanco.
                    if (annotations && Form() is var form && form != IntPtr.Zero) Native.FPDF_FFLDraw(form, bitmap, page, -left, -top, all, high, turn & 3, flags);
                }
                finally
                {
                    if (_form != IntPtr.Zero) Native.FORM_OnBeforeClosePage(page, _form);
                    Native.FPDFBitmap_Destroy(bitmap);
                    Native.FPDF_ClosePage(page);
                }
            }
        }
        finally { handle.Free(); }
        return new PageBitmap(width, height, pixels);
    }

    /// <summary>Las letras de una página tal como las dibuja PDFium, con su caja «holgada» (altura de la fuente, no del
    /// trazo), en el espacio de usuario PDF. Sin los espacios y saltos que PDFium inventa al leer.</summary>
    public IReadOnlyList<PdfiumChar> GetChars(int index)
    {
        lock (Native.Lock)
        {
            IntPtr page = Load(index);
            if (page == IntPtr.Zero) throw new InvalidDataException(T($"No se puede leer la página {index + 1}."));
            IntPtr text = Native.FPDFText_LoadPage(page);
            try
            {
                if (text == IntPtr.Zero) return [];
                int count = Native.FPDFText_CountChars(text);
                var chars = new List<PdfiumChar>(Math.Max(0, count));
                for (int i = 0; i < count; i++)
                {
                    if (Native.FPDFText_IsGenerated(text, i) == 1) continue;
                    uint code = Native.FPDFText_GetUnicode(text, i);
                    if (code is 0 or '\r' or '\n' or 0xFFFE or 0xFFFF) continue;
                    if (Native.FPDFText_GetLooseCharBox(text, i, out Native.RectF r) == 0) continue;
                    chars.Add(new PdfiumChar(code > 0xFFFF ? '\uFFFD' : (char)code,
                        Math.Min(r.Left, r.Right), Math.Min(r.Bottom, r.Top), Math.Max(r.Left, r.Right), Math.Max(r.Bottom, r.Top),
                        Native.FPDFText_GetFontSize(text, i)));
                }
                return chars;
            }
            finally
            {
                if (text != IntPtr.Zero) Native.FPDFText_ClosePage(text);
                Native.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Los permisos con los que se ha abierto (tabla 22 de la norma): todo a 1 si no hay cifrado o se abrió con la
    /// contraseña de permisos.</summary>
    public uint Permissions { get { lock (Native.Lock) return Native.FPDF_GetDocPermissions(Check()); } }

    /// <summary>Sin ningún límite: no está protegido, o se ha abierto con la contraseña de permisos. Son imprimir, modificar, copiar y comentar;
    /// y, salvo en los más antiguos, que no los tenían, también rellenar, montar páginas e imprimir en buena calidad.</summary>
    public bool AllAllowed
    {
        get
        {
            lock (Native.Lock)
            {
                uint all = Native.FPDF_GetSecurityHandlerRevision(Check()) == 2 ? 60u : 3388u;
                return (Native.FPDF_GetDocPermissions(Check()) & all) == all;
            }
        }
    }

    /// <summary>Trae todas las páginas de otro documento a la posición <paramref name="at"/>. Solo cambia lo que está en memoria: después, <see cref="SaveCopy"/>.</summary>
    public bool Import(PdfiumDocument other, int at)
    {
        lock (Native.Lock) return Native.FPDF_ImportPages(Check(), other.Check(), null, at) != 0;
    }

    /// <summary>Una copia reescrita entera por PDFium: arregla defectos de estructura (claves repetidas, índices rotos).
    /// <paramref name="removeSecurity"/> la deja sin contraseña.</summary>
    public byte[] SaveCopy(bool removeSecurity = false)
    {
        lock (Native.Lock)
        {
            using var output = new MemoryStream();
            Native.WriteBlock write = (_, data, size) =>
            {
                var block = new byte[size];
                Marshal.Copy(data, block, 0, (int)size);
                output.Write(block);
                return 1;
            };
            var writer = new Native.FileWrite { Version = 1, Write = Marshal.GetFunctionPointerForDelegate(write) };
            int ok = Native.FPDF_SaveAsCopy(Check(), ref writer, removeSecurity ? 3u : 2u);
            GC.KeepAlive(write);
            return ok != 0 ? output.ToArray() : throw new InvalidDataException(T("PDFium no pudo reescribir el documento."));
        }
    }

    /// <summary>Una imagen de la página, por su puesto entre las imágenes y grupos (<c>PageObject.Order</c>).</summary>
    public PdfiumImage? GetImage(int index, int order)
    {
        lock (Native.Lock)
        {
            IntPtr page = Load(index);
            if (page == IntPtr.Zero) return null;
            try
            {
                for (int i = 0, seen = -1, n = Native.FPDFPage_CountObjects(page); i < n; i++)
                {
                    IntPtr o = Native.FPDFPage_GetObject(page, i);
                    int type = Native.FPDFPageObj_GetType(o);
                    if (type is 3 or 5 && ++seen == order) return type == 3 ? ReadImage(page, o) : null;
                }
                return null;
            }
            finally { Native.FPDF_ClosePage(page); }
        }
    }

    /// <summary>Las imágenes de la página tal como vienen: el JPEG original si lo es, o sus puntos (con transparencia si la tiene).</summary>
    /// <param name="wanted">Si se da, solo se leen las que diga (se le enseñan sin sus puntos); las demás salen vacías. Las de dentro de un grupo, no salen. De un
    /// JPEG basta su fichero: descomprimirlo para nada era media conversión a Word.</param>
    public IReadOnlyList<PdfiumImage> GetImages(int index, Func<PdfiumImage, bool>? wanted = null)
    {
        var found = new List<PdfiumImage>();
        long room = ImageRoom;
        lock (Native.Lock)
        {
            IntPtr page = Load(index);
            if (page == IntPtr.Zero) return found;
            try
            {
                for (int i = 0, n = Native.FPDFPage_CountObjects(page); i < n; i++) Visit(Native.FPDFPage_GetObject(page, i), 0);
                void Visit(IntPtr o, int depth)
                {
                    int type = Native.FPDFPageObj_GetType(o);
                    if (type == 5 && depth < 8) { if (wanted is null) for (uint i = 0, n = (uint)Math.Max(0, Native.FPDFFormObj_CountObjects(o)); i < n; i++) Visit(Native.FPDFFormObj_GetObject(o, i), depth + 1); return; }
                    if (type == 3 && wanted is not null && Clipped(o, Outline(o, depth)) is var outline && !wanted(outline)) { found.Add(outline); return; }
                    // Miles de imágenes, o la misma repetida, agotarían la memoria: por encima de esto ya no se leen.
                    if (type == 3 && room <= 0) { ImagesLeftOut++; return; }
                    if (type == 3 && ReadImage(page, o, depth, whole: wanted is null) is { } image)
                    {
                        room -= Weight(image);
                        found.Add(depth == 0 ? Clipped(o, image) : image);
                    }
                }
            }
            finally { Native.FPDF_ClosePage(page); }
        }
        return found;
    }

    /// <summary>Las que no se han leído, por no caber todas en la memoria: quien las saque o las convierta tiene que decirlo.</summary>
    public int ImagesLeftOut { get; private set; }

    // Lo que pueden ocupar en memoria todas las imágenes de una página.
    private const long ImageRoom = 1_000_000_000;
    private static long Weight(PdfiumImage image) => 1000 + (image.Pixels?.Bgra.LongLength ?? 0) + (image.Jpeg?.LongLength ?? 0);

    /// <summary>Lo que se ve de la imagen: muchas webs la recortan, y su caja entera taparía lo de al lado.</summary>
    private PdfiumImage Clipped(IntPtr o, PdfiumImage image)
    {
        var (l, b, r, t) = Clip(o, image.Left, image.Bottom, image.Right, image.Top);
        double all = (image.Right - image.Left) * (image.Top - image.Bottom), left = Math.Max(0, r - l) * Math.Max(0, t - b);
        return left > all * 0.98 ? image : image with { Left = l, Bottom = b, Right = Math.Max(l, r), Top = Math.Max(b, t), Cut = true };
    }

    // Lo que se mira de los recortes en cada página, entre todos sus objetos. Se renueva al empezar con otra.
    private const int ClipRoom = 3_000_000;
    private int _clipRoom;

    private IntPtr Load(int index)
    {
        _clipRoom = ClipRoom;
        return Native.FPDF_LoadPage(Check(), index);
    }

    /// <summary>La caja de un objeto, recortada por lo que lo recorta en la página. Si no queda nada, sale del revés.</summary>
    private (double Left, double Bottom, double Right, double Top) Clip(IntPtr o, double l, double b, double r, double t)
    {
        IntPtr clip = Native.FPDFPageObj_GetClipPath(o);
        for (int c = 0, n = clip == IntPtr.Zero ? 0 : Native.FPDFClipPath_CountPaths(clip); c < n; c++)
        {
            double cl = double.MaxValue, cb = double.MaxValue, cr = double.MinValue, ct = double.MinValue;
            // Un recorte de miles de trazos se repetiría por cada objeto: con los primeros no se sabría, así que se deja sin recortar.
            int k = Native.FPDFClipPath_CountPathSegments(clip, c);
            if (k > 20_000 || (_clipRoom -= k + 4) < 0) continue;
            for (int i = 0; i < k; i++)
                if (Native.FPDFPathSegment_GetPoint(Native.FPDFClipPath_GetPathSegment(clip, c, i), out float x, out float y) != 0) (cl, cb, cr, ct) = (Math.Min(cl, x), Math.Min(cb, y), Math.Max(cr, x), Math.Max(ct, y));
            if (cr > double.MinValue) (l, b, r, t) = (Math.Max(l, cl), Math.Max(b, cb), Math.Min(r, cr), Math.Min(t, ct));
        }
        return (l, b, r, t);
    }

    /// <summary>Una imagen sin sus puntos: dónde está y cómo.</summary>
    private static PdfiumImage Outline(IntPtr o, int depth)
    {
        if (Native.FPDFPageObj_GetBounds(o, out float l, out float b, out float r, out float t) == 0) (l, b, r, t) = (0, 0, 0, 0);
        return new PdfiumImage(depth, l, b, r, t, null, null)
            { Upright = Native.FPDFPageObj_GetMatrix(o, out Native.MatrixF m) == 0 || m.A > 0 && m.D > 0 && Math.Abs(m.B) + Math.Abs(m.C) < 0.02 * (m.A + m.D) };
    }

    private unsafe PdfiumImage? ReadImage(IntPtr page, IntPtr o, int depth = 0, bool whole = true)
    {
        // La pintada lleva la transparencia, pero sale al tamaño de la página: si no tiene, vale más la suya.
        IntPtr shown = Native.FPDFImageObj_GetRenderedBitmap(_doc, page, o);
        bool clear = shown != IntPtr.Zero && Transparent(shown);
        byte[]? jpeg = null;
        if (!clear && Native.FPDFImageObj_GetImageFilterCount(o) == 1 && Filter(o) == "DCTDecode")
        {
            uint size = Native.FPDFImageObj_GetImageDataRaw(o, IntPtr.Zero, 0);
            IntPtr buffer = Marshal.AllocHGlobal((int)Math.Max(1, size));
            try { if (Native.FPDFImageObj_GetImageDataRaw(o, buffer, size) == size && size > 0) { jpeg = new byte[size]; Marshal.Copy(buffer, jpeg, 0, (int)size); } }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        PageBitmap? best = null;
        if (whole || jpeg is null)
        {
            IntPtr plain = clear ? IntPtr.Zero : Native.FPDFImageObj_GetBitmap(o);
            best = plain == IntPtr.Zero ? null : Pixels(plain);
            if (best is null && shown != IntPtr.Zero) (best, shown) = (Pixels(shown), IntPtr.Zero);
        }
        if (shown != IntPtr.Zero) Native.FPDFBitmap_Destroy(shown);
        return best is null && jpeg is null ? null : Outline(o, depth) with { Pixels = best, Jpeg = jpeg };

        static bool Transparent(IntPtr bitmap)
        {
            int w = Native.FPDFBitmap_GetWidth(bitmap), h = Native.FPDFBitmap_GetHeight(bitmap), stride = Native.FPDFBitmap_GetStride(bitmap);
            if (Native.FPDFBitmap_GetFormat(bitmap) != 4 || w <= 0 || h <= 0 || (long)w * h > 60_000_000) return false;
            byte* data = (byte*)Native.FPDFBitmap_GetBuffer(bitmap);
            for (int y = 0; y < h; y++)
                for (byte* at = data + (long)y * stride + 3, end = at + 4L * w; at < end; at += 4) if (*at < 250) return true;
            return false;
        }
        static string Filter(IntPtr o)
        {
            IntPtr name = Marshal.AllocHGlobal(64);
            try { return Native.FPDFImageObj_GetImageFilter(o, 0, name, 64) is > 0 and <= 64 ? Marshal.PtrToStringAnsi(name) ?? "" : ""; }
            finally { Marshal.FreeHGlobal(name); }
        }
        static PageBitmap? Pixels(IntPtr bitmap)
        {
            try
            {
                int w = Native.FPDFBitmap_GetWidth(bitmap), h = Native.FPDFBitmap_GetHeight(bitmap), stride = Native.FPDFBitmap_GetStride(bitmap), format = Native.FPDFBitmap_GetFormat(bitmap);
                if (w <= 0 || h <= 0 || (long)w * h > 60_000_000) return null;
                int from = format switch { 1 => 1, 2 => 3, 3 or 4 => 4, _ => 0 };
                if (from == 0) return null;
                byte[] pixels = new byte[w * h * 4];
                byte* data = (byte*)Native.FPDFBitmap_GetBuffer(bitmap);
                fixed (byte* made = pixels)
                    for (int y = 0; y < h; y++)
                    {
                        byte* row = data + (long)y * stride, to = made + (long)y * w * 4;
                        if (format == 4) { Buffer.MemoryCopy(row, to, w * 4L, w * 4L); continue; }
                        for (int x = 0; x < w; x++, row += from, to += 4)
                            (to[0], to[1], to[2], to[3]) = from == 1 ? (row[0], row[0], row[0], (byte)255) : (row[0], row[1], row[2], (byte)255);
                    }
                return new PageBitmap(w, h, pixels);
            }
            finally { Native.FPDFBitmap_Destroy(bitmap); }
        }
    }

    /// <summary>Lo dibujado en la página que no es texto, en su orden: trazos e imágenes, con su recorte. Los degradados van como imagen.</summary>
    public IReadOnlyList<VectorShape> GetShapes(int index, bool images = true, Action? other = null)
    {
        var shapes = new List<VectorShape>();
        long room = ImageRoom, clipRoom = 4_000_000;
        // El mismo recorte se repite en cada objeto: se recorre y se guarda una vez. PDFium lo comparte entre ellos, y se conoce por dónde está su primer punto.
        var known = new Dictionary<(IntPtr First, int Count, (double, double, double, double, double, double) Outer), string>();
        bool shaded = false;
        lock (Native.Lock)
        {
            IntPtr page = Load(index);
            if (page == IntPtr.Zero) return shapes;
            try
            {
                for (int i = 0, n = Native.FPDFPage_CountObjects(page); i < n && shapes.Count < 60_000; i++) Visit(Native.FPDFPage_GetObject(page, i), (1, 0, 0, 1, 0, 0), [], 0);
                if (shaded) Shade(page);
            }
            finally { Native.FPDF_ClosePage(page); }

            void Visit(IntPtr o, (double A, double B, double C, double D, double E, double F) outer, IReadOnlyList<string> clips, int depth)
            {
                int type = Native.FPDFPageObj_GetType(o);
                if (type == 1 || o == IntPtr.Zero || depth > 8) return;
                var own = new List<string>(clips);
                if (images && Native.FPDFPageObj_GetClipPath(o) is var clip && clip != IntPtr.Zero)
                    for (int c = 0, n = Native.FPDFClipPath_CountPaths(clip); c < n && c < 6; c++)
                    {
                        int at = c, segments = Native.FPDFClipPath_CountPathSegments(clip, c);
                        if (segments <= 0) continue;
                        var key = (Native.FPDFClipPath_GetPathSegment(clip, at, 0), segments, outer);
                        if (!known.TryGetValue(key, out string? d))
                        {
                            // Un recorte distinto de miles de trazos en cada objeto no acabaría. Sin él, se vería lo que no se ve: esa pieza se deja fuera y se cuenta.
                            if (segments > 20_000 || (clipRoom -= segments + 4) < 0) { ImagesLeftOut++; return; }
                            known[key] = d = Trace(segments, k => Native.FPDFClipPath_GetPathSegment(clip, at, k), outer);
                        }
                        if (d.Length == 0) continue;
                        if (!own.Contains(d)) own.Add(d);
                    }
                Native.FPDFPageObj_GetMatrix(o, out Native.MatrixF m);
                var all = Times((m.A, m.B, m.C, m.D, m.E, m.F), outer);
                if (type == 5) { for (uint i = 0, n = (uint)Math.Max(0, Native.FPDFFormObj_CountObjects(o)); i < n; i++) Visit(Native.FPDFFormObj_GetObject(o, i), all, own, depth + 1); return; }
                string matrix = string.Join(' ', new[] { all.A, all.B, all.C, all.D, all.E, all.F }.Select(v => Math.Round(v, 5).ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture)));
                if (!images && type != 2) { other?.Invoke(); return; }
                if (type == 3) { if (room <= 0) ImagesLeftOut++; else if (ReadImage(page, o) is { } image) { room -= Weight(image); shapes.Add(new VectorShape(matrix) { Image = image, Clips = own }); } return; }
                if (type == 4)
                {
                    if (Native.FPDFPageObj_GetBounds(o, out float l, out float b, out float r, out float t) == 0 || depth > 0) return;
                    shaded = true;
                    shapes.Add(new VectorShape("") { Clips = own, Shade = (l, b, r, t) });
                    return;
                }
                if (type != 2) return;
                string path = Trace(Native.FPDFPath_CountSegments(o), i => Native.FPDFPath_GetPathSegment(o, i), null);
                if (path.Length == 0 || Native.FPDFPath_GetDrawMode(o, out int fill, out int stroke) == 0 || fill == 0 && stroke == 0) return;
                Native.FPDFPageObj_GetFillColor(o, out uint fr, out uint fg, out uint fb, out uint fa);
                Native.FPDFPageObj_GetStrokeColor(o, out uint sr, out uint sg, out uint sb, out uint sa);
                Native.FPDFPageObj_GetStrokeWidth(o, out float width);
                int count = Math.Clamp(Native.FPDFPageObj_GetDashCount(o), 0, 16);
                var dashes = new float[count];
                if (count > 0) Native.FPDFPageObj_GetDashArray(o, dashes, (nuint)count);
                shapes.Add(new VectorShape(matrix)
                {
                    Path = path, Clips = own, Parts = Parts(o, all), Thick = width * Math.Max(1, Math.Max(Math.Abs(all.A) + Math.Abs(all.B), Math.Abs(all.C) + Math.Abs(all.D))) > 1.6, EvenOdd = fill == 1, Width = width, Dashes = dashes, FillOpacity = fa / 255.0, StrokeOpacity = sa / 255.0,
                    Fill = fill == 0 ? null : $"#{fr:X2}{fg:X2}{fb:X2}", Stroke = stroke == 0 ? null : $"#{sr:X2}{sg:X2}{sb:X2}"
                });
            }

            // Los degradados se recortan de la página pintada sin su texto.
            void Shade(IntPtr page)
            {
                for (int i = Native.FPDFPage_CountObjects(page) - 1; i >= 0; i--)
                    if (Native.FPDFPage_GetObject(page, i) is var o && Native.FPDFPageObj_GetType(o) == 1 && Native.FPDFPage_RemoveObject(page, o) != 0) Native.FPDFPageObj_Destroy(o);
                PageGeometry g = GetGeometry(index);
                if (g.Rotation != 0) { shapes.RemoveAll(s => s.Shade is not null); return; }
                double scale = Math.Min(2, 3000 / Math.Max(g.Width, g.Height));
                int w = Math.Max(1, (int)(g.Width * scale)), h = Math.Max(1, (int)(g.Height * scale));
                byte[] pixels = new byte[w * h * 4];
                var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                IntPtr bitmap = Native.FPDFBitmap_CreateEx(w, h, Native.BitmapBgra, handle.AddrOfPinnedObject(), w * 4);
                try { Native.FPDFBitmap_FillRect(bitmap, 0, 0, w, h, 0xFFFFFFFF); Native.FPDF_RenderPageBitmap(bitmap, page, 0, 0, w, h, 0, 0); }
                finally { Native.FPDFBitmap_Destroy(bitmap); handle.Free(); }
                var picture = new PageBitmap(w, h, pixels);
                var cut = new Dictionary<(double, double, double, double), PageBitmap>();
                for (int i = shapes.Count - 1; i >= 0; i--)
                {
                    if (shapes[i].Shade is not { } b) continue;
                    double l = Math.Max(b.Left, g.CropLeft), r = Math.Min(b.Right, g.CropLeft + g.Width), low = Math.Max(b.Bottom, g.CropBottom), t = Math.Min(b.Top, g.CropBottom + g.Height);
                    if (r - l < 0.5 || t - low < 0.5) { shapes.RemoveAt(i); continue; }
                    if (!cut.TryGetValue((l, low, r, t), out PageBitmap? part))
                    {
                        if ((room -= (long)((r - l) * scale + 1) * (long)((t - low) * scale + 1) * 4) < 0) { ImagesLeftOut++; shapes.RemoveAt(i); continue; }
                        cut[(l, low, r, t)] = part = picture.Crop((l - g.CropLeft) / g.Width, 1 - (t - g.CropBottom) / g.Height, (r - g.CropLeft) / g.Width, 1 - (low - g.CropBottom) / g.Height);
                    }
                    shapes[i] = new VectorShape(FormattableString.Invariant($"{r - l:0.###} 0 0 {t - low:0.###} {l:0.###} {low:0.###}")) { Clips = shapes[i].Clips, Image = new PdfiumImage(0, l, low, r, t, part, null) };
                }
            }
        }
        return shapes;

        // Cada trazo suelto por separado: hay programas que dibujan todas las rayas de una tabla de una vez.
        static List<PdfContentBounds> Parts(IntPtr o, (double A, double B, double C, double D, double E, double F) m)
        {
            var parts = new List<PdfContentBounds>();
            double l = double.MaxValue, b = double.MaxValue, r = double.MinValue, t = double.MinValue;
            for (int i = 0, n = Native.FPDFPath_CountSegments(o); i < n && parts.Count < 5000; i++)
            {
                IntPtr s = Native.FPDFPath_GetPathSegment(o, i);
                if (s == IntPtr.Zero || Native.FPDFPathSegment_GetPoint(s, out float px, out float py) == 0) continue;
                if (Native.FPDFPathSegment_GetType(s) == 2) { if (r > double.MinValue) parts.Add(new(l, b, r, t)); (l, b, r, t) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue); }
                double x = px * m.A + py * m.C + m.E, y = px * m.B + py * m.D + m.F;
                (l, b, r, t) = (Math.Min(l, x), Math.Min(b, y), Math.Max(r, x), Math.Max(t, y));
            }
            if (r > double.MinValue) parts.Add(new(l, b, r, t));
            return parts;
        }
        static (double A, double B, double C, double D, double E, double F) Times((double A, double B, double C, double D, double E, double F) m, (double A, double B, double C, double D, double E, double F) n) =>
            (m.A * n.A + m.B * n.C, m.A * n.B + m.B * n.D, m.C * n.A + m.D * n.C, m.C * n.B + m.D * n.D, m.E * n.A + m.F * n.C + n.E, m.E * n.B + m.F * n.D + n.F);
        static string Trace(int count, Func<int, IntPtr> segment, (double A, double B, double C, double D, double E, double F)? by)
        {
            var d = new System.Text.StringBuilder();
            for (int i = 0, curve = 0; i < count; i++)
            {
                IntPtr s = segment(i);
                if (s == IntPtr.Zero || Native.FPDFPathSegment_GetPoint(s, out float px, out float py) == 0) continue;
                (double x, double y) = by is { } m ? (px * m.A + py * m.C + m.E, px * m.B + py * m.D + m.F) : (px, py);
                int type = Native.FPDFPathSegment_GetType(s);
                d.Append(type switch { 2 => "M", 0 => "L", 1 => curve % 3 == 0 ? "C" : " ", _ => "L" });
                curve = type == 1 ? curve + 1 : 0;
                d.Append(FormattableString.Invariant($"{x:0.###} {y:0.###}"));
                if (Native.FPDFPathSegment_GetClose(s) != 0) { d.Append('Z'); curve = 0; }
            }
            return d.ToString();
        }
    }

    /// <summary>El color de cada letra, dónde está su centro y a qué altura se apoya, de una vez para toda la página.</summary>
    public IReadOnlyList<(double X, double Y, string Color, double Baseline)> GetTextColors(int index)
    {
        var colors = new List<(double, double, string, double)>();
        lock (Native.Lock)
        {
            IntPtr page = Load(index);
            if (page == IntPtr.Zero) return colors;
            IntPtr text = Native.FPDFText_LoadPage(page);
            try
            {
                int count = text == IntPtr.Zero ? 0 : Native.FPDFText_CountChars(text);
                for (int i = 0; i < count; i++)
                    if (Native.FPDFText_IsGenerated(text, i) != 1 && Native.FPDFText_GetLooseCharBox(text, i, out Native.RectF r) != 0
                        && Native.FPDFText_GetFillColor(text, i, out uint red, out uint green, out uint blue, out _) != 0)
                        colors.Add(((r.Left + r.Right) / 2, (r.Bottom + r.Top) / 2, $"{red:X2}{green:X2}{blue:X2}", Native.FPDFText_GetCharOrigin(text, i, out _, out double foot) != 0 ? foot : r.Bottom));
                return colors;
            }
            finally
            {
                if (text != IntPtr.Zero) Native.FPDFText_ClosePage(text);
                Native.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Las imágenes de la página, también las que van dentro de un grupo: su tamaño en píxeles y a cuántos ppp salen.</summary>
    public IReadOnlyList<(int Width, int Height, double Dpi)> GetImageSizes(int index)
    {
        var found = new List<(int, int, double)>();
        lock (Native.Lock)
        {
            IntPtr page = Load(index);
            if (page == IntPtr.Zero) return found;
            try
            {
                for (int i = 0, n = Native.FPDFPage_CountObjects(page); i < n; i++) Visit(Native.FPDFPage_GetObject(page, i), 1, 0);
            }
            finally { Native.FPDF_ClosePage(page); }
        }
        return found;

        void Visit(IntPtr obj, double scale, int depth)
        {
            if (obj == IntPtr.Zero || depth > 8) return;
            int type = Native.FPDFPageObj_GetType(obj);
            if (type is not (3 or 5) || Native.FPDFPageObj_GetMatrix(obj, out Native.MatrixF m) == 0) return;
            double wide = Math.Sqrt(m.A * m.A + m.B * m.B) * scale;
            if (type == 3)
            {
                if (Native.FPDFImageObj_GetImagePixelSize(obj, out uint w, out uint h) != 0 && w > 0 && h > 0)
                    found.Add(((int)w, (int)h, wide > 0.01 ? w / wide * 72 : 0));
                return;
            }
            for (int i = 0, n = Native.FPDFFormObj_CountObjects(obj); i < n; i++) Visit(Native.FPDFFormObj_GetObject(obj, (uint)i), wide, depth + 1);
        }
    }

    /// <summary>El texto de la página, solo si ya se ha leído (no espera a PDFium).</summary>
    public PageText? TextIfLoaded(int index)
    {
        lock (_texts) return _texts.GetValueOrDefault(index);
    }

    /// <summary>Suelta el texto guardado de una página que no se va a volver a mirar.</summary>
    public void ForgetText(int index) { lock (_texts) _texts.Remove(index); }

    /// <summary>Todo el texto de una página, letra a letra, para seleccionar, copiar y buscar.</summary>
    public PageText GetText(int index)
    {
        lock (Native.Lock)
        {
            if (TextIfLoaded(index) is { } known) return known;
            IntPtr page = Load(index);
            if (page == IntPtr.Zero) return PageText.Empty;
            IntPtr text = Native.FPDFText_LoadPage(page);
            var letters = new List<PageLetter>();
            try
            {
                // Ninguna página de verdad pasa de unas decenas de miles.
                int count = text == IntPtr.Zero ? 0 : Math.Min(2_000_000, Native.FPDFText_CountChars(text));
                for (int i = 0; i < count; i++)
                {
                    uint code = Native.FPDFText_GetUnicode(text, i);
                    if (code is 0 or 0xFFFE or 0xFFFF) continue;
                    if (code == 2) code = '-'; // el guion de final de línea
                    Native.FPDFText_GetLooseCharBox(text, i, out Native.RectF r);
                    letters.Add(new PageLetter(char.ConvertFromUtf32((int)(code is >= 0xD800 and <= 0xDFFF or > 0x10FFFF ? 0xFFFD : code)),
                        Math.Min(r.Left, r.Right), Math.Min(r.Bottom, r.Top), Math.Max(r.Left, r.Right), Math.Max(r.Bottom, r.Top)));
                }
            }
            finally
            {
                if (text != IntPtr.Zero) Native.FPDFText_ClosePage(text);
                Native.FPDF_ClosePage(page);
            }
            var result = new PageText(letters);
            lock (_texts) _texts[index] = result;
            return result;
        }
    }

    /// <summary>El color de la primera letra que cae en una zona (espacio de usuario PDF), como #RRGGBB.</summary>
    public string? GetTextColor(int index, double left, double bottom, double right, double top)
    {
        lock (Native.Lock)
        {
            IntPtr page = Load(index);
            if (page == IntPtr.Zero) return null;
            IntPtr text = Native.FPDFText_LoadPage(page);
            try
            {
                int count = text == IntPtr.Zero ? 0 : Native.FPDFText_CountChars(text);
                for (int i = 0; i < count; i++)
                {
                    if (Native.FPDFText_IsGenerated(text, i) == 1 || Native.FPDFText_GetLooseCharBox(text, i, out Native.RectF r) == 0) continue;
                    double x = (r.Left + r.Right) / 2, y = (r.Bottom + r.Top) / 2;
                    if (x < left || x > right || y < bottom || y > top) continue;
                    if (Native.FPDFText_GetFillColor(text, i, out uint red, out uint green, out uint blue, out _) == 0) return null;
                    return $"#{red:X2}{green:X2}{blue:X2}";
                }
                return null;
            }
            finally
            {
                if (text != IntPtr.Zero) Native.FPDFText_ClosePage(text);
                Native.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Los objetos de primer nivel de una página, en el orden en que se dibujan.</summary>
    public IReadOnlyList<PdfiumObject> GetObjects(int index)
    {
        lock (Native.Lock)
        {
            IntPtr page = Load(index);
            if (page == IntPtr.Zero) throw new InvalidDataException(T($"No se puede leer la página {index + 1}."));
            try
            {
                int count = Native.FPDFPage_CountObjects(page);
                var objects = new List<PdfiumObject>(Math.Max(0, count));
                for (int i = 0; i < count; i++)
                {
                    IntPtr o = Native.FPDFPage_GetObject(page, i);
                    int type = Native.FPDFPageObj_GetType(o);
                    if (Native.FPDFPageObj_GetBounds(o, out float l, out float b, out float r, out float t) == 0) (l, b, r, t) = (0, 0, 0, 0);
                    Native.MatrixF m = default;
                    if (type is 1 or 3 or 5) Native.FPDFPageObj_GetMatrix(o, out m);
                    objects.Add(new PdfiumObject(type, l, b, r, t, m.E, m.F) { Seen = type is 3 or 5 ? Clip(o, l, b, r, t) : null });
                }
                return objects;
            }
            finally { Native.FPDF_ClosePage(page); }
        }
    }

    /// <summary>Las líneas rectas dibujadas en la página, también dentro de los bloques. De una curva, solo sus extremos. Para engancharse a ellas al medir.</summary>
    public IReadOnlyList<(double X0, double Y0, double X1, double Y1)> GetLines(int index, int most = 400_000)
    {
        var lines = new List<(double, double, double, double)>();
        lock (Native.Lock)
        {
            IntPtr page = Load(index);
            if (page == IntPtr.Zero) return lines;
            try { for (int i = 0, n = Native.FPDFPage_CountObjects(page); i < n && lines.Count < most; i++) Visit(Native.FPDFPage_GetObject(page, i), (1, 0, 0, 1, 0, 0), 0); }
            finally { Native.FPDF_ClosePage(page); }
        }
        return lines;

        void Visit(IntPtr o, (double A, double B, double C, double D, double E, double F) by, int depth)
        {
            if (o == IntPtr.Zero || depth > 8 || Native.FPDFPageObj_GetType(o) is var type && type is not (2 or 5)) return;
            Native.FPDFPageObj_GetMatrix(o, out Native.MatrixF n);
            var m = (A: n.A * by.A + n.B * by.C, B: n.A * by.B + n.B * by.D, C: n.C * by.A + n.D * by.C, D: n.C * by.B + n.D * by.D, E: n.E * by.A + n.F * by.C + by.E, F: n.E * by.B + n.F * by.D + by.F);
            if (type == 5) { for (uint i = 0, k = (uint)Math.Max(0, Native.FPDFFormObj_CountObjects(o)); i < k && lines.Count < most; i++) Visit(Native.FPDFFormObj_GetObject(o, i), m, depth + 1); return; }
            (double X, double Y) start = default, last = default;
            for (int i = 0, k = Native.FPDFPath_CountSegments(o), curve = 0; i < k && lines.Count < most; i++)
            {
                IntPtr s = Native.FPDFPath_GetPathSegment(o, i);
                if (s == IntPtr.Zero || Native.FPDFPathSegment_GetPoint(s, out float px, out float py) == 0) continue;
                (double X, double Y) at = (px * m.A + py * m.C + m.E, px * m.B + py * m.D + m.F);
                int kind = Native.FPDFPathSegment_GetType(s);
                // Una curva son tres puntos, y solo el último está en ella.
                if (kind == 1 && ++curve % 3 != 0) continue;
                if (kind != 1) curve = 0;
                if (kind == 2) start = at;
                else if (kind == 1) lines.Add((at.X, at.Y, at.X, at.Y));
                else lines.Add((last.X, last.Y, at.X, at.Y));
                last = at;
                if (Native.FPDFPathSegment_GetClose(s) != 0 && (Math.Abs(last.X - start.X) > 1e-6 || Math.Abs(last.Y - start.Y) > 1e-6)) { lines.Add((last.X, last.Y, start.X, start.Y)); last = start; }
            }
        }
    }

    /// <summary>Los trazos de la página, en su orden y con sus colores: rectángulos, líneas y rellenos.</summary>
    /// <param name="unseen">Si se da, se llena con los que parecen no verse: del mismo color que lo que tienen debajo.</param>
    public IReadOnlyList<(PdfiumObject Object, string? Fill, string? Stroke, double Width)> GetPaths(int index, Unseen? unseen = null)
    {
        Undercoat? under = unseen is null ? null : new Undercoat();
        lock (Native.Lock)
        {
            IntPtr page = Load(index);
            if (page == IntPtr.Zero) throw new InvalidDataException(T($"No se puede leer la página {index + 1}."));
            try
            {
                var paths = new List<(PdfiumObject, string?, string?, double)>();
                for (int i = 0, n = Native.FPDFPage_CountObjects(page); i < n; i++)
                {
                    IntPtr o = Native.FPDFPage_GetObject(page, i);
                    int type = Native.FPDFPageObj_GetType(o);
                    if (type != 2 && under is null) continue;
                    if (Native.FPDFPageObj_GetBounds(o, out float l, out float b, out float r, out float t) == 0) (l, b, r, t) = (0, 0, 0, 0);
                    if (type != 2) { var other = Clip(o, l, b, r, t); under!.Add(other, null); unseen!.Others.Add(other); continue; }
                    if (Native.FPDFPath_GetDrawMode(o, out int fill, out int stroke) == 0) (fill, stroke) = (0, 0);
                    Native.FPDFPageObj_GetFillColor(o, out uint fr, out uint fg, out uint fb, out uint fa);
                    Native.FPDFPageObj_GetStrokeColor(o, out uint sr, out uint sg, out uint sb, out _);
                    Native.FPDFPageObj_GetStrokeWidth(o, out float width);
                    var seen = Clip(o, l, b, r, t);
                    if (under is not null && (fill != 0 || stroke != 0))
                    {
                        uint? color = stroke == 0 && fa == 255 ? fr << 16 | fg << 8 | fb : null;
                        if (color is { } same && under.Matches(seen, same)) unseen!.Paths.Add(paths.Count);
                        else { under.Add(seen, color is not null && Native.FPDFPath_CountSegments(o) is >= 4 and <= 5 ? color : null); unseen!.Others.Add(seen); }
                    }
                    paths.Add((new PdfiumObject(2, l, b, r, t, 0, 0) { Seen = seen }, fill == 0 ? null : $"#{fr:X2}{fg:X2}{fb:X2}", stroke == 0 ? null : $"#{sr:X2}{sg:X2}{sb:X2}", width));
                }
                return paths;
            }
            finally { Native.FPDF_ClosePage(page); }
        }
    }

    /// <summary>Los trazos que parecen no verse, por su puesto, y la zona de todo lo demás.</summary>
    public sealed class Unseen
    {
        public HashSet<int> Paths { get; } = [];
        public List<(double Left, double Bottom, double Right, double Top)> Others { get; } = [];
    }

    /// <summary>Lo ya dibujado en la página, para saber sobre qué cae lo siguiente.</summary>
    private sealed class Undercoat
    {
        private readonly List<((double Left, double Bottom, double Right, double Top) Box, uint? Color)> _drawn = [];
        private int _room = 4_000_000;

        /// <param name="color">El de un rectángulo relleno y sin borde; de lo demás, nada.</param>
        public void Add((double Left, double Bottom, double Right, double Top) box, uint? color) => _drawn.Add((box, color));

        /// <summary>Todo lo que hay debajo de esa zona es de ese color: el papel, o un relleno que la cubre entera.</summary>
        public bool Matches((double Left, double Bottom, double Right, double Top) box, uint color)
        {
            // Dos líneas de texto seguidas se rozan: solo cuenta lo que entra más de un punto, o la mitad si el trazo es más fino.
            double w = Math.Min(1, (box.Right - box.Left) / 2), h = Math.Min(1, (box.Top - box.Bottom) / 2);
            for (int i = _drawn.Count - 1; i >= 0; i--)
            {
                if (--_room < 0) return false;
                var (d, paint) = _drawn[i];
                if (Math.Min(d.Right, box.Right) - Math.Max(d.Left, box.Left) <= w || Math.Min(d.Top, box.Top) - Math.Max(d.Bottom, box.Bottom) <= h) continue;
                return paint == color && d.Left <= box.Left + 0.2 && d.Bottom <= box.Bottom + 0.2 && d.Right >= box.Right - 0.2 && d.Top >= box.Top - 0.2;
            }
            return color == 0xFFFFFF;
        }
    }

    private IntPtr Check() => _doc != IntPtr.Zero ? _doc : throw new ObjectDisposedException(nameof(PdfiumDocument));

    public void Dispose()
    {
        lock (Native.Lock)
        {
            if (_form != IntPtr.Zero) Native.FPDFDOC_ExitFormFillEnvironment(_form);
            _form = IntPtr.Zero;
            if (_doc != IntPtr.Zero) Native.FPDF_CloseDocument(_doc);
            _doc = IntPtr.Zero;
        }
        if (_formInfo != IntPtr.Zero) Marshal.FreeHGlobal(_formInfo);
        _formInfo = IntPtr.Zero;
        if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
        _buffer = IntPtr.Zero;
    }
}

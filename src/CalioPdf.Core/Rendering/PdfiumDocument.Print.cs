using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CalioPdf.Core.Printing;

namespace CalioPdf.Core.Rendering;

internal static partial class Native
{
    [DllImport(Lib)] public static extern int FPDFPage_GetAnnotCount(IntPtr page);
    [DllImport(Lib)] public static extern IntPtr FPDFPage_GetAnnot(IntPtr page, int index);
    [DllImport(Lib)] public static extern void FPDFPage_CloseAnnot(IntPtr annot);
    [DllImport(Lib)] public static extern int FPDFPage_RemoveAnnot(IntPtr page, int index);
    [DllImport(Lib)] public static extern int FPDFAnnot_GetSubtype(IntPtr annot);
    [DllImport(Lib, CharSet = CharSet.Ansi)] public static extern int FPDFAnnot_HasKey(IntPtr annot, string key);
    [DllImport(Lib)] public static extern int FPDFPage_Flatten(IntPtr page, int use);
    [DllImport(Lib)] public static extern int FPDFPage_HasTransparency(IntPtr page);
    [DllImport(Lib)] public static extern int FPDF_VIEWERREF_GetPrintScaling(IntPtr document);
    [DllImport(Lib)] public static extern int FPDF_VIEWERREF_GetNumCopies(IntPtr document);
    [DllImport(Lib)] public static extern int FPDF_VIEWERREF_GetDuplex(IntPtr document);
    /// <summary>Solo está en la biblioteca de Windows.</summary>
    [DllImport(Lib)] public static extern void FPDF_RenderPage(IntPtr dc, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
    public const int FlagGray = 0x08;
}

/// <summary>Dibujar para imprimir. Se hace sobre una copia abierta para eso: quitar los comentarios la cambia.</summary>
public sealed partial class PdfiumDocument
{
    // Los que son un comentario y no algo puesto en la página: nota, resaltado, subrayado, ondulado, tachado, intercalado y ventanita.
    private static readonly int[] Remarks = [1, 9, 10, 11, 12, 14, 16];
    private readonly HashSet<int> _stripped = [];

    /// <summary>Cómo pide el PDF que se le imprima. Solo sirve para rellenar el diálogo.</summary>
    public PrintWishes PrintWishes()
    {
        lock (Native.Lock)
            return new(Native.FPDF_VIEWERREF_GetPrintScaling(_doc) == 0, Native.FPDF_VIEWERREF_GetDuplex(_doc) switch { 1 => PrintSides.One, 2 => PrintSides.ShortEdge, 3 => PrintSides.LongEdge, _ => null },
                Math.Clamp(Native.FPDF_VIEWERREF_GetNumCopies(_doc), 1, 99));
    }

    private void Strip(IntPtr page, int index, PrintInk ink)
    {
        if (ink == PrintInk.All) return;
        if (_stripped.Add(index))
            for (int i = Native.FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
            {
                IntPtr annot = Native.FPDFPage_GetAnnot(page, i);
                if (annot == IntPtr.Zero) continue;
                // Un texto, un sello o una firma que se ha puesto con esta app es parte del documento. Un sello, una casilla, un enlace o una marca de agua, también.
                int kind = Native.FPDFAnnot_GetSubtype(annot);
                bool remark = Remarks.Contains(kind) || kind is not (2 or 13 or 20 or 22 or 24 or 27) && Native.FPDFAnnot_HasKey(annot, "EditorPDF") == 0;
                Native.FPDFPage_CloseAnnot(annot);
                if (remark) Native.FPDFPage_RemoveAnnot(page, i);
            }
        if (ink != PrintInk.Filled) return;
        for (int i = Native.FPDFPage_CountObjects(page) - 1; i >= 0; i--)
            if (Native.FPDFPage_GetObject(page, i) is var o && Native.FPDFPage_RemoveObject(page, o) != 0) Native.FPDFPageObj_Destroy(o);
    }

    /// <summary>Una zona de la página (en puntos, como se ve) pintada para el papel: con lo que solo sale al imprimir y sin suavizar las letras con colores.</summary>
    /// <param name="scale">Píxeles por punto.</param>
    public PageBitmap RenderForPrint(int index, PrintBox area, double scale, PrintInk ink = PrintInk.All)
    {
        var (w, h) = GetGeometry(index).Displayed;
        int width = Math.Max(1, (int)Math.Round(area.Width * scale)), height = Math.Max(1, (int)Math.Round(area.Height * scale));
        byte[] pixels = new byte[(long)width * height * 4];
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
                    Strip(page, index, ink);
                    Native.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                    int x = -(int)Math.Round(area.X * scale), y = -(int)Math.Round(area.Y * scale), full = Math.Max(1, (int)Math.Round(w * scale)), tall = Math.Max(1, (int)Math.Round(h * scale));
                    Native.FPDF_RenderPageBitmap(bitmap, page, x, y, full, tall, 0, Native.FlagAnnotations | Native.FlagPrinting);
                    if (Form() is var form && form != IntPtr.Zero) Native.FPDF_FFLDraw(form, bitmap, page, x, y, full, tall, 0, Native.FlagAnnotations | Native.FlagPrinting);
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

    /// <summary>Dibuja la página en una impresora de Windows con sus letras y sus líneas, no como una foto: sale más nítida y el trabajo pesa mucho menos. Devuelve falso, sin
    /// haber dibujado nada, si tiene transparencias: PDFium la haría entera como imagen, y a los puntos de la impresora, que pueden no caber en memoria.</summary>
    [SupportedOSPlatform("windows")]
    public bool DrawForPrint(int index, IntPtr dc, int x, int y, int width, int height, PrintInk ink, bool gray)
    {
        lock (Native.Lock)
        {
            IntPtr page = Load(index);
            if (page == IntPtr.Zero) return false;
            try
            {
                Strip(page, index, ink);
                if (ink == PrintInk.Filled || Native.FPDFPage_HasTransparency(page) != 0) return false;
                // Las casillas y los sellos pasan a ser parte de la página, con el aspecto que tienen para imprimir.
                if (Native.FPDFPage_GetAnnotCount(page) > 0)
                {
                    int done = Native.FPDFPage_Flatten(page, 1);
                    if (done == 0) return false;
                    if (done == 1) { Native.FPDF_ClosePage(page); page = Load(index); if (page == IntPtr.Zero || Native.FPDFPage_HasTransparency(page) != 0) return false; }
                }
                Native.FPDF_RenderPage(dc, page, x, y, width, height, 0, Native.FlagPrinting | (gray ? Native.FlagGray : 0));
                return true;
            }
            finally { if (page != IntPtr.Zero) Native.FPDF_ClosePage(page); }
        }
    }
}

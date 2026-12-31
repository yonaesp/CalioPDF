using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CalioPdf.Core.Rendering;
using SD = System.Drawing;
using SDP = System.Drawing.Printing;

namespace CalioPdf.App.Views;

public enum PrintSize { Fit, Actual, Custom }
public enum PrintSides { One, LongEdge, ShortEdge }

public sealed record PrintJob(string Printer, int Copies, IReadOnlyList<int> Pages, PrintSize Size, double Scale, int Dpi, PrintSides Sides, bool Gray, bool Marks, Rect? View = null)
{
    /// <summary>Lo que se imprime de una página, en puntos: entera, o solo la parte que se ve en pantalla.</summary>
    public Size Area(PdfiumDocument document, int page) => View is { } view ? view.Size : new Size(document.GetGeometry(page).Displayed.Width, document.GetGeometry(page).Displayed.Height);

    public PageBitmap Paint(PdfiumDocument document, int page, double scale)
    {
        PageBitmap whole = document.Render(page, scale, annotations: Marks);
        if (View is not { } view) return whole;
        var (w, h) = document.GetGeometry(page).Displayed;
        return whole.Crop(view.Left / w, view.Top / h, view.Right / w, view.Bottom / h);
    }
}

/// <summary>Impresión en Windows y en Linux. Cada página va como imagen a los ppp elegidos: sale igual que en pantalla, con cualquier fuente.</summary>
public static class Printing
{
    public static IReadOnlyList<string> Printers() => OperatingSystem.IsWindows() ? [.. SDP.PrinterSettings.InstalledPrinters.Cast<string>()] : Brand.Linux ? Linux.LinuxServices.Printers() : [];
    public static string? DefaultPrinter() => OperatingSystem.IsWindows() ? new SDP.PrinterSettings().PrinterName : Brand.Linux ? Linux.LinuxServices.DefaultPrinter() : null;

    /// <summary>Dónde cae la página en la hoja, en las mismas unidades que <paramref name="paper"/>. Centrada.</summary>
    /// <param name="page">Tamaño de la página en puntos.</param>
    /// <param name="unitsPerPoint">Unidades de hoja por punto PDF.</param>
    public static Rect Layout(Size paper, Rect printable, Size page, PrintJob job, double unitsPerPoint)
    {
        double scale = job.Size switch
        {
            PrintSize.Fit => Math.Min(printable.Width / page.Width, printable.Height / page.Height),
            PrintSize.Actual => unitsPerPoint,
            _ => unitsPerPoint * job.Scale
        };
        var size = new Size(page.Width * scale, page.Height * scale);
        Point center = job.Size == PrintSize.Fit ? printable.Center : new Point(paper.Width / 2, paper.Height / 2);
        return new Rect(center.X - size.Width / 2, center.Y - size.Height / 2, size.Width, size.Height);
    }

    public static void ToGray(byte[] bgra)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
            bgra[i] = bgra[i + 1] = bgra[i + 2] = (byte)((bgra[i] * 29 + bgra[i + 1] * 150 + bgra[i + 2] * 77) >> 8);
    }

    /// <param name="opened">El documento ya abierto, si no se puede abrir otra vez sin su contraseña.</param>
    public static void Print(byte[] bytes, PdfiumDocument? opened, PrintJob job, string name, Action<int> progress)
    {
        if (!OperatingSystem.IsWindows() && !Brand.Linux) throw new PlatformNotSupportedException(T("solo se puede imprimir en Windows."));
        using PdfiumDocument? copy = opened is null ? PdfiumDocument.Open(bytes) : null;
        if (OperatingSystem.IsWindows()) PrintOnWindows(opened ?? copy!, job, name, progress);
        else Linux.LinuxServices.Print(opened ?? copy!, job, name, progress);
    }

    [SupportedOSPlatform("windows")]
    private static void PrintOnWindows(PdfiumDocument document, PrintJob job, string name, Action<int> progress)
    {
        using var print = new SDP.PrintDocument { DocumentName = name, PrintController = new SDP.StandardPrintController(), OriginAtMargins = false };
        print.PrinterSettings.PrinterName = job.Printer;
        if (!print.PrinterSettings.IsValid) throw new InvalidOperationException(T($"la impresora «{job.Printer}» no responde."));
        // Las copias las hace la impresora si sabe; si no, se repite el trabajo aquí.
        bool ownCopies = print.PrinterSettings.MaximumCopies < job.Copies;
        if (!ownCopies) { print.PrinterSettings.Copies = (short)job.Copies; print.PrinterSettings.Collate = true; }
        if (print.PrinterSettings.CanDuplex)
            print.PrinterSettings.Duplex = job.Sides switch { PrintSides.LongEdge => SDP.Duplex.Vertical, PrintSides.ShortEdge => SDP.Duplex.Horizontal, _ => SDP.Duplex.Simplex };
        print.DefaultPageSettings.Color = !job.Gray && print.PrinterSettings.SupportsColor;
        // De las resoluciones de la impresora, la más parecida a la pedida.
        var resolution = print.PrinterSettings.PrinterResolutions.Cast<SDP.PrinterResolution>().Where(r => r.X > 0 && r.Y > 0)
            .OrderBy(r => Math.Abs(Math.Min(r.X, r.Y) - job.Dpi)).ThenBy(r => Math.Abs(r.X - r.Y)).FirstOrDefault();
        if (resolution is not null) print.DefaultPageSettings.PrinterResolution = resolution;
        var pages = ownCopies ? Enumerable.Range(0, job.Copies).SelectMany(_ => job.Pages).ToList() : job.Pages;
        int at = 0;
        print.QueryPageSettings += (_, e) =>
        {
            Size area = job.Area(document, pages[at]);
            e.PageSettings.Landscape = area.Width > area.Height;
        };
        print.PrintPage += (_, e) =>
        {
            int page = pages[at];
            progress(at + 1);
            var (w, h) = document.GetGeometry(page).Displayed;
            Size shown = job.Area(document, page);
            SD.Graphics g = e.Graphics!;
            // Unidades de 1/100 de pulgada, con el origen en la zona imprimible y no en el borde del papel.
            var paper = new Size(e.PageBounds.Width, e.PageBounds.Height);
            SD.RectangleF area = e.PageSettings.PrintableArea;
            Rect printable = e.PageSettings.Landscape ? new Rect(area.Y, area.X, area.Height, area.Width) : new Rect(area.X, area.Y, area.Width, area.Height);
            Rect to = Layout(paper, printable, shown, job, 100.0 / 72);
            // Los ppp son los del papel: si la página se reduce, no hace falta pintarla más grande.
            // Tope de 80 megapíxeles (un A3 a 600 ppp): un plano a tamaño real no cabría en memoria.
            double scale = Math.Min(job.Dpi / 72.0 * (to.Width / (shown.Width * 100 / 72)), Math.Sqrt(80e6 / (w * h)));
            PageBitmap bitmap = job.Paint(document, page, scale);
            if (job.Gray) ToGray(bitmap.Bgra);
            GCHandle pin = GCHandle.Alloc(bitmap.Bgra, GCHandleType.Pinned);
            try
            {
                using var image = new SD.Bitmap(bitmap.Width, bitmap.Height, bitmap.Stride, SD.Imaging.PixelFormat.Format32bppRgb, pin.AddrOfPinnedObject());
                g.InterpolationMode = SD.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = SD.Drawing2D.PixelOffsetMode.Half;
                g.DrawImage(image, new SD.RectangleF((float)(to.X - e.PageSettings.HardMarginX), (float)(to.Y - e.PageSettings.HardMarginY), (float)to.Width, (float)to.Height));
            }
            finally { pin.Free(); }
            e.HasMorePages = ++at < pages.Count;
        };
        print.Print();
    }
}

/// <summary>La hoja de la vista previa: un A4 con la página donde va a caer.</summary>
public sealed class PrintPreview : Control
{
    private WriteableBitmap? _bitmap;
    private Size _page = new(595, 842);
    private PrintJob? _job;
    private int _count = 1;
    /// <summary>Qué página del trabajo se enseña.</summary>
    public int Index { get; set; }
    public event Action? Turned;

    public PrintPreview() => Cursor = new Cursor(StandardCursorType.Hand);

    public void Show(PageBitmap page, (double Width, double Height) size, PrintJob job, int count)
    {
        if (job.Gray) Printing.ToGray(page.Bgra);
        var bitmap = new WriteableBitmap(new PixelSize(page.Width, page.Height), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
        using (var buffer = bitmap.Lock())
            for (int y = 0; y < page.Height; y++) Marshal.Copy(page.Bgra, y * page.Stride, buffer.Address + y * buffer.RowBytes, page.Stride);
        _bitmap?.Dispose();
        (_bitmap, _page, _job, _count) = (bitmap, new Size(size.Width, size.Height), job, count);
        ToolTip.SetTip(this, count > 1 ? T("Clic: página siguiente. Clic derecho: anterior.") : null);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_count < 2) return;
        Index = (Index + (e.GetCurrentPoint(this).Properties.IsRightButtonPressed ? _count - 1 : 1)) % _count;
        Turned?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Paleta.Workspace, null, new Rect(Bounds.Size));
        if (_bitmap is null || _job is null) return;
        Size paper = _page.Width > _page.Height ? new Size(842, 595) : new Size(595, 842);
        double k = Math.Min((Bounds.Width - 24) / paper.Width, (Bounds.Height - 44) / paper.Height);
        var sheet = new Rect((Bounds.Width - paper.Width * k) / 2, (Bounds.Height - 20 - paper.Height * k) / 2, paper.Width * k, paper.Height * k);
        context.DrawRectangle(Brushes.White, new Pen(Paleta.Divider, 1), sheet);
        const double margin = 12; // unos 4 mm, lo normal en una impresora de casa
        Rect to = Printing.Layout(paper, new Rect(paper).Deflate(margin), _page, _job, 1);
        using (context.PushClip(sheet))
            context.DrawImage(_bitmap, new Rect(0, 0, _bitmap.PixelSize.Width, _bitmap.PixelSize.Height), new Rect(sheet.X + to.X * k, sheet.Y + to.Y * k, to.Width * k, to.Height * k));
        var text = new FormattedText(T($"Hoja {Index + 1} de {_count}"), System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Paleta.TextMuted);
        context.DrawText(text, new Point((Bounds.Width - text.Width) / 2, Bounds.Height - 20));
    }
}

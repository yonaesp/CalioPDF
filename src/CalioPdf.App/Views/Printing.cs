using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CalioPdf.Core.Printing;
using CalioPdf.Core.Rendering;
using SD = System.Drawing;
using SDP = System.Drawing.Printing;

namespace CalioPdf.App.Views;

/// <summary>Un trabajo ya decidido: las hojas y cómo se piden a la impresora.</summary>
public sealed record PrintJob(string Printer, int Copies, IReadOnlyList<PrintSheet> Sheets, int Dpi, PrintSides Sides, bool Gray, PrintInk Ink)
{
    /// <summary>El mismo trabajo para otro PDF entero, con sus hojas. Recibe los papeles de los que ya se saben los márgenes de verdad.</summary>
    public Func<PdfiumDocument, IReadOnlyDictionary<string, PrintPaper>, PrintJob>? Again { get; init; }
    /// <summary>La bandeja, como la llama la impresora; vacío, la que ella elija.</summary>
    public string Tray { get; init; } = "";
    /// <summary>Los papeles que salen: a doble cara, la mitad que las caras.</summary>
    public int Papers => Sides == PrintSides.One ? Sheets.Count : (Sheets.Count + 1) / 2;
    /// <summary>1, 2, 3, 1, 2, 3 y no 1, 1, 2, 2, 3, 3.</summary>
    public bool Collate { get; init; } = true;
    /// <summary>Cada página, como una foto. Por si una impresora dibuja mal las letras o las líneas.</summary>
    public bool AsImage { get; init; }
    /// <summary>En las pruebas, a este fichero en vez de al papel.</summary>
    internal string? ToFile { get; init; }
    /// <summary>Lo elegido en la ventana de la propia impresora (su DEVMODE, solo en Windows).</summary>
    public byte[]? Device { get; init; }

    /// <summary>Un trozo de página pintado a los ppp del trabajo.</summary>
    public PageBitmap Paint(PdfiumDocument document, PrintPiece piece, double dpi)
    {
        // Los ppp son los del papel: si la página se reduce, no hace falta pintarla más grande. Tope de 80 megapíxeles (un A3 a 600 ppp): un plano a tamaño real no cabría en memoria.
        double scale = Math.Min(dpi / 72 * piece.Scale, Math.Sqrt(80e6 / (piece.From.Width * piece.From.Height)));
        PageBitmap bitmap = document.RenderForPrint(piece.Page.Index, piece.From, scale, Ink);
        if (Gray) Printing.ToGray(bitmap.Bgra);
        return piece.Turned ? bitmap.TurnedRight() : bitmap;
    }
}

/// <summary>Lo que se sabe de una impresora.</summary>
/// <param name="Usual">El papel que tiene puesto.</param>
public sealed record PrinterFacts(IReadOnlyList<PrintPaper> Papers, PrintPaper Usual)
{
    public IReadOnlyList<(string Id, string Name)> Trays { get; init; } = [];
    public bool Duplex { get; init; } = true;
    public bool Color { get; init; } = true;
    /// <summary>Lo que trae elegido de su propia ventana.</summary>
    public PrintSides Sides { get; init; }
    public bool Gray { get; init; }
    public int Copies { get; init; } = 1;
    public string Tray { get; init; } = "";

    public static readonly PrintPaper A4 = new("A4", "A4", 595.28, 841.89), Letter = new("Letter", "Letter", 612, 792);
    /// <summary>El papel corriente en el país del equipo.</summary>
    public static PrintPaper OfCountry => System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName is "US" or "CA" or "MX" or "CO" or "CL" or "VE" or "PH" ? Letter : A4;
    public static readonly PrinterFacts Unknown = new([A4, new("A3", "A3", 841.89, 1190.55), Letter], A4);
}

/// <summary>Impresión en Windows y en Linux. En el Mac la lleva su propio diálogo.</summary>
public static class Printing
{
    public static IReadOnlyList<string> Printers() => OperatingSystem.IsWindows() ? [.. SDP.PrinterSettings.InstalledPrinters.Cast<string>()] : Brand.Linux ? Linux.LinuxServices.Printers() : [];
    public static string? DefaultPrinter() => OperatingSystem.IsWindows() ? new SDP.PrinterSettings().PrinterName : Brand.Linux ? Linux.LinuxServices.DefaultPrinter() : null;

    /// <summary>Papeles, bandejas y lo que sabe hacer. Una de red puede tardar segundos: nunca desde la ventana.</summary>
    public static PrinterFacts Facts(string printer, byte[]? device = null)
    {
        try { return OperatingSystem.IsWindows() ? FactsOnWindows(printer, device) : Brand.Linux ? Linux.LinuxServices.Facts(printer) : PrinterFacts.Unknown; }
        catch (Exception e) when (e is SDP.InvalidPrinterException or System.ComponentModel.Win32Exception or ExternalException or ArgumentException) { CrashLog.Write(e); return PrinterFacts.Unknown; }
    }

    /// <summary>El mismo papel, con los márgenes de esa impresora.</summary>
    public static PrintPaper WithMargins(string printer, PrintPaper paper)
    {
        if (!OperatingSystem.IsWindows()) return paper;
        try
        {
            var settings = new SDP.PrinterSettings { PrinterName = printer };
            if (!settings.IsValid || SizeOf(settings, paper) is not { } size) return paper;
            SD.RectangleF area = new SDP.PageSettings(settings) { PaperSize = size, Landscape = false }.PrintableArea;
            // Alguna impresora dice cero, o más de lo que mide la hoja.
            var box = new PrintBox(area.X * 0.72, area.Y * 0.72, area.Width * 0.72, area.Height * 0.72);
            return box.Width > paper.Width / 2 && box.Height > paper.Height / 2 && box.Right <= paper.Width + 1 && box.Bottom <= paper.Height + 1 ? paper with { Printable = box } : paper;
        }
        catch (Exception e) when (e is SDP.InvalidPrinterException or System.ComponentModel.Win32Exception or ExternalException or ArgumentException) { return paper; }
    }

    public static void ToGray(byte[] bgra)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
            bgra[i] = bgra[i + 1] = bgra[i + 2] = (byte)((bgra[i] * 29 + bgra[i + 1] * 150 + bgra[i + 2] * 77) >> 8);
    }

    /// <param name="document">Una copia abierta para esto: imprimir sin comentarios los quita de ella.</param>
    public static void Print(PdfiumDocument document, PrintJob job, string name, Action<int> progress)
    {
        if (OperatingSystem.IsWindows()) PrintOnWindows(document, job, name, progress);
        else if (Brand.Linux) Linux.LinuxServices.Print(document, job, name, progress);
        else throw new PlatformNotSupportedException(T("solo se puede imprimir en Windows."));
    }

    // ───────────────────────── Windows ─────────────────────────

    [SupportedOSPlatform("windows")]
    private static string IdOf(SDP.PaperSize size) => $"{size.RawKind}|{size.PaperName}";

    [SupportedOSPlatform("windows")]
    private static SDP.PaperSize? SizeOf(SDP.PrinterSettings settings, PrintPaper paper) => settings.PaperSizes.Cast<SDP.PaperSize>().FirstOrDefault(s => IdOf(s) == paper.Id);

    [SupportedOSPlatform("windows")]
    private static PrinterFacts FactsOnWindows(string printer, byte[]? device)
    {
        var settings = new SDP.PrinterSettings { PrinterName = printer };
        if (!settings.IsValid) return PrinterFacts.Unknown;
        if (device is not null) Windows.PrinterWindow.Put(settings, null, device);
        SDP.PageSettings page = settings.DefaultPageSettings;
        if (device is not null) Windows.PrinterWindow.Put(null, page, device);
        static PrintPaper Of(SDP.PaperSize s) => new(IdOf(s), s.PaperName, s.Width * 0.72, s.Height * 0.72);
        List<PrintPaper> papers = [.. settings.PaperSizes.Cast<SDP.PaperSize>().Where(s => s.Width > 50 && s.Height > 50).Select(Of).DistinctBy(p => p.Id)];
        SDP.PaperSize put = page.PaperSize;
        PrintPaper usual = papers.FirstOrDefault(p => p.Id == IdOf(put)) ?? papers.FirstOrDefault(p => p.Id.StartsWith($"{put.RawKind}|", StringComparison.Ordinal)) ?? (put.Width > 50 ? Of(put) : PrinterFacts.OfCountry);
        List<(string, string)> trays = [.. settings.PaperSources.Cast<SDP.PaperSource>().Where(s => s.SourceName.Trim().Length > 0).Select(s => ($"{s.RawKind}", s.SourceName.Trim())).Distinct()];
        return new PrinterFacts(papers.Count > 0 ? papers : [usual], usual)
        {
            Trays = trays, Duplex = settings.CanDuplex, Color = settings.SupportsColor, Tray = device is null ? "" : $"{page.PaperSource.RawKind}",
            Sides = settings.Duplex switch { SDP.Duplex.Vertical => PrintSides.LongEdge, SDP.Duplex.Horizontal => PrintSides.ShortEdge, _ => PrintSides.One }, Gray = settings.SupportsColor && !page.Color, Copies = Math.Max(1, (int)settings.Copies)
        };
    }

    [SupportedOSPlatform("windows")]
    private static void PrintOnWindows(PdfiumDocument document, PrintJob job, string name, Action<int> progress)
    {
        using var print = new SDP.PrintDocument { DocumentName = name, PrintController = new SDP.StandardPrintController(), OriginAtMargins = false };
        SDP.PrinterSettings settings = print.PrinterSettings;
        settings.PrinterName = job.Printer;
        if (!settings.IsValid) throw new InvalidOperationException(T($"la impresora «{job.Printer}» no responde."));
        if (job.Device is not null) Windows.PrinterWindow.Put(settings, print.DefaultPageSettings, job.Device);
        if (job.ToFile is { } file) (settings.PrintToFile, settings.PrintFileName) = (true, file);
        // Las copias las hace la impresora si sabe; si no, se repite el trabajo aquí.
        bool ownCopies = settings.MaximumCopies < job.Copies;
        settings.Copies = (short)(ownCopies ? 1 : job.Copies);
        settings.Collate = job.Collate;
        if (settings.CanDuplex)
            settings.Duplex = (SDP.Duplex)PrintPlan.WindowsSides(job.Sides);
        print.DefaultPageSettings.Color = !job.Gray && settings.SupportsColor;
        // De las resoluciones de la impresora, la más parecida a la pedida.
        var resolution = settings.PrinterResolutions.Cast<SDP.PrinterResolution>().Where(r => r.X > 0 && r.Y > 0)
            .OrderBy(r => Math.Abs(Math.Min(r.X, r.Y) - job.Dpi)).ThenBy(r => Math.Abs(r.X - r.Y)).FirstOrDefault();
        if (resolution is not null) print.DefaultPageSettings.PrinterResolution = resolution;
        var tray = job.Tray.Length == 0 ? null : settings.PaperSources.Cast<SDP.PaperSource>().FirstOrDefault(s => $"{s.RawKind}" == job.Tray);
        var sizes = new Dictionary<string, SDP.PaperSize?>();
        List<PrintSheet> sheets = !ownCopies ? [.. job.Sheets] : job.Collate ? [.. Enumerable.Range(0, job.Copies).SelectMany(_ => job.Sheets)] : [.. job.Sheets.SelectMany(s => Enumerable.Repeat(s, job.Copies))];
        int at = 0;
        print.QueryPageSettings += (_, e) =>
        {
            PrintSheet sheet = sheets[at];
            if (!sizes.TryGetValue(sheet.Paper.Id, out var size)) sizes[sheet.Paper.Id] = size = SizeOf(settings, sheet.Paper);
            if (size is not null) e.PageSettings.PaperSize = size;
            if (tray is not null) e.PageSettings.PaperSource = tray;
            e.PageSettings.Landscape = sheet.Landscape;
        };
        print.PrintPage += (_, e) =>
        {
            PrintSheet sheet = sheets[at];
            progress(at % job.Sheets.Count + 1);
            Draw(document, job, sheet, e.Graphics!);
            e.HasMorePages = ++at < sheets.Count;
        };
        print.Print();
    }

    [SupportedOSPlatform("windows")]
    private static void Draw(PdfiumDocument document, PrintJob job, PrintSheet sheet, SD.Graphics g)
    {
        // El origen de Windows es la esquina de la zona imprimible, no la del papel.
        IntPtr dc = g.GetHdc();
        double dotsX, dotsY, offX, offY;
        var asImage = new List<PrintPiece>();
        try
        {
            (dotsX, dotsY) = (Windows.PrinterWindow.GetDeviceCaps(dc, 88) / 72.0, Windows.PrinterWindow.GetDeviceCaps(dc, 90) / 72.0);
            (offX, offY) = (Windows.PrinterWindow.GetDeviceCaps(dc, 112), Windows.PrinterWindow.GetDeviceCaps(dc, 113));
            foreach (PrintPiece piece in sheet.Pieces)
            {
                // Lo girado va como imagen: es siempre algo reducido, de varias páginas por hoja.
                if (job.AsImage || piece.Turned) { asImage.Add(piece); continue; }
                var (w, h) = document.GetGeometry(piece.Page.Index).Displayed;
                int saved = Windows.PrinterWindow.SaveDC(dc);
                try
                {
                    Windows.PrinterWindow.IntersectClipRect(dc, (int)Math.Floor(piece.To.X * dotsX - offX), (int)Math.Floor(piece.To.Y * dotsY - offY), (int)Math.Ceiling(piece.To.Right * dotsX - offX), (int)Math.Ceiling(piece.To.Bottom * dotsY - offY));
                    int x = (int)Math.Round((piece.To.X - piece.From.X * piece.Scale) * dotsX - offX), y = (int)Math.Round((piece.To.Y - piece.From.Y * piece.Scale) * dotsY - offY);
                    if (!document.DrawForPrint(piece.Page.Index, dc, x, y, (int)Math.Round(w * piece.Scale * dotsX), (int)Math.Round(h * piece.Scale * dotsY), job.Ink, job.Gray)) asImage.Add(piece);
                }
                finally { Windows.PrinterWindow.RestoreDC(dc, saved); }
            }
        }
        finally { g.ReleaseHdc(dc); }
        g.PageUnit = SD.GraphicsUnit.Pixel;
        foreach (PrintPiece piece in asImage)
        {
            PageBitmap bitmap = job.Paint(document, piece, job.Dpi);
            GCHandle pin = GCHandle.Alloc(bitmap.Bgra, GCHandleType.Pinned);
            try
            {
                using var image = new SD.Bitmap(bitmap.Width, bitmap.Height, bitmap.Stride, SD.Imaging.PixelFormat.Format32bppRgb, pin.AddrOfPinnedObject());
                g.InterpolationMode = SD.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = SD.Drawing2D.PixelOffsetMode.Half;
                g.DrawImage(image, new SD.RectangleF((float)(piece.To.X * dotsX - offX), (float)(piece.To.Y * dotsY - offY), (float)(piece.To.Width * dotsX), (float)(piece.To.Height * dotsY)));
            }
            finally { pin.Free(); }
        }
        if (sheet.Lines.Count > 0)
        {
            using var pen = new SD.Pen(SD.Color.Black, (float)(0.5 * dotsX));
            foreach (var (x1, y1, x2, y2) in sheet.Lines) g.DrawLine(pen, (float)(x1 * dotsX - offX), (float)(y1 * dotsY - offY), (float)(x2 * dotsX - offX), (float)(y2 * dotsY - offY));
        }
        if (sheet.Label is { } label)
        {
            using var font = new SD.Font("Arial", (float)(LabelSize * dotsY), SD.GraphicsUnit.Pixel);
            g.DrawString(label, font, SD.Brushes.Black, (float)((sheet.Printable.X + LabelAt) * dotsX - offX), (float)((sheet.Printable.Bottom - LabelSize * 1.4) * dotsY - offY));
        }
    }

    /// <summary>El letrero de las hojas de un póster: tamaño y separación del borde, en puntos.</summary>
    internal const double LabelSize = 7, LabelAt = 40;
}

/// <summary>La vista previa: la hoja de verdad, con su papel y lo que lleva cada trozo en su sitio.</summary>
public sealed class PrintPreview : Control
{
    private readonly List<WriteableBitmap> _bitmaps = [];
    private PrintSheet? _sheet;

    public void Show(PrintSheet? sheet, IReadOnlyList<PageBitmap> pieces)
    {
        foreach (WriteableBitmap old in _bitmaps) old.Dispose();
        _bitmaps.Clear();
        foreach (PageBitmap page in pieces)
        {
            var bitmap = new WriteableBitmap(new PixelSize(page.Width, page.Height), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            using (var buffer = bitmap.Lock())
                for (int y = 0; y < page.Height; y++) Marshal.Copy(page.Bgra, y * page.Stride, buffer.Address + y * buffer.RowBytes, page.Stride);
            _bitmaps.Add(bitmap);
        }
        _sheet = sheet;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Paleta.Workspace, null, new Rect(Bounds.Size));
        if (_sheet is not { } sheet) return;
        double k = Math.Min((Bounds.Width - 20) / sheet.Width, (Bounds.Height - 20) / sheet.Height);
        var paper = new Rect((Bounds.Width - sheet.Width * k) / 2, (Bounds.Height - sheet.Height * k) / 2, sheet.Width * k, sheet.Height * k);
        Rect On(PrintBox b) => new(paper.X + b.X * k, paper.Y + b.Y * k, b.Width * k, b.Height * k);
        context.DrawRectangle(Brushes.White, new Pen(Paleta.Divider, 1), paper);
        // Lo que cae fuera de donde llega la tinta no sale: se ve apagado.
        using (context.PushClip(paper))
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            for (int pass = 0; pass < 2; pass++)
                using (pass == 0 ? context.PushOpacity(0.3) : context.PushClip(On(sheet.Printable)))
                    for (int i = 0; i < Math.Min(_bitmaps.Count, sheet.Pieces.Count); i++)
                        context.DrawImage(_bitmaps[i], new Rect(0, 0, _bitmaps[i].PixelSize.Width, _bitmaps[i].PixelSize.Height), On(sheet.Pieces[i].To));
            var pen = new Pen(Brushes.Black, 0.8);
            foreach (var (x1, y1, x2, y2) in sheet.Lines) context.DrawLine(pen, new Point(paper.X + x1 * k, paper.Y + y1 * k), new Point(paper.X + x2 * k, paper.Y + y2 * k));
        }
    }
}

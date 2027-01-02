using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

namespace CalioPdf.App.Views;

/// <summary>Una página: el dibujo de PDFium, los recuadros del texto editable y, encima, el cuadro de edición.</summary>
public sealed class PageView : Canvas
{
    private static readonly IPen BlockPen = new Pen(new SolidColorBrush(Color.Parse("#8C1473E6")), 1);
    private static readonly IPen HoverPen = new Pen(Paleta.AccentBrush, 1.5);
    private static readonly IBrush HoverFill = new SolidColorBrush(Color.Parse("#141473E6"));
    private static readonly IPen ShadowPen = new Pen(new SolidColorBrush(Color.Parse("#22000000")), 1);

    public int PageIndex { get; }
    public PageGeometry Geometry { get; private set; }
    /// <summary>DIP por punto PDF.</summary>
    public double Scale { get; private set; }
    public WriteableBitmap? Bitmap { get; private set; }
    public int BitmapVersion { get; private set; } = -1;
    public double BitmapScale { get; private set; }
    /// <summary>En una página muy ampliada, lo que se ve de ella a su medida exacta. Va encima de la página entera, que está más pequeña.</summary>
    private (WriteableBitmap Map, PixelRect At, PixelSize All, int Version, double Scale)? _part;
    /// <summary>La última versión que se ha visto pintada.</summary>
    private int _shown = -1;
    public IReadOnlyList<EditableBlock>? Blocks { get => _blocks; set { _blocks = value; Preferred = null; } }
    private IReadOnlyList<EditableBlock>? _blocks;
    /// <summary>De dos textos impresos uno encima de otro, el que se ha elegido en el menú.</summary>
    public EditableBlock? Preferred { get; set; }
    /// <summary>Si se está editando la página.</summary>
    public bool ShowBlocks { get; set; }
    /// <summary>Si, al editar, se ven los recuadros de todo o solo el de lo que hay bajo el ratón. Vale para todas las páginas.</summary>
    public static bool Outlines { get; set; } = true;
    /// <summary>Modo noche: papel oscuro y letra clara, con los mismos tonos de color.</summary>
    public static bool Night { get; set; }
    public static bool Grid { get; set; }
    public static bool Rulers { get; set; }
    /// <summary>La separación de la cuadrícula, en milímetros.</summary>
    public static double GridStep { get; set; } = 10;
    /// <summary>Las guías de la página, en píxeles de ahora.</summary>
    public Func<IEnumerable<(bool Vertical, double At, bool Chosen)>>? Guides { get; set; }
    /// <summary>Mientras se arrastra algo, las rayas que enseñan con qué ha quedado alineado.</summary>
    public IReadOnlyList<(Point From, Point To)> Aligned { get; set; } = [];
    public EditableBlock? Hover { get; set; }
    public EditableBlock? Editing { get; set; }

    // Lo elegido y lo que se está arrastrando, en DIP de este control.
    public PageObject? HoverImage { get; set; }
    public IReadOnlyList<PageObject> Images { get; set; } = [];
    /// <summary>Los recuadros de fondo y las líneas que dibuja la página.</summary>
    public IReadOnlyList<PageObject> Paths { get; set; } = [];
    /// <summary>Si <see cref="Images"/> ya es de esta versión: vacía también puede ser que la página no tenga.</summary>
    public bool ImagesLoaded { get; set; }
    /// <summary>Varias cosas elegidas a la vez, y cuánto se han arrastrado.</summary>
    public IReadOnlyList<Rect> Picks { get; set; } = [];
    public Vector PicksShift { get; set; }
    /// <summary>El marco con el que se eligen. Hacia la izquierda coge todo lo que toca.</summary>
    public (Rect Box, bool Crossing)? Frame { get; set; }
    public Rect? Selection { get; private set; }
    public IReadOnlyList<Point> Handles { get; private set; } = [];
    /// <summary>Copia translúcida de un trozo de la página, mientras se arrastra.</summary>
    public (Rect From, Rect To)? Ghost { get; set; }
    /// <summary>Lo que se está dibujando a mano o con el ratón, antes de pasar al PDF.</summary>
    public Action<DrawingContext>? Preview { get; set; }
    /// <summary>Se están marcando puntos en ella: lo dibujado se queda aunque la página se vuelva a pintar.</summary>
    public bool Drawing { get; set; }
    /// <summary>A qué se ha enganchado el puntero al medir.</summary>
    public (Point At, SnapKind Kind)? Caught { get; set; }

    private static readonly IPen CaughtPen = new Pen(new SolidColorBrush(Color.Parse("#0B9E4A")), 2), CaughtHalo = new Pen(Brushes.White, 4.5);

    /// <summary>Un cuadrado en un extremo, un aspa en un cruce, un triángulo en la mitad y un punto sobre la línea.</summary>
    private static void DrawCaught(DrawingContext context, Point p, SnapKind kind)
    {
        foreach (IPen pen in (IPen[])[CaughtHalo, CaughtPen])
            switch (kind)
            {
                case SnapKind.End: context.DrawRectangle(null, pen, new Rect(p.X - 5.5, p.Y - 5.5, 11, 11)); break;
                case SnapKind.Cross: context.DrawLine(pen, p + new Vector(-6, -6), p + new Vector(6, 6)); context.DrawLine(pen, p + new Vector(-6, 6), p + new Vector(6, -6)); break;
                case SnapKind.Middle:
                    Point a = p + new Vector(0, -7), b = p + new Vector(6.5, 5), c = p + new Vector(-6.5, 5);
                    context.DrawLine(pen, a, b); context.DrawLine(pen, b, c); context.DrawLine(pen, c, a);
                    break;
                default: context.DrawEllipse(null, pen, p, 4, 4); break;
            }
    }
    /// <summary>Zonas marcadas para tachar o recortar.</summary>
    public Action<DrawingContext>? Zones { get; set; }
    /// <summary>Las casillas del formulario.</summary>
    public Action<DrawingContext>? Fields { get; set; }
    // Letras marcadas (espacio de usuario PDF): selección y resultados de la búsqueda.
    public IReadOnlyList<PdfContentBounds> SelectedText { get; set; } = [];
    public IReadOnlyList<PdfContentBounds> Found { get; set; } = [];
    public PdfContentBounds? CurrentFound { get; set; }

    private static readonly IBrush TextSelectionFill = new SolidColorBrush(Color.Parse("#551473E6"));
    private static readonly IBrush FoundFill = new SolidColorBrush(Color.Parse("#66FFD400"));
    private static readonly IBrush CurrentFoundFill = new SolidColorBrush(Color.Parse("#99FF9900"));
    private static readonly IPen ImagePen = new Pen(new SolidColorBrush(Color.Parse("#8C1473E6")), 1, new DashStyle([4, 3], 0));
    private static readonly IPen SelectionPen = new Pen(Paleta.AccentBrush, 1.5), HalfPen = new Pen(Paleta.AccentBrush, 1);
    private static readonly IPen PathPen = new Pen(new SolidColorBrush(Color.Parse("#8C7A5AA6")), 1, new DashStyle([2, 3], 0));
    private static readonly IBrush FrameFill = new SolidColorBrush(Color.Parse("#221473E6")), CrossingFill = new SolidColorBrush(Color.Parse("#2222A052"));
    private static readonly IPen CrossingPen = new Pen(new SolidColorBrush(Color.Parse("#1B8A45")), 1.5, new DashStyle([4, 3], 0));
    /// <summary>Con más recuadros que estos en la página (un plano, un mapa), solo se marca el que hay bajo el ratón.</summary>
    public const int MostOutlines = 300;

    private static readonly IBrush NightPaper = new SolidColorBrush(Color.Parse("#1E1E1E"));
    private readonly PageSurface _surface;

    /// <summary>Los tiradores son los puntos de una forma, y desde este, las mitades de sus lados. En una caja, -1.</summary>
    public int FirstSmall { get; private set; } = -1;
    /// <summary>El punto elegido, que se ve relleno.</summary>
    public int Marked { get; set; } = -1;

    public void Select(Rect? rect, IReadOnlyList<Point>? handles = null, int firstSmall = -1)
    {
        Selection = rect;
        Handles = rect is null ? [] : handles ?? [];
        // Al moverlo se quitan los tiradores, y el marco no puede cambiar de sitio por eso.
        if (rect is null || Handles.Count > 0) _boxed = Handles.Count is 0 or 8;
        (FirstSmall, Marked) = (Handles.Count == 0 ? -1 : firstSmall, -1);
        Redraw();
    }

    /// <summary>El tirador bajo el punto, o -1.</summary>
    public int HandleAt(Point point)
    {
        if (HandlesOut > 0 && Selection!.Value.Deflate(1).Contains(point)) return -1;
        for (int i = 0; i < Handles.Count; i++)
            if (ShownHandle(i) is { } at && Math.Abs(at.X - point.X) <= 7 && Math.Abs(at.Y - point.Y) <= 7) return i;
        return -1;
    }

    private bool _boxed = true;
    /// <summary>Lo pequeño lleva el marco y los tiradores un poco por fuera: el dibujo queda a la vista y todo su interior sirve para moverlo.</summary>
    private double HandlesOut => _boxed && FirstSmall < 0 && Selection is { } s && Math.Min(s.Width, s.Height) < 44 ? 5 : 0;

    /// <summary>Dónde se ve un tirador, o null si no se enseña: en un lado corto, el del medio taparía los de las esquinas.</summary>
    public Point? ShownHandle(int i)
    {
        if (FirstSmall >= 0 || Handles.Count != 8 || Selection is not { } s) return Handles[i];
        if (i is 1 or 5 && s.Width < 32 || i is 3 or 7 && s.Height < 32) return null;
        int x = i is 0 or 6 or 7 ? -1 : i is 2 or 3 or 4 ? 1 : 0, y = i is 0 or 1 or 2 ? -1 : i is 4 or 5 or 6 ? 1 : 0;
        return Handles[i] + new Vector(x, y) * HandlesOut;
    }

    private int _hot = -1;
    /// <summary>El tirador bajo el ratón, o del que se está tirando, se ve entero; los demás, a medias, para no tapar lo que hay debajo.</summary>
    public void Heat(int handle) { if (_hot != handle) { _hot = handle; if (Handles.Count > 0) Redraw(); } }

    private static readonly IBrush HandleFill = new SolidColorBrush(Colors.White, 0.35);
    private static readonly IPen HandlePen = new Pen(new SolidColorBrush(Color.Parse("#1473E6"), 0.7), 1.5);

    /// <summary>Un rectángulo del espacio de usuario PDF, en DIP.</summary>
    public Rect FromUser(PdfContentBounds b)
    {
        var (x0, y0) = Geometry.ToDevice(b.Left, b.Top, Scale);
        var (x1, y1) = Geometry.ToDevice(b.Right, b.Bottom, Scale);
        return new Rect(new Point(Math.Min(x0, x1), Math.Min(y0, y1)), new Point(Math.Max(x0, x1), Math.Max(y0, y1)));
    }

    /// <summary>Lo contrario de <see cref="FromUser"/>.</summary>
    public PdfContentBounds ToUser(Rect r)
    {
        var (x0, y0) = Geometry.ToUser(r.Left, r.Top, Scale);
        var (x1, y1) = Geometry.ToUser(r.Right, r.Bottom, Scale);
        return new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
    }

    /// <summary>Píxeles de pantalla por DIP: 1,25 con Windows al 125 %.</summary>
    private double _density = 1;

    public PageView(int pageIndex, PageGeometry geometry, double scale, double density)
    {
        PageIndex = pageIndex;
        Geometry = geometry;
        ClipToBounds = true;
        Background = Brushes.White;
        _surface = new PageSurface(this);
        Children.Add(_surface);
        SetScale(scale, density);
        Cursor = Cursor.Default;
    }

    /// <summary>Vuelve a pintar la página y sus recuadros.</summary>
    public void Redraw() => _surface.InvalidateVisual();

    /// <param name="scale">DIP por punto.</param>
    public void SetScale(double scale, double density)
    {
        Scale = scale;
        _density = density;
        (double w, double h) = Geometry.Displayed;
        // Píxeles enteros de la pantalla, los mismos que pinta PDFium: si no coinciden, Avalonia estira la página y las letras salen borrosas.
        Width = Math.Max(1, Math.Round(w * scale * density)) / density;
        Height = Math.Max(1, Math.Round(h * scale * density)) / density;
        _surface.Width = Width;
        _surface.Height = Height;
        Redraw();
    }

    /// <summary>Cuartos de vuelta que se le dan solo para mirarla. <see cref="Geometry"/> ya los lleva.</summary>
    public int Turn { get; private set; }

    public void SetGeometry(PageGeometry geometry, int turn = 0)
    {
        if (turn != Turn) { Bitmap?.Dispose(); Bitmap = null; BitmapVersion = -1; DropPart(); }
        (Geometry, Turn) = (geometry.Turned(turn), turn);
        SetScale(Scale, _density);
    }

    public void SetBitmap(PageBitmap page, int version, double scale)
    {
        // A 96 ppp a propósito: Avalonia toma el recorte de origen de DrawImage en píxeles. Con los ppp de la pantalla
        // (120 al 125 % de Windows) pintaba solo el 80 % de la página, estirado, y los recuadros no casaban.
        WriteableBitmap bitmap = ToBitmap(page);
        Bitmap?.Dispose();
        Bitmap = bitmap;
        if (_part is { } part && part.Version != version) DropPart();
        BitmapVersion = version;
        BitmapScale = scale;
        Shown(version);
    }

    /// <summary>Lo arrastrado se queda a la vista hasta que la página nueva está pintada: así no salta atrás un instante.</summary>
    private void Shown(int version)
    {
        if (version != _shown) { Ghost = null; if (!Drawing) Preview = null; }
        _shown = version;
        Redraw();
    }

    public void SetPart(PageBitmap part, PixelRect at, PixelSize all, int version, double scale)
    {
        _part?.Map.Dispose();
        _part = (ToBitmap(part), at, all, version, scale);
        Shown(version);
    }

    /// <summary>Si ese trozo ya está pintado, a esa escala.</summary>
    public bool HasPart(int version, double scale, PixelRect needed) => _part is { } part && part.Version == version && Math.Abs(part.Scale - scale) < 0.001
        && part.At.X <= needed.X && part.At.Y <= needed.Y && part.At.Right >= needed.Right && part.At.Bottom >= needed.Bottom;

    public PixelRect? PartAt => _part?.At;

    public void DropPart()
    {
        if (_part is null) return;
        _part?.Map.Dispose();
        _part = null;
        Redraw();
    }

    internal static WriteableBitmap ToBitmap(PageBitmap page)
    {
        byte[] pixels = Night ? Dark(page.Bgra) : page.Bgra;
        var bitmap = new WriteableBitmap(new PixelSize(page.Width, page.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using ILockedFramebuffer buffer = bitmap.Lock();
        for (int y = 0; y < page.Height; y++)
            System.Runtime.InteropServices.Marshal.Copy(pixels, y * page.Stride, buffer.Address + y * buffer.RowBytes, page.Stride);
        return bitmap;
    }

    /// <summary>Le da la vuelta a la luz sin cambiar el tono: el blanco pasa a gris muy oscuro, el negro a claro, y un azul sigue siendo azul.</summary>
    private static byte[] Dark(byte[] bgra)
    {
        var dark = new byte[bgra.Length];
        for (int k = 0; k + 3 < bgra.Length; k += 4)
        {
            int b = bgra[k], g = bgra[k + 1], r = bgra[k + 2], turn = 255 - Math.Max(b, Math.Max(g, r)) - Math.Min(b, Math.Min(g, r));
            dark[k] = (byte)(30 + (b + turn) * 200 / 255);
            dark[k + 1] = (byte)(30 + (g + turn) * 200 / 255);
            dark[k + 2] = (byte)(30 + (r + turn) * 200 / 255);
            dark[k + 3] = bgra[k + 3];
        }
        return dark;
    }

    /// <summary>El color de la página alrededor de un texto, sacado de lo que hay pintado: el más repetido en el borde de su
    /// recuadro, donde casi no hay letras. Blanco si la página aún no está pintada.</summary>
    public Color PaperAround(Rect box)
    {
        if (Bitmap is null || Night || Bounds.Width < 1) return Colors.White;
        using ILockedFramebuffer buffer = Bitmap.Lock();
        double k = buffer.Size.Width / Bounds.Width;
        int x0 = Math.Clamp((int)((box.Left - 1) * k), 0, buffer.Size.Width - 1), x1 = Math.Clamp((int)((box.Right + 1) * k), 0, buffer.Size.Width - 1);
        int y0 = Math.Clamp((int)((box.Top - 1) * k), 0, buffer.Size.Height - 1), y1 = Math.Clamp((int)((box.Bottom + 1) * k), 0, buffer.Size.Height - 1);
        var seen = new Dictionary<int, (int Count, uint First)>();
        void See(int x, int y)
        {
            uint pixel = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(buffer.Address + y * buffer.RowBytes + x * 4);
            int key = (int)((pixel >> 4 & 0xF) | (pixel >> 8 & 0xF0) | (pixel >> 12 & 0xF00));
            seen[key] = seen.TryGetValue(key, out var known) ? (known.Count + 1, known.First) : (1, pixel);
        }
        for (int x = x0; x <= x1; x++) { See(x, y0); See(x, y1); }
        for (int y = y0; y <= y1; y++) { See(x0, y); See(x1, y); }
        uint best = seen.Values.MaxBy(v => v.Count).First;
        return Color.FromRgb((byte)(best >> 16), (byte)(best >> 8), (byte)best);
    }

    /// <summary>Que se vuelva a pintar, sin dejarla en blanco mientras.</summary>
    public void Outdate()
    {
        BitmapVersion = -1;
        if (_part is { } part) _part = part with { Version = -1 };
    }

    public void DropBitmap()
    {
        Bitmap?.Dispose();
        Bitmap = null;
        BitmapVersion = -1;
        DropPart();
        Redraw();
    }

    /// <summary>Recuadro de un bloque en coordenadas de este control (DIP).</summary>
    public Rect ToRect(PdfContentBounds b)
    {
        var (x0, y0) = Geometry.ToDevice(b.Left + Geometry.CropLeft, b.Top + Geometry.CropBottom, Scale);
        var (x1, y1) = Geometry.ToDevice(b.Right + Geometry.CropLeft, b.Bottom + Geometry.CropBottom, Scale);
        return new Rect(new Point(Math.Min(x0, x1), Math.Min(y0, y1)), new Point(Math.Max(x0, x1), Math.Max(y0, y1)));
    }

    public EditableBlock? HitTest(Point point)
    {
        if (Blocks is null) return null;
        if (Preferred is { } chosen && ToRect(chosen.Bounds).Inflate(3).Contains(point)) return chosen;
        EditableBlock? best = null;
        double bestArea = double.MaxValue;
        foreach (EditableBlock block in Blocks)
        {
            Rect rect = ToRect(block.Bounds).Inflate(3);
            if (!rect.Contains(point)) continue;
            double area = rect.Width * rect.Height;
            if (area < bestArea) { best = block; bestArea = area; }
        }
        return best;
    }

    /// <summary>Ocupa casi toda la página: se elige desde el menú, para que no se lleve todos los clics.</summary>
    public bool IsBackdrop(PageObject path) => path.Bounds.Width * path.Bounds.Height > 0.85 * Geometry.Width * Geometry.Height;

    /// <summary>La imagen o el recuadro más pequeño bajo el ratón. Uno sin relleno solo se coge por su borde.</summary>
    public PageObject? ObjectAt(Point point)
    {
        PageObject? best = null;
        double bestArea = double.MaxValue;
        foreach (PageObject o in Images.Concat(Paths))
        {
            Rect r = ToRect(o.Bounds);
            if (o.Kind == PageObjectKind.Path)
            {
                // Una línea fina se coge con holgura.
                if (IsBackdrop(o) || !r.Inflate(3).Contains(point)) continue;
                if (o.Look is { Fill: null } && r.Width > 14 && r.Height > 14 && r.Deflate(5 + o.Look.Width * Scale).Contains(point)) continue;
            }
            else if (!r.Contains(point)) continue;
            double area = Math.Max(1, r.Width) * Math.Max(1, r.Height);
            if (area < bestArea) (best, bestArea) = (o, area);
        }
        return best;
    }

    /// <summary>Si dos recuadros se tocan, aunque uno sea una línea sin grosor.</summary>
    public static bool Touches(Rect a, Rect b) => a.Left <= b.Right && b.Left <= a.Right && a.Top <= b.Bottom && b.Top <= a.Bottom;

    /// <summary>Los otros textos que hay impresos en ese punto.</summary>
    public IEnumerable<EditableBlock> Under(Point point, EditableBlock but) =>
        but.Over.Count == 0 || Blocks is null ? [] : Blocks.Where(b => !ReferenceEquals(b, but) && b.Over.Count > 0 && ToRect(b.Bounds).Inflate(3).Contains(point));

    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.Parse("#2E1473E6")), 1);
    private static readonly IPen GridStrongPen = new Pen(new SolidColorBrush(Color.Parse("#661473E6")), 1);
    private static readonly IPen RulerPen = new Pen(Paleta.RulerLine, 1);

    private static readonly IPen GuidePen = new Pen(new SolidColorBrush(Color.Parse("#00A0B8")), 1), GuideChosenPen = new Pen(new SolidColorBrush(Color.Parse("#00A0B8")), 2.5);
    private static readonly IPen AlignedPen = new Pen(new SolidColorBrush(Color.Parse("#E91E8C")), 1);

    private void PaintGuides(DrawingContext context, Rect bounds)
    {
        foreach (var (vertical, at, chosen) in Guides?.Invoke() ?? [])
            context.DrawLine(chosen ? GuideChosenPen : GuidePen, vertical ? new Point(at, 0) : new Point(0, at), vertical ? new Point(at, bounds.Height) : new Point(bounds.Width, at));
    }

    /// <summary>Un cuadro cada tantos milímetros (un centímetro, de fábrica), y más marcado cada cinco.</summary>
    private void PaintGrid(DrawingContext context, Rect bounds)
    {
        double cm = GridStep * 72 / 25.4 * Scale;
        if (Math.Max(bounds.Width, bounds.Height) > 2000 * cm || cm < 3) return; // en un plano enorme o muy de lejos solo sería una mancha
        for (int i = 1; i * cm < bounds.Width; i++) context.DrawLine(i % 5 == 0 ? GridStrongPen : GridPen, new Point(i * cm, 0), new Point(i * cm, bounds.Height));
        for (int i = 1; i * cm < bounds.Height; i++) context.DrawLine(i % 5 == 0 ? GridStrongPen : GridPen, new Point(0, i * cm), new Point(bounds.Width, i * cm));
    }

    /// <summary>En centímetros, desde la esquina de arriba a la izquierda, sobre el borde de la página.</summary>
    private void PaintRulers(DrawingContext context, Rect bounds)
    {
        const double thick = 16;
        double mm = 72 / 25.4 * Scale;
        int step = mm >= 3 ? 1 : mm >= 1 ? 5 : 10;
        if (Math.Max(bounds.Width, bounds.Height) > 20_000 * mm) return;
        context.DrawRectangle(Paleta.RulerFill, null, new Rect(0, 0, bounds.Width, thick));
        context.DrawRectangle(Paleta.RulerFill, null, new Rect(0, thick, thick, Math.Max(0, bounds.Height - thick)));
        for (int i = step; i * mm < Math.Max(bounds.Width, bounds.Height); i += step)
        {
            double at = i * mm, tick = i % 10 == 0 ? 7 : i % 5 == 0 ? 5 : 3;
            if (at < bounds.Width) context.DrawLine(RulerPen, new Point(at, thick - tick), new Point(at, thick));
            if (at < bounds.Height && at > thick) context.DrawLine(RulerPen, new Point(thick - tick, at), new Point(thick, at));
            if (i % 10 != 0 || mm * 10 < 14 && i % 50 != 0) continue;
            var number = new FormattedText((i / 10).ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 9, Paleta.RulerText);
            if (at < bounds.Width) context.DrawText(number, new Point(at + 2, 0));
            if (at < bounds.Height && at > thick) context.DrawText(number, new Point(1, at + 1));
        }
    }

    internal void Paint(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.DrawRectangle(Night ? NightPaper : Brushes.White, ShadowPen, bounds.Inflate(0.5));
        if (Bitmap is not null)
        {
            // A la medida justa se copia tal cual. Mientras llega la nueva, tras un cambio de tamaño, se estira la que hay.
            bool exact = Math.Abs(Bitmap.PixelSize.Width - bounds.Width * _density) < 0.5 && Math.Abs(Bitmap.PixelSize.Height - bounds.Height * _density) < 0.5;
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = exact ? BitmapInterpolationMode.None : BitmapInterpolationMode.MediumQuality }))
                context.DrawImage(Bitmap, new Rect(0, 0, Bitmap.PixelSize.Width, Bitmap.PixelSize.Height), bounds);
        }
        if (_part is { } part)
        {
            // Su sitio, en proporción: al cambiar de zoom se estira en él mientras llega el nuevo.
            double kx = bounds.Width / part.All.Width, ky = bounds.Height / part.All.Height;
            bool same = Math.Abs(kx * _density - 1) < 1e-6 && Math.Abs(ky * _density - 1) < 1e-6;
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = same ? BitmapInterpolationMode.None : BitmapInterpolationMode.MediumQuality }))
                context.DrawImage(part.Map, new Rect(0, 0, part.Map.PixelSize.Width, part.Map.PixelSize.Height), new Rect(part.At.X * kx, part.At.Y * ky, part.At.Width * kx, part.At.Height * ky));
        }
        Fields?.Invoke(context);
        foreach (PdfContentBounds b in Found) context.DrawRectangle(b == CurrentFound ? CurrentFoundFill : FoundFill, null, FromUser(b));
        foreach (PdfContentBounds b in SelectedText) context.DrawRectangle(TextSelectionFill, null, FromUser(b));
        if (ShowBlocks)
            foreach (PageObject image in Images)
                if (Outlines || ReferenceEquals(image, HoverImage)) context.DrawRectangle(ReferenceEquals(image, HoverImage) ? HoverFill : null, ReferenceEquals(image, HoverImage) ? HoverPen : ImagePen, ToRect(image.Bounds));
        if (ShowBlocks)
        {
            bool few = Outlines && Paths.Count <= MostOutlines;
            foreach (PageObject path in Paths)
            {
                bool hover = ReferenceEquals(path, HoverImage);
                if (!hover && (!few || IsBackdrop(path))) continue;
                Rect r = ToRect(path.Bounds);
                // Las rayas de una tabla ya se ven: con marcarlas al pasar por encima basta.
                if (hover) context.DrawRectangle(HoverFill, HoverPen, r.Inflate(1.5));
                else if (r.Width > 14 && r.Height > 10) context.DrawRectangle(null, PathPen, r);
            }
        }
        if (ShowBlocks && Blocks is not null)
        {
            foreach (EditableBlock block in Blocks)
            {
                if (ReferenceEquals(block, Editing)) continue;
                Rect rect = ToRect(block.Bounds).Inflate(2);
                if (ReferenceEquals(block, Hover)) context.DrawRectangle(HoverFill, HoverPen, rect);
                else if (Outlines) context.DrawRectangle(null, BlockPen, rect);
            }
        }
        if (Ghost is { } ghost && Bitmap is not null && ghost.From.Width > 0.5 && ghost.From.Height > 0.5)
        {
            double k = Bitmap.PixelSize.Width / Math.Max(1, Bounds.Width);
            using (context.PushOpacity(0.75))
                context.DrawImage(Bitmap, new Rect(ghost.From.X * k, ghost.From.Y * k, ghost.From.Width * k, ghost.From.Height * k), ghost.To);
        }
        if (PicksShift != default && Bitmap is not null)
        {
            double k = Bitmap.PixelSize.Width / Math.Max(1, Bounds.Width);
            using (context.PushOpacity(0.75))
                foreach (Rect r in Picks)
                    if (r.Intersect(bounds) is { Width: > 0.5, Height: > 0.5 } seen) context.DrawImage(Bitmap, new Rect(seen.X * k, seen.Y * k, seen.Width * k, seen.Height * k), seen.Translate(PicksShift));
        }
        if (Grid) PaintGrid(context, bounds);
        Zones?.Invoke(context);
        Preview?.Invoke(context);
        if (Caught is { } caught) DrawCaught(context, caught.At, caught.Kind);
        if (Rulers) { PaintRulers(context, bounds); PaintGuides(context, bounds); }
        foreach (var (from, to) in Aligned) context.DrawLine(AlignedPen, from, to);
        foreach (Rect r in Picks) context.DrawRectangle(FrameFill, SelectionPen, r.Translate(PicksShift).Inflate(1));
        if (Frame is { } frame) context.DrawRectangle(frame.Crossing ? CrossingFill : FrameFill, frame.Crossing ? CrossingPen : SelectionPen, frame.Box);
        if (Selection is { } selected)
        {
            context.DrawRectangle(null, SelectionPen, selected.Inflate(HandlesOut));
            for (int i = 0; i < Handles.Count; i++)
            {
                if (ShownHandle(i) is not { } h) continue;
                bool hot = i == _hot;
                double half = hot ? 5 : 4;
                if (FirstSmall >= 0 && i >= FirstSmall) context.DrawEllipse(hot ? Brushes.White : HandleFill, HalfPen, h, 2.5, 2.5);
                else context.DrawRectangle(i == Marked ? Paleta.AccentBrush : hot ? Brushes.White : HandleFill, hot ? SelectionPen : HandlePen, new Rect(h.X - half, h.Y - half, half * 2, half * 2), 1, 1);
            }
        }
    }
}

/// <summary>El dibujo de la página (Avalonia 12 no deja redefinir el Render de un panel).</summary>
internal sealed class PageSurface(PageView owner) : Control
{
    public override void Render(DrawingContext context) => owner.Paint(context);
}

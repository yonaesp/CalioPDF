using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Documents;

namespace CalioPdf.App.Views;

/// <summary>Lo que se hace marcando zonas en la página: tachar datos y recortar. Primero se marca y se ve; después se aplica.</summary>
public sealed partial class MainWindow
{
    private sealed class ZoneMode(string title, string hint, string apply)
    {
        public string Title { get; } = title;
        public string Hint { get; } = hint;
        public string Apply { get; } = apply;
        /// <summary>Se pueden marcar varias; si no, cada una sustituye a la anterior.</summary>
        public bool Many { get; init; }
        /// <summary>Lo de fuera de la zona se ve apagado (recortar), en vez de la zona rellena (tachar).</summary>
        public bool DimOutside { get; init; }
        /// <summary>Se aplica nada más marcarla, sin botón.</summary>
        public bool Immediate { get; init; }
        /// <summary>Lo marcado y sin aplicar se avisa antes de guardar, imprimir o enviar: quien tacha cree que ya está tapado.</summary>
        public bool Warns { get; init; }
        /// <summary>Al volver a la herramienta, lo marcado sigue ahí.</summary>
        public bool Keeps { get; init; }
        /// <summary>No cambia el documento.</summary>
        public bool OnlyLooks { get; init; }
        public Action<StackPanel>? Options { get; init; }
        /// <summary>Las opciones ya enseñan las zonas una a una.</summary>
        public bool Lists { get; init; }
        /// <summary>En puntos: con un clic sin arrastrar se pone de este tamaño.</summary>
        public (double Width, double Height)? DefaultSize { get; init; }
        public Action<(int Page, PdfContentBounds Area)>? Added { get; init; }
        /// <summary>Se marcan puntos, con un clic y con el imán, en vez de zonas.</summary>
        public Func<PageView, Point, Task>? Click { get; init; }
        /// <summary>Lo que se enseña encima de la página, con <see cref="Click"/>.</summary>
        public Action<PageView, DrawingContext>? Draw { get; init; }
        public required Func<IReadOnlyList<(int Page, PdfContentBounds Area)>, Task<bool>> Run { get; init; }
        /// <summary>En el espacio de usuario del PDF: siguen en su sitio al cambiar el zoom.</summary>
        public List<(int Page, PdfContentBounds Area)> Zones { get; } = [];
    }

    private ZoneMode? _zone;
    // Las zonas van por número de página: si las páginas cambian de sitio, dejan de valer.
    private IReadOnlyList<int> _zonePages = [];
    /// <summary>De qué documento son: al cambiar de pestaña, el de delante ya es otro.</summary>
    private Core.Documents.DocumentSession? _zoneOf;

    private static readonly IBrush ZoneFill = new SolidColorBrush(Color.Parse("#55C62828"));
    private static readonly IPen ZonePen = new Pen(new SolidColorBrush(Color.Parse("#C62828")), 1.5);
    private static readonly IBrush OutsideFill = new SolidColorBrush(Color.Parse("#80303030"));

    private async Task StartZoneAsync(ZoneMode mode)
    {
        if (_session is null) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!mode.OnlyLooks && !_session.CanModify) { SetStatus(LockedMessage, Paleta.Bad); return; }
        if (!await CommitAllAsync()) return;
        if (_tool != Tool.Select) SetTool(Tool.Select);
        StopPlacing();
        StopZone();
        Pick(null);
        ClearTextSelection();
        if (!mode.OnlyLooks) Straighten();
        (_zone, _zonePages, _zoneOf) = (mode, _session.PageIds, _session);
        SetStatus(mode.Hint);
        ShowZones();
    }

    private void StopZone()
    {
        if (_zone is not { } left) return;
        // Son muchas marcas: al volver a «Tachar zonas» siguen ahí.
        if (left is { Warns: true, Keeps: true, Zones.Count: > 0 } && left != _struck && _zoneOf is { } session) _strikesLeft = (session, _zonePages, [.. left.Zones]);
        _zone = null;
        DropMagnet();
        foreach (PageView page in _pages) { page.Zones = null; SetCursor(page, StandardCursorType.Arrow); page.Redraw(); }
        UpdatePanel();
    }

    private void ShowZones()
    {
        if (_zone is not { } mode) return;
        foreach (PageView page in _pages)
        {
            PageView own = page;
            if (mode.Draw is { } draw) { page.Zones = context => draw(own, context); page.Redraw(); continue; }
            PdfContentBounds[] areas = [.. mode.Zones.Where(z => z.Page == own.PageIndex).Select(z => z.Area)];
            page.Zones = areas.Length == 0 ? null : context =>
            {
                foreach (PdfContentBounds area in areas)
                {
                    Rect r = own.FromUser(area);
                    if (!mode.DimOutside) { context.DrawRectangle(ZoneFill, ZonePen, r); continue; }
                    double w = own.Width, h = own.Height;
                    foreach (Rect side in (Rect[])[new(0, 0, w, r.Top), new(0, r.Bottom, w, Math.Max(0, h - r.Bottom)), new(0, r.Top, r.Left, r.Height), new(r.Right, r.Top, Math.Max(0, w - r.Right), r.Height)])
                        context.DrawRectangle(OutsideFill, null, side);
                    context.DrawRectangle(null, new Pen(Paleta.AccentBrush, 1.5), r);
                }
            };
            page.Redraw();
        }
        UpdatePanel();
    }

    private async Task FinishZoneAsync(Drag drag)
    {
        PageView page = drag.Page;
        page.Preview = null;
        page.Redraw();
        if (_zone is not { } mode || drag.Points.Count < 2 && mode.DefaultSize is null) return;
        Point a = drag.Points[0], b = drag.Points[^1];
        var rect = new Rect(new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
        if (rect.Width < 4 || rect.Height < 4)
        {
            if (mode.DefaultSize is not { } size) return;
            rect = new Rect(a.X, a.Y - size.Height * page.Scale / 2, size.Width * page.Scale, size.Height * page.Scale);
        }
        if (!mode.Many) mode.Zones.Clear();
        mode.Zones.Add((page.PageIndex, page.ToUser(rect)));
        // Lo que se dijo de dejar sin tachar era lo que había entonces.
        _leftUnstruck = null;
        mode.Added?.Invoke(mode.Zones[^1]);
        ShowZones();
        if (mode.Immediate) await ApplyZonesAsync();
    }

    private async Task ApplyZonesAsync()
    {
        if (_zone is not { Zones.Count: > 0 } mode) { SetStatus(T("Marca antes una zona, arrastrando en la página.")); return; }
        if (!await mode.Run([.. mode.Zones])) return;
        _struck = mode;
        if (_zone == mode) StopZone();
    }

    private void BuildZonePanel(StackPanel panel, ZoneMode mode)
    {
        panel.Children.Add(Heading(mode.Title));
        panel.Children.Add(Muted(mode.Hint));
        mode.Options?.Invoke(panel);
        if (mode.Many && mode.Zones.Count > 0 && !mode.Lists)
            panel.Children.Add(WideButton(Icons.Undo, T($"Quitar la última ({mode.Zones.Count})"), () => { mode.Zones.RemoveAt(mode.Zones.Count - 1); ShowZones(); }));
        var apply = new Button { Content = mode.Apply, Background = Paleta.AccentBrush, Foreground = Brushes.White, Padding = new Thickness(16, 6), IsEnabled = mode.Zones.Count > 0, IsVisible = !mode.Immediate };
        apply.Click += (_, _) => _ = ApplyZonesAsync();
        var cancel = new Button { Content = T("Cancelar"), Padding = new Thickness(16, 6) };
        cancel.Click += (_, _) => { StopZone(); SetStatus(""); };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, apply } });
    }

    /// <summary>El motor cuenta desde la esquina de la parte visible.</summary>
    private static PdfContentBounds InEngine(PageView page, PdfContentBounds b) =>
        new(b.Left - page.Geometry.CropLeft, b.Bottom - page.Geometry.CropBottom, b.Right - page.Geometry.CropLeft, b.Top - page.Geometry.CropBottom);

    private async Task<bool> SignedChangeAcceptedAsync()
    {
        if (_session is not { IsSigned: true } session || _signedAccepted == session) return true;
        if (await Dialogs.AskAsync(this, T("Documento firmado"), T("Este PDF lleva firma digital. Si lo cambias, la firma deja de valer. ¿Seguir?"), T("Seguir"), T("Cancelar")) != T("Seguir")) return false;
        _signedAccepted = session;
        // Con la pregunta delante se puede haber pasado a otro documento.
        return session == _session;
    }

    // ───────────────────────── Recortar a mano ─────────────────────────

    private async Task CropByHandAsync()
    {
        string[] which = [T("Solo esta página"), T("Todas"), T("Las pares"), T("Las impares")];
        int chosen = 0;
        await StartZoneAsync(new ZoneMode(T("Recortar"), T("Arrastra para marcar la parte que se queda."), T("Recortar"))
        {
            DimOutside = true,
            Options = panel =>
            {
                var pages = new ComboBox { ItemsSource = which, SelectedIndex = chosen, HorizontalAlignment = HorizontalAlignment.Stretch };
                pages.SelectionChanged += (_, _) => chosen = Math.Max(0, pages.SelectedIndex);
                panel.Children.Add(pages);
            },
            Run = async zones =>
            {
                if (ToolCatalog.Find("recortar-márgenes") is not { } tool || zones[0].Page >= _pages.Count) return false;
                PageView page = _pages[zones[0].Page];
                Rect r = page.FromUser(zones[0].Area);
                string Mm(double dip) => Math.Max(0, dip / page.Scale * 25.4 / 72).ToString("0.##", CultureInfo.InvariantCulture);
                var values = tool.Defaults();
                (values["modo"], values["izquierda"], values["arriba"], values["derecha"], values["abajo"]) = ("medida", Mm(r.Left), Mm(r.Top), Mm(page.Width - r.Right), Mm(page.Height - r.Bottom));
                values["páginas"] = chosen switch { 0 => $"{page.PageIndex + 1}", 2 => "pares", 3 => "impares", _ => "" };
                if (await RunToolAsync(tool, values, text => Avalonia.Threading.Dispatcher.UIThread.Post(() => SetStatus(text)), CancellationToken.None) is not { } problem) return true;
                SetStatus(T($"No se pudo: {problem}"), Paleta.Bad);
                return false;
            }
        });
    }
}

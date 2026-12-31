using System.Globalization;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Types.Units;
using CalioPdf.Core.Creation.Cad;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Core.Creation;

/// <summary>Planos de AutoCAD (DWG y DXF) a PDF, sin AutoCAD: cada presentación, en su hoja y a su tamaño; si no hay ninguna, el modelo entero a una escala redonda.</summary>
public static class Drawings
{
    public static readonly string[] Extensions = [".dwg", ".dxf"];
    private const double Mm = 72 / 25.4;
    /// <summary>El valor de PSLTSCALE con el que las rayas se miden en el papel.</summary>
    private const int PerWindow = 1;
    private static readonly double[] Scales = [1, 2, 2.5, 5, 10, 20, 25, 50, 75, 100, 150, 200, 250, 300, 400, 500, 750, 1000, 1250, 1500, 2000, 2500, 3000, 4000, 5000, 7500, 10000, 15000, 20000, 25000, 50000, 100000, 200000, 250000, 500000, 1000000];

    private sealed record Page(string Name, double Width, double Height, Action<Pen> Draw) { public List<(double L, double B, double R, double T, MeasureScale Scale)> Views { get; } = []; }

    public static (byte[] Pdf, string? Note) ToPdf(string path, FontResolver fonts, ImportOptions options, string title, CancellationToken cancel = default)
    {
        CadDocument drawing = Read(path);
        var painter = new Painter(drawing, new Writing(fonts), Path.GetDirectoryName(Path.GetFullPath(path)), cancel);
        var notes = new List<string>();
        List<Page> pages = [];
        foreach (Layout layout in drawing.Layouts.Where(l => l.IsPaperSpace && l.AssociatedBlock is not null).OrderBy(l => l.TabOrder))
            if (Sheet(layout, drawing, painter) is { } page) pages.Add(page);
        if (pages.Count == 0) pages.Add(Model(drawing, painter, options, notes) ?? throw new NotSupportedException(T("el plano está vacío, o lo que tiene está en capas apagadas.")));

        var builder = new PdfDocumentBuilder().SetMetadata(new PdfDocumentMetadata { Title = title, Producer = Brand.Name, Creator = Brand.Name });
        for (int i = 0; i < pages.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var content = new PdfContentStreamBuilder();
            content.SetLineJoin(PdfLineJoin.Round);
            var pen = new Pen(content);
            painter.Pen = pen;
            pages[i].Draw(pen);
            pen.Layer(null);
            builder.AddPage(pages[i].Width, pages[i].Height, content);
            if (pages.Count > 1) builder.AddBookmark(pages[i].Name, i, 0, new PdfBookmarkOptions { Destination = PdfDestination.At(top: pages[i].Height) });
        }
        if (painter.Missing.Count > 0) notes.Add(T($"No se han podido dibujar: {string.Join(", ", painter.Missing.OrderByDescending(m => m.Value).Select(m => $"{m.Key} ({m.Value})"))}."));
        if (painter.Taken.Count > 0) notes.Add(T($"Lleva dentro imágenes que estaban en la carpeta del plano: {string.Join(", ", painter.Taken.Take(8).Select(Documents.ForeignFile.SafeName))}{(painter.Taken.Count > 8 ? "…" : "")}."));
        return (Measured(builder.Build(), pages), notes.Count == 0 ? null : string.Join(' ', notes));
    }

    private static CadDocument Read(string path)
    {
        try
        {
            using FileStream file = File.OpenRead(path);
            if (Path.GetExtension(path).Equals(".dwg", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new DwgReader(file);
                return reader.Read();
            }
            using var dxf = new DxfReader(file);
            return dxf.Read();
        }
        catch (Exception e) when (e is EndOfStreamException or not (IOException or UnauthorizedAccessException or OutOfMemoryException or OperationCanceledException))
        {
            throw new NotSupportedException(T("el plano está dañado o es de una versión de AutoCAD que no se sabe leer. Guárdalo en AutoCAD como DXF 2018 y prueba otra vez."), e);
        }
    }

    // ---------- el modelo ----------

    private static Page? Model(CadDocument drawing, Painter painter, ImportOptions options, List<string> notes)
    {
        List<Entity> all = [.. drawing.ModelSpace.GetSortedEntities()];
        var boxes = new List<(double L, double B, double R, double T)>();
        painter.Pen = new Pen(null);
        foreach (Entity e in all)
        {
            painter.Pen.Reset();
            painter.Draw(e, Place.Same);
            if (painter.Pen.Any) boxes.Add((painter.Pen.L, painter.Pen.B, painter.Pen.R, painter.Pen.T));
        }
        if (boxes.Count == 0) return null;
        var (l, b, r, t) = Bounds(boxes, out int far);
        if (far > 0) notes.Add(T($"Hay objetos sueltos muy lejos del dibujo, y no salen en la hoja: {far}."));
        double w = Math.Max(r - l, 1e-6), h = Math.Max(t - b, 1e-6);

        // Si no se ha elegido papel, A3: en un A4 un plano no se lee.
        (double paperW, double paperH) = Creation.Sheet.Paper(options.Paper.Length == 0 ? "a3" : options.Paper);
        (paperW, paperH) = (paperW / Mm, paperH / Mm);
        if (options.Orientation == "horizontal" || options.Orientation != "vertical" && w > h) (paperW, paperH) = (Math.Max(paperW, paperH), Math.Min(paperW, paperH));
        else (paperW, paperH) = (Math.Min(paperW, paperH), Math.Max(paperW, paperH));
        double margin = Math.Clamp(options.Margin > 0 ? options.Margin : 7, 0, paperW / 4);
        double fit = Math.Min((paperW - 2 * margin) / w, (paperH - 2 * margin) / h);
        double perUnit = Millimetres(drawing.Header.InsUnits);
        double scale = fit;
        MeasureScale? measure = null;
        if (perUnit > 0)
        {
            // La escala redonda que quepa; un detalle más pequeño que el papel se amplía.
            double exact = perUnit / fit;
            double round = Scales.FirstOrDefault(s => s >= exact * 0.9999, exact);
            if (exact < 1) round = 1 / Math.Max(1, Math.Floor(1 / exact));
            scale = perUnit / round;
            measure = ScaleOf(drawing.Header.InsUnits, scale);
            notes.Add(round >= 1 ? T($"Escala 1:{round.ToString("0.##", CultureInfo.CurrentCulture)}, contando que el plano está en {UnitName(drawing.Header.InsUnits)}.") : T($"Escala {1 / round:0}:1, contando que el plano está en {UnitName(drawing.Header.InsUnits)}."));
        }
        double k = scale * Mm, width = paperW * Mm, height = paperH * Mm;
        Place place = Place.Move(new(width / 2 - (l + r) / 2 * k, height / 2 - (b + t) / 2 * k)).Of(Place.Size(k, k, k));
        var page = new Page(T("Modelo"), width, height, pen =>
        {
            (painter.DashUnit, painter.DashView) = (1, 1);
            foreach (Entity e in all) painter.Draw(e, place);
        });
        if (measure is not null) page.Views.Add((0, 0, width, height, measure));
        return page;
    }

    /// <summary>Lo que ocupa el dibujo. Un punto perdido a kilómetros dejaría el plano del tamaño de una mota: si casi todo está junto, se queda con eso.</summary>
    private static (double L, double B, double R, double T) Bounds(List<(double L, double B, double R, double T)> boxes, out int far)
    {
        static (double L, double B, double R, double T) Around(IEnumerable<(double L, double B, double R, double T)> some) =>
            some.Aggregate((L: double.MaxValue, B: double.MaxValue, R: double.MinValue, T: double.MinValue), (a, x) => (Math.Min(a.L, x.L), Math.Min(a.B, x.B), Math.Max(a.R, x.R), Math.Max(a.T, x.T)));
        var whole = Around(boxes);
        far = 0;
        if (boxes.Count < 20) return whole;
        double Middle(IEnumerable<double> v) { double[] s = [.. v.Order()]; return s[s.Length / 2]; }
        double x = Middle(boxes.Select(v => (v.L + v.R) / 2)), y = Middle(boxes.Select(v => (v.B + v.T) / 2));
        double Away((double L, double B, double R, double T) v) => Math.Max(Math.Max(Math.Abs(v.L - x), Math.Abs(v.R - x)), Math.Max(Math.Abs(v.B - y), Math.Abs(v.T - y)));
        double[] sorted = [.. boxes.Select(Away).Order()];
        double most = sorted[(int)(sorted.Length * 0.97)] * 3;
        List<(double L, double B, double R, double T)> near = [.. boxes.Where(v => Away(v) <= most)];
        var core = Around(near);
        if (near.Count == boxes.Count || Math.Max(whole.R - whole.L, whole.T - whole.B) < 12 * Math.Max(core.R - core.L, core.T - core.B)) return whole;
        far = boxes.Count - near.Count;
        return core;
    }

    // ---------- las presentaciones ----------

    private static Page? Sheet(Layout layout, CadDocument drawing, Painter painter)
    {
        List<Entity> own = [.. layout.AssociatedBlock.GetSortedEntities()];
        List<Viewport> windows = [.. own.OfType<Viewport>().Where(v => !v.RepresentsPaper && v.Height > 0 && v.Width > 0 && v.ViewHeight > 0 && !v.Status.HasFlag(ViewportStatusFlags.ViewportOff))];
        double unit = layout.PaperUnits == PlotPaperUnits.Inches ? 25.4 : 1;
        double w = layout.PaperWidth, h = layout.PaperHeight;
        bool turned = layout.PaperRotation is PlotRotation.Degrees90 or PlotRotation.Degrees270;
        if (turned) (w, h) = (h, w);
        PaperMargin m = layout.UnprintableMargin;
        P3 corner = turned ? new(m.Bottom, m.Left) : new(m.Left, m.Bottom);

        List<Entity> model = windows.Count > 0 ? [.. drawing.ModelSpace.GetSortedEntities()] : [];
        void Paper(Place place)
        {
            (painter.DashUnit, painter.DashView) = (1, 1);
            painter.Frozen([]);
            foreach (Entity e in own) if (e is not Viewport) painter.Draw(e, place);
        }
        // Lo que ocupa: el cajetín y las ventanas. Una hoja sin nada no se saca.
        painter.Pen = new Pen(null);
        Paper(Place.Same);
        Pen ink = painter.Pen;
        if (!ink.Any && windows.Count == 0) return null;
        double l = ink.L, b = ink.B, r = ink.R, t = ink.T;
        foreach (Viewport v in windows) (l, b, r, t) = (Math.Min(l, v.Center.X - v.Width / 2), Math.Min(b, v.Center.Y - v.Height / 2), Math.Max(r, v.Center.X + v.Width / 2), Math.Max(t, v.Center.Y + v.Height / 2));

        double k = unit * (layout.PlotType == PlotType.LayoutInformation && layout.PrintScale > 0 && double.IsFinite(layout.PrintScale) ? layout.PrintScale : 1);
        if (w < 20 || h < 20 || w > 20000 || h > 20000) (w, h) = ((r - l) * k + 10, (t - b) * k + 10);
        P3 origin = corner + new P3(layout.PlotOriginX, layout.PlotOriginY);
        const double slack = 3;
        bool Fits(P3 o) => l * k + o.X > -slack && b * k + o.Y > -slack && r * k + o.X < w + slack && t * k + o.Y < h + slack;
        if (!Fits(origin))
        {
            // El origen no era ese (cada trazador lo cuenta a su manera): al centro; y si no cabe, más pequeño.
            if ((r - l) * k > w + slack || (t - b) * k > h + slack) k *= Math.Min((w - 6) / ((r - l) * k), (h - 6) / ((t - b) * k));
            origin = new P3(w / 2 - (l + r) / 2 * k, h / 2 - (b + t) / 2 * k);
        }
        Place place = Place.Size(Mm, Mm, Mm).Of(Place.Move(origin)).Of(Place.Size(k, k, k));
        var page = new Page(layout.Name, w * Mm, h * Mm, pen =>
        {
            foreach (Viewport v in windows)
            {
                if (v.Layer is { } on && (on.Flags.HasFlag(ACadSharp.Tables.LayerFlags.Frozen))) continue;
                pen.Layer(null);
                pen.Save();
                P3 c = Painter.V(v.Center);
                pen.Clip(new Trace().Poly([c + new P3(-v.Width / 2, -v.Height / 2), c + new P3(v.Width / 2, -v.Height / 2), c + new P3(v.Width / 2, v.Height / 2), c + new P3(-v.Width / 2, v.Height / 2)], true), place);
                Place seen = Seen(v);
                painter.Frozen(v.FrozenLayers);
                // Con PSLTSCALE a 1, que es lo normal, las rayas miden lo mismo en todas las ventanas.
                (painter.DashUnit, painter.DashView) = (1, (int)drawing.Header.PaperSpaceLineTypeScaling == PerWindow ? v.Height / v.ViewHeight : 1);
                foreach (Entity e in model) painter.Draw(e, place.Of(seen));
                pen.Layer(null);
                pen.Restore();
            }
            Paper(place);
        });
        foreach (Viewport v in windows.OrderByDescending(v => v.Width * v.Height))
            // Una vista inclinada (una perspectiva) no se puede medir: ahí el plano no dice nada.
            if (Math.Abs(v.ViewDirection.X) + Math.Abs(v.ViewDirection.Y) < 1e-6 * Math.Abs(v.ViewDirection.Z) && ScaleOf(drawing.Header.InsUnits, v.Height / v.ViewHeight * k) is { } measure)
            {
                P3 a = place.At(Painter.V(v.Center) + new P3(-v.Width / 2, -v.Height / 2)), z = place.At(Painter.V(v.Center) + new P3(v.Width / 2, v.Height / 2));
                page.Views.Add((a.X, a.Y, z.X, z.Y, measure));
            }
        return page;
    }

    /// <summary>Del modelo al papel, como lo enseña la ventana: hacia dónde mira, cuánto está girada y a qué escala.</summary>
    private static Place Seen(Viewport v)
    {
        Place eye = Place.Plane(Painter.V(v.ViewDirection));
        // La inversa de un giro es su traspuesta.
        Place look = new(new(eye.Ax.X, eye.Ay.X, eye.Az.X), new(eye.Ax.Y, eye.Ay.Y, eye.Az.Y), new(eye.Ax.Z, eye.Ay.Z, eye.Az.Z), new(0, 0, 0));
        double k = v.Height / v.ViewHeight;
        return Place.Move(Painter.V(v.Center) with { Z = 0 }).Of(Place.Size(k, k, k)).Of(Place.Move(Painter.V(v.ViewCenter) * -1)).Of(Place.Turn(v.TwistAngle)).Of(look).Of(Place.Move(Painter.V(v.ViewTarget) * -1));
    }

    // ---------- unidades ----------

    private static double Millimetres(UnitsType unit) => unit switch
    {
        UnitsType.Millimeters => 1, UnitsType.Centimeters => 10, UnitsType.Decimeters => 100, UnitsType.Meters => 1000, UnitsType.Kilometers => 1e6, UnitsType.Inches => 25.4, UnitsType.Feet => 304.8, _ => 0
    };

    private static string UnitName(UnitsType unit) => unit switch
    {
        UnitsType.Millimeters => T("milímetros"), UnitsType.Centimeters => T("centímetros"), UnitsType.Decimeters => T("decímetros"), UnitsType.Meters => T("metros"), UnitsType.Kilometers => T("kilómetros"), UnitsType.Inches => T("pulgadas"), _ => T("pies")
    };

    /// <summary>Cuánto mide de verdad un punto del papel, con <paramref name="mmPerUnit"/> milímetros de papel por cada unidad del plano.</summary>
    private static MeasureScale? ScaleOf(UnitsType unit, double mmPerUnit)
    {
        double real = Millimetres(unit);
        if (real <= 0 || !(mmPerUnit > 0)) return null;
        double mm = real / mmPerUnit / Mm;
        return unit is UnitsType.Inches ? new MeasureScale(mm / 25.4, "in") : unit is UnitsType.Feet ? new MeasureScale(mm / 304.8, "ft") : unit is UnitsType.Millimeters && mm * Mm < 40 ? new MeasureScale(mm, "mm", 1) : new MeasureScale(mm / 1000, "m");
    }

    /// <summary>La escala, dentro del PDF: al medir, aquí y en Acrobat, sale lo que mide de verdad.</summary>
    private static byte[] Measured(byte[] pdf, List<Page> pages)
    {
        if (pages.All(p => p.Views.Count == 0)) return pdf;
        PdfDocument document = PdfDocument.Open(pdf);
        IReadOnlyList<PageNode> nodes = PdfAccess.Pages(document);
        var update = new PdfIncrementalUpdateBuilder(document);
        for (int i = 0; i < pages.Count; i++)
            if (pages[i].Views.Count > 0)
                update.ReplaceObject(nodes[i].Reference.ObjectNumber, PdfAccess.With(nodes[i].Dictionary, ("VP", new PdfArray(pages[i].Views.Select(v => PdfAccess.Dict(("Type", PdfAccess.N("Viewport")),
                    ("BBox", new PdfArray(new[] { v.L, v.B, v.R, v.T }.Select(n => new PdfReal(Math.Round(n, 2))))), ("Measure", OverlayService.MeasureDictionary(v.Scale))))))));
        return update.Build();
    }

}

using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CSMath;
using KillerPdf.Engine.Authoring;
using CadColor = ACadSharp.Color;

namespace CalioPdf.Core.Creation.Cad;

/// <summary>Dibuja las entidades de un plano. Lo que no sabe dibujar lo cuenta en <see cref="Missing"/>, para decirlo.</summary>
internal sealed class Painter(CadDocument drawing, Writing writing, string? folder, CancellationToken cancel)
{
    /// <summary>Lo que un objeto de dentro de un bloque toma del bloque: la capa, si está en la «0», y el color o la línea «por bloque».</summary>
    private sealed record Heir(Layer? Layer, CadColor Color, LineWeightType Weight, LineType? Line);

    private const int MostDepth = 24, MostHatchLines = 6000;
    // Un plano de verdad, con todas sus ventanas, no llega ni a la décima parte. Un bloque que se repite dentro de otro, y ese dentro de otro, no acabaría nunca.
    private const long Most = 10_000_000;
    private readonly Dictionary<string, PdfOptionalContentGroup> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Spline, List<P3>> _curves = [];
    private HashSet<string> _frozen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Entity> _missed = new(ReferenceEqualityComparer.Instance);
    private long _seen;

    public Dictionary<string, int> Missing { get; } = [];
    /// <summary>Las imágenes de la carpeta del plano que se han metido en el PDF. Se dicen: el plano lo ha podido hacer otro, y la imagen es de quien lo convierte.</summary>
    public SortedSet<string> Taken { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Pen Pen { get; set; } = new(null);
    /// <summary>Puntos de papel por cada unidad de línea discontinua.</summary>
    public double DashUnit { get; set; } = 1;
    /// <summary>Si las rayas se miden en el papel y no en el modelo, lo que hay que descontar de la escala de la ventana.</summary>
    public double DashView { get; set; } = 1;
    public bool Layers { get; set; } = true;

    private void Miss(string what, Entity e) { if (_missed.Add(e)) Missing[what] = Missing.GetValueOrDefault(what) + 1; }

    public static P3 V(XYZ p) => new(p.X, p.Y, p.Z);
    public static P3 V(XY p) => new(p.X, p.Y);

    public void Frozen(IEnumerable<Layer> layers) => _frozen = new(layers.Where(l => l is not null).Select(l => l.Name), StringComparer.OrdinalIgnoreCase);

    private void Step()
    {
        if ((++_seen & 1023) == 0) cancel.ThrowIfCancellationRequested();
        if (_seen > Most) throw new NotSupportedException(T("el plano tiene demasiadas piezas repetidas unas dentro de otras."));
    }

    public void Draw(Entity e, Place place) => Draw(e, place, new Heir(null, new CadColor(7), LineWeightType.Default, null), 0);

    /// <summary>Se ve: ni la capa está apagada, inutilizada o sin imprimir, ni el objeto está escondido.</summary>
    private bool Shows(Entity e, Layer? layer) =>
        !e.IsInvisible && (layer is null || layer.IsOn && !layer.Flags.HasFlag(LayerFlags.Frozen) && layer.PlotFlag && !_frozen.Contains(layer.Name) && !layer.Name.Equals("Defpoints", StringComparison.OrdinalIgnoreCase));

    private void Draw(Entity e, Place place, Heir heir, int depth)
    {
        Step();
        if (depth > MostDepth) return;
        Layer? layer = e.Layer is { } own && (own.Name != "0" || heir.Layer is null) ? own : heir.Layer;
        // La capa de un bloque apagada solo esconde lo que toma su capa; congelada, lo esconde entero.
        if (e is Insert or Dimension ? e.IsInvisible || layer is not null && (layer.Flags.HasFlag(LayerFlags.Frozen) || _frozen.Contains(layer.Name)) : !Shows(e, layer)) return;
        CadColor color = e.Color.IsByLayer ? layer?.Color ?? new CadColor(7) : e.Color.IsByBlock ? heir.Color : e.Color;
        LineWeightType weight = e.LineWeight == LineWeightType.ByLayer ? layer?.LineWeight ?? LineWeightType.Default : e.LineWeight == LineWeightType.ByBlock ? heir.Weight : e.LineWeight;
        LineType? type = Named(e.LineType, "ByLayer") ? layer?.LineType : Named(e.LineType, "ByBlock") ? heir.Line : e.LineType;
        var mine = new Heir(layer, color, weight, type);

        switch (e)
        {
            case TableEntity { Block: null }: Miss(T("tablas"), e); return;
            case Insert insert: Block(insert, place, mine, depth); return;
            case Dimension dimension:
                if (dimension.Block is null) try { dimension.UpdateBlock(); } catch (Exception x) when (x is not OperationCanceledException) { }
                if (dimension.Block is not { } made) { Miss(T("cotas"), e); return; }
                foreach (Entity part in made.Entities) Draw(part, place, mine, depth + 1);
                return;
        }
        if (Layers) Pen.Layer(Group(layer));
        Ink ink = Inked(e, color, weight, type, place);
        switch (e)
        {
            case ACadSharp.Entities.Line line: Pen.Stroke(new Trace().Move(V(line.StartPoint)).Line(V(line.EndPoint)), place, ink); break;
            case Arc arc: Round(arc, arc.StartAngle, arc.EndAngle, place, ink); break;
            case Circle circle: Round(circle, 0, Math.Tau, place, ink); break;
            case Ellipse oval:
            {
                P3 u = V(oval.MajorAxisEndPoint), v = V(oval.Normal).Unit.Cross(u) * oval.RadiusRatio;
                double from = oval.StartParameter, to = oval.EndParameter;
                if (to <= from + 1e-9) to += Math.Tau;
                Pen.Stroke(new Trace().Arc(V(oval.Center), u, v, from, to), place, ink);
                break;
            }
            case Spline spline: if (Curve(spline) is { Count: > 1 } points) Pen.Stroke(new Trace().Poly(points), place, ink); else Miss(T("curvas"), e); break;
            case PolyfaceMesh mesh:
            {
                List<P3> corners = [.. mesh.Vertices.Select(x => V(x.Location))];
                foreach (VertexFaceRecord face in mesh.Faces)
                {
                    List<P3> around = [.. new[] { face.Index1, face.Index2, face.Index3, face.Index4 }.Where(i => i != 0 && Math.Abs(i) <= corners.Count).Select(i => corners[Math.Abs(i) - 1])];
                    if (around.Count > 1) Pen.Stroke(new Trace().Poly(around, true), place, ink);
                }
                break;
            }
            case PolygonMesh net: Pen.Stroke(new Trace().Poly(net.Vertices.Select(x => V(x.Location))), place, ink); break;
            case Polyline3D rope: Pen.Stroke(new Trace().Poly(rope.Vertices.Select(x => V(x.Location)), rope.IsClosed), place, ink); break;
            case LwPolyline poly:
                Poly([.. poly.Vertices.Select(x => (V(x.Location) with { Z = poly.Elevation }, x.Bulge, x.StartWidth > 0 || x.EndWidth > 0 ? x.StartWidth : poly.ConstantWidth, x.StartWidth > 0 || x.EndWidth > 0 ? x.EndWidth : poly.ConstantWidth))],
                    poly.IsClosed, place.Of(Place.Plane(V(poly.Normal))), ink);
                break;
            case Polyline2D poly:
                // Los puntos de control de una curva ajustada no se dibujan: solo los de la curva.
                Poly([.. poly.Vertices.Where(x => !x.Flags.HasFlag(VertexFlags.SplineFrameControlPoint)).Select(x => (V(x.Location), x.Bulge, x.StartWidth, x.EndWidth))], poly.IsClosed, place.Of(Place.Plane(V(poly.Normal))), ink);
                break;
            case Solid solid:
            {
                P3 a = V(solid.FirstCorner), b = V(solid.SecondCorner), c = V(solid.ThirdCorner), d = V(solid.FourthCorner);
                Pen.Fill(new Trace().Poly([a, b, d, c], true), place.Of(Place.Plane(V(solid.Normal))), ink.Rgb);
                break;
            }
            case Face3D face: Pen.Stroke(new Trace().Poly([V(face.FirstCorner), V(face.SecondCorner), V(face.ThirdCorner), V(face.FourthCorner)], true), place, ink); break;
            case Hatch hatch: Fill(hatch, place, ink); break;
            case AttributeDefinition: break;
            case AttributeEntity { MText: { } several } when several.Value.Length > 0: Text(several, place, color, mine); break;
            case TextEntity text: Text(text, place, ink.Rgb); break;
            case MText text: Text(text, place, color, mine); break;
            case Leader leader: Pointer([.. leader.Vertices.Select(V)], leader.ArrowHeadEnabled ? leader.Style.ArrowSize * Factor(leader.Style.ScaleFactor) : 0, place, ink); break;
            case MultiLeader leader: Balloon(leader, place, mine, ink, depth); break;
            case MLine line: Several(line, place, ink); break;
            case Point point:
            {
                double r = 0.15 * 72 / 25.4 / Math.Max(1e-12, place.Scale);
                if (drawing.Header.PointDisplayMode != 1) Pen.Fill(new Trace().Arc(V(point.Location), new(r, 0), new(0, r), 0, Math.Tau).Close(), place, ink.Rgb);
                break;
            }
            case Wipeout hole: Cover(hole, place); break;
            case Viewport or Seqend: break;
            case RasterImage picture: if (!Picture(picture, place)) Miss(T("imágenes que no están en su carpeta"), e); break;
            case Ray or XLine: Miss(T("líneas de construcción"), e); break;
            case PdfUnderlay: Miss(T("PDF o planos de fondo"), e); break;
            case Ole2Frame: Miss(T("objetos de Office"), e); break;
            case Solid3D or ACadSharp.Entities.Region or CadBody or Mesh: Miss(T("sólidos en 3D"), e); break;
            default: Miss(T("objetos de otros programas"), e); break;
        }
    }

    private static bool Named(LineType? type, string name) => type is null || type.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
    private static double Factor(double k) => k > 0 && double.IsFinite(k) ? k : 1;

    private PdfOptionalContentGroup? Group(Layer? layer)
    {
        if (layer is null || string.IsNullOrWhiteSpace(layer.Name)) return null;
        if (!_groups.TryGetValue(layer.Name, out PdfOptionalContentGroup? group)) _groups[layer.Name] = group = new PdfOptionalContentGroup(layer.Name);
        return group;
    }

    /// <summary>El color, para papel blanco: el blanco de la pantalla de AutoCAD se imprime en negro.</summary>
    private static int Rgb(CadColor color)
    {
        if (!color.IsTrueColor && color.Index is 7 or 0 or 256 or 255) return 0;
        int rgb = color.R << 16 | color.G << 8 | color.B;
        return rgb >= 0xFAFAFA && color.R > 249 && color.G > 249 && color.B > 249 ? 0 : rgb;
    }

    private Ink Inked(Entity e, CadColor color, LineWeightType weight, LineType? type, Place place)
    {
        double mm = (short)weight switch { < 0 => 0.25, 0 => 0.09, var w => w / 100.0 };
        IReadOnlyList<double>? dash = null;
        if (type is not null && type.Segments.Any(s => s.Length < 0))
        {
            // Rayas y huecos alternados, empezando por raya; un punto es una raya muy corta.
            double k = Factor(drawing.Header.LineTypeScale) * Factor(e.LineTypeScale) * place.Scale / DashView * DashUnit, dot = Math.Max(0.5, mm * 72 / 25.4);
            var parts = new List<double>();
            foreach (var s in type.Segments)
            {
                double length = s.Length * k;
                if (parts.Count > 0 && parts[^1] < 0 == length < 0) parts[^1] += length;
                else parts.Add(Math.Abs(length) < 1e-9 ? dot : length);
            }
            if (parts.Count > 1 && parts[0] < 0) { parts.Add(parts[0]); parts.RemoveAt(0); }
            if (parts.Count % 2 == 1) { parts[0] += parts[^1]; parts.RemoveAt(parts.Count - 1); }
            // Demasiado juntas para verse, o tan largas que no caben: va seguida.
            if (parts.Count >= 2 && parts.Sum(Math.Abs) is > 1.4 and < 4000) dash = [.. parts.Select(p => Math.Round(Math.Abs(p), 2))];
        }
        return new Ink(Rgb(color), mm, dash);
    }

    private void Round(Circle circle, double from, double to, Place place, Ink ink)
    {
        if (circle.Radius <= 0) return;
        bool whole = to - from >= Math.Tau - 1e-9;
        if (!whole && to <= from + 1e-9) to += Math.Tau;
        Trace trace = new Trace().Arc(V(circle.Center), new(circle.Radius, 0), new(0, circle.Radius), from, to);
        Pen.Stroke(whole ? trace.Close() : trace, place.Of(Place.Plane(V(circle.Normal))), ink);
    }

    private void Poly(List<(P3 At, double Bulge, double From, double To)> v, bool closed, Place place, Ink ink)
    {
        if (v.Count < 2) return;
        // Un ancho que no es un número no es un ancho.
        if (v.Exists(x => !double.IsFinite(x.From) || !double.IsFinite(x.To))) v = [.. v.Select(x => (x.At, x.Bulge, double.IsFinite(x.From) ? x.From : 0, double.IsFinite(x.To) ? x.To : 0))];
        int count = closed ? v.Count : v.Count - 1;
        double scale = place.Scale;
        if (v.Take(count).All(x => x.From <= 0 && x.To <= 0))
        {
            var trace = new Trace().Move(v[0].At);
            for (int i = 0; i < count; i++) trace.Bulge(v[i].At, v[(i + 1) % v.Count].At, v[i].Bulge);
            Pen.Stroke(closed ? trace.Close() : trace, place, ink);
            return;
        }
        // Con el mismo ancho, de una vez; si se estrecha (una flecha), relleno.
        double Mm(double w) => Math.Max(w * scale * 25.4 / 72, ink.Mm);
        for (int i = 0; i < count;)
        {
            var (at, bulge, from, to) = v[i];
            P3 next = v[(i + 1) % v.Count].At;
            // Lo contrario justo de lo que mira el bucle de abajo: si no, con una diferencia de 1e-9 no avanzaría.
            if (!(Math.Abs(from - to) < 1e-9))
            {
                P3 side = new P3(-(next.Y - at.Y), next.X - at.X).Unit * 0.5;
                if ((next - at).Length > 1e-12) Pen.Fill(new Trace().Poly([at + side * from, next + side * to, next - side * to, at - side * from], true), place, ink.Rgb);
                i++;
                continue;
            }
            var trace = new Trace().Move(at);
            int k = i;
            for (; k < count && Math.Abs(v[k].From - v[k].To) < 1e-9 && Math.Abs(v[k].From - from) < 1e-9; k++) trace.Bulge(v[k].At, v[(k + 1) % v.Count].At, v[k].Bulge);
            Pen.Stroke(closed && i == 0 && k == count ? trace.Close() : trace, place, ink with { Mm = Mm(from), Dash = from > 0 ? null : ink.Dash });
            i = k;
        }
    }

    private List<P3> Curve(Spline spline)
    {
        if (_curves.TryGetValue(spline, out List<P3>? known)) return known;
        List<P3> made = spline.ControlPoints.Count > 0
            ? Cad.Curve.Points([.. spline.ControlPoints.Select(V)], spline.Weights, spline.Knots, (int)spline.Degree)
            : Cad.Curve.Through([.. spline.FitPoints.Select(V)], spline.IsClosed, V(spline.StartTangent), V(spline.EndTangent));
        if (made.Count < 2) made = [.. (spline.FitPoints.Count > 1 ? spline.FitPoints : spline.ControlPoints).Select(V)];
        if (spline.IsClosed && made.Count > 2 && (made[0] - made[^1]).Length > 1e-9) made.Add(made[0]);
        return _curves[spline] = made;
    }

    private void Block(Insert insert, Place place, Heir heir, int depth)
    {
        if (insert.Block is not { } block) return;
        if (block.Entities.Count == 0 && !string.IsNullOrEmpty(block.BlockEntity?.XRefPath)) { Miss(T("planos enlazados"), insert); return; }
        if (insert.SpatialFilter is not null) Miss(T("recortes de bloque"), insert);
        Place axes = place.Of(Place.Plane(V(insert.Normal)));
        Place inside = Place.Turn(insert.Rotation).Of(Place.Size(insert.XScale, insert.YScale, insert.ZScale)).Of(Place.Move(V(block.BlockEntity?.BasePoint ?? XYZ.Zero) * -1));
        // Ordenarlas cuesta, y un bloque se repite cientos de veces.
        if (!_sorted.TryGetValue(block, out Entity[]? parts)) _sorted[block] = parts = [.. block.GetSortedEntities()];
        for (int row = 0; row < Math.Clamp((int)insert.RowCount, 1, 1000); row++)
            for (int column = 0; column < Math.Clamp((int)insert.ColumnCount, 1, 1000); column++)
            {
                Step();
                Place at = axes.Of(Place.Move(V(insert.InsertPoint))).Of(Place.Turn(insert.Rotation)).Of(Place.Move(new(column * insert.ColumnSpacing, row * insert.RowSpacing))).Of(Place.Turn(-insert.Rotation)).Of(inside);
                foreach (Entity part in parts) Draw(part, at, heir, depth + 1);
            }
        foreach (AttributeEntity text in insert.Attributes) if (!text.Flags.HasFlag(AttributeFlags.Hidden)) Draw(text, place, heir, depth + 1);
    }

    // ---------- rellenos ----------

    private void Fill(Hatch hatch, Place place, Ink ink)
    {
        Place at = place.Of(Place.Plane(V(hatch.Normal))).Of(Place.Move(new(0, 0, hatch.Elevation)));
        var area = new Trace();
        var bounds = new Pen(null);
        foreach (Hatch.BoundaryPath path in hatch.Paths) Contour(path, area);
        if (area.Empty) return;
        // Un sombreado no agranda la hoja: su borde ya lo dibuja otro objeto, y los hay con el contorno estropeado.
        bounds.Fill(area, Place.Same, 0);
        if (Pen.Measuring) { Pen.Fill(area, at, 0); return; }
        if (hatch.IsSolid || hatch.Pattern is null || hatch.Pattern.Lines.Count == 0)
        {
            bool blend = hatch.GradientColor is { Enabled: true, Colors.Count: > 0 };
            Pen.Fill(area, at, blend ? Rgb(hatch.GradientColor.Colors[0].Color) : ink.Rgb);
            return;
        }
        double scale = at.Scale;
        Pen.Save();
        Pen.Clip(area, at);
        P3[] corners = [new(bounds.L, bounds.B), new(bounds.R, bounds.B), new(bounds.L, bounds.T), new(bounds.R, bounds.T)];
        int lines = 0;
        foreach (HatchPattern.Line family in hatch.Pattern.Lines)
        {
            P3 way = new(Math.Cos(family.Angle), Math.Sin(family.Angle)), up = new(-way.Y, way.X), origin = V(family.BasePoint), step = V(family.Offset);
            double gap = step.Dot(up), low = corners.Min(c => (c - origin).Dot(up)), high = corners.Max(c => (c - origin).Dot(up));
            bool one = Math.Abs(gap) < 1e-12;
            // Tan juntas que serían una mancha: un gris del mismo color.
            if (!one && Math.Abs(gap) * scale < 0.35) { Pen.Fill(area, at, Pale(ink.Rgb)); continue; }
            int first = one ? 0 : (int)Math.Ceiling(Math.Min(low / gap, high / gap)), last = one ? 0 : (int)Math.Floor(Math.Max(low / gap, high / gap));
            double[] dashes = [.. family.DashLengths];
            double period = dashes.Sum(Math.Abs);
            List<double>? dash = dashes.Length > 1 && period * scale > 1 ? [.. dashes.Select(d => Math.Round(Math.Max(Math.Abs(d) * scale, d == 0 ? 0.4 : 0.01), 2))] : null;
            if (dash is not null && dash.Count % 2 == 1) dash.AddRange(dash);
            // Una raya que empieza por hueco se dibuja al revés: el motor siempre empieza pintando.
            if (dashes.Length > 1 && dashes[0] < 0) dash = null;
            for (int k = first; k <= last && lines < MostHatchLines; k++, lines++)
            {
                P3 b = origin + step * k;
                double from = corners.Min(c => (c - b).Dot(way)), to = corners.Max(c => (c - b).Dot(way));
                if (dash is not null) from = Math.Floor(from / period) * period;
                Pen.Stroke(new Trace().Move(b + way * from).Line(b + way * to), at, ink with { Mm = Math.Min(ink.Mm, 0.18), Dash = dash });
            }
        }
        Pen.Restore();
    }

    private static int Pale(int rgb) => ((rgb >> 16 & 255) + 255) / 2 << 16 | ((rgb >> 8 & 255) + 255) / 2 << 8 | ((rgb & 255) + 255) / 2;

    /// <summary>El contorno de un relleno. Sus lados pueden venir del revés: se empalman por la punta más cercana.</summary>
    private static void Contour(Hatch.BoundaryPath path, Trace area)
    {
        P3? end = null;
        foreach (Hatch.BoundaryPath.Edge edge in path.Edges)
        {
            if (edge is Hatch.BoundaryPath.Polyline { Vertices.Count: > 1 } poly)
            {
                List<XYZ> v = poly.Vertices;
                area.Move(new(v[0].X, v[0].Y));
                for (int i = 0; i < v.Count; i++) area.Bulge(new(v[i].X, v[i].Y), new(v[(i + 1) % v.Count].X, v[(i + 1) % v.Count].Y), v[i].Z);
                area.Close();
                continue;
            }
            List<P3> points = edge switch
            {
                Hatch.BoundaryPath.Line line => [V(line.Start), V(line.End)],
                Hatch.BoundaryPath.Arc arc => Turned(V(arc.Center), new(arc.Radius, 0), arc.StartAngle, arc.EndAngle, 1, arc.CounterClockWise),
                Hatch.BoundaryPath.Ellipse oval => Turned(V(oval.Center), V(oval.MajorAxisEndPoint), oval.StartAngle, oval.EndAngle, oval.RadiusRatio, oval.CounterClockWise),
                Hatch.BoundaryPath.Spline curve => Spun(curve),
                _ => []
            };
            if (points.Count < 2) continue;
            if (end is { } last && (points[^1] - last).Length < (points[0] - last).Length) points.Reverse();
            if (end is null) area.Move(points[0]); else area.Line(points[0]);
            foreach (P3 p in points.Skip(1)) area.Line(p);
            end = points[^1];
        }
        if (end is not null) area.Close();
    }

    private static List<P3> Turned(P3 center, P3 u, double from, double to, double ratio, bool counter)
    {
        // En el sentido de las agujas, los ángulos vienen cambiados de signo.
        if (!counter) (from, to) = (-to, -from);
        // De una vez, y no sumando vueltas: con un ángulo de 1e17 no se acabaría.
        double turn = (to - from) % Math.Tau;
        if (!double.IsFinite(turn)) return [];
        to = from + (turn <= 1e-9 ? turn + Math.Tau : turn);
        P3 v = new P3(-u.Y, u.X) * ratio;
        int parts = Math.Clamp((int)Math.Ceiling((to - from) / 0.06), 4, 400);
        return [.. Enumerable.Range(0, parts + 1).Select(i => from + (to - from) * i / parts).Select(t => center + u * Math.Cos(t) + v * Math.Sin(t))];
    }

    private static List<P3> Spun(Hatch.BoundaryPath.Spline curve)
    {
        // En un relleno, el peso de cada punto va en su tercera coordenada.
        List<P3> control = [.. curve.ControlPoints.Select(p => new P3(p.X, p.Y))], made = Cad.Curve.Points(control, curve.IsRational ? [.. curve.Weights] : [], curve.Knots, curve.Degree);
        return made.Count > 1 ? made : control;
    }

    private readonly Dictionary<BlockRecord, Entity[]> _sorted = [];
    private readonly Dictionary<string, PageImage?> _pictures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>La imagen a la que apunta el plano (una ortofoto, un logotipo), si está en su misma carpeta: la ruta que trae es la del ordenador donde se dibujó.</summary>
    private PageImage? Beside(string? name)
    {
        string file = Path.GetFileName((name ?? "").Replace('\\', '/'));
        if (folder is null || file.Length == 0 || !PictureReader.Extensions.Contains(Path.GetExtension(file).ToLowerInvariant())) return null;
        if (_pictures.TryGetValue(file, out PageImage? known)) return known;
        PageImage? read = null;
        try
        {
            string? path = Directory.EnumerateFiles(folder).FirstOrDefault(f => Path.GetFileName(f).Equals(file, StringComparison.OrdinalIgnoreCase));
            if (path is not null && new FileInfo(path).Length < 400_000_000) read = PictureReader.Read(File.ReadAllBytes(path)).FirstOrDefault();
            if (read is not null) Taken.Add(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException or ArgumentException) { }
        return _pictures[file] = read;
    }

    private bool Picture(RasterImage picture, Place place)
    {
        if (!picture.ShowImage || Beside(picture.Definition?.FileName) is not { } image) return !picture.ShowImage;
        P3 o = V(picture.InsertPoint), u = V(picture.UVector) * picture.Size.X, v = V(picture.VVector) * picture.Size.Y;
        bool cut = picture.ClippingState && picture.ClipBoundaryVertices.Count > 1;
        if (cut)
        {
            List<P3> c = [.. picture.ClipBoundaryVertices.Select(p => o + u * ((p.X + 0.5) / Math.Max(1, picture.Size.X)) + v * (1 - (p.Y + 0.5) / Math.Max(1, picture.Size.Y)))];
            if (c.Count == 2) { P3 a = V(picture.ClipBoundaryVertices[0]), b = V(picture.ClipBoundaryVertices[1]); P3 On(double x, double y) => o + u * ((x + 0.5) / Math.Max(1, picture.Size.X)) + v * (1 - (y + 0.5) / Math.Max(1, picture.Size.Y)); c = [On(a.X, a.Y), On(b.X, a.Y), On(b.X, b.Y), On(a.X, b.Y)]; }
            Pen.Save();
            Pen.Clip(new Trace().Poly(c, true), place);
        }
        Pen.Picture(image.Image, place.Of(new Place(u, v, new(0, 0, 1), o)));
        if (cut) Pen.Restore();
        return true;
    }

    private void Cover(Wipeout hole, Place place)
    {
        P3 o = V(hole.InsertPoint), u = V(hole.UVector) * hole.Size.X, v = V(hole.VVector) * hole.Size.Y;
        // El contorno va de -0,5 a 0,5 del tamaño, con el eje vertical hacia abajo.
        List<P3> points = hole.ClipBoundaryVertices.Count > 2 ? [.. hole.ClipBoundaryVertices.Select(p => o + u * ((p.X + 0.5) / Math.Max(1, hole.Size.X)) + v * (1 - (p.Y + 0.5) / Math.Max(1, hole.Size.Y)))] : [o, o + u, o + u + v, o + v];
        Pen.Fill(new Trace().Poly(points, true), place, 0xFFFFFF);
    }

    // ---------- directrices ----------

    private void Pointer(List<P3> points, double arrow, Place place, Ink ink)
    {
        if (points.Count < 2) return;
        if (arrow > 0 && (points[1] - points[0]).Length > arrow)
        {
            P3 way = (points[1] - points[0]).Unit, side = new P3(-way.Y, way.X) * (arrow / 6), foot = points[0] + way * arrow;
            Pen.Fill(new Trace().Poly([points[0], foot + side, foot - side], true), place, ink.Rgb);
            points = [foot, .. points.Skip(1)];
        }
        Pen.Stroke(new Trace().Poly(points), place, ink);
    }

    private void Balloon(MultiLeader leader, Place place, Heir heir, Ink ink, int depth)
    {
        if (leader.ContextData is not { } data) { Miss(T("directrices"), leader); return; }
        CadColor Own(CadColor c) => c.IsByLayer || c.IsByBlock ? heir.Color : c;
        ink = ink with { Rgb = Rgb(Own(leader.LineColor)) };
        double arrow = data.ArrowheadSize > 0 ? data.ArrowheadSize : leader.ArrowheadSize;
        foreach (var root in data.LeaderRoots)
            foreach (var line in root.Lines)
            {
                List<P3> points = [.. line.Points.Select(V), V(root.ConnectionPoint)];
                if (leader.EnableDogleg && root.LandingDistance > 0) points.Add(V(root.ConnectionPoint) + V(root.Direction).Unit * root.LandingDistance);
                Pointer(points, arrow, place, ink);
            }
        if (data.HasTextContents && !string.IsNullOrEmpty(data.TextLabel))
        {
            P3 across = V(data.Direction) is { Length: > 1e-9 } d ? d.Unit : new P3(Math.Cos(data.TextRotation), Math.Sin(data.TextRotation));
            Place at = place.Of(new Place(across, new P3(-across.Y, across.X), new(0, 0, 1), V(data.TextLocation)));
            Write(data.TextLabel, data.TextHeight, data.BoundaryWidth, data.TextAlignment.ToString() is "Center" ? 1 : data.TextAlignment.ToString() is "Right" ? 2 : 0, 0, Factor(data.LineSpacingFactor), leader.TextStyle, at, Own(data.TextColor), heir);
        }
        if (data.HasContentsBlock && leader.BlockContent is { } block)
        {
            Place at = place.Of(Place.Move(V(data.BlockContentLocation))).Of(Place.Turn(data.BlockContentRotation)).Of(Place.Size(Factor(data.BlockContentScale.X), Factor(data.BlockContentScale.Y), 1)).Of(Place.Move(V(block.BlockEntity?.BasePoint ?? XYZ.Zero) * -1));
            foreach (Entity part in block.GetSortedEntities()) Draw(part, at, heir, depth + 1);
            foreach (var value in leader.BlockAttributes)
                if (value.AttributeDefinition is { } where && !string.IsNullOrEmpty(value.Text)) Text(where, at, Rgb(Own(leader.BlockContentColor)), value.Text);
        }
    }

    private void Several(MLine line, Place place, Ink ink)
    {
        if (line.Vertices.Count < 2) return;
        int elements = line.Vertices.Min(v => v.Segments.Count);
        for (int i = 0; i < elements; i++)
        {
            List<P3> points = [.. line.Vertices.Where(v => v.Segments[i].Parameters.Count > 0).Select(v => V(v.Position) + V(v.Miter) * v.Segments[i].Parameters[0])];
            if (points.Count > 1) Pen.Stroke(new Trace().Poly(points, line.Flags.HasFlag(MLineFlags.Closed)), place, ink);
        }
    }

    // ---------- textos ----------

    private void Text(TextEntity text, Place place, int rgb, string? value = null)
    {
        (string plain, bool under) = Writing.Signs(value ?? text.Value ?? "");
        if (string.IsNullOrWhiteSpace(plain) || text.Height <= 0) return;
        var (font, cap) = writing.Face(Writing.Family(text.Style?.Filename), text.Style?.TrueType.HasFlag(FontFlags.Bold) == true, text.Style?.TrueType.HasFlag(FontFlags.Italic) == true);
        double size = text.Height / cap, wide = Factor(text.WidthFactor);
        var parts = writing.Split(plain, font);
        double width = parts.Sum(p => p.Width) * size * wide;
        var h = text.HorizontalAlignment;
        bool stretched = h is TextHorizontalAlignment.Fit or TextHorizontalAlignment.Aligned;
        P3 a = V(text.InsertPoint), b = V(text.AlignmentPoint), at = stretched || h == TextHorizontalAlignment.Left && text.VerticalAlignment == TextVerticalAlignmentType.Baseline ? a : b;
        double turn = text.Rotation;
        if (stretched && (b - a).Length > 1e-9 && width > 0)
        {
            double k = (b - a).Length / width;
            turn = Math.Atan2(b.Y - a.Y, b.X - a.X);
            if (h == TextHorizontalAlignment.Fit) wide *= k; else size *= k;
            width *= k;
        }
        double dx = h switch { TextHorizontalAlignment.Center or TextHorizontalAlignment.Middle => -width / 2, TextHorizontalAlignment.Right => -width, _ => 0 };
        double dy = h == TextHorizontalAlignment.Middle ? -text.Height / 2 : text.VerticalAlignment switch { TextVerticalAlignmentType.Middle => -text.Height / 2, TextVerticalAlignmentType.Top => -text.Height, TextVerticalAlignmentType.Bottom => text.Height * 0.2, _ => 0 };
        Place own = place.Of(Place.Plane(V(text.Normal))).Of(Place.Move(at)).Of(Place.Turn(turn)).Of(Place.Size(text.Mirror.HasFlag(TextMirrorFlag.Backward) ? -1 : 1, text.Mirror.HasFlag(TextMirrorFlag.UpsideDown) ? -1 : 1, 1));
        if (Math.Abs(text.ObliqueAngle) is > 1e-6 and < 1.4) own = own.Of(Place.Same with { Ay = new(Math.Tan(text.ObliqueAngle), 1) });
        Put(parts, size, wide, dx, dy, own, rgb, under);
    }

    private double Put(List<(string Text, KillerPdf.Engine.Fonts.TrueTypeFont Font, double Width)> parts, double size, double wide, double x, double y, Place place, int rgb, bool under)
    {
        double start = x;
        foreach (var (text, font, width) in parts)
        {
            Pen.Text(text, font, size, wide, width * size * wide, place.Of(Place.Move(new(x, y))), rgb);
            x += width * size * wide;
        }
        if (under) Pen.Stroke(new Trace().Move(new(start, y - size * 0.12)).Line(new(x, y - size * 0.12)), place, new Ink(rgb, Math.Max(0.1, size * place.Scale * 0.05 * 25.4 / 72)));
        return x;
    }

    private void Text(MText text, Place place, CadColor color, Heir heir)
    {
        if (string.IsNullOrWhiteSpace(text.Value) || text.Height <= 0) return;
        int attach = Math.Clamp((int)text.AttachmentPoint - 1, 0, 8);
        Place at = place.Of(Place.Move(V(text.InsertPoint))).Of(V(text.Normal) is { Z: < 0 } n ? Place.Plane(n) : Place.Same).Of(Place.Turn(text.Rotation));
        Write(text.Value, text.Height, text.RectangleWidth, attach % 3, attach / 3, Factor(text.LineSpacing), text.Style, at, color, heir);
    }

    /// <summary>Un texto de varias líneas desde su punto: <paramref name="side"/>, izquierda, centro o derecha; <paramref name="down"/>, arriba, en medio o abajo.</summary>
    private void Write(string value, double height, double room, int side, int down, double spacing, TextStyle? style, Place place, CadColor color, Heir heir)
    {
        string family = Writing.Family(style?.Filename);
        bool bold = style?.TrueType.HasFlag(FontFlags.Bold) == true, italic = style?.TrueType.HasFlag(FontFlags.Italic) == true;
        double base_ = Factor(style?.Width ?? 1);
        var lines = new List<(List<(List<(string, KillerPdf.Engine.Fonts.TrueTypeFont, double)> Parts, Letters Look, double Size, double Width)> Words, double Width, double Height, char? Align)>();
        foreach (var (parts, align) in Writing.Paragraphs(value, height))
        {
            var line = new List<(List<(string, KillerPdf.Engine.Fonts.TrueTypeFont, double)>, Letters, double, double)>();
            double x = 0, tall = 0;
            void End() { lines.Add((line, x, tall > 0 ? tall : height, align)); line = []; (x, tall) = (0, 0); }
            foreach (Letters look in parts)
            {
                var (font, cap) = writing.Face(look.Family ?? family, look.Bold || look.Family is null && bold, look.Italic || look.Family is null && italic);
                double size = look.Height / cap;
                foreach (string word in Words(look.Text))
                {
                    var split = writing.Split(word, font);
                    double width = split.Sum(s => s.Width) * size * look.Wide * base_;
                    if (room > 0 && x > 0 && x + split.Sum(s => s.Width) * size * look.Wide * base_ * (word.TrimEnd().Length / (double)Math.Max(1, word.Length)) > room * 1.005) End();
                    line.Add((split, look, size, width));
                    (x, tall) = (x + width, Math.Max(tall, look.Height));
                }
            }
            End();
        }
        while (lines.Count > 1 && lines[^1].Words.Count == 0) lines.RemoveAt(lines.Count - 1);
        double total = lines[0].Height + lines.Skip(1).Sum(l => l.Height * spacing * 5 / 3), y = down switch { 0 => 0, 1 => total / 2, _ => total } - lines[0].Height;
        for (int i = 0; i < lines.Count; i++)
        {
            var (words, width, tall, align) = lines[i];
            if (i > 0) y -= tall * spacing * 5 / 3;
            // El ancho del recuadro manda para alinear, si lo tiene.
            double left = side switch { 0 => 0, 1 => -room / 2, _ => -room };
            double x = room > 0 ? left + ((align ?? (side == 1 ? 'c' : side == 2 ? 'r' : 'l')) switch { 'c' => (room - width) / 2, 'r' => room - width, _ => 0 }) : side switch { 0 => 0, 1 => -width / 2, _ => -width };
            foreach (var (split, look, size, _) in words)
            {
                CadColor own = look.Color switch { null => color, 256 => heir.Layer?.Color ?? color, 0 => heir.Color, { } index => new CadColor(index) };
                x = Put(split, size, look.Wide * base_, x, y, place, look.Rgb ?? Rgb(own), look.Under);
            }
        }
    }

    private static IEnumerable<string> Words(string text)
    {
        int from = 0;
        for (int i = 1; i < text.Length; i++) if (text[i - 1] == ' ' && text[i] != ' ') { yield return text[from..i]; from = i; }
        if (from < text.Length) yield return text[from..];
    }
}

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Tools;

/// <summary>Encoge, agranda o corre lo que hay en una página, con todo lo suyo: las casillas se siguen rellenando, los comentarios conservan sus respuestas y las medidas, su número.
/// El motor solo sabe llevarse los enlaces: lo demás lo pinta en la página y lo quita.</summary>
public static partial class PageFit
{
    /// <summary>Lo que se le ha hecho a la página: la parte del encabezado, para poder deshacerla, y cuánto ha cambiado de tamaño en total, para las medidas.</summary>
    private const string Key = "EditorPDFFit";

    /// <summary>Dónde va la página, tal como se ve, dentro de un papel de <paramref name="Width"/>×<paramref name="Height"/>: su tamaño y su esquina de abajo a la izquierda.</summary>
    public sealed record Placing(double Scale, double X, double Y, double Width, double Height);

    /// <summary>Cambia las páginas que se digan, sin importar lo que se les haya hecho antes.</summary>
    public static byte[] Apply(byte[] source, IReadOnlyDictionary<int, Placing> places) => Move(source, places, header: false);

    /// <summary>Deja sitio a un encabezado. Si la página ya se había encogido para otro, se parte de como era y no se encoge dos veces.</summary>
    public static byte[] MakeRoom(byte[] source, IReadOnlyDictionary<int, Placing> places) => Move(source, places, header: true);

    /// <summary>Devuelve a su tamaño las páginas que se encogieron para un encabezado.</summary>
    /// <param name="except">Las que no.</param>
    public static byte[] Restore(byte[] source, Func<int, bool>? except = null)
    {
        if (source.AsSpan().IndexOf("EditorPDFFit"u8) < 0 && source.AsSpan().IndexOf("ObjStm"u8) < 0) return source;
        PdfDocument document = TextEditService.OpenDocument(source);
        IReadOnlyList<PageNode> pages = Pages(document);
        var back = new Dictionary<int, Placing>();
        using PdfiumDocument render = PdfiumDocument.Open(source);
        for (int p = 0; p < pages.Count; p++)
            if (except?.Invoke(p) != true && RoomOf(document, pages[p]) is not null && render.GetGeometry(p).Displayed is var (w, h)) back[p] = new(1, 0, 0, w, h);
        return back.Count == 0 ? source : Move(source, back, header: true);
    }

    /// <summary>Cuánto ha cambiado de tamaño lo que hay en la página desde que se abrió el plano: con la mitad, cada punto vale el doble.</summary>
    public static double ScaleOf(PdfDocument document, PageNode page) =>
        Get(document, page.Dictionary, Key) is PdfDictionary own && Number(Get(document, own, "S"), 1) is > 1e-4 and < 1e4 and var size ? size : 1;

    private static Affine? RoomOf(PdfDocument document, PageNode page)
    {
        if (Get(document, page.Dictionary, Key) is not PdfDictionary own || NumberArray(document, Get(document, own, "Room")) is not { Length: 3 } m || m[0] < 1e-4) return null;
        // Si después se ha recortado o ha cambiado de papel con otra herramienta, ya no se sabe de dónde venía.
        double[]? then = NumberArray(document, Get(document, own, "Box"));
        foreach (string box in new[] { "MediaBox", "CropBox" })
            if (NumberArray(document, Inherited(document, page.Dictionary, box)) is { Length: 4 } now && (then is not { Length: 2 } || Math.Abs(now[0]) > 0.01 || Math.Abs(now[1]) > 0.01 || Math.Abs(now[2] - then[0]) > 0.01 || Math.Abs(now[3] - then[1]) > 0.01)) return null;
        return new Affine(m[0], 0, 0, m[0], m[1], m[2]);
    }

    private static byte[] Move(byte[] source, IReadOnlyDictionary<int, Placing> places, bool header)
    {
        if (places.Count == 0) return source;
        PdfDocument before = TextEditService.OpenDocument(source);
        IReadOnlyList<PageNode> pages = Pages(before);
        var moves = new Dictionary<int, PdfPageTransform>();
        var how = new Dictionary<int, (Affine Move, Affine? Room, PageGeometry Was, List<PdfObject> Own)>();
        var detach = new PdfIncrementalUpdateBuilder(before);
        using (PdfiumDocument render = PdfiumDocument.Open(source))
            foreach (var (p, place) in places)
            {
                PageGeometry g = render.GetGeometry(p);
                bool side = g.Rotation % 2 != 0;
                (double w, double h) = side ? (place.Height, place.Width) : (place.Width, place.Height);
                // De la esquina del papel a como se ve, a su sitio, y de vuelta al papel: la página sigue girada igual.
                Affine corner = Affine.Translate(-g.CropLeft, -g.CropBottom), fit = PageMarks.Upright(g.Width, g.Height, g.Rotation * 90).Then(new Affine(place.Scale, 0, 0, place.Scale, place.X, place.Y)).Then(PageMarks.Upright(w, h, g.Rotation * 90).Inverse());
                Affine? old = RoomOf(before, pages[p]), room;
                if (header)
                {
                    room = fit;
                    if (old is { } undo) fit = undo.Inverse().Then(fit);
                }
                else room = old is { } kept ? fit.Inverse().Then(kept).Then(fit) : null;
                Affine move = corner.Then(fit);
                moves[p] = new PdfPageTransform(move.A, move.B, move.C, move.D, move.E, move.F, w, h);
                List<PdfObject> own = Get(before, pages[p].Dictionary, "Annots") is PdfArray list ? [.. list] : [];
                how[p] = (move, room, g, own);
                PdfObject[] links = [.. own.Where(a => IsLink(before, a))];
                if (links.Length < own.Count) detach.ReplaceObject(pages[p].Reference.ObjectNumber, With(pages[p].Dictionary, ("Annots", links.Length > 0 ? new PdfArray(links) : null)));
            }
        byte[] bare = how.Any(x => x.Value.Own.Any(a => !IsLink(before, a))) ? detach.Build() : source;
        PdfDocument made = TextEditService.OpenDocument(PdfPageTransformer.Transform(TextEditService.OpenDocument(bare), moves));
        IReadOnlyList<PageNode> after = Pages(made);
        var update = new PdfIncrementalUpdateBuilder(made);
        foreach (var (p, (move, room, was, own)) in how)
        {
            PageNode page = after[p];
            var links = new Queue<PdfObject>(Get(made, page.Dictionary, "Annots") is PdfArray moved ? moved : []);
            var annots = new List<PdfObject>();
            foreach (PdfObject a in own)
            {
                if (IsLink(made, a)) { if (links.TryDequeue(out PdfObject? link)) annots.Add(link); continue; }
                if (Resolve(made, a) is not PdfDictionary d) continue;
                PdfDictionary carried = SheetReplace.Carry(made, d, move, update);
                if (a is PdfIndirectReference r) update.ReplaceObject(r.ObjectNumber, carried);
                annots.Add(a is PdfIndirectReference ? a : carried);
            }
            // Lo que no se veía por estar fuera del recorte no puede asomar ahora por los márgenes.
            PdfObject clip = update.AddObject(Deflate(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{was.CropLeft:0.####} {was.CropBottom:0.####} {was.Width:0.####} {was.Height:0.####} re W n\n"))));
            PdfObject contents = page.Dictionary.TryGetValue(N("Contents"), out PdfObject? now) && Resolve(made, now) is PdfArray { Count: > 0 } parts ? new PdfArray([parts[0], clip, .. parts.Skip(1)]) : now ?? new PdfArray([]);
            double size = ScaleOf(made, page) * move.A;
            (double w, double h) = (moves[p].Width, moves[p].Height);
            bool still = room is null or { A: > 0.99999 and < 1.00001, E: > -0.01 and < 0.01, F: > -0.01 and < 0.01 };
            PdfDictionary? note = still && Math.Abs(size - 1) < 1e-5 ? null : Dict(("S", new PdfReal(Math.Round(size, 9))));
            if (note is not null && !still && room is { } m) note = With(note, ("Room", new PdfArray([new PdfReal(Math.Round(m.A, 9)), new PdfReal(Math.Round(m.E, 6)), new PdfReal(Math.Round(m.F, 6))])), ("Box", Numbers(w, h)));
            update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Contents", contents), ("Rotate", new PdfInteger(was.Rotation * 90)), ("Annots", annots.Count > 0 ? new PdfArray(annots) : null),
                ("Resources", Patterns(made, page.Resources, move, update)), ("VP", Views(made, page.Dictionary, move)), (Key, note)));
        }
        return update.Build();
    }

    private static bool IsLink(PdfDocument document, PdfObject annotation) => Resolve(document, annotation) is PdfDictionary a && Get(document, a, "Subtype") is PdfName kind && kind.ValueAsLatin1() == "Link";

    /// <summary>Los rayados y los degradados se colocan sobre el papel y no sobre el dibujo: si no se mueven ellos, se quedan donde estaban.</summary>
    private static PdfDictionary Patterns(PdfDocument document, PdfDictionary resources, Affine move, PdfIncrementalUpdateBuilder update)
    {
        if (Get(document, resources, "Pattern") is not PdfDictionary { Count: > 0 } patterns) return resources;
        PdfObject Moved(PdfObject pattern)
        {
            PdfObject own = Resolve(document, pattern);
            if ((own as PdfStream)?.Dictionary is not { } d && (d = own as PdfDictionary) is null) return pattern;
            double[] m = NumberArray(document, Get(document, d, "Matrix")) is { Length: 6 } has ? has : [1, 0, 0, 1, 0, 0];
            Affine t = new Affine(m[0], m[1], m[2], m[3], m[4], m[5]).Then(move);
            PdfDictionary made = With(d, ("Matrix", new PdfArray(new[] { t.A, t.B, t.C, t.D, t.E, t.F }.Select(v => new PdfReal(Math.Round(v, 9))))));
            return update.AddObject(own is PdfStream drawn ? new PdfStream(made, drawn.EncodedData.Span) : made);
        }
        return With(resources, ("Pattern", new PdfDictionary(patterns.Select(p => new KeyValuePair<PdfName, PdfObject>(p.Key, Moved(p.Value))))));
    }

    /// <summary>Las zonas con escala del plano: su sitio y lo que vale cada punto.</summary>
    private static PdfArray? Views(PdfDocument document, PdfDictionary page, Affine move)
    {
        if (Get(document, page, "VP") is not PdfArray views) return null;
        return new PdfArray(views.Select(v =>
        {
            if (Resolve(document, v) is not PdfDictionary view || NumberArray(document, Get(document, view, "BBox")) is not { Length: 4 } b) return v;
            var (x0, y0) = move.Map(b[0], b[1]);
            var (x1, y1) = move.Map(b[2], b[3]);
            return With(view, ("BBox", Numbers(x0, y0, x1, y1)), ("Measure", Measured(document, view, move.A) ?? Get(document, view, "Measure")));
        }));
    }

    /// <summary>La escala que leen los demás programas, cuando cada punto pasa a valer otra cosa. Null: no la lleva.</summary>
    internal static PdfDictionary? Measured(PdfDocument document, PdfDictionary holder, double size) =>
        Get(document, holder, "Measure") is PdfDictionary measure && Get(document, measure, "X") is PdfArray { Count: > 0 } x && Resolve(document, x[0]) is PdfDictionary first
            ? With(measure, ("X", new PdfArray([With(first, ("C", new PdfReal(Number(Get(document, first, "C"), 1) / size))), .. x.Skip(1)]))) : null;

    /// <summary>«/Helv 12 Tf» con otro tamaño. El 0 es «según la altura», y se queda.</summary>
    internal static string Lettered(string look, double size) => FontSize().Replace(look, m =>
        double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 ? (v * size).ToString("0.###", CultureInfo.InvariantCulture) + m.Groups[2].Value : m.Value);

    [GeneratedRegex(@"(\d*\.?\d+)(\s+Tf)")] private static partial Regex FontSize();
}

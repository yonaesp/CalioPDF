using CalioPdf.Core.Editing;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Core.Pdf;

/// <param name="Visible">Si se ve al abrir el documento.</param>
public sealed record LayerInfo(int Index, int Number, string Name, bool Visible, bool Locked);

/// <summary>Las capas del documento y cuáles se ven.</summary>
public static class LayerView
{
    public static IReadOnlyList<LayerInfo> Read(PdfDocument document) =>
        [.. PdfOptionalContentReader.Read(document).Groups.Select((g, i) => new LayerInfo(i, g.ObjectNumber, g.Name, StateOf(document, g.ObjectNumber, "View") ?? g.IsInitiallyVisible, g.IsLocked))];

    /// <summary>Lo que dice la propia capa de cuándo se ve. PDFium le hace caso antes que a la lista del documento.</summary>
    private static bool? StateOf(PdfDocument document, int number, string when) =>
        PdfAccess.Resolve(document, new PdfIndirectReference(number, 0)) is PdfDictionary layer && PdfAccess.Get(document, layer, "Usage") is PdfDictionary usage
        && PdfAccess.Get(document, usage, when) is PdfDictionary use && PdfAccess.Get(document, use, when + "State") is PdfName state ? state.ValueAsLatin1() != "OFF" : null;

    /// <summary>El mismo documento con esas capas a la vista o escondidas, todas de una vez.</summary>
    /// <param name="wanted">Por el número de objeto de la capa.</param>
    /// <param name="printToo">Que se imprima lo mismo que se ve, aunque la capa diga otra cosa para el papel.</param>
    public static byte[] Show(PdfDocument document, IReadOnlyDictionary<int, bool> wanted, bool printToo)
    {
        if (!document.Trailer.TryGetValue(PdfAccess.N("Root"), out PdfObject? root) || root is not PdfIndirectReference rootAt || PdfAccess.Resolve(document, root) is not PdfDictionary catalog
            || PdfAccess.Get(document, catalog, "OCProperties") is not PdfDictionary all || PdfAccess.Get(document, all, "D") is not PdfDictionary view)
            throw new NotSupportedException(T("el documento no tiene capas."));
        var update = new PdfIncrementalUpdateBuilder(document);
        // Las que ya estaban en cada lista, menos las que cambian.
        PdfObject[] Rest(string key) => PdfAccess.Get(document, view, key) is PdfArray list ? [.. list.Where(o => o is not PdfIndirectReference r || !wanted.ContainsKey(r.ObjectNumber))] : [];
        PdfObject[] Those(bool on) => [.. wanted.Where(w => w.Value == on).Select(w => (PdfObject)new PdfIndirectReference(w.Key, 0))];
        PdfDictionary changed = PdfAccess.With(view, ("ON", new PdfArray([.. Rest("ON"), .. Those(true)])), ("OFF", new PdfArray([.. Rest("OFF"), .. Those(false)])));
        if (printToo) changed = PdfAccess.With(changed, ("AS", null));
        PdfDictionary properties = PdfAccess.With(all, ("D", changed));
        if (catalog.TryGetValue(PdfAccess.N("OCProperties"), out PdfObject? at) && at is PdfIndirectReference own) update.ReplaceObject(own.ObjectNumber, properties);
        else update.ReplaceObject(rootAt.ObjectNumber, PdfAccess.With(catalog, ("OCProperties", properties)));
        foreach (var (number, on) in wanted)
        {
            if (PdfAccess.Resolve(document, new PdfIndirectReference(number, 0)) is not PdfDictionary layer || PdfAccess.Get(document, layer, "Usage") is not PdfDictionary usage) continue;
            PdfDictionary now = usage;
            foreach (string when in printToo ? new[] { "View", "Print" } : ["View"])
                if (StateOf(document, number, when) is { } was && was != on)
                    now = PdfAccess.With(now, (when, PdfAccess.With((PdfDictionary)PdfAccess.Get(document, usage, when)!, (when + "State", PdfAccess.N(on ? "ON" : "OFF")))));
            if (!ReferenceEquals(now, usage)) update.ReplaceObject(number, PdfAccess.With(layer, ("Usage", now)));
        }
        return update.Build();
    }
}

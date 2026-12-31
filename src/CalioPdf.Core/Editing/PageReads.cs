using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;

namespace CalioPdf.Core.Editing;

/// <summary>Lo ya abierto y leído mientras dura un cambio. Cambiar una palabra prueba, mide y comprueba sobre cuatro o cinco versiones de la página, y
/// leer cada una era casi la mitad de lo que se esperaba. Los bytes de una versión no se tocan nunca, así que lo leído de ellos vale; y se guarda
/// sin sujetarlos: cuando nadie usa una versión, se va lo suyo.</summary>
internal sealed class PageReads : IDisposable
{
    private sealed class Version
    {
        public PdfDocument? Document;
        public readonly ConcurrentDictionary<int, Lazy<PdfPageContent>> Pages = new();
        public readonly ConcurrentDictionary<(int, PdfContentBounds), Lazy<PdfTextLineInspection>> Lines = new();
    }

    // Va con el hilo y con los que él lance, y con nadie más.
    private static readonly AsyncLocal<PageReads?> Now = new();
    private readonly ConditionalWeakTable<byte[], Version> _versions = [];
    private readonly PageReads? _outer;

    private PageReads() => _outer = Now.Value;

    /// <summary>Abre un cambio. Uno dentro de otro (un párrafo que acaba yendo línea a línea) aprovecha lo del de fuera.</summary>
    public static IDisposable? Begin() => Now.Value is null ? Now.Value = new PageReads() : null;

    public void Dispose() => Now.Value = _outer;

    public static PdfDocument Open(byte[] bytes)
    {
        if (Now.Value is not { } reads) return TextEditService.OpenFresh(bytes);
        Version version = reads._versions.GetOrCreateValue(bytes);
        lock (version) return version.Document ??= TextEditService.OpenFresh(bytes);
    }

    public static PdfPageContent Page(byte[] bytes, int page)
    {
        if (Now.Value is not { } reads) return new PdfPageContentReader(Open(bytes)).Read(page);
        return reads._versions.GetOrCreateValue(bytes).Pages.GetOrAdd(page, p => new(() => new PdfPageContentReader(Open(bytes)).Read(p))).Value;
    }

    public static PdfTextLineInspection Line(byte[] bytes, int page, PdfContentBounds region)
    {
        if (Now.Value is not { } reads) return PdfTextLineEditor.Inspect(Open(bytes), page, region);
        return reads._versions.GetOrCreateValue(bytes).Lines.GetOrAdd((page, region), k => new(() => PdfTextLineEditor.Inspect(Open(bytes), k.Item1, k.Item2))).Value;
    }
}

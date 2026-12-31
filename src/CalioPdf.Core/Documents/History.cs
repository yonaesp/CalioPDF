using System.Collections.Immutable;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Documents;

/// <summary>Un estado del documento: sus bytes y los cambios que han llevado hasta él desde que se abrió.</summary>
public sealed class DocumentVersion
{
    private const int WorthPacking = 128 * 1024;
    private readonly object _gate = new();
    private readonly SharedBytes _shared;
    private byte[]? _whole;
    private byte[][]? _pieces;
    private WeakReference<byte[]>? _joined;
    private bool _inUse;

    internal DocumentVersion(byte[] bytes, ImmutableList<DocumentChange> log, int[] pageIds, DocumentVersion? before = null)
    {
        (_whole, Log, PageIds) = (bytes, log, pageIds);
        _shared = before?._shared ?? new SharedBytes();
    }

    /// <summary>El fichero de esta versión. El de una que no es la actual se monta al pedirlo: quien compare por referencia lo guarda antes en una variable.</summary>
    public byte[] Bytes
    {
        get
        {
            lock (_gate)
            {
                if (_whole is not null) return _whole;
                if (_joined is not null && _joined.TryGetTarget(out byte[]? still)) return still;
                byte[] joined = SharedBytes.Join(_pieces!);
                _joined = new WeakReference<byte[]>(joined);
                return joined;
            }
        }
        internal set { lock (_gate) (_whole, _pieces, _joined) = (value, null, null); }
    }

    /// <summary>Es la versión que se ve: entera en memoria.</summary>
    internal void Use()
    {
        lock (_gate) (_whole, _inUse) = (Bytes, true);
    }

    /// <summary>Ya no se ve: se queda en trozos, en segundo plano.</summary>
    internal Task Leave()
    {
        lock (_gate) _inUse = false;
        return Task.Run(Pack);
    }

    private void Pack()
    {
        byte[] whole;
        lock (_gate)
        {
            if (_inUse || _whole is null || _whole.Length < WorthPacking) return;
            if (_pieces is not null) { _whole = null; return; }
            whole = _whole;
        }
        byte[][] pieces = _shared.Split(whole);
        lock (_gate)
        {
            if (!ReferenceEquals(_whole, whole)) return;
            _pieces = pieces;
            if (!_inUse) _whole = null;
        }
    }

    public ImmutableList<DocumentChange> Log { get; private set; }

    /// <summary>Apunta el cambio que ha llevado a este estado (el cambio y el estado se señalan el uno al otro).</summary>
    internal DocumentVersion WithLast(DocumentChange change)
    {
        Log = Log.Add(change);
        return this;
    }
    /// <summary>La identidad de cada página, que no cambia al moverla ni al quitar otras.</summary>
    public int[] PageIds { get; }
    private readonly Dictionary<int, IReadOnlyList<EditableBlock>> _blocks = [];

    /// <summary>Los bloques de una página de este estado. Se guardan: seguir el rastro de un texto los pide muchas veces.</summary>
    public IReadOnlyList<EditableBlock> Blocks(int pageIndex, PdfDocument? open = null)
    {
        lock (_blocks)
        {
            if (_blocks.TryGetValue(pageIndex, out var known)) return known;
            try { return _blocks[pageIndex] = TextEditService.GetBlocks(open ?? TextEditService.OpenDocument(Bytes), pageIndex); }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return _blocks[pageIndex] = []; }
        }
    }
}

/// <summary>Un cambio del documento, con lo necesario para repetirlo sobre otra versión: así se quita uno del medio sin perder
/// los que vinieron después.</summary>
public abstract record DocumentChange
{
    internal DocumentVersion Before { get; init; } = null!;
    internal DocumentVersion After { get; init; } = null!;
    /// <summary>Quita, añade o cambia de sitio páginas.</summary>
    public bool MovesPages { get; init; }
    internal abstract byte[] Repeat(byte[] bytes);
}

/// <summary>Un cambio que no es de un texto de la página: objetos, imágenes, páginas.</summary>
public sealed record OtherChange(Func<byte[], byte[]> Run) : DocumentChange
{
    internal override byte[] Repeat(byte[] bytes) => Run(bytes);
}

/// <summary>Un cambio en un texto que ya estaba en la página.</summary>
public abstract record TextChange(EditableBlock Block) : DocumentChange
{
    internal override byte[] Repeat(byte[] bytes) => Repeat(bytes, TextEditService.FindAgain(bytes, Block)
        ?? throw new NotSupportedException(T("otro cambio posterior depende de este texto.")));
    protected abstract byte[] Repeat(byte[] bytes, EditableBlock block);
    /// <summary>El mismo cambio, sin cambiar la fuente.</summary>
    internal abstract TextChange WithoutFont();
    /// <summary>Puede dejar la línea con el mismo texto en el mismo sitio (un cambio de color).</summary>
    protected virtual bool Restyles => false;

    private (IReadOnlyList<PdfContentBounds> Removed, IReadOnlyList<PdfContentBounds> Added)? _rows;

    /// <summary>Las líneas que este cambio quitó de la página y las que puso.</summary>
    internal (IReadOnlyList<PdfContentBounds> Removed, IReadOnlyList<PdfContentBounds> Added) Rows => _rows ??= Compare();

    /// <summary>Al repetirlo de otra manera, las líneas ya no son las mismas.</summary>
    internal void ForgetRows() => _rows = null;

    private (IReadOnlyList<PdfContentBounds>, IReadOnlyList<PdfContentBounds>) Compare()
    {
        var before = Before.Blocks(Block.PageIndex).SelectMany(b => b.Rows).ToList();
        var after = After.Blocks(Block.PageIndex).SelectMany(b => b.Rows).ToList();
        var removed = before.Where(r => !after.Any(o => Same(r, o))).Select(r => r.Bounds).ToList();
        var added = after.Where(r => !before.Any(o => Same(r, o))).Select(r => r.Bounds).ToList();
        if (Restyles)
            foreach (TextRow row in Block.Rows.Where(r => after.Any(o => Same(r, o)))) { removed.Add(row.Bounds); added.Add(row.Bounds); }
        return (removed, added);
    }

    private static bool Same(TextRow a, TextRow b) => a.Text == b.Text && Near(a.Bounds, b.Bounds);

    internal static bool Near(PdfContentBounds a, PdfContentBounds b) => Math.Abs(a.Left - b.Left) < 0.3 && Math.Abs(a.Right - b.Right) < 0.3
        && Math.Abs(a.Bottom - b.Bottom) < 0.3 && Math.Abs(a.Top - b.Top) < 0.3;
}

public sealed record TextEdit(TextEditService Editor, EditableBlock Block, BlockStyle Style, string NewText, bool Reflow, TextFormat Format) : TextChange(Block)
{
    protected override bool Restyles => !Format.IsEmpty;
    protected override byte[] Repeat(byte[] bytes, EditableBlock block) => Editor.Apply(bytes, block, NewText, Reflow, Format).Document;
    internal override TextChange WithoutFont() => this with { Format = Format with { Family = null, DocumentFonts = null, OriginalFont = false } };
}

public sealed record TextMove(EditableBlock Block, double Dx, double Dy) : TextChange(Block)
{
    protected override byte[] Repeat(byte[] bytes, EditableBlock block) => PageSurgeon.MoveText(bytes, block, Dx, Dy);
    internal override TextChange WithoutFont() => this;
}

public sealed record TextDelete(EditableBlock Block) : TextChange(Block)
{
    protected override byte[] Repeat(byte[] bytes, EditableBlock block) => PageSurgeon.DeleteText(bytes, block);
    internal override TextChange WithoutFont() => this;
}

/// <summary>Varias cosas de una página llevadas a su sitio de una vez. <paramref name="Rest"/> hace lo mismo con los objetos añadidos.</summary>
public sealed record GroupMove(int PageIndex, IReadOnlyList<Moved> Pieces, Func<byte[], byte[]>? Rest) : DocumentChange
{
    public byte[] Run(byte[] bytes)
    {
        if (Pieces.Count > 0) bytes = PageSurgeon.MoveAll(bytes, PageIndex, Pieces);
        return Rest?.Invoke(bytes) ?? bytes;
    }

    internal override byte[] Repeat(byte[] bytes)
    {
        if (!Pieces.Any(p => p.Text is not null)) return Run(bytes);
        // Los textos se vuelven a buscar: uno anterior puede haber cambiado de sitio o de letra.
        IReadOnlyList<EditableBlock> blocks = TextEditService.GetBlocks(TextEditService.OpenDocument(bytes), PageIndex);
        return (this with { Pieces = [.. Pieces.Select(p => p.Text is not { } old ? p : TextEditService.FindAgain(blocks, old) is { } now
            ? new Moved(now, null, Affine.Fit(p.From, p.To) is var f && f.Map(now.Bounds.Left, now.Bounds.Bottom) is var a && f.Map(now.Bounds.Right, now.Bounds.Top) is var b ? new(a.X, a.Y, b.X, b.Y) : p.To)
            : throw new NotSupportedException(T("otro cambio posterior depende de este texto.")))] }).Run(bytes);
    }

    /// <summary>Dónde quedan las líneas de un texto del grupo.</summary>
    internal static IEnumerable<PdfContentBounds> Landed(Moved piece)
    {
        Affine fit = Affine.Fit(piece.From, piece.To);
        foreach (TextRow row in piece.Text!.Rows)
        {
            var (l, b) = fit.Map(row.Bounds.Left, row.Bounds.Bottom);
            var (r, t) = fit.Map(row.Bounds.Right, row.Bounds.Top);
            yield return new(l, b, r, t);
        }
    }
}

/// <summary>Los cambios que ha tenido un texto desde que se abrió el documento, y cómo era.</summary>
public sealed record TextHistory
{
    internal DocumentVersion Version { get; init; } = null!;
    internal IReadOnlyList<int> Chain { get; init; } = [];
    /// <summary>De los cambios de varias cosas a la vez, cuáles son de este texto.</summary>
    internal IReadOnlyDictionary<int, HashSet<Moved>> Shares { get; init; } = new Dictionary<int, HashSet<Moved>>();
    internal IReadOnlyList<PdfContentBounds> Zones { get; init; } = [];
    internal EditableBlock Current { get; init; } = null!;
    public string OriginalText { get; init; } = "";
    /// <summary>La letra que tenía; null si solo se ha movido.</summary>
    public BlockStyle? OriginalStyle { get; init; }

    /// <summary>Sigue hacia atrás el rastro de un bloque: qué cambios lo tocaron. Null si está como al abrir el PDF.</summary>
    internal static TextHistory? Of(DocumentVersion version, EditableBlock block)
    {
        int page = block.PageIndex < version.PageIds.Length ? version.PageIds[block.PageIndex] : -1;
        if (page < 0) return null;
        var rows = block.Rows.Select(r => r.Bounds).ToList();
        var zones = new List<PdfContentBounds>(rows);
        var chain = new List<int>();
        var shares = new Dictionary<int, HashSet<Moved>>();
        for (int i = version.Log.Count - 1; i >= 0; i--)
        {
            if (version.Log[i] is GroupMove group && group.Before.PageIds[group.PageIndex] == page)
            {
                // De dónde venía cada uno se suma al acabar: si no, el que ha caído donde estaba su vecino se tomaría por él.
                var origins = new List<PdfContentBounds>();
                foreach (Moved piece in group.Pieces.Where(p => p.Text is not null))
                {
                    List<PdfContentBounds> landed = [.. GroupMove.Landed(piece)];
                    if (rows.RemoveAll(r => landed.Any(a => TextChange.Near(a, r))) == 0) continue;
                    if (!shares.TryGetValue(i, out HashSet<Moved>? own)) { shares[i] = own = new(ReferenceEqualityComparer.Instance); chain.Insert(0, i); }
                    own.Add(piece);
                    origins.AddRange(piece.Text!.Rows.Select(r => r.Bounds));
                    zones.AddRange(landed);
                    zones.AddRange(piece.Text.Rows.Select(r => r.Bounds));
                }
                rows.AddRange(origins);
                continue;
            }
            if (version.Log[i] is not TextChange change || change.Before.PageIds[change.Block.PageIndex] != page) continue;
            var (removed, added) = change.Rows;
            if (rows.RemoveAll(r => added.Any(a => TextChange.Near(a, r))) == 0) continue;
            chain.Insert(0, i);
            rows.AddRange(removed);
            zones.AddRange(removed);
            zones.AddRange(added);
        }
        if (chain.Count == 0) return null;
        return new TextHistory
        {
            Version = version, Chain = chain, Shares = shares, Zones = zones, Current = block,
            OriginalText = shares.TryGetValue(chain[0], out HashSet<Moved>? first) ? first.First().Text!.Text : ((TextChange)version.Log[chain[0]]).Block.Text,
            OriginalStyle = chain.Select(i => version.Log[i]).OfType<TextEdit>().FirstOrDefault()?.Style
        };
    }

    /// <summary>El documento sin los cambios de este texto y con todos los demás, repetidos encima. Con <paramref name="onlyFont"/>,
    /// solo se deshace el cambio de fuente, y <paramref name="then"/> se aplica al final sobre el texto con su letra de antes.</summary>
    internal DocumentVersion Rebuild(bool onlyFont, TextEdit? then = null)
    {
        int first = Chain[0];
        DocumentVersion state = Version.Log[first].Before;
        for (int i = first; i < Version.Log.Count; i++)
        {
            DocumentChange change = Version.Log[i];
            bool own = Chain.Contains(i);
            // De un cambio de varias cosas se quita solo lo de este texto: las demás se quedan donde se pusieron. Y mover no cambia la letra.
            if (own && change is GroupMove group)
            {
                if (!onlyFont && group.Pieces.Count == Shares[i].Count && group.Rest is null) continue;
                if (!onlyFont) change = group with { Pieces = [.. group.Pieces.Where(p => !Shares[i].Contains(p))] };
            }
            else if (own && !onlyFont) continue;
            else if (own) change = ((TextChange)change).WithoutFont();
            byte[] now = state.Bytes, bytes = change.Repeat(now);
            // Era solo un cambio de fuente: ya no hay nada que apuntar.
            if (ReferenceEquals(bytes, now)) continue;
            state = Next(state, change, bytes, change.After.PageIds, sameRows: !own);
        }
        Check(state);
        if (then is null) return state;
        EditableBlock block = TextEditService.FindAgain(state.Bytes, Current)
            ?? throw new NotSupportedException(T("no se encuentra el texto con su letra de antes."));
        TextEdit last = then with { Block = block, Format = then.Format with { Family = null, DocumentFonts = null, OriginalFont = false } };
        byte[] start = state.Bytes, edited = last.Repeat(start);
        return ReferenceEquals(edited, start) ? state : Next(state, last, edited, state.PageIds);
    }

    internal static DocumentVersion Next(DocumentVersion before, DocumentChange change, byte[] bytes, int[] pageIds, bool sameRows = false)
    {
        var after = new DocumentVersion(bytes, before.Log, pageIds, before);
        if (sameRows && change is TextChange text) _ = text.Rows;
        DocumentChange linked = change with { Before = before, After = after };
        if (!sameRows && linked is TextChange fresh) fresh.ForgetRows();
        return after.WithLast(linked);
    }

    /// <summary>Fuera de donde estaba y está este texto, la página tiene que verse igual que antes de restaurarlo.</summary>
    private void Check(DocumentVersion restored)
    {
        using PdfiumDocument now = PdfiumDocument.Open(Version.Bytes), then = PdfiumDocument.Open(restored.Bytes);
        if (now.PageCount == then.PageCount
            && PageCheck.Compare(now, then, Current.PageIndex, [.. Zones.Select(z => new PdfContentBounds(z.Left - 6, z.Bottom - 6, z.Right + 6, z.Top + 6))]).OutsideRatio <= 0.0004) return;
        throw new NotSupportedException(T("cambiaría también otra parte de la página, así que se deja como está."));
    }
}

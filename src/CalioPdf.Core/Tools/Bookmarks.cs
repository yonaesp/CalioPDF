using KillerPdf.Engine.Editing;

namespace CalioPdf.Core.Tools;

/// <summary>Dónde cae un marcador que se arrastra, respecto al que tiene debajo.</summary>
public enum BookmarkDrop { Before, Into, After }

/// <summary>Cambiar de sitio los marcadores. La lista va seguida, de arriba abajo, y cada uno lleva su nivel: lo que cuelga de uno es lo que va detrás con más nivel.</summary>
public static class Bookmarks
{
    /// <summary>Dónde acaba lo que cuelga de un marcador.</summary>
    public static int End(IReadOnlyList<PdfBookmarkOutlineItem> list, int at)
    {
        int end = at + 1;
        while (end < list.Count && list[end].Level > list[at].Level) end++;
        return end;
    }

    /// <summary>¿Se puede soltar ahí? Uno no cabe dentro de sí mismo ni de lo que cuelga de él.</summary>
    public static bool CanMove(IReadOnlyList<PdfBookmarkOutlineItem> list, int from, int to) =>
        from >= 0 && to >= 0 && from < list.Count && to < list.Count && (to < from || to >= End(list, from));

    /// <summary>Lo lleva a otro sitio con todo lo que cuelga de él.</summary>
    /// <param name="open">Si el de debajo enseña lo suyo: «detrás» es entonces el primero de los de dentro, que es donde se ve la raya.</param>
    /// <returns>Su puesto nuevo, o -1 si se queda como estaba.</returns>
    public static int Move(List<PdfBookmarkOutlineItem> list, int from, int to, BookmarkDrop drop, bool open = false)
    {
        if (!CanMove(list, from, to)) return -1;
        int end = End(list, from), level = list[to].Level, at;
        bool first = drop == BookmarkDrop.After && open && End(list, to) > to + 1;
        if (drop == BookmarkDrop.Before) at = to;
        else if (first) (at, level) = (to + 1, level + 1);
        else at = End(list, to);
        if (drop == BookmarkDrop.Into) { level++; list[to] = list[to] with { IsOpen = true }; }
        int by = level - list[from].Level;
        if (by == 0 && (at == from || at == end)) return -1;
        List<PdfBookmarkOutlineItem> own = [.. list.GetRange(from, end - from).Select(i => i with { Level = i.Level + by })];
        list.RemoveRange(from, own.Count);
        // Puede caer justo detrás de lo suyo, o dentro de su tramo si era el último de ese padre.
        if (at >= end) at -= own.Count; else if (at > from) at = from;
        list.InsertRange(at, own);
        return at;
    }
}

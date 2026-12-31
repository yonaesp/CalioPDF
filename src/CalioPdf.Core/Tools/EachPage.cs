using System.Runtime.ExceptionServices;

namespace CalioPdf.Core.Tools;

/// <summary>Leer muchas páginas a la vez: el motor lo admite, y pasar a Word un documento largo tarda la mitad. Lo que se pinta con PDFium va de una en una
/// de todos modos, que él solo sabe hacer una cosa cada vez.</summary>
internal static class EachPage
{
    /// <summary>Lo de cada página, en su orden. Si una falla, sale su error tal cual, el de la primera.</summary>
    public static T[] Read<T>(IReadOnlyList<int> pages, Func<int, T> read, CancellationToken cancel = default, Action<int>? done = null)
    {
        var all = new T[pages.Count];
        if (pages.Count < 3)
        {
            for (int n = 0; n < pages.Count; n++) { cancel.ThrowIfCancellationRequested(); done?.Invoke(n + 1); all[n] = read(pages[n]); }
            return all;
        }
        int count = 0;
        object turn = new();
        try
        {
            // Más de cuatro a la vez no ahorra casi nada y llena la memoria.
            Parallel.For(0, pages.Count, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 4) }, n =>
            {
                all[n] = read(pages[n]);
                if (done is not null) lock (turn) done(++count);
            });
        }
        catch (AggregateException e)
        {
            Exception first = e.Flatten().InnerExceptions.FirstOrDefault(i => i is OperationCanceledException) ?? e.Flatten().InnerExceptions[0];
            ExceptionDispatchInfo.Throw(first);
        }
        return all;
    }
}

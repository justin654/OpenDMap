using System.Runtime.ExceptionServices;

namespace OpenDMap.Editing;

public static class ParallelWork
{
    /// <summary>Works on several things at once. Throws the first real error, after all threads have ended.</summary>
    internal static void Run<T>(IEnumerable<T> things, int atOnce, Action<T> work, CancellationToken stop = default) =>
        Run(things, atOnce, () => 0, (thing, _) => work(thing), stop);

    /// <param name="own">Makes what each thread keeps for itself, such as its buffers.</param>
    internal static void Run<T, TOwn>(IEnumerable<T> things, int atOnce, Func<TOwn> own, Action<T, TOwn> work,
        CancellationToken stop = default)
    {
        try
        {
            Parallel.ForEach(things, new ParallelOptions { MaxDegreeOfParallelism = atOnce, CancellationToken = stop }, own,
                (thing, _, mine) =>
            {
                work(thing, mine);
                return mine;
            }, _ => { });
        }
        catch (AggregateException many)
        {
            ExceptionDispatchInfo.Throw(many.FirstCause());
        }
    }

    internal static TResult[] Map<T, TResult>(IReadOnlyList<T> things, int atOnce, Func<T, TResult> work)
    {
        var results = new TResult[things.Count];
        Run(Enumerable.Range(0, things.Count), atOnce, i => results[i] = work(things[i]));
        return results;
    }

    /// <summary>The first real error, not the cancelling that followed it.</summary>
    public static Exception FirstCause(this AggregateException many)
    {
        var all = many.Flatten().InnerExceptions;
        return all.FirstOrDefault(e => e is not OperationCanceledException) ?? all.FirstOrDefault() ?? many;
    }
}

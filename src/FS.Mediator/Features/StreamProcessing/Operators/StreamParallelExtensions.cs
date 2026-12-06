using System.Runtime.CompilerServices;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.StreamProcessing.Operators;

/// <summary>
/// Bounded parallel transform for <see cref="IAsyncEnumerable{T}"/> pipelines (for example running inference or
/// enrichment calls for several items at once) without reading the whole source ahead.
/// </summary>
public static class StreamParallelExtensions
{
    /// <summary>
    /// Projects each item of <paramref name="source"/> with <paramref name="selector"/>, running at most
    /// <paramref name="maxDegreeOfParallelism"/> calls at the same time.
    /// </summary>
    /// <typeparam name="TSource">The type of the source items.</typeparam>
    /// <typeparam name="TResult">The type of the results.</typeparam>
    /// <param name="source">The stream to transform.</param>
    /// <param name="selector">
    /// The asynchronous transform. Each call receives a token that is cancelled when the enumeration is cancelled,
    /// another call or the source fails, or the consumer stops early. Each call runs on the thread pool, like the
    /// body of <see cref="Parallel.ForEachAsync{TSource}(IAsyncEnumerable{TSource}, ParallelOptions, Func{TSource, CancellationToken, ValueTask})"/>,
    /// so CPU-bound and synchronous selectors run in parallel too.
    /// </param>
    /// <param name="maxDegreeOfParallelism">The maximum number of concurrent <paramref name="selector"/> calls; at least 1.</param>
    /// <param name="preserveOrder">
    /// <see langword="true"/> (default) to emit results in source order; <see langword="false"/> to emit them as they
    /// complete (results that are ready at the same time are emitted in source order).
    /// </param>
    /// <returns>A stream with one result per source item.</returns>
    /// <remarks>
    /// <para>
    /// Memory is bounded: an item is read from the source only while fewer than
    /// <paramref name="maxDegreeOfParallelism"/> items are being processed or waiting to be emitted. With
    /// <paramref name="preserveOrder"/> a slow item therefore holds back reading once that window is full (results
    /// that are ready behind it count towards the window), and a consumer that does not pull stops the source.
    /// </para>
    /// <para>
    /// Failures are fail-fast: the first failure observed, from a <paramref name="selector"/> call or from the
    /// source, cancels the calls still running, waits for them to finish and is then rethrown; results not yet
    /// emitted are discarded. When the consumer stops early (break, dispose or cancellation), the running calls and any
    /// pending source read are cancelled and awaited, and the source is disposed, before disposal completes, so no work
    /// outlives the enumeration. Cancellation is cooperative: a call that ignores its token delays this.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="selector"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDegreeOfParallelism"/> is less than 1.</exception>
    public static IAsyncEnumerable<TResult> SelectParallel<TSource, TResult>(this IAsyncEnumerable<TSource> source,
        Func<TSource, CancellationToken, ValueTask<TResult>> selector, int maxDegreeOfParallelism, bool preserveOrder = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDegreeOfParallelism, 1);

        return ParallelIterator(source, selector, maxDegreeOfParallelism, preserveOrder, CancellationToken.None);
    }

    private static async IAsyncEnumerable<TResult> ParallelIterator<TSource, TResult>(IAsyncEnumerable<TSource> source,
        Func<TSource, CancellationToken, ValueTask<TResult>> selector, int maxDegreeOfParallelism, bool preserveOrder,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = stop.Token;
        var enumerator = source.GetAsyncEnumerator(token);
        // Calls in source order, running or completed but not yet emitted.
        var window = new List<Task<TResult>>(maxDegreeOfParallelism);
        var waitSet = new List<Task>(maxDegreeOfParallelism + 1);
        Task<bool>? pendingMove = null;
        var sourceDone = false;

        try
        {
            while (true)
            {
                // Read while there is room; synchronous reads are taken directly.
                while (!sourceDone && pendingMove is null && window.Count < maxDegreeOfParallelism)
                {
                    var move = enumerator.MoveNextAsync();
                    if (!move.IsCompleted)
                    {
                        pendingMove = move.AsTask();
                        break;
                    }

                    if (move.GetAwaiter().GetResult()) window.Add(Run(selector, enumerator.Current, token));
                    else sourceDone = true;
                }

                if (pendingMove is { IsCompleted: true })
                {
                    var moved = await pendingMove.ConfigureAwait(false); // rethrows a source failure
                    pendingMove = null;
                    if (moved) window.Add(Run(selector, enumerator.Current, token));
                    else sourceDone = true;
                    continue;
                }

                foreach (var call in window)
                {
                    if (call.IsFaulted || call.IsCanceled) await call.ConfigureAwait(false); // rethrows; finally cancels the rest
                }

                var ready = NextReady(window, preserveOrder);
                if (ready >= 0)
                {
                    var result = window[ready].Result;
                    window.RemoveAt(ready);
                    yield return result;
                    continue;
                }

                if (sourceDone && window.Count == 0) yield break;

                // A call can finish between the checks above and here: then there is nothing to wait for
                if (!FillPendingWaitSet(waitSet, window, pendingMove, preserveOrder)) continue;
                await Task.WhenAny(waitSet).ConfigureAwait(false);
            }
        }
        finally
        {
            if (window.Count > 0 || pendingMove != null)
            {
                waitSet.Clear();
                waitSet.AddRange(window);
                if (pendingMove != null) waitSet.Add(pendingMove);
                await BackgroundProducer.StopAsync(stop, Task.WhenAll(waitSet)).ConfigureAwait(false);
            }

            await enumerator.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Starts a call on the thread pool so synchronous or CPU-bound selectors run in parallel; a throw becomes a
    /// faulted task. The call is always started (CancellationToken.None) so it observes cancellation through its own
    /// token and every started call is awaited before the enumeration ends.
    /// </summary>
    private static Task<TResult> Run<TSource, TResult>(Func<TSource, CancellationToken, ValueTask<TResult>> selector,
        TSource item, CancellationToken cancellationToken)
    {
        return Task.Run(() => selector(item, cancellationToken).AsTask(), CancellationToken.None);
    }

    /// <summary>
    /// Collects the tasks worth waiting for: calls still running and the pending source read. A finished call that
    /// cannot be emitted yet (in source order, a successful call behind a running head) is left out: waiting on it would
    /// return immediately and spin the loop (100% of a core) until the head finishes.
    /// <para>
    /// Returns <see langword="false"/> when there is nothing to wait for because something the loop can act on has
    /// finished since it last looked (the calls run concurrently): a call that can be emitted, a failed call, or the
    /// source read. The loop then goes round again instead of waiting (an empty set would make Task.WhenAny throw, and
    /// waiting on the rest would hold back a ready result).
    /// </para>
    /// </summary>
    internal static bool FillPendingWaitSet<TResult>(List<Task> waitSet, List<Task<TResult>> window, Task<bool>? pendingMove,
        bool preserveOrder)
    {
        waitSet.Clear();
        for (var i = 0; i < window.Count; i++)
        {
            var call = window[i];
            if (!call.IsCompleted)
            {
                waitSet.Add(call);
                continue;
            }

            if (i == 0 || !preserveOrder || !call.IsCompletedSuccessfully) return false;
        }

        if (pendingMove != null)
        {
            if (pendingMove.IsCompleted) return false;
            waitSet.Add(pendingMove);
        }

        return waitSet.Count > 0;
    }

    /// <summary>Index of the next result to emit, or -1 if none is ready.</summary>
    private static int NextReady<TResult>(List<Task<TResult>> window, bool preserveOrder)
    {
        if (preserveOrder) return window.Count > 0 && window[0].IsCompletedSuccessfully ? 0 : -1;

        for (var i = 0; i < window.Count; i++)
        {
            if (window[i].IsCompletedSuccessfully) return i;
        }

        return -1;
    }
}

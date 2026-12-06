using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.StreamProcessing.Operators;

/// <summary>
/// Batching operator for <see cref="IAsyncEnumerable{T}"/> pipelines: groups items into arrays by size or by time,
/// whichever limit is reached first (for example to feed a model or a bulk insert with micro-batches).
/// </summary>
public static class StreamBatchingExtensions
{
    // Upper bound for the buffer's initial capacity, so a large maxSize does not allocate up front.
    private const int InitialCapacityLimit = 1024;

    /// <summary>
    /// Groups the items of <paramref name="source"/> into batches. A batch is emitted as soon as it holds
    /// <paramref name="maxSize"/> items, or once <paramref name="maxWait"/> has elapsed since its first item arrived,
    /// whichever happens first. Unlike <c>AsyncEnumerable.Chunk</c>, a slow source cannot hold a partial batch back
    /// indefinitely.
    /// </summary>
    /// <typeparam name="T">The type of the items.</typeparam>
    /// <param name="source">The stream to batch.</param>
    /// <param name="maxSize">The maximum number of items in a batch; at least 1.</param>
    /// <param name="maxWait">
    /// How long a batch may wait for more items after its first item arrived; greater than zero and at most
    /// <c>uint.MaxValue - 1</c> milliseconds.
    /// </param>
    /// <param name="timeProvider">The clock for <paramref name="maxWait"/>; defaults to <see cref="TimeProvider.System"/>.</param>
    /// <returns>A stream of non-empty batches, in source order, every item exactly once.</returns>
    /// <remarks>
    /// <para>The remaining items are emitted as a final batch when the source completes. Empty batches are never emitted.</para>
    /// <para>
    /// If the source throws, the items buffered so far are emitted as a last batch and the exception is rethrown on the
    /// next <c>MoveNextAsync</c>: the consumer sees exactly the items the source produced before the failure, as it
    /// would without batching. When the failure is the consumer's own cancellation, the partial batch is dropped
    /// and the <see cref="OperationCanceledException"/> propagates immediately.
    /// </para>
    /// <para>
    /// The cancellation token of the enumeration is passed to the source. While a batch is waiting for its
    /// deadline, one read from the source may be in flight; when the consumer stops early (break, dispose or
    /// cancellation) that read is cancelled and awaited, and the source is disposed, before disposal completes.
    /// A source that ignores its cancellation token delays this until it produces its next item.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maxSize"/> is less than 1, or <paramref name="maxWait"/> is not a positive timer duration.
    /// </exception>
    public static IAsyncEnumerable<T[]> BatchByCountOrTime<T>(this IAsyncEnumerable<T> source, int maxSize,
        TimeSpan maxWait, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSize, 1);
        StreamOperatorGuard.ThrowIfNotTimerDuration(maxWait, nameof(maxWait));

        return BatchIterator(source, maxSize, maxWait, timeProvider ?? TimeProvider.System, CancellationToken.None);
    }

    private static async IAsyncEnumerable<T[]> BatchIterator<T>(IAsyncEnumerable<T> source, int maxSize,
        TimeSpan maxWait, TimeProvider timeProvider, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var deadline = new BatchDeadline(maxWait, timeProvider, cancellationToken);
        var enumerator = source.GetAsyncEnumerator(stop.Token);
        var batch = new List<T>(Math.Min(maxSize, InitialCapacityLimit));
        Task<bool>? pendingMove = null;

        try
        {
            while (true)
            {
                var step = Step.Item;
                ExceptionDispatchInfo? failure = null;
                try
                {
                    step = await NextStepAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    pendingMove = null;
                    failure = ExceptionDispatchInfo.Capture(ex);
                }

                if (failure != null)
                {
                    // Deliver what the source produced before failing, unless the consumer itself cancelled.
                    if (batch.Count > 0 && !cancellationToken.IsCancellationRequested)
                        yield return TakeBatch();
                    failure.Throw();
                }

                switch (step)
                {
                    case Step.Deadline:
                        // The deadline task is only cancelled through the consumer's token (TakeBatch drops it first).
                        cancellationToken.ThrowIfCancellationRequested();
                        yield return TakeBatch();
                        break;

                    case Step.End:
                        if (batch.Count > 0) yield return TakeBatch();
                        yield break;

                    default:
                        batch.Add(enumerator.Current);
                        if (batch.Count >= maxSize) yield return TakeBatch();
                        else if (batch.Count == 1) deadline.Start();
                        break;
                }
            }
        }
        finally
        {
            deadline.Stop();
            if (pendingMove != null) await BackgroundProducer.StopAsync(stop, pendingMove).ConfigureAwait(false);
            await enumerator.DisposeAsync().ConfigureAwait(false);
        }

        async ValueTask<Step> NextStepAsync()
        {
            if (deadline.Task is { IsCompleted: true }) return Step.Deadline;

            if (pendingMove is null)
            {
                var move = enumerator.MoveNextAsync();
                if (move.IsCompleted) return move.GetAwaiter().GetResult() ? Step.Item : Step.End;
                pendingMove = move.AsTask();
            }

            // A batch is open: wait for the next item or its deadline. The read stays pending if the deadline wins.
            if (deadline.Task is { } due && await Task.WhenAny(pendingMove, due).ConfigureAwait(false) == due)
                return Step.Deadline;

            var moved = await pendingMove.ConfigureAwait(false);
            pendingMove = null;
            return moved ? Step.Item : Step.End;
        }

        T[] TakeBatch()
        {
            deadline.Stop();
            var items = batch.ToArray();
            batch.Clear();
            return items;
        }
    }

    private enum Step
    {
        Item,
        Deadline,
        End
    }

    /// <summary>The timer of the open batch; stopping it releases the timer so none outlives its batch.</summary>
    private sealed class BatchDeadline(TimeSpan wait, TimeProvider timeProvider, CancellationToken cancellationToken)
        : IDisposable
    {
        private CancellationTokenSource? _cts;

        /// <summary>Completes when the open batch is due; cancelled if the consumer cancels. Null when no batch is open.</summary>
        public Task? Task { get; private set; }

        public void Start()
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task = System.Threading.Tasks.Task.Delay(wait, timeProvider, _cts.Token);
        }

        public void Stop()
        {
            if (_cts is null) return;
            _cts.Cancel();
            _cts.Dispose();
            _cts = null;
            Task = null;
        }

        public void Dispose() => Stop();
    }
}

using System.Threading.Channels;

namespace FS.Mediator.Internal;

/// <summary>
/// Channel between the background producer of a channel-based streaming behavior and the behavior's iterator.
/// <para>
/// The channel holds a single item and its writer waits while it is full, so the stream stays pull-driven: the
/// producer asks the upstream for the next item only after the consumer has taken the previous one. At any time the
/// producer is at most two items ahead of the consumer (one in the channel, one waiting to be written), however slow
/// the consumer is; an unbounded channel would instead read the whole upstream (a database cursor, a file) into memory
/// and defeat a backpressure behavior registered further in.
/// </para>
/// <para>
/// Because the producer now waits for the consumer, time-based behaviors must decide whether that wait counts.
/// <see cref="WriteAsync{T}"/> reports how long a write waited for room so they can leave it out.
/// </para>
/// </summary>
internal static class HandoffChannel
{
    /// <summary>Items the channel holds: one, enough for the producer to fetch the next item while one is consumed.</summary>
    public const int Capacity = 1;

    /// <summary>Creates the bounded, single-reader, single-writer channel described on <see cref="HandoffChannel"/>.</summary>
    public static Channel<T> Create<T>() => Channel.CreateBounded<T>(new BoundedChannelOptions(Capacity)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = true
    });

    /// <summary>
    /// Writes <paramref name="item"/>, waiting while the consumer has not taken the previous one, and returns how long
    /// it waited (<see cref="TimeSpan.Zero"/> when there was room). <paramref name="cancellationToken"/> must be the
    /// producer's token: it ends the wait when the consumer leaves or the caller cancels.
    /// </summary>
    public static async ValueTask<TimeSpan> WriteAsync<T>(
        ChannelWriter<T> writer, T item, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        // Like ChannelWriter.WriteAsync, fail on a cancelled token even when there is room: an upstream that ignores
        // its token is still stopped at its next item.
        cancellationToken.ThrowIfCancellationRequested();
        if (writer.TryWrite(item)) return TimeSpan.Zero;

        var waitStarted = timeProvider.GetTimestamp();
        await writer.WriteAsync(item, cancellationToken).ConfigureAwait(false);
        return timeProvider.GetElapsedTime(waitStarted);
    }
}

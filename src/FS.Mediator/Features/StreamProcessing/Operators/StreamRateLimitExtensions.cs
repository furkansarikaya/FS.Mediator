using System.Runtime.CompilerServices;

namespace FS.Mediator.Features.StreamProcessing.Operators;

/// <summary>
/// Rate limiting operator for <see cref="IAsyncEnumerable{T}"/> pipelines (for example to stay within the quota of
/// a downstream API or model endpoint).
/// </summary>
public static class StreamRateLimitExtensions
{
    /// <summary>
    /// Passes the items of <paramref name="source"/> through unchanged, delaying them so that at most
    /// <paramref name="maxItems"/> items are emitted within any interval of length <paramref name="window"/>.
    /// </summary>
    /// <typeparam name="T">The type of the items.</typeparam>
    /// <param name="source">The stream to rate limit.</param>
    /// <param name="maxItems">The maximum number of items per window; at least 1.</param>
    /// <param name="window">
    /// The length of the window; greater than zero and at most <c>uint.MaxValue - 1</c> milliseconds.
    /// </param>
    /// <param name="timeProvider">The clock for the window; defaults to <see cref="TimeProvider.System"/>.</param>
    /// <returns>The same items, in the same order.</returns>
    /// <remarks>
    /// <para>
    /// Algorithm: sliding window log. The emission times of the last <paramref name="maxItems"/> items are kept;
    /// the next item is held until the oldest of them is <paramref name="window"/> old. This is a strict guarantee for
    /// every interval (a token bucket would allow up to twice the limit across a window boundary), and it still
    /// allows bursts of up to <paramref name="maxItems"/> items after a quiet period. For evenly spaced items, use
    /// <paramref name="maxItems"/> = 1 with a window of the desired spacing. Memory grows to at most
    /// <paramref name="maxItems"/> timestamps.
    /// </para>
    /// <para>
    /// The item is read from the source first and then held while waiting (a timer, no polling), so completion
    /// is never delayed. Source exceptions propagate unchanged. The cancellation token of the enumeration is passed to
    /// the source and also cancels the wait.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maxItems"/> is less than 1, or <paramref name="window"/> is not a positive timer duration.
    /// </exception>
    public static IAsyncEnumerable<T> RateLimit<T>(this IAsyncEnumerable<T> source, int maxItems, TimeSpan window,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxItems, 1);
        StreamOperatorGuard.ThrowIfNotTimerDuration(window, nameof(window));

        return RateLimitIterator(source, maxItems, window, timeProvider ?? TimeProvider.System, CancellationToken.None);
    }

    private static async IAsyncEnumerable<T> RateLimitIterator<T>(IAsyncEnumerable<T> source, int maxItems,
        TimeSpan window, TimeProvider timeProvider, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Emission timestamps of the most recent items, oldest first.
        var emitted = new Queue<long>();

        await foreach (var item in source.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (emitted.Count == maxItems)
            {
                var oldest = emitted.Dequeue();
                TimeSpan elapsed;
                while ((elapsed = timeProvider.GetElapsedTime(oldest)) < window)
                {
                    // Round up to whole milliseconds: timers have millisecond resolution, so a sub-millisecond delay
                    // completes at once and the loop would spin until the window has passed.
                    var wait = TimeSpan.FromMilliseconds(Math.Ceiling((window - elapsed).TotalMilliseconds));
                    await Task.Delay(wait, timeProvider, cancellationToken).ConfigureAwait(false);
                }
            }

            emitted.Enqueue(timeProvider.GetTimestamp());
            yield return item;
        }
    }
}

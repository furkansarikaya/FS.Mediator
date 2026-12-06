namespace FS.Mediator.Internal;

/// <summary>
/// Shutdown for the background producer of the channel-based streaming behaviors. Their iterators call
/// <see cref="StopAsync"/> from a <c>finally</c> block: when the consumer leaves early (break, dispose or its own
/// cancellation) the producer would otherwise keep reading the upstream stream with nobody listening.
/// </summary>
internal static class BackgroundProducer
{
    /// <summary>
    /// Cancels <paramref name="producerCts"/> and waits for <paramref name="producer"/> to finish without rethrowing
    /// its outcome (the consumer is gone, or has already observed it). A no-op wait once the producer has completed.
    /// </summary>
    public static async Task StopAsync(CancellationTokenSource producerCts, Task producer)
    {
        await producerCts.CancelAsync().ConfigureAwait(false);
        await producer.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _ = producer.Exception; // observe a failure nobody awaits any more
    }
}

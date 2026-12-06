using System.Runtime.CompilerServices;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Telemetry;
using FS.Mediator.Features.Timeout.Exceptions;
using FS.Mediator.Features.Timeout.Models.Options;
using Microsoft.Extensions.Logging;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.Timeout.Behaviors.Streaming;

/// <summary>
/// Streaming pipeline behavior that enforces a maximum time the upstream stream may take to produce its items.
///
/// Think of this as a parking meter for the upstream: it runs while the behavior is waiting for the upstream to
/// produce its next item (or to complete) and is paused while an item waits for the consumer. When the accumulated
/// upstream time reaches <see cref="TimeoutOptions.DefaultTimeout"/>, the upstream is cancelled and the stream fails
/// with <see cref="MediatorTimeoutException"/> after the items produced so far have been delivered.
///
/// Unlike the regular <see cref="TimeoutBehavior{TRequest, TResponse}"/> which times out a single request/response
/// cycle, this behavior limits the whole stream: the budget is shared by all items, it is not a time-between-items
/// limit. A stream that produces one item per second for 10 minutes times out at the configured limit, even though
/// each individual item arrives promptly.
///
/// What the budget does not include: the upstream is read pull-driven (the producer hands items over through a
/// single-item channel), so while the consumer is still busy with earlier items the producer waits before it asks the
/// upstream for more. That time is the consumer's, not the upstream's, and does not count: a slow consumer never makes
/// a fast upstream time out. To limit how long a caller may take to consume a stream, cancel the caller's token.
///
/// The implementation uses the Channel-based pattern:
/// 1. A background producer pulls items from the upstream and hands them to a single-item channel, so it reads the
///    next item only after the consumer has taken the previous one
/// 2. A timer-based <see cref="CancellationTokenSource"/>, linked with the caller's token, is passed to the upstream;
///    its timer is armed with the remaining budget while the upstream is asked for an item and disarmed otherwise
/// 3. If the timer fires, the <see cref="OperationCanceledException"/> is caught in the producer
/// 4. After the channel drains, the behavior throws <see cref="MediatorTimeoutException"/>
///
/// This behavior protects against:
/// - Streams that produce data indefinitely without completing
/// - Slow producers that drip-feed items but never finish
/// - Hung connections to external data sources
/// </summary>
/// <typeparam name="TRequest">The type of streaming request being processed.</typeparam>
/// <typeparam name="TResponse">The type of each item in the stream.</typeparam>
public class StreamingTimeoutBehavior<TRequest, TResponse>(
    ILogger<StreamingTimeoutBehavior<TRequest, TResponse>> logger,
    StreamingTimeoutOptions options,
    TimeProvider? timeProvider = null) : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    private readonly ILogger<StreamingTimeoutBehavior<TRequest, TResponse>> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly StreamingTimeoutOptions _options = OptionGuard.Validated(options, static o => o.Validate());
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async IAsyncEnumerable<TResponse> HandleAsync(
        TRequest request,
        StreamRequestHandlerDelegate<TResponse> next,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var requestName = typeof(TRequest).Name;
        var timeout = _options.DefaultTimeout;

        _logger.LogDebug("Starting streaming request {RequestName} with timeout of {Timeout}s", requestName, timeout.TotalSeconds);

        // The timer starts disarmed: it runs only while the upstream is being asked for an item. The consumer-left source
        // lets the iterator stop the producer when the consumer abandons the stream, without that being mistaken for a
        // timeout.
        using var timerCts = new CancellationTokenSource(System.Threading.Timeout.InfiniteTimeSpan, _timeProvider);
        using var consumerLeftCts = new CancellationTokenSource();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timerCts.Token, consumerLeftCts.Token);

        var channel = HandoffChannel.Create<TResponse>();
        var reader = channel.Reader;
        var writer = channel.Writer;
        var timedOut = false;

        // Background task produces items with the timeout-linked token
        var producerTask = Task.Run(async () =>
        {
            try
            {
                var remaining = timeout;
                var upstream = next(timeoutCts.Token).GetAsyncEnumerator(timeoutCts.Token);
                await using (upstream.ConfigureAwait(false))
                {
                    while (true)
                    {
                        // Run the meter while the upstream works on the next item
                        if (remaining <= TimeSpan.Zero) await timerCts.CancelAsync().ConfigureAwait(false);
                        else timerCts.CancelAfter(remaining);

                        var askedAt = _timeProvider.GetTimestamp();
                        bool hasItem;
                        try
                        {
                            hasItem = await upstream.MoveNextAsync().ConfigureAwait(false);
                        }
                        finally
                        {
                            timerCts.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan);
                            remaining -= _timeProvider.GetElapsedTime(askedAt);
                        }

                        if (!hasItem) break;

                        // Waiting here for the consumer is not upstream time: the meter is paused. The token still ends
                        // the wait when the caller cancels or the consumer leaves (and fails it once the budget is spent).
                        await writer.WriteAsync(upstream.Current, timeoutCts.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !consumerLeftCts.IsCancellationRequested)
            {
                // Our timeout fired, not the caller's cancellation
                timedOut = true;
                _logger.LogWarning("Streaming request {RequestName} timed out after {Timeout}s", requestName, timeout.TotalSeconds);
                MediatorInstrumentation.RecordTimeout(TelemetryNames<TRequest>.TypeName, MediatorInstrumentation.Stream);
            }
            finally
            {
                writer.Complete();
            }
        }, CancellationToken.None); // never skip the producer: only it completes the channel the consumer is reading

        try
        {
            // Yield items from the channel - safe, no try-catch needed
            await foreach (var item in reader.ReadAllAsync(cancellationToken))
            {
                yield return item;
            }

            await producerTask;
        }
        finally
        {
            // No-op when the stream completed; stops the producer when the consumer left early
            await BackgroundProducer.StopAsync(consumerLeftCts, producerTask);
        }

        // After all buffered items are delivered, throw if we timed out
        if (timedOut)
        {
            throw new MediatorTimeoutException(typeof(TRequest), timeout);
        }
    }
}

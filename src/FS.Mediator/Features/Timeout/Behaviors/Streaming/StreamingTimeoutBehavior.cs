using System.Runtime.CompilerServices;
using System.Threading.Channels;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Telemetry;
using FS.Mediator.Features.Timeout.Exceptions;
using FS.Mediator.Features.Timeout.Models.Options;
using Microsoft.Extensions.Logging;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.Timeout.Behaviors.Streaming;

/// <summary>
/// Streaming pipeline behavior that enforces a maximum total duration for streaming operations.
///
/// Think of this as a parking meter for a streaming operation. When you park (start streaming),
/// you feed the meter with your allotted time. The meter ticks down continuously, and when
/// time expires, you get a ticket (timeout exception) regardless of whether you're still
/// loading groceries (processing items) into your car.
///
/// Unlike the regular <see cref="TimeoutBehavior{TRequest, TResponse}"/> which times out a
/// single request/response cycle, this behavior times the entire stream duration from the
/// moment enumeration begins until the last item is yielded or the stream completes.
///
/// The implementation uses the Channel-based pattern with a linked
/// <see cref="CancellationTokenSource"/>:
/// 1. A timeout CTS is created, combining the caller's token with a time-based cancellation
/// 2. The timeout token is passed to the background stream producer task
/// 3. Items flow through the channel until either the stream completes or timeout fires
/// 4. If timeout fires, the <see cref="OperationCanceledException"/> is caught in the producer
/// 5. After the channel drains, the behavior throws <see cref="MediatorTimeoutException"/>
///
/// This behavior protects against:
/// - Streams that produce data indefinitely without completing
/// - Slow producers that drip-feed items but never finish
/// - Hung connections to external data sources
/// - Resource leaks from streams that are abandoned but never disposed
///
/// Important: The timeout covers the total stream duration, not the time between items.
/// A stream that produces one item per second for 10 minutes will time out at the
/// configured limit, even though each individual item arrives promptly.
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

        // Create a linked token source for timeout enforcement. The consumer-left source lets the iterator stop the
        // producer when the consumer abandons the stream, without that being mistaken for a timeout.
        using var timerCts = new CancellationTokenSource(timeout, _timeProvider);
        using var consumerLeftCts = new CancellationTokenSource();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timerCts.Token, consumerLeftCts.Token);

        var channel = Channel.CreateUnbounded<TResponse>();
        var reader = channel.Reader;
        var writer = channel.Writer;
        var timedOut = false;

        // Background task produces items with the timeout-linked token
        var producerTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var item in next(timeoutCts.Token))
                {
                    await writer.WriteAsync(item, timeoutCts.Token).ConfigureAwait(false);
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

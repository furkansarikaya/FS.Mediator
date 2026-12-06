using System.Runtime.CompilerServices;
using FS.Mediator.Features.Performance.Models.Options;
using FS.Mediator.Features.StreamHandling.Core;
using Microsoft.Extensions.Logging;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.Performance.Behaviors.Streaming;

/// <summary>
/// Streaming pipeline behavior that monitors performance and logs slow streams.
/// 
/// Performance monitoring for streams focuses on throughput (items/second), time to first item,
/// and total duration. This implementation uses the channel pattern to separate performance
/// monitoring logic from the yielding operations.
///
/// The measurements describe the upstream stream. The channel holds a single item, so the producer waits whenever
/// the consumer has not taken the previous item yet; that wait is the consumer's time and is left out of the
/// throughput and the total duration (time to first item is measured before any wait). A slow consumer therefore does
/// not make a fast stream look slow, and the warnings point at the stream, not at its caller.
/// </summary>
/// <typeparam name="TRequest">The type of streaming request</typeparam>
/// <typeparam name="TResponse">The type of each item in the stream</typeparam>
public class StreamingPerformanceBehavior<TRequest, TResponse> : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    private readonly ILogger<StreamingPerformanceBehavior<TRequest, TResponse>> _logger;
    private readonly StreamingPerformanceOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamingPerformanceBehavior{TRequest, TResponse}"/> class.
    /// </summary>
    /// <param name="logger">Logger that receives performance warnings.</param>
    /// <param name="options">Performance thresholds.</param>
    /// <param name="timeProvider">Clock used to measure time to first item, throughput and total duration.
    /// Defaults to <see cref="TimeProvider.System"/>.</param>
    public StreamingPerformanceBehavior(
        ILogger<StreamingPerformanceBehavior<TRequest, TResponse>> logger,
        StreamingPerformanceOptions options,
        TimeProvider? timeProvider = null)
    {
        _logger = logger;
        _options = OptionGuard.Validated(options, static o => o.Validate());
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<TResponse> HandleAsync(
        TRequest request, 
        StreamRequestHandlerDelegate<TResponse> next,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var requestName = typeof(TRequest).Name;
        var channel = HandoffChannel.Create<TResponse>();
        var reader = channel.Reader;
        var writer = channel.Writer;

        // The producer gets its own token so it can be stopped when the consumer abandons the stream
        using var producerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var producerToken = producerCts.Token;

        // Performance monitoring happens in background task with full error handling capability
        var monitoringTask = Task.Run(async () =>
        {
            var startTimestamp = _timeProvider.GetTimestamp();
            long itemCount = 0;
            var firstItemSeen = false;
            var lastPerformanceCheck = _timeProvider.GetUtcNow();
            var consumerWait = TimeSpan.Zero; // time blocked handing items to the consumer, excluded below
            TimeSpan UpstreamTime() => _timeProvider.GetElapsedTime(startTimestamp) - consumerWait;

            try
            {
                await foreach (var item in next(producerToken))
                {
                    itemCount++;

                    // Record time to first item
                    if (!firstItemSeen)
                    {
                        firstItemSeen = true;
                        var timeToFirstItem = _timeProvider.GetElapsedTime(startTimestamp);
                        
                        if (timeToFirstItem.TotalMilliseconds > _options.TimeToFirstItemWarningMs)
                        {
                            _logger.LogWarning("Slow time to first item for {RequestName}: {TimeToFirstItem}ms",
                                requestName, timeToFirstItem.TotalMilliseconds);
                        }
                    }

                    // Check throughput periodically
                    var now = _timeProvider.GetUtcNow();
                    if ((now - lastPerformanceCheck).TotalSeconds >= _options.ThroughputCheckIntervalSeconds)
                    {
                        var itemsPerSecond = itemCount / UpstreamTime().TotalSeconds;
                        
                        if (itemsPerSecond < _options.MinimumThroughputItemsPerSecond)
                        {
                            _logger.LogWarning("Low throughput detected for {RequestName}: {ItemsPerSecond:F1} items/sec (minimum: {MinThroughput})",
                                requestName, itemsPerSecond, _options.MinimumThroughputItemsPerSecond);
                        }
                        
                        lastPerformanceCheck = now;
                    }

                    // Write to channel
                    consumerWait += await HandoffChannel.WriteAsync(writer, item, _timeProvider, producerToken).ConfigureAwait(false);
                }

                // Final performance summary
                var totalDuration = UpstreamTime();
                var averageThroughput = itemCount > 0 ? itemCount / totalDuration.TotalSeconds : 0;

                if (totalDuration.TotalMilliseconds > _options.TotalDurationWarningMs)
                {
                    _logger.LogWarning("Long-running stream detected for {RequestName}: {Duration}ms, {ItemCount} items, {Throughput:F1} items/sec",
                        requestName, totalDuration.TotalMilliseconds, itemCount, averageThroughput);
                }
                else
                {
                    _logger.LogDebug("Stream {RequestName} completed: {Duration}ms, {ItemCount} items, {Throughput:F1} items/sec",
                        requestName, totalDuration.TotalMilliseconds, itemCount, averageThroughput);
                }
            }
            catch (OperationCanceledException) when (producerToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // The consumer left early and stopped the producer: not a monitoring failure
                _logger.LogDebug("Stream {RequestName} abandoned by its consumer after {ItemCount} items", requestName, itemCount);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Performance monitoring failed for stream {RequestName}", requestName);
                throw;
            }
            finally
            {
                writer.Complete();
            }
        }, CancellationToken.None); // never skip the producer: only it completes the channel the consumer is reading

        try
        {
            // Yield items from channel - completely safe with no error handling needed
            await foreach (var item in reader.ReadAllAsync(cancellationToken))
            {
                yield return item; // ← Safe yielding operation
            }

            // Ensure monitoring task completed
            await monitoringTask;
        }
        finally
        {
            // No-op when the stream completed; stops the producer when the consumer left early
            await BackgroundProducer.StopAsync(producerCts, monitoringTask);
        }
    }
}
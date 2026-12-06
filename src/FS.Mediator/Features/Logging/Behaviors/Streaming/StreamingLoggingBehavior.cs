using System.Runtime.CompilerServices;
using System.Threading.Channels;
using FS.Mediator.Features.Logging.Models.Options;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.StreamHandling.Exceptions;
using FS.Mediator.Features.StreamHandling.Models;
using Microsoft.Extensions.Logging;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.Logging.Behaviors.Streaming;

/// <summary>
/// Streaming pipeline behavior that provides comprehensive logging for stream operations.
/// 
/// This implementation uses a Channel-based pattern to completely separate error handling
/// from yielding operations. The key insight is that we process the stream in a background
/// task (where we can use try-catch), and then yield items from a channel (no try-catch needed).
/// 
/// This approach ensures we never have yield return statements inside try-catch blocks,
/// which is a fundamental C# language constraint.
/// </summary>
/// <typeparam name="TRequest">The type of streaming request</typeparam>
/// <typeparam name="TResponse">The type of each item in the stream</typeparam>
public class StreamingLoggingBehavior<TRequest, TResponse> : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    private readonly ILogger<StreamingLoggingBehavior<TRequest, TResponse>> _logger;
    private readonly StreamingLoggingOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamingLoggingBehavior{TRequest, TResponse}"/> class.
    /// </summary>
    /// <param name="logger">Logger that receives the stream log entries.</param>
    /// <param name="options">Logging options. Defaults to a new <see cref="StreamingLoggingOptions"/> instance.</param>
    /// <param name="timeProvider">Clock used for timestamps, durations and time-based progress logging.
    /// Defaults to <see cref="TimeProvider.System"/>.</param>
    public StreamingLoggingBehavior(
        ILogger<StreamingLoggingBehavior<TRequest, TResponse>> logger,
        StreamingLoggingOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        _logger = logger;
        _options = options ?? new StreamingLoggingOptions();
        _options.Validate();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    /// <inheritdoc />
    public async IAsyncEnumerable<TResponse> HandleAsync(
        TRequest request, 
        StreamRequestHandlerDelegate<TResponse> next,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var requestName = typeof(TRequest).Name;
        var correlationId = Guid.NewGuid().ToString("N")[..8];
        
        // Create an unbounded channel to separate processing from yielding
        var channel = Channel.CreateUnbounded<TResponse>();
        var reader = channel.Reader;
        var writer = channel.Writer;
        
        // Metrics tracking for the stream
        var metrics = new StreamProcessingMetrics
        {
            StartTime = UtcNow,
            CorrelationId = correlationId,
            RequestName = requestName
        };

        _logger.LogInformation("Starting stream processing for {RequestName} with correlation {CorrelationId}", 
            requestName, correlationId);

        // The producer gets its own token so it can be stopped when the consumer abandons the stream
        using var producerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var producerToken = producerCts.Token;

        // Background task processes the stream with full error handling capability
        var processingTask = Task.Run(async () =>
        {
            var startTimestamp = _timeProvider.GetTimestamp();
            var lastProgressLog = UtcNow;

            try
            {
                // Process the actual stream with try-catch (safe because no yield here)
                await foreach (var item in next(producerToken))
                {
                    metrics.ItemCount++;

                    // Log periodic progress to provide visibility into long-running operations
                    var now = UtcNow;
                    if (ShouldLogProgress(metrics.ItemCount, now, lastProgressLog))
                    {
                        var elapsed = _timeProvider.GetElapsedTime(startTimestamp);
                        var itemsPerSecond = metrics.ItemCount / elapsed.TotalSeconds;
                        
                        _logger.LogDebug("Stream {RequestName} progress: {ItemCount} items processed in {Elapsed}ms ({ItemsPerSecond:F1} items/sec) - Correlation: {CorrelationId}",
                            requestName, metrics.ItemCount, elapsed.TotalMilliseconds, itemsPerSecond, correlationId);
                        
                        lastProgressLog = now;
                    }

                    // Write item to channel (this can throw but we handle it)
                    await writer.WriteAsync(item, producerToken).ConfigureAwait(false);
                }

                // Stream completed successfully
                var duration = _timeProvider.GetElapsedTime(startTimestamp);
                metrics.EndTime = UtcNow;
                metrics.CompletedSuccessfully = true;

                var finalRate = metrics.ItemCount > 0 ? metrics.ItemCount / duration.TotalSeconds : 0;
                _logger.LogInformation("Stream {RequestName} completed successfully: {ItemCount} items in {Duration}ms ({ItemsPerSecond:F1} items/sec) - Correlation: {CorrelationId}",
                    requestName, metrics.ItemCount, (long)duration.TotalMilliseconds, finalRate, correlationId);
            }
            catch (OperationCanceledException) when (producerToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // The consumer left early and stopped the producer: not a stream failure
                _logger.LogInformation("Stream {RequestName} abandoned by its consumer after {ItemCount} items - Correlation: {CorrelationId}",
                    requestName, metrics.ItemCount, correlationId);
            }
            catch (Exception ex)
            {
                // Full error handling capability here since we're not using yield
                var duration = _timeProvider.GetElapsedTime(startTimestamp);
                metrics.EndTime = UtcNow;
                metrics.LastError = ex;
                metrics.CompletedSuccessfully = false;

                _logger.LogError(ex, "Stream {RequestName} failed after processing {ItemCount} items in {Duration}ms - Correlation: {CorrelationId}",
                    requestName, metrics.ItemCount, (long)duration.TotalMilliseconds, correlationId);
            }
            finally
            {
                // Always close the channel to signal completion
                writer.Complete();
            }
        }, CancellationToken.None); // never skip the producer: only it completes the channel the consumer is reading

        try
        {
            // Yield items from channel - this is completely safe and has no try-catch
            await foreach (var item in reader.ReadAllAsync(cancellationToken))
            {
                yield return item; // ← Completely safe - no try-catch anywhere in this path
            }

            // Wait for processing task to complete and handle any final errors
            try
            {
                await processingTask;
            }
            catch (Exception ex)
            {
                // If the processing task failed catastrophically, rethrow as streaming exception
                throw new StreamingOperationException(
                    $"Stream processing task failed for {requestName}",
                    metrics.ItemCount,
                    ex);
            }
        }
        finally
        {
            // No-op when the stream completed; stops the producer when the consumer left early
            await BackgroundProducer.StopAsync(producerCts, processingTask);
        }

        // If stream failed, throw the original exception
        if (!metrics.CompletedSuccessfully && metrics.LastError != null)
        {
            throw metrics.LastError;
        }
    }

    /// <summary>
    /// Determines whether progress should be logged based on configured intervals.
    /// This prevents log spam while ensuring visibility into long-running operations.
    /// </summary>
    private bool ShouldLogProgress(long itemCount, DateTime now, DateTime lastProgressLog)
    {
        if (_options.LogProgressEveryNItems > 0 && itemCount % _options.LogProgressEveryNItems == 0)
            return true;

        return _options.LogProgressEveryNSeconds > 0 && 
               (now - lastProgressLog).TotalSeconds >= _options.LogProgressEveryNSeconds;
    }
}

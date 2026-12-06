using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.CircuitBreaker.Models.Streaming;
using FS.Mediator.Features.HealthReporting.Models;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Telemetry;
using FS.Mediator.Features.StreamHandling.Exceptions;
using FS.Mediator.Features.StreamHandling.Models;
using Microsoft.Extensions.Logging;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.CircuitBreaker.Behaviors.Streaming;

/// <summary>
/// Streaming pipeline behavior that implements circuit breaker pattern for stream operations.
/// 
/// Circuit breaker for streams protects against cascade failures by monitoring stream-level
/// failures rather than individual item failures. This implementation uses the channel pattern
/// to ensure circuit breaker logic (with try-catch) is completely separated from yielding.
/// The channel holds a single item, so the upstream is read at the consumer's pace; a stream's result is recorded
/// when its upstream completes or fails, and a stream the consumer abandons records nothing.
/// </summary>
/// <typeparam name="TRequest">The type of streaming request</typeparam>
/// <typeparam name="TResponse">The type of each item in the stream</typeparam>
public class StreamingCircuitBreakerBehavior<TRequest, TResponse> : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    private readonly ILogger<StreamingCircuitBreakerBehavior<TRequest, TResponse>> _logger;
    private readonly StreamingCircuitBreakerOptions _options;
    private readonly TimeProvider _timeProvider;
    
    // Static state shared across all instances for this request type
    // (registered so health reporting can read every circuit)
    private static readonly ConcurrentDictionary<Type, StreamingCircuitBreakerState> CircuitStates =
        CircuitBreakerRegistry.Track<StreamingCircuitBreakerState>(
            typeof(StreamingCircuitBreakerBehavior<TRequest, TResponse>), CircuitBreakerKind.Stream, static state => state.GetSnapshot());

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamingCircuitBreakerBehavior{TRequest, TResponse}"/> class.
    /// </summary>
    /// <param name="logger">Logger used to report rejected streams and state transitions.</param>
    /// <param name="options">Circuit breaker thresholds and timing.</param>
    /// <param name="timeProvider">
    /// Clock used for break durations, the sampling window and stream metrics. Defaults to <see cref="TimeProvider.System"/>.
    /// </param>
    public StreamingCircuitBreakerBehavior(
        ILogger<StreamingCircuitBreakerBehavior<TRequest, TResponse>> logger,
        StreamingCircuitBreakerOptions options,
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
        var requestType = typeof(TRequest);
        var requestName = requestType.Name;
        
        // Get or create circuit breaker state for this request type
        var circuitState = CircuitStates.GetOrAdd(requestType, _ => new StreamingCircuitBreakerState(_options, _timeProvider)
        {
            TelemetryRequestType = TelemetryNames<TRequest>.TypeName
        });

        // Check circuit breaker state before starting stream
        if (!circuitState.ShouldAllowStream())
        {
            MediatorInstrumentation.RecordRejection(TelemetryNames<TRequest>.TypeName, MediatorInstrumentation.Stream);
            _logger.LogWarning("Circuit breaker is open for {RequestName}. Stream rejected to prevent cascade failure", requestName);
            throw new StreamingOperationException($"Circuit breaker is open for {requestName}", 0)
            {
                FailureTime = _timeProvider.GetUtcNow().UtcDateTime
            };
        }

        var currentState = circuitState.CurrentState;
        if (currentState == CircuitState.HalfOpen)
        {
            _logger.LogInformation("Circuit breaker for {RequestName} is half-open. Testing service recovery with trial stream", requestName);
        }

        var channel = HandoffChannel.Create<TResponse>();
        var reader = channel.Reader;
        var writer = channel.Writer;
        var streamMetrics = new StreamingOperationMetrics { StartTime = _timeProvider.GetUtcNow().UtcDateTime };

        // The producer gets its own token so it can be stopped when the consumer abandons the stream
        using var producerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var producerToken = producerCts.Token;

        // Process stream with circuit breaker monitoring in background task. It always runs (even when the token is
        // already cancelled): it owns the channel completion and must settle the stream admitted above.
        var processingTask = Task.Run(async () =>
        {
            try
            {
                producerToken.ThrowIfCancellationRequested();

                await foreach (var item in next(producerToken))
                {
                    streamMetrics.ItemCount++;

                    await writer.WriteAsync(item, producerToken).ConfigureAwait(false);
                }

                // Stream completed successfully
                streamMetrics.CompletedSuccessfully = true;
                streamMetrics.EndTime = _timeProvider.GetUtcNow().UtcDateTime;

                // Record successful stream execution
                circuitState.RecordStreamResult(true, streamMetrics);

                if (currentState == CircuitState.HalfOpen)
                {
                    _logger.LogInformation("Trial stream for {RequestName} succeeded with {ItemCount} items. Circuit breaker may transition to closed state",
                        requestName, streamMetrics.ItemCount);
                }
            }
            catch (OperationCanceledException) when (producerToken.IsCancellationRequested)
            {
                // The caller cancelled or the consumer left: says nothing about the downstream's health.
                // Record nothing, but free a half-open trial slot so the next stream can run the trial.
                circuitState.ReleaseStream();
                throw;
            }
            catch (Exception ex)
            {
                streamMetrics.CompletedSuccessfully = false;
                streamMetrics.EndTime = _timeProvider.GetUtcNow().UtcDateTime;
                streamMetrics.LastError = ex;
                streamMetrics.ErrorCount = 1;

                // Record the stream failure
                circuitState.RecordStreamResult(false, streamMetrics, ex);

                var newState = circuitState.CurrentState;
                if (currentState != newState)
                {
                    _logger.LogWarning("Circuit breaker for {RequestName} transitioned from {OldState} to {NewState} due to stream failure after {ItemCount} items: {Exception}",
                        requestName, currentState, newState, streamMetrics.ItemCount, ex.Message);
                }
                else if (currentState == CircuitState.HalfOpen)
                {
                    _logger.LogWarning("Trial stream for {RequestName} failed after {ItemCount} items. Circuit breaker opened again: {Exception}",
                        requestName, streamMetrics.ItemCount, ex.Message);
                }

                throw; // Re-throw for proper error handling
            }
            finally
            {
                writer.Complete();
            }
        }, CancellationToken.None);

        try
        {
            // Yield items from channel - safe operation with no try-catch
            await foreach (var item in reader.ReadAllAsync(cancellationToken))
            {
                yield return item; // ← Completely safe yielding
            }

            // Ensure processing completed and handle any errors
            try
            {
                await processingTask;
            }
            catch (Exception ex)
            {
                throw new StreamingOperationException(
                    $"Circuit breaker protected stream failed for {requestName}",
                    streamMetrics.ItemCount,
                    ex)
                {
                    FailureTime = _timeProvider.GetUtcNow().UtcDateTime,
                    SuccessfulItemCount = streamMetrics.ItemCount
                };
            }
        }
        finally
        {
            // No-op when the stream completed; stops the producer when the consumer left early
            await BackgroundProducer.StopAsync(producerCts, processingTask);
        }
    }
}
using System.Runtime.CompilerServices;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.Retry.Models.Options;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.StreamHandling.Exceptions;
using FS.Mediator.Features.Telemetry;
using Microsoft.Extensions.Logging;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.Retry.Behaviors.Streaming;

/// <summary>
/// Streaming pipeline behavior that implements intelligent retry logic for stream operations.
/// 
/// Retry for streaming is complex because streams can partially succeed. Every retry runs the upstream stream again
/// from its start; <see cref="StreamingRetryOptions.ResumeStrategy"/> decides what the consumer sees:
/// <list type="bullet">
/// <item><see cref="StreamingRetryStrategy.RestartFromBeginning"/> (default): every item of the new run is passed on,
/// so the items the consumer already received before the failure are received again (duplicates).</item>
/// <item><see cref="StreamingRetryStrategy.ResumeFromLastPosition"/>: the first N items of the new run are dropped,
/// N being the number of items already passed to the consumer, so each position is received once. Correct only
/// for streams that produce the same items in the same order on every run.</item>
/// </list>
/// The channel-based pattern allows us to handle retry logic with full try-catch capability
/// while keeping yield statements completely separate. The channel holds a single item, so the upstream is read at the
/// consumer's pace; time the producer spends waiting for the consumer to take an item does not count towards
/// <see cref="StreamingRetryOptions.MaxTotalRetryTime"/>, which limits the time spent on the upstream and on retry
/// delays.
/// </summary>
/// <typeparam name="TRequest">The type of streaming request</typeparam>
/// <typeparam name="TResponse">The type of each item in the stream</typeparam>
public class StreamingRetryBehavior<TRequest, TResponse> : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    private readonly ILogger<StreamingRetryBehavior<TRequest, TResponse>> _logger;
    private readonly StreamingRetryOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamingRetryBehavior{TRequest, TResponse}"/> class.
    /// </summary>
    /// <param name="logger">Logger used to report retry attempts and failures.</param>
    /// <param name="options">Retry configuration (attempt count, delays, strategy and retry predicate).</param>
    /// <param name="timeProvider">
    /// Clock used for retry delays and the total retry time budget. Defaults to <see cref="TimeProvider.System"/>.
    /// </param>
    public StreamingRetryBehavior(
        ILogger<StreamingRetryBehavior<TRequest, TResponse>> logger,
        StreamingRetryOptions options,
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

        // Retry processing happens in background task with full error handling
        var retryTask = Task.Run(async () =>
        {
            try
            {
                var startTimestamp = _timeProvider.GetTimestamp();
                var totalItemsProcessed = 0L;
                // Items handed to the consumer (written to the channel) over all attempts. An item still in the channel
                // when the upstream fails is delivered all the same: the consumer drains the channel before it sees
                // the outcome.
                var deliveredItems = 0L;
                // Time spent waiting for the consumer to take items: not part of the retry time budget
                var consumerWait = TimeSpan.Zero;
                var resumeFromLastPosition = _options.ResumeStrategy == StreamingRetryStrategy.ResumeFromLastPosition;
                var attemptNumber = 0;
                Exception? lastException = null;

                while (attemptNumber <= _options.MaxRetryAttempts)
                {
                    if (attemptNumber > 0)
                    {
                        _logger.LogInformation("Retrying stream {RequestName} (attempt {Attempt}/{MaxAttempts})",
                            requestName, attemptNumber + 1, _options.MaxRetryAttempts + 1);
                        MediatorInstrumentation.RecordRetry(TelemetryNames<TRequest>.TypeName, MediatorInstrumentation.Stream);

                        // Waiting is outside the try block: cancelling the wait ends the operation instead of
                        // being treated as another (retryable) stream failure.
                        var delay = CalculateRetryDelay(attemptNumber);
                        await Task.Delay(delay, _timeProvider, producerToken);

                        // Check total timeout
                        if (_timeProvider.GetElapsedTime(startTimestamp) - consumerWait >= _options.MaxTotalRetryTime)
                        {
                            _logger.LogWarning("Stream {RequestName} exceeded maximum retry time ({MaxTime}ms)",
                                requestName, _options.MaxTotalRetryTime.TotalMilliseconds);

                            // Surface the failure: returning here would end the stream as if it had succeeded.
                            throw new StreamingOperationException(
                                $"Stream exceeded maximum retry time of {_options.MaxTotalRetryTime.TotalMilliseconds}ms after {attemptNumber} attempts",
                                totalItemsProcessed,
                                lastException)
                            {
                                FailureTime = _timeProvider.GetUtcNow().UtcDateTime,
                                SuccessfulItemCount = deliveredItems
                            };
                        }
                    }

                    try
                    {
                        var itemsInThisAttempt = 0L;

                        // ResumeFromLastPosition: the upstream runs again from its start, and the items the consumer
                        // already received on earlier attempts are dropped. With RestartFromBeginning nothing is
                        // skipped, so the consumer receives those items a second time.
                        var skipCount = resumeFromLastPosition ? deliveredItems : 0L;
                        if (resumeFromLastPosition && attemptNumber > 0)
                        {
                            _logger.LogDebug("Resuming stream {RequestName}: skipping the first {SkipCount} items already delivered",
                                requestName, skipCount);
                        }

                        // Execute the stream attempt with full error handling
                        await foreach (var item in next(producerToken))
                        {
                            itemsInThisAttempt++;
                            if (itemsInThisAttempt <= skipCount) continue; // delivered by an earlier attempt

                            totalItemsProcessed = itemsInThisAttempt; // For successful completion, this is the final count

                            consumerWait += await HandoffChannel.WriteAsync(writer, item, _timeProvider, producerToken).ConfigureAwait(false);
                            deliveredItems++;
                        }

                        if (itemsInThisAttempt < skipCount)
                        {
                            // The upstream is not repeatable: this run ended before the position already delivered.
                            _logger.LogWarning("Resumed stream {RequestName} completed after {ItemCount} items, before the {SkipCount} items already delivered; nothing new was delivered",
                                requestName, itemsInThisAttempt, skipCount);
                        }

                        // If we reach here, the stream completed successfully
                        if (attemptNumber > 0)
                        {
                            _logger.LogInformation("Stream {RequestName} succeeded after {Attempts} attempts, processed {ItemCount} items",
                                requestName, attemptNumber + 1, totalItemsProcessed);
                        }

                        return; // Exit retry loop on success
                    }
                    catch (OperationCanceledException) when (producerToken.IsCancellationRequested)
                    {
                        throw; // the caller cancelled or the consumer left: stop instead of retrying
                    }
                    catch (Exception ex)
                    {
                        lastException = ex;

                        // Check if this exception should trigger a retry
                        if (!_options.ShouldRetryPredicate(ex))
                        {
                            _logger.LogDebug("Stream {RequestName} failed with non-retryable exception: {ExceptionType}",
                                requestName, ex.GetType().Name);
                            throw; // Non-retryable exception
                        }

                        // Check if we've exhausted retry attempts
                        if (attemptNumber >= _options.MaxRetryAttempts)
                        {
                            _logger.LogError("Stream {RequestName} failed after {MaxAttempts} attempts. Final exception: {Exception}",
                                requestName, _options.MaxRetryAttempts + 1, ex.Message);
                        
                            throw new StreamingOperationException(
                                $"Stream failed after {_options.MaxRetryAttempts + 1} attempts",
                                totalItemsProcessed,
                                ex)
                            {
                                FailureTime = _timeProvider.GetUtcNow().UtcDateTime,
                                SuccessfulItemCount = deliveredItems
                            };
                        }

                        _logger.LogWarning("Stream {RequestName} attempt {Attempt} failed with {ExceptionType}: {Message}. Will retry...",
                            requestName, attemptNumber + 1, ex.GetType().Name, ex.Message);

                        attemptNumber++;
                    }
                }
            }
            finally
            {
                // Always complete the channel, even when cancellation stopped the producer early
                writer.Complete();
            }
        }, CancellationToken.None); // never skip the producer: only it completes the channel the consumer is reading

        try
        {
            // Yield items from channel - completely safe, no error handling needed here
            await foreach (var item in reader.ReadAllAsync(cancellationToken))
            {
                yield return item; // ← Safe yielding with no try-catch
            }

            // Ensure processing completed and surface any failure
            await retryTask;
        }
        finally
        {
            // No-op when the stream completed; stops the producer when the consumer left early
            await BackgroundProducer.StopAsync(producerCts, retryTask);
        }
    }

    private TimeSpan CalculateRetryDelay(int attemptNumber)
    {
        return _options.RetryStrategy switch
        {
            RetryStrategy.FixedDelay => _options.InitialDelay,
            RetryStrategy.ExponentialBackoff => 
                TimeSpan.FromMilliseconds(_options.InitialDelay.TotalMilliseconds * Math.Pow(2, attemptNumber)),
            RetryStrategy.ExponentialBackoffWithJitter => 
                CalculateJitteredDelay(attemptNumber),
            _ => _options.InitialDelay
        };
    }

    private TimeSpan CalculateJitteredDelay(int attemptNumber)
    {
        var baseDelay = _options.InitialDelay.TotalMilliseconds * Math.Pow(2, attemptNumber);
        var jitterRange = baseDelay * 0.25;
        var jitter = (Random.Shared.NextDouble() - 0.5) * 2 * jitterRange;
        var finalDelay = Math.Max(0, baseDelay + jitter);
        return TimeSpan.FromMilliseconds(finalDelay);
    }
}

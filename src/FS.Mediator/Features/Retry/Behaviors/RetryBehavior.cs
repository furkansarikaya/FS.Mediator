using FS.Mediator.Internal;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.Retry.Models.Options;
using FS.Mediator.Features.Telemetry;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Features.Retry.Behaviors;

/// <summary>
/// Pipeline behavior that implements intelligent retry logic for handling transient failures.
/// This behavior wraps request handlers with sophisticated retry mechanisms that can
/// significantly improve the resilience of your distributed system.
/// 
/// The retry logic follows these principles:
/// 1. Only retry exceptions that are likely to be transient
/// 2. Use exponential backoff to avoid overwhelming failing systems
/// 3. Respect total timeout limits to prevent hanging operations
/// 4. Provide detailed logging for debugging and monitoring
/// </summary>
/// <typeparam name="TRequest">The type of request being processed.</typeparam>
/// <typeparam name="TResponse">The type of response returned by the request.</typeparam>
/// <param name="logger">Logger that receives retry diagnostics.</param>
/// <param name="options">Retry policy configuration.</param>
/// <param name="timeProvider">Clock used for retry delays and the total retry time budget.
/// Defaults to <see cref="TimeProvider.System"/>.</param>
/// <param name="random">Source of the jitter used by <see cref="RetryStrategy.ExponentialBackoffWithJitter"/>.
/// Defaults to a new <see cref="Random"/> instance.</param>
public class RetryBehavior<TRequest, TResponse>(
    ILogger<RetryBehavior<TRequest, TResponse>> logger,
    RetryPolicyOptions options,
    TimeProvider? timeProvider = null,
    Random? random = null) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly ILogger<RetryBehavior<TRequest, TResponse>> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly RetryPolicyOptions _options = OptionGuard.Validated(options, static o => o.Validate());
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly Random _random = random ?? new Random(); // Used for jitter calculation

    /// <inheritdoc />
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default)
    {
        var requestName = typeof(TRequest).Name;
        var startTimestamp = _timeProvider.GetTimestamp();
        Exception? lastException = null;

        // Track our retry journey for detailed logging and debugging
        for (var attempt = 0; attempt <= _options.MaxRetryAttempts; attempt++)
        {
            try
            {
                // First attempt is not technically a "retry", so we log it differently
                if (attempt == 0)
                {
                    _logger.LogDebug("Executing request {RequestName} (initial attempt)", requestName);
                }
                else
                {
                    _logger.LogInformation("Retrying request {RequestName} (attempt {Attempt}/{MaxAttempts})", 
                        requestName, attempt + 1, _options.MaxRetryAttempts + 1);
                    MediatorInstrumentation.RecordRetry(TelemetryNames<TRequest>.TypeName, MediatorInstrumentation.Send);
                }

                // Execute the actual request handler
                var result = await next(cancellationToken);
                
                // Success! If this was a retry, log the good news
                if (attempt > 0)
                {
                    _logger.LogInformation("Request {RequestName} succeeded after {Attempt} retries in {TotalTime}ms", 
                        requestName, attempt, _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds);
                }
                
                return result;
            }
            catch (Exception ex)
            {
                lastException = ex;
                
                // Check if we should even attempt to retry this type of exception
                if (!_options.ShouldRetryPredicate(ex))
                {
                    _logger.LogDebug("Request {RequestName} failed with non-retryable exception: {ExceptionType}", 
                        requestName, ex.GetType().Name);
                    throw; // Rethrow immediately for non-retryable exceptions
                }

                // Check if we've exceeded our total retry time budget
                if (_timeProvider.GetElapsedTime(startTimestamp) >= _options.MaxTotalRetryTime)
                {
                    _logger.LogWarning("Request {RequestName} exceeded maximum total retry time ({MaxTime}ms) after {Attempts} attempts", 
                        requestName, _options.MaxTotalRetryTime.TotalMilliseconds, attempt + 1);
                    throw; // We've spent too much time on this already
                }

                // If this was our last allowed attempt, don't bother calculating delay
                if (attempt >= _options.MaxRetryAttempts)
                {
                    _logger.LogWarning("Request {RequestName} failed after {MaxAttempts} attempts. Final exception: {Exception}", 
                        requestName, _options.MaxRetryAttempts + 1, ex.Message);
                    throw; // We've used up all our retry attempts
                }

                // Calculate how long to wait before the next attempt
                var delay = CalculateDelay(attempt);
                
                _logger.LogWarning("Request {RequestName} failed on attempt {Attempt} with {ExceptionType}: {Message}. Retrying in {Delay}ms", 
                    requestName, attempt + 1, ex.GetType().Name, ex.Message, delay.TotalMilliseconds);

                // Wait for the calculated delay (unless cancellation is requested)
                await Task.Delay(delay, _timeProvider, cancellationToken);
            }
        }

        // If we reach here, we've exhausted all retries - throw the last exception we caught
        throw lastException ?? new InvalidOperationException("Retry loop completed without success or exception");
    }

    /// <summary>
    /// Calculates the delay before the next retry attempt based on the configured strategy.
    /// This method implements the mathematical logic behind different retry strategies,
    /// each optimized for different failure scenarios.
    /// </summary>
    /// <param name="attemptNumber">Zero-based attempt number (0 = first retry)</param>
    /// <returns>The calculated delay before the next attempt</returns>
    private TimeSpan CalculateDelay(int attemptNumber)
    {
        return _options.Strategy switch
        {
            RetryStrategy.FixedDelay => _options.InitialDelay,
            
            RetryStrategy.ExponentialBackoff => 
                TimeSpan.FromMilliseconds(_options.InitialDelay.TotalMilliseconds * Math.Pow(2, attemptNumber)),
            
            RetryStrategy.ExponentialBackoffWithJitter => 
                CalculateJitteredDelay(attemptNumber),
            
            _ => _options.InitialDelay
        };
    }

    /// <summary>
    /// Calculates exponential backoff delay with added jitter to prevent thundering herd problems.
    /// The jitter uses a ±25% random variation to spread out retry attempts across time.
    /// </summary>
    /// <param name="attemptNumber">Zero-based attempt number</param>
    /// <returns>Exponential delay with random jitter applied</returns>
    private TimeSpan CalculateJitteredDelay(int attemptNumber)
    {
        // Calculate base exponential delay
        var baseDelay = _options.InitialDelay.TotalMilliseconds * Math.Pow(2, attemptNumber);
        
        // Add jitter: ±25% random variation
        // This prevents all clients from retrying at exactly the same time
        var jitterRange = baseDelay * 0.25; // 25% of base delay
        var jitter = (_random.NextDouble() - 0.5) * 2 * jitterRange; // Random between -jitterRange and +jitterRange
        
        var finalDelay = Math.Max(0, baseDelay + jitter); // Ensure we never get negative delay
        
        return TimeSpan.FromMilliseconds(finalDelay);
    }
}

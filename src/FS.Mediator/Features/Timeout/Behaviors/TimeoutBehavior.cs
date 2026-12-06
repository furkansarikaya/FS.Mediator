using FS.Mediator.Internal;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.Telemetry;
using FS.Mediator.Features.Timeout.Exceptions;
using FS.Mediator.Features.Timeout.Models.Options;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Features.Timeout.Behaviors;

/// <summary>
/// Pipeline behavior that enforces a maximum execution time for request handlers.
///
/// Think of this as a chess clock in a tournament. Each player (request) gets a fixed
/// amount of time to make their move (complete processing). When the clock runs out,
/// the game is over regardless of the board position:
/// 1. A linked <see cref="CancellationTokenSource"/> is created combining the caller's token with a timeout
/// 2. The timeout token is passed down to the handler and all downstream behaviors
/// 3. If the handler completes in time, everything proceeds normally
/// 4. If the timeout fires first, an <see cref="OperationCanceledException"/> is caught
/// 5. The behavior checks if it was the timeout (not the caller) that caused cancellation
/// 6. If timeout-caused, it throws <see cref="MediatorTimeoutException"/> with diagnostic context
///
/// This distinction between caller-cancellation and timeout-cancellation is critical:
/// - If the user cancels (e.g., navigates away), the <see cref="OperationCanceledException"/> propagates as-is
/// - If the timeout fires, it's wrapped in <see cref="MediatorTimeoutException"/> for targeted handling
///
/// The timeout behavior protects your system from:
/// - Runaway queries that consume database connections indefinitely
/// - External API calls that hang due to network issues
/// - Deadlocked operations that would otherwise block forever
/// - Resource exhaustion from accumulated slow operations
///
/// This behavior is typically placed early in the pipeline (after validation, before retry)
/// so that the timeout covers the entire processing time including retries, circuit breaker
/// waits, and the actual handler execution.
/// </summary>
/// <typeparam name="TRequest">The type of request being processed.</typeparam>
/// <typeparam name="TResponse">The type of response returned by the request.</typeparam>
public class TimeoutBehavior<TRequest, TResponse>(
    ILogger<TimeoutBehavior<TRequest, TResponse>> logger,
    TimeoutOptions options,
    TimeProvider? timeProvider = null) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly ILogger<TimeoutBehavior<TRequest, TResponse>> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly TimeoutOptions _options = OptionGuard.Validated(options, static o => o.Validate());
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default)
    {
        var requestName = typeof(TRequest).Name;
        var timeout = _options.DefaultTimeout;

        _logger.LogDebug("Executing request {RequestName} with timeout of {Timeout}s", requestName, timeout.TotalSeconds);

        // Create a linked token source that cancels when either the caller's token
        // or our timeout token fires - whichever comes first
        using var timerCts = new CancellationTokenSource(timeout, _timeProvider);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timerCts.Token);

        try
        {
            return await next(timeoutCts.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // The caller's token was NOT cancelled, so this was our timeout that fired.
            // Wrap it in MediatorTimeoutException for targeted exception handling.
            _logger.LogWarning("Request {RequestName} timed out after {Timeout}s", requestName, timeout.TotalSeconds);
            MediatorInstrumentation.RecordTimeout(TelemetryNames<TRequest>.TypeName, MediatorInstrumentation.Send);
            throw new MediatorTimeoutException(typeof(TRequest), timeout, ex);
        }
        // If cancellationToken.IsCancellationRequested is true, the OperationCanceledException
        // propagates naturally - the caller requested cancellation, not our timeout.
    }
}

using FS.Mediator.Internal;
using FS.Mediator.Features.Performance.Models.Options;
using FS.Mediator.Features.RequestHandling.Core;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Features.Performance.Behaviors;

/// <summary>
/// Pipeline behavior that monitors request performance and logs slow-running requests.
/// </summary>
/// <typeparam name="TRequest">The type of request being processed.</typeparam>
/// <typeparam name="TResponse">The type of response returned by the request.</typeparam>
/// <param name="logger">Logger that receives slow-request warnings.</param>
/// <param name="options">Threshold configuration.</param>
/// <param name="timeProvider">Clock used to measure execution time. Defaults to <see cref="TimeProvider.System"/>.</param>
public class PerformanceBehavior<TRequest, TResponse>(
    ILogger<PerformanceBehavior<TRequest, TResponse>> logger,
    PerformanceBehaviorOptions options,
    TimeProvider? timeProvider = null)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    private readonly ILogger<PerformanceBehavior<TRequest, TResponse>> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly PerformanceBehaviorOptions _options = OptionGuard.Validated(options, static o => o.Validate());
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default)
    {
        var startTimestamp = _timeProvider.GetTimestamp();
        var response = await next(cancellationToken);
        var elapsedMilliseconds = (long)_timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;

        if (elapsedMilliseconds <= _options.WarningThresholdMs) return response;
        var requestName = typeof(TRequest).Name;
        _logger.LogWarning("Long running request detected: {RequestName} took {ElapsedMilliseconds}ms",
            requestName, elapsedMilliseconds);

        return response;
    }
}

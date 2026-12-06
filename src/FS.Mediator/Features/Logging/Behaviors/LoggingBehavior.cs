using FS.Mediator.Features.RequestHandling.Core;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Features.Logging.Behaviors;

/// <summary>
/// Pipeline behavior that provides logging for request processing.
/// Logs the request type, execution time, and any exceptions that occur.
/// </summary>
/// <typeparam name="TRequest">The type of request being processed.</typeparam>
/// <typeparam name="TResponse">The type of response returned by the request.</typeparam>
/// <param name="logger">Logger that receives the request log entries.</param>
/// <param name="timeProvider">Clock used to measure execution time. Defaults to <see cref="TimeProvider.System"/>.</param>
public class LoggingBehavior<TRequest, TResponse>(
    ILogger<LoggingBehavior<TRequest, TResponse>> logger,
    TimeProvider? timeProvider = null)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default)
    {
        var requestName = typeof(TRequest).Name;
        var startTimestamp = _timeProvider.GetTimestamp();

        logger.LogInformation("Handling request {RequestName}", requestName);

        try
        {
            var response = await next(cancellationToken);

            logger.LogInformation("Request {RequestName} handled successfully in {ElapsedMilliseconds}ms",
                requestName, ElapsedMilliseconds(startTimestamp));

            return response;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Request {RequestName} failed after {ElapsedMilliseconds}ms",
                requestName, ElapsedMilliseconds(startTimestamp));

            throw;
        }
    }

    private long ElapsedMilliseconds(long startTimestamp)
        => (long)_timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;
}

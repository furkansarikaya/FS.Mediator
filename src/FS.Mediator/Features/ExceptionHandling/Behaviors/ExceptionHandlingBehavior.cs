using FS.Mediator.Features.ExceptionHandling.Core;
using FS.Mediator.Features.ExceptionHandling.Models;
using FS.Mediator.Features.ExceptionHandling.Models.Options;
using FS.Mediator.Features.RequestHandling.Core;
using Microsoft.Extensions.Logging;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.ExceptionHandling.Behaviors;

/// <summary>
/// Pipeline behavior that provides centralized exception handling with structured recovery.
///
/// Imagine a hospital emergency department. When a patient arrives (an exception is thrown),
/// the triage system works like this:
/// 1. The exception type is identified (like diagnosing the condition)
/// 2. The most specialized handler available is called (like routing to the right specialist)
/// 3. The handler decides if recovery is possible (like determining treatment)
/// 4. If treated, the patient leaves healthy (a recovery response is returned)
/// 5. If untreatable, they're referred elsewhere (the exception is rethrown)
///
/// This behavior dynamically resolves <see cref="IExceptionHandler{TRequest, TResponse, TException}"/>
/// implementations from the service provider based on the runtime exception type.
/// It walks the exception type hierarchy from most specific to least specific,
/// ensuring that a handler for <c>SqlTimeoutException</c> is preferred over one
/// for <c>DbException</c>, which is preferred over one for <c>Exception</c>.
///
/// Key capabilities:
/// - **Type-safe recovery**: Handlers can provide typed recovery responses via the context
/// - **Hierarchical resolution**: Exception type inheritance is respected for handler matching
/// - **Configurable behavior**: Control rethrow, logging, and swallow policies via options
/// - **Zero overhead**: When no handlers are registered, exceptions pass through unchanged
///
/// This behavior is particularly valuable for:
/// - Returning cached or default responses when external services fail
/// - Converting infrastructure exceptions into domain-specific error responses
/// - Implementing graceful degradation in microservice architectures
/// - Centralizing exception logging and monitoring across all request types
/// </summary>
/// <typeparam name="TRequest">The type of request being processed.</typeparam>
/// <typeparam name="TResponse">The type of response returned by the request.</typeparam>
public class ExceptionHandlingBehavior<TRequest, TResponse>(
    IServiceProvider serviceProvider,
    ILogger<ExceptionHandlingBehavior<TRequest, TResponse>> logger,
    ExceptionHandlingOptions? options = null) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IServiceProvider _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    private readonly ILogger<ExceptionHandlingBehavior<TRequest, TResponse>> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly ExceptionHandlingOptions _options = options ?? new ExceptionHandlingOptions();

    /// <inheritdoc />
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default)
    {
        try
        {
            return await next(cancellationToken);
        }
        catch (Exception ex)
        {
            var requestName = typeof(TRequest).Name;
            var context = new ExceptionHandlingContext<TRequest, TResponse>(request, ex);

            // Try to resolve a handler for the specific exception type
            var handled = await TryHandleExceptionAsync(context, ex, cancellationToken);

            if (handled && context.IsHandled)
            {
                if (_options.LogHandledExceptions)
                {
                    _logger.LogWarning(ex, "Exception handled for {RequestName} by {ExceptionType} handler with recovery response",
                        requestName, ex.GetType().Name);
                }

                return context.Response!;
            }

            if (_options.LogUnhandledExceptions)
            {
                _logger.LogError(ex, "Unhandled exception for {RequestName}: {ExceptionType}", requestName, ex.GetType().Name);
            }

            if (_options.RethrowUnhandledExceptions)
            {
                throw;
            }

            return default!;
        }
    }

    /// <summary>
    /// Attempts to resolve and invoke an exception handler for the specific exception type.
    /// Walks up the exception type hierarchy from the most specific type to <see cref="Exception"/>,
    /// using <c>MakeGenericType</c> to dynamically construct the handler interface type
    /// since the exception type is only known at runtime.
    /// </summary>
    private async Task<bool> TryHandleExceptionAsync(
        ExceptionHandlingContext<TRequest, TResponse> context,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var exceptionType = exception.GetType();

        // Walk the exception type hierarchy from most specific to least specific
        while (exceptionType != null && exceptionType != typeof(object))
        {
            var handlerType = typeof(IExceptionHandler<,,>).MakeGenericType(
                typeof(TRequest), typeof(TResponse), exceptionType);

            var handler = _serviceProvider.GetService(handlerType);
            if (handler != null)
            {
                // Invoke HandleAsync via reflection since the generic type is only known at runtime
                var handleMethod = handlerType.GetMethod(nameof(IExceptionHandler<TRequest, TResponse, Exception>.HandleAsync));
                if (handleMethod != null)
                {
                    var task = (Task)handleMethod.InvokeUnwrapped(handler, [context, exception, cancellationToken])!;
                    await task;
                    return true;
                }
            }

            exceptionType = exceptionType.BaseType;
        }

        return false;
    }
}

using FS.Mediator.Features.ExceptionHandling.Models;

namespace FS.Mediator.Features.ExceptionHandling.Core;

/// <summary>
/// Defines a handler for a specific exception type thrown during request processing.
///
/// Think of exception handlers as specialized emergency response teams. Just as different
/// emergencies require different specialists (fire department, paramedics, hazmat team),
/// different exception types benefit from different handling strategies:
/// - A **database timeout** handler might return cached data
/// - A **not found** handler might return a default/empty response
/// - A **rate limit** handler might log a metric and return a throttled response
/// - A **third-party API failure** handler might switch to a fallback service
///
/// The three generic type parameters provide full type safety:
/// - **TRequest**: Access the original request for conditional recovery logic
/// - **TResponse**: Provide a typed recovery response via <see cref="ExceptionHandlingContext{TRequest,TResponse}.SetResponse"/>
/// - **TException**: Receive the strongly-typed exception with all its specific properties
///
/// Key behaviors:
/// - Handlers are resolved dynamically at runtime using <c>IServiceProvider</c>
/// - The behavior walks the exception type hierarchy (most specific to least specific)
/// - Multiple handlers can be registered; the most specific match wins
/// - If no handler is found, the exception follows the configured rethrow/swallow policy
///
/// Registration: Exception handlers are auto-discovered during assembly scanning and
/// registered as Scoped services. They can also be registered manually for explicit control.
/// </summary>
/// <typeparam name="TRequest">The type of request that caused the exception.</typeparam>
/// <typeparam name="TResponse">The type of response expected by the request.</typeparam>
/// <typeparam name="TException">The specific type of exception to handle.</typeparam>
public interface IExceptionHandler<TRequest, TResponse, in TException>
    where TException : Exception
{
    /// <summary>
    /// Handles the specified exception that occurred during request processing.
    ///
    /// To provide a recovery response, call
    /// <see cref="ExceptionHandlingContext{TRequest,TResponse}.SetResponse"/> on the context.
    /// If <c>SetResponse</c> is not called, the exception remains unhandled and will
    /// follow the configured <see cref="Models.Options.ExceptionHandlingOptions.RethrowUnhandledExceptions"/> policy.
    ///
    /// This method can also be used for side effects without recovery:
    /// - Logging additional context about the failure
    /// - Sending alerts to monitoring systems
    /// - Recording metrics for failure analysis
    /// - Cleaning up resources affected by the failure
    /// </summary>
    /// <param name="context">The exception handling context containing the request and the ability to set a recovery response.</param>
    /// <param name="exception">The strongly-typed exception that was thrown.</param>
    /// <param name="cancellationToken">A cancellation token to cancel the handling operation.</param>
    /// <returns>A task representing the asynchronous exception handling operation.</returns>
    Task HandleAsync(ExceptionHandlingContext<TRequest, TResponse> context, TException exception, CancellationToken cancellationToken = default);
}

namespace FS.Mediator.Features.ExceptionHandling.Models;

/// <summary>
/// Provides rich context for exception handling, enabling handlers to inspect the
/// failed request, analyze the exception, and optionally provide a recovery response.
///
/// Think of this as an insurance claim form after an accident. The form contains:
/// - **What happened** (<see cref="Exception"/>) - the full details of the incident
/// - **Who was involved** (<see cref="Request"/>) - the request that caused the failure
/// - **Resolution** (<see cref="SetResponse"/>) - the ability to file a successful claim
///
/// The key feature is the <see cref="SetResponse"/> method, which allows exception handlers
/// to mark an exception as "handled" and provide a recovery value. This enables patterns like:
/// - Returning a cached response when the live service is unavailable
/// - Providing a default value when a non-critical operation fails
/// - Returning a graceful degradation response instead of an error
/// - Mapping domain exceptions to user-friendly response objects
///
/// If <see cref="SetResponse"/> is never called, the exception remains unhandled and will
/// be rethrown (or swallowed, depending on <see cref="Options.ExceptionHandlingOptions"/>).
/// </summary>
/// <typeparam name="TRequest">The type of request that caused the exception.</typeparam>
/// <typeparam name="TResponse">The type of response expected by the request.</typeparam>
public class ExceptionHandlingContext<TRequest, TResponse>
{
    /// <summary>
    /// Initializes a new instance of <see cref="ExceptionHandlingContext{TRequest, TResponse}"/>
    /// with the request that failed and the exception that was thrown.
    /// </summary>
    /// <param name="request">The request that caused the exception.</param>
    /// <param name="exception">The exception that was thrown during request processing.</param>
    public ExceptionHandlingContext(TRequest request, Exception exception)
    {
        Request = request;
        Exception = exception;
    }

    /// <summary>
    /// Gets the request that caused the exception.
    /// Use this to inspect request properties for conditional recovery logic,
    /// such as returning cached data for read operations but rethrowing for writes.
    /// </summary>
    public TRequest Request { get; }

    /// <summary>
    /// Gets the exception that was thrown during request processing.
    /// This is the original exception from the handler or a downstream behavior,
    /// providing full stack trace and inner exception details for analysis.
    /// </summary>
    public Exception Exception { get; }

    /// <summary>
    /// Gets the recovery response if the exception was handled.
    /// This value is only meaningful when <see cref="IsHandled"/> is <c>true</c>.
    /// </summary>
    public TResponse? Response { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the exception has been handled with a recovery response.
    /// When <c>true</c>, the pipeline returns <see cref="Response"/> instead of rethrowing.
    /// When <c>false</c>, the exception behavior follows the configured
    /// <see cref="Options.ExceptionHandlingOptions.RethrowUnhandledExceptions"/> policy.
    /// </summary>
    public bool IsHandled { get; private set; }

    /// <summary>
    /// Marks the exception as handled and provides a recovery response that will be
    /// returned to the caller instead of the exception being rethrown.
    ///
    /// This is the "magic" method that turns an exception into a successful response.
    /// Once called, the pipeline considers the exception resolved and returns this
    /// response as if the handler had completed normally.
    ///
    /// Example: When a database timeout occurs, an exception handler could call
    /// <c>context.SetResponse(cachedValue)</c> to return stale-but-available data
    /// instead of failing the entire request.
    /// </summary>
    /// <param name="response">The recovery response to return to the caller.</param>
    public void SetResponse(TResponse response)
    {
        Response = response;
        IsHandled = true;
    }
}

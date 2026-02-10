namespace FS.Mediator.Features.Processing.Core;

/// <summary>
/// Defines a post-processor that executes after the request handler completes successfully.
///
/// Think of post-processors as the cleanup and follow-up steps after a successful surgery.
/// After the surgeon (handler) completes the procedure (processes the request), the team:
/// - Documents the outcome (audit logging with response details)
/// - Updates the patient's records (cache population)
/// - Notifies the family (triggering side-effect notifications)
/// - Cleans the operating room (resource cleanup)
///
/// Post-processors are ideal for cross-cutting concerns that need access to both
/// the original request and the successful response. Unlike pipeline behaviors,
/// post-processors:
/// - Only run on success (if the handler throws, post-processors are skipped)
/// - Have access to the response (they see what the handler produced)
/// - Cannot modify the response (they observe it, but the caller gets the original)
/// - Are simpler to implement (no pipeline orchestration needed)
/// - Run in registration order (deterministic sequencing)
///
/// Common use cases:
/// - **Audit Logging**: Record the request and response for compliance trails
/// - **Cache Population**: Store the response in cache for future requests
/// - **Notification Dispatch**: Send events based on the operation result
/// - **Metrics Collection**: Record response characteristics for monitoring
/// - **Response Enrichment**: Add metadata to response objects
///
/// Multiple post-processors can be registered for the same request/response type.
/// They are executed sequentially in registration order after the handler returns.
///
/// Registration: Post-processors are auto-discovered during assembly scanning and
/// registered as Scoped services. Zero overhead when none are registered.
/// </summary>
/// <typeparam name="TRequest">The type of request that was processed.</typeparam>
/// <typeparam name="TResponse">The type of response produced by the handler.</typeparam>
public interface IRequestPostProcessor<in TRequest, in TResponse>
{
    /// <summary>
    /// Processes the request and response after the handler has completed successfully.
    /// This method is NOT called when the handler throws an exception.
    ///
    /// Post-processor exceptions do not affect the response already returned to the caller.
    /// If a post-processor throws, the exception is logged but the original response
    /// has already been captured by the behavior and will still be returned.
    /// </summary>
    /// <param name="request">The request that was processed.</param>
    /// <param name="response">The response produced by the handler.</param>
    /// <param name="cancellationToken">A cancellation token to cancel the post-processing operation.</param>
    /// <returns>A task representing the asynchronous post-processing operation.</returns>
    Task ProcessAsync(TRequest request, TResponse response, CancellationToken cancellationToken = default);
}

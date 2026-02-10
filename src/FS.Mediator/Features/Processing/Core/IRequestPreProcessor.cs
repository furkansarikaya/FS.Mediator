namespace FS.Mediator.Features.Processing.Core;

/// <summary>
/// Defines a pre-processor that executes before the request handler is invoked.
///
/// Think of pre-processors as the preparation steps before a surgery. Before the surgeon
/// (handler) begins the procedure (processes the request), the preparation team ensures:
/// - The patient is properly identified (authorization checks)
/// - The operating room is set up (request enrichment)
/// - All instruments are sterilized (input sanitization)
/// - The anesthesiologist has done their work (logging, tracing context setup)
///
/// Pre-processors are ideal for cross-cutting concerns that must happen before the
/// handler sees the request. Unlike pipeline behaviors, pre-processors:
/// - Cannot short-circuit the pipeline (they always run, then the handler runs)
/// - Cannot modify the response (they only see the request)
/// - Are simpler to implement (no next() delegate to manage)
/// - Run in registration order (deterministic sequencing)
///
/// Common use cases:
/// - **Authorization**: Verify the current user has permission for this operation
/// - **Request Enrichment**: Add correlation IDs, timestamps, or user context
/// - **Input Sanitization**: Trim strings, normalize values before processing
/// - **Audit Logging**: Record that a request was received with its parameters
/// - **Cache Warming**: Pre-load data that the handler will likely need
///
/// Multiple pre-processors can be registered for the same request type. They are
/// executed sequentially in registration order, and all must complete before the
/// handler is invoked.
///
/// Registration: Pre-processors are auto-discovered during assembly scanning and
/// registered as Scoped services. Zero overhead when none are registered.
/// </summary>
/// <typeparam name="TRequest">The type of request to pre-process.</typeparam>
public interface IRequestPreProcessor<in TRequest>
{
    /// <summary>
    /// Processes the request before it reaches the handler.
    /// This method is called for every request of type <typeparamref name="TRequest"/>
    /// and completes before the handler is invoked.
    ///
    /// To reject a request from a pre-processor, throw an appropriate exception
    /// (e.g., <see cref="UnauthorizedAccessException"/> for authorization failures).
    /// </summary>
    /// <param name="request">The request about to be handled.</param>
    /// <param name="cancellationToken">A cancellation token to cancel the pre-processing operation.</param>
    /// <returns>A task representing the asynchronous pre-processing operation.</returns>
    Task ProcessAsync(TRequest request, CancellationToken cancellationToken = default);
}

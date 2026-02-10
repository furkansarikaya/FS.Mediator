using FS.Mediator.Features.Processing.Core;
using FS.Mediator.Features.RequestHandling.Core;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Features.Processing.Behaviors;

/// <summary>
/// Pipeline behavior that executes all registered post-processors after the request handler
/// completes successfully.
///
/// Think of this as the post-game analysis after a sports match. After the game (handler)
/// is played and the result (response) is determined:
/// 1. The commentators analyze the performance (audit logging)
/// 2. Statistics are recorded (metrics collection)
/// 3. Highlight reels are prepared (cache population)
/// 4. Press conferences are held (notification dispatch)
///
/// Crucially, the game result stands regardless of what happens in post-game analysis.
/// Similarly, post-processors cannot change the response - they observe it and perform
/// side effects. If a post-processor fails, the original response is still returned
/// to the caller because it was captured before post-processing began.
///
/// This behavior acts as the orchestrator for <see cref="IRequestPostProcessor{TRequest, TResponse}"/>
/// implementations. It resolves all post-processors from DI and executes them after
/// the handler returns a successful response.
///
/// Key behaviors:
/// - **Success only**: Post-processors only run when the handler completes without throwing
/// - **Response preserved**: The response is captured before post-processing and returned as-is
/// - **Sequential execution**: Post-processors run in registration order
/// - **Exception isolation**: Post-processor failures are logged but don't affect the response
/// - **Zero overhead**: When no post-processors are registered, passes through immediately
///
/// Pipeline positioning: This behavior should typically be the outermost behavior
/// (registered first) so it captures the final response after all other behaviors
/// have had their effect.
/// </summary>
/// <typeparam name="TRequest">The type of request being processed.</typeparam>
/// <typeparam name="TResponse">The type of response returned by the request.</typeparam>
public class RequestPostProcessorBehavior<TRequest, TResponse>(
    IEnumerable<IRequestPostProcessor<TRequest, TResponse>> postProcessors,
    ILogger<RequestPostProcessorBehavior<TRequest, TResponse>> logger) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IEnumerable<IRequestPostProcessor<TRequest, TResponse>> _postProcessors = postProcessors ?? throw new ArgumentNullException(nameof(postProcessors));
    private readonly ILogger<RequestPostProcessorBehavior<TRequest, TResponse>> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <inheritdoc />
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default)
    {
        // Execute the handler and capture the response
        var response = await next(cancellationToken);

        var requestName = typeof(TRequest).Name;
        var processorList = _postProcessors.ToList();

        if (processorList.Count > 0)
        {
            _logger.LogDebug("Executing {ProcessorCount} post-processor(s) for {RequestName}", processorList.Count, requestName);

            foreach (var processor in processorList)
            {
                var processorName = processor.GetType().Name;

                try
                {
                    _logger.LogDebug("Running post-processor {ProcessorName} for {RequestName}", processorName, requestName);
                    await processor.ProcessAsync(request, response, cancellationToken);
                }
                catch (Exception ex)
                {
                    // Post-processor failures are logged but don't affect the response.
                    // The handler already completed successfully, so we return its result.
                    _logger.LogError(ex, "Post-processor {ProcessorName} failed for {RequestName}. " +
                                         "The original response will still be returned",
                        processorName, requestName);
                }
            }
        }

        return response;
    }
}

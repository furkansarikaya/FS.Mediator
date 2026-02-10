using FS.Mediator.Features.Processing.Core;
using FS.Mediator.Features.RequestHandling.Core;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Features.Processing.Behaviors;

/// <summary>
/// Pipeline behavior that executes all registered pre-processors before the request handler.
///
/// Think of this as the warm-up routine before an athletic competition. Before the main
/// event (the handler) begins, each athlete (pre-processor) goes through their preparation:
/// 1. The behavior collects all registered pre-processors for the request type
/// 2. Each pre-processor is executed sequentially in registration order
/// 3. If all pre-processors complete successfully, the handler is invoked
/// 4. If any pre-processor throws, the handler is never reached
///
/// This behavior acts as the orchestrator for <see cref="IRequestPreProcessor{TRequest}"/>
/// implementations. It resolves all pre-processors from DI via <c>IEnumerable</c> injection
/// and executes them before delegating to the next handler in the pipeline.
///
/// The behavior has zero overhead when no pre-processors are registered - it detects
/// an empty collection and immediately passes through to the next handler without
/// any additional allocations or logging.
///
/// Pipeline positioning: This behavior should be registered early in the pipeline,
/// typically after validation but before retry, circuit breaker, and timeout behaviors.
/// This ensures pre-processors run once (not on each retry) and within the timeout window.
/// </summary>
/// <typeparam name="TRequest">The type of request being processed.</typeparam>
/// <typeparam name="TResponse">The type of response returned by the request.</typeparam>
public class RequestPreProcessorBehavior<TRequest, TResponse>(
    IEnumerable<IRequestPreProcessor<TRequest>> preProcessors,
    ILogger<RequestPreProcessorBehavior<TRequest, TResponse>> logger) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IEnumerable<IRequestPreProcessor<TRequest>> _preProcessors = preProcessors ?? throw new ArgumentNullException(nameof(preProcessors));
    private readonly ILogger<RequestPreProcessorBehavior<TRequest, TResponse>> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <inheritdoc />
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default)
    {
        var requestName = typeof(TRequest).Name;
        var processorList = _preProcessors.ToList();

        if (processorList.Count > 0)
        {
            _logger.LogDebug("Executing {ProcessorCount} pre-processor(s) for {RequestName}", processorList.Count, requestName);

            foreach (var processor in processorList)
            {
                var processorName = processor.GetType().Name;
                _logger.LogDebug("Running pre-processor {ProcessorName} for {RequestName}", processorName, requestName);
                await processor.ProcessAsync(request, cancellationToken);
            }
        }

        return await next(cancellationToken);
    }
}

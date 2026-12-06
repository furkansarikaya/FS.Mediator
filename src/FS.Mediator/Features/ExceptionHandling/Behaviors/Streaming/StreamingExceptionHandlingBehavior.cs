using System.Runtime.CompilerServices;
using System.Threading.Channels;
using FS.Mediator.Features.ExceptionHandling.Core;
using FS.Mediator.Features.ExceptionHandling.Models;
using FS.Mediator.Features.ExceptionHandling.Models.Options;
using FS.Mediator.Features.StreamHandling.Core;
using Microsoft.Extensions.Logging;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.ExceptionHandling.Behaviors.Streaming;

/// <summary>
/// Streaming pipeline behavior that provides centralized exception handling for streaming requests.
///
/// Think of this as a safety net beneath a high-wire act. The performers (stream items) flow
/// across the wire successfully, but if someone falls (an exception occurs during enumeration),
/// the safety net catches them and determines the appropriate response:
/// 1. Items already yielded are preserved (they've already reached the consumer)
/// 2. The exception is caught in a background task (using the Channel-based pattern)
/// 3. After the channel drains, the exception handler is consulted for recovery
/// 4. If unhandled, the exception is rethrown after all buffered items are delivered
///
/// This implementation uses the Channel-based pattern (consistent with other streaming
/// behaviors in the library) because C# does not allow yield return inside try-catch blocks.
/// The pattern separates the error-prone stream consumption (in a background Task with full
/// try-catch support) from the yield-based channel reading (safe, no try-catch needed).
///
/// Key differences from the regular <see cref="ExceptionHandlingBehavior{TRequest, TResponse}"/>:
/// - Streaming handlers cannot provide typed recovery responses (the stream may have already
///   partially completed), so handlers are invoked primarily for side effects (logging, alerting)
/// - The exception is evaluated after the channel has been fully drained
/// - Items yielded before the exception are not rolled back
///
/// This behavior is essential for:
/// - Logging and monitoring streaming failures with full context
/// - Sending alerts when critical data streams encounter errors
/// - Implementing cleanup logic when streams fail mid-processing
/// - Preventing unhandled exceptions from crashing long-running stream consumers
/// </summary>
/// <typeparam name="TRequest">The type of streaming request being processed.</typeparam>
/// <typeparam name="TResponse">The type of each item in the stream.</typeparam>
public class StreamingExceptionHandlingBehavior<TRequest, TResponse>(
    IServiceProvider serviceProvider,
    ILogger<StreamingExceptionHandlingBehavior<TRequest, TResponse>> logger,
    StreamingExceptionHandlingOptions? options = null) : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    private readonly IServiceProvider _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    private readonly ILogger<StreamingExceptionHandlingBehavior<TRequest, TResponse>> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly StreamingExceptionHandlingOptions _options = options ?? new StreamingExceptionHandlingOptions();

    /// <inheritdoc />
    public async IAsyncEnumerable<TResponse> HandleAsync(
        TRequest request,
        StreamRequestHandlerDelegate<TResponse> next,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var requestName = typeof(TRequest).Name;
        var channel = Channel.CreateUnbounded<TResponse>();
        var reader = channel.Reader;
        var writer = channel.Writer;
        Exception? caughtException = null;

        // The producer gets its own token so it can be stopped when the consumer abandons the stream
        using var producerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var producerToken = producerCts.Token;

        // Background task processes the stream with full error handling capability
        var processingTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var item in next(producerToken))
                {
                    await writer.WriteAsync(item, producerToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (producerToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // The consumer left early and stopped the producer: not a stream failure, nobody to report it to
            }
            catch (Exception ex)
            {
                caughtException = ex;

                if (_options.LogUnhandledExceptions)
                {
                    _logger.LogError(ex, "Exception in streaming request {RequestName}: {ExceptionType}",
                        requestName, ex.GetType().Name);
                }
            }
            finally
            {
                // Always close the channel to signal completion to the reader
                writer.Complete();
            }
        }, CancellationToken.None); // never skip the producer: only it completes the channel the consumer is reading

        try
        {
            // Yield items from channel - completely safe, no try-catch needed
            await foreach (var item in reader.ReadAllAsync(cancellationToken))
            {
                yield return item;
            }

            // Wait for the processing task to complete
            await processingTask;
        }
        finally
        {
            // No-op when the stream completed; stops the producer when the consumer left early
            await BackgroundProducer.StopAsync(producerCts, processingTask);
        }

        // After all items are delivered, handle the exception if one occurred
        if (caughtException != null)
        {
            var handled = await TryHandleStreamExceptionAsync(request, caughtException, cancellationToken);

            if (!handled)
            {
                if (_options.RethrowUnhandledExceptions)
                {
                    throw caughtException;
                }
            }
        }
    }

    /// <summary>
    /// Attempts to resolve and invoke an exception handler for the streaming exception.
    /// Walks the exception type hierarchy from most specific to least specific,
    /// using dynamic type construction since the exception type is only known at runtime.
    /// </summary>
    private async Task<bool> TryHandleStreamExceptionAsync(
        TRequest request,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var exceptionType = exception.GetType();

        while (exceptionType != null && exceptionType != typeof(object))
        {
            var handlerType = typeof(IExceptionHandler<,,>).MakeGenericType(
                typeof(TRequest), typeof(object), exceptionType);

            var handler = _serviceProvider.GetService(handlerType);
            if (handler != null)
            {
                var context = new ExceptionHandlingContext<TRequest, object>(request, exception);
                var handleMethod = handlerType.GetMethod(nameof(IExceptionHandler<TRequest, object, Exception>.HandleAsync));
                if (handleMethod != null)
                {
                    var task = (Task)handleMethod.InvokeUnwrapped(handler, [context, exception, cancellationToken])!;
                    await task;

                    if (_options.LogHandledExceptions)
                    {
                        _logger.LogWarning(exception, "Streaming exception handled for {RequestName} by {ExceptionType} handler",
                            typeof(TRequest).Name, exception.GetType().Name);
                    }

                    return context.IsHandled;
                }
            }

            exceptionType = exceptionType.BaseType;
        }

        return false;
    }
}

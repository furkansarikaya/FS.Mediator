using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Exceptions;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.RequestHandling.Implementation.Dispatch;

/// <summary>
/// Builds the stream pipeline for a stream request whose item type is known statically but whose concrete request
/// type is only known at runtime. Created with reflection once per concrete request type, then reused.
/// </summary>
internal abstract class StreamDispatcher<TResponse>
{
    private static readonly ConcurrentDictionary<Type, StreamDispatcher<TResponse>> Cache = new();

    /// <summary>
    /// Resolves the handler and stream behaviors and returns the outermost stream. Throws
    /// <see cref="HandlerNotFoundException"/> when there is no handler.
    /// </summary>
    public abstract IAsyncEnumerable<TResponse> CreateStream(IStreamRequest<TResponse> request, ServiceFactory serviceFactory,
        ServiceFactoryCollection serviceFactoryCollection, CancellationToken cancellationToken);

    public static StreamDispatcher<TResponse> For(Type requestType)
        => Cache.TryGetValue(requestType, out var dispatcher)
            ? dispatcher
            : Cache.GetOrAdd(requestType, (StreamDispatcher<TResponse>)Activator.CreateInstance(
                typeof(StreamDispatcher<,>).MakeGenericType(requestType, typeof(TResponse)))!);
}

/// <summary>The strongly typed stream pipeline: stream behaviors (first registered is outermost) around the handler.</summary>
internal sealed class StreamDispatcher<TRequest, TResponse> : StreamDispatcher<TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    public override IAsyncEnumerable<TResponse> CreateStream(IStreamRequest<TResponse> request, ServiceFactory serviceFactory,
        ServiceFactoryCollection serviceFactoryCollection, CancellationToken cancellationToken)
    {
        var handler = serviceFactory(typeof(IStreamRequestHandler<TRequest, TResponse>)) as IStreamRequestHandler<TRequest, TResponse>
                      ?? throw new HandlerNotFoundException(typeof(IStreamRequestHandler<TRequest, TResponse>));

        var typedRequest = (TRequest)request;
        var behaviors = ServiceResolver.GetAll<IStreamPipelineBehavior<TRequest, TResponse>>(serviceFactory, serviceFactoryCollection);

        StreamRequestHandlerDelegate<TResponse> next = ct => handler.HandleAsync(typedRequest, ct);
        for (var i = behaviors.Length - 1; i >= 0; i--)
        {
            var behavior = behaviors[i];
            var inner = next;
            next = ct => behavior.HandleAsync(typedRequest, inner, ct);
        }

        return next(cancellationToken);
    }
}

/// <summary>
/// Backs <see cref="IMediator.CreateStream(object, CancellationToken)"/>: finds the item type from the request's
/// <see cref="IStreamRequest{TResponse}"/> interface once per request type and routes through the typed pipeline.
/// </summary>
internal abstract class BoxedStreamDispatcher
{
    private static readonly ConcurrentDictionary<Type, BoxedStreamDispatcher> Cache = new();

    public abstract IAsyncEnumerable<object?> CreateStream(IMediator mediator, object request, CancellationToken cancellationToken);

    /// <exception cref="ArgumentException">The request type does not implement <see cref="IStreamRequest{TResponse}"/>.</exception>
    public static BoxedStreamDispatcher For(Type requestType)
        => Cache.TryGetValue(requestType, out var dispatcher) ? dispatcher : Cache.GetOrAdd(requestType, Create(requestType));

    private static BoxedStreamDispatcher Create(Type requestType)
    {
        var streamInterface = requestType.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IStreamRequest<>))
            ?? throw new ArgumentException(
                $"Request type '{requestType.Name}' does not implement {typeof(IStreamRequest<>).Name}.", "request");

        var responseType = streamInterface.GetGenericArguments()[0];
        return (BoxedStreamDispatcher)Activator.CreateInstance(typeof(BoxedStreamDispatcher<>).MakeGenericType(responseType))!;
    }
}

internal sealed class BoxedStreamDispatcher<TResponse> : BoxedStreamDispatcher
{
    public override IAsyncEnumerable<object?> CreateStream(IMediator mediator, object request, CancellationToken cancellationToken)
        => Box(mediator, (IStreamRequest<TResponse>)request, cancellationToken);

    private static async IAsyncEnumerable<object?> Box(IMediator mediator, IStreamRequest<TResponse> request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in mediator.CreateStream(request, cancellationToken).WithCancellation(cancellationToken))
        {
            yield return item;
        }
    }
}

using System.Diagnostics;
using System.Runtime.CompilerServices;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Exceptions;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Telemetry;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.RequestHandling.Implementation.Dispatch;

/// <summary>
/// Builds the stream pipeline for a stream request whose item type is known statically but whose concrete request
/// type is only known at runtime. Created with reflection once per concrete request type, then reused.
/// </summary>
internal abstract class StreamDispatcher<TResponse>
{
    // Weak keys, like RequestDispatcher's cache: collectible request types must stay unloadable.
    private static readonly ConditionalWeakTable<Type, StreamDispatcher<TResponse>> Cache = new();

    /// <summary>
    /// Resolves the handler and stream behaviors and returns the outermost stream. Throws
    /// <see cref="HandlerNotFoundException"/> when there is no handler.
    /// </summary>
    /// <remarks>
    /// While anything listens to <see cref="MediatorTelemetry"/>, the returned stream runs inside a <c>stream</c> span
    /// that ends when the stream completes, fails or is disposed early; durations use <paramref name="timeProvider"/>.
    /// </remarks>
    public abstract IAsyncEnumerable<TResponse> CreateStream(IStreamRequest<TResponse> request, ServiceFactory serviceFactory,
        ServiceFactoryCollection serviceFactoryCollection, TimeProvider timeProvider, CancellationToken cancellationToken);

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
        ServiceFactoryCollection serviceFactoryCollection, TimeProvider timeProvider, CancellationToken cancellationToken)
        => MediatorInstrumentation.IsStreamInstrumented
            ? CreateInstrumentedStream(request, serviceFactory, serviceFactoryCollection, timeProvider, cancellationToken)
            : CreatePipeline(request, serviceFactory, serviceFactoryCollection, cancellationToken);

    /// <summary>
    /// Enumerates the pipeline inside a span. Building the pipeline (handler resolution) happens inside the span too,
    /// on the first <c>MoveNextAsync</c>, like the uninstrumented path called from the mediator's iterator.
    /// </summary>
    private static async IAsyncEnumerable<TResponse> CreateInstrumentedStream(IStreamRequest<TResponse> request,
        ServiceFactory serviceFactory, ServiceFactoryCollection serviceFactoryCollection, TimeProvider timeProvider,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var activity = MediatorInstrumentation.StartActivity(TelemetryNames<TRequest>.StreamSpan, MediatorInstrumentation.Stream,
            MediatorInstrumentation.RequestTypeTag, TelemetryNames<TRequest>.TypeName);
        if (activity is { IsAllDataRequested: true })
            activity.SetTag(MediatorInstrumentation.ResponseTypeTag, TelemetryNames<TResponse>.TypeName);
        var startTimestamp = timeProvider.GetTimestamp();

        // Until the stream ends on its own or fails, leaving means the consumer disposed it early.
        var outcome = MediatorInstrumentation.Abandoned;
        Exception? failure = null;
        long itemCount = 0;
        IAsyncEnumerator<TResponse>? enumerator = null;
        try
        {
            while (true)
            {
                bool hasItem;
                // Every MoveNextAsync of an async iterator starts from the consumer's execution context, so the span
                // must be made current again for the pipeline (and spans it starts) to run under it.
                if (activity is not null)
                    Activity.Current = activity;
                try
                {
                    enumerator ??= CreatePipeline(request, serviceFactory, serviceFactoryCollection, cancellationToken)
                        .GetAsyncEnumerator();
                    hasItem = await enumerator.MoveNextAsync();
                }
                catch (Exception ex)
                {
                    failure = ex;
                    outcome = MediatorInstrumentation.Classify(ex, cancellationToken);
                    throw;
                }

                if (!hasItem)
                    break;

                itemCount++;
                if (MediatorInstrumentation.StreamItems.Enabled)
                    MediatorInstrumentation.StreamItems.Add(1,
                        new KeyValuePair<string, object?>(MediatorInstrumentation.RequestTypeTag, TelemetryNames<TRequest>.TypeName));
                yield return enumerator.Current;
            }

            outcome = MediatorInstrumentation.Success;
        }
        finally
        {
            try
            {
                if (enumerator is not null)
                    await enumerator.DisposeAsync();
            }
            catch (Exception ex) when (failure is null)
            {
                failure = ex;
                outcome = MediatorInstrumentation.Classify(ex, cancellationToken);
                throw;
            }
            finally
            {
                if (activity is { IsAllDataRequested: true })
                    activity.SetTag(MediatorInstrumentation.ItemCountTag, itemCount);
                MediatorInstrumentation.Complete(activity, MediatorInstrumentation.StreamDuration, timeProvider, startTimestamp,
                    MediatorInstrumentation.RequestTypeTag, TelemetryNames<TRequest>.TypeName, outcome, failure);
            }
        }
    }

    private static IAsyncEnumerable<TResponse> CreatePipeline(IStreamRequest<TResponse> request, ServiceFactory serviceFactory,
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
    // Weak keys: a type from a collectible AssemblyLoadContext must not be kept loaded by this process-wide cache (its
    // entry, which references the type, goes away with it).
    private static readonly ConditionalWeakTable<Type, BoxedStreamDispatcher> Cache = new();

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

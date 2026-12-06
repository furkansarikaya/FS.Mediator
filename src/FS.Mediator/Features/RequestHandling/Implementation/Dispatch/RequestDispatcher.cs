using System.Runtime.CompilerServices;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Exceptions;
using FS.Mediator.Features.RequestHandling.Interceptors;
using FS.Mediator.Features.Telemetry;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.RequestHandling.Implementation.Dispatch;

/// <summary>
/// Runs a request whose response type is known statically but whose concrete request type is only known at runtime.
/// One instance exists per concrete request type (per <typeparamref name="TResponse"/>); it is created with reflection
/// the first time that type is sent and reused afterwards, so sending never reflects.
/// </summary>
internal abstract class RequestDispatcher<TResponse>
{
    // Keyed per TResponse as well as per request type: a request type may implement IRequest<T> for several T.
    // Weak keys: for a TResponse that is never unloaded (string, int...) this static lives for the whole process and
    // must not keep a request type from a collectible AssemblyLoadContext loaded (its entry goes away with the type).
    private static readonly ConditionalWeakTable<Type, RequestDispatcher<TResponse>> Cache = new();

    /// <summary>
    /// Runs the pipeline; while anything listens to <see cref="MediatorTelemetry"/>, inside a <c>send</c> span with its
    /// duration recorded (measured with <paramref name="timeProvider"/>).
    /// </summary>
    public abstract Task<TResponse> SendAsync(IRequest<TResponse> request, ServiceFactory serviceFactory,
        ServiceFactoryCollection serviceFactoryCollection, TimeProvider timeProvider, CancellationToken cancellationToken);

    public static RequestDispatcher<TResponse> For(Type requestType)
        => Cache.TryGetValue(requestType, out var dispatcher) ? dispatcher : Cache.GetOrAdd(requestType, Create(requestType));

    private static RequestDispatcher<TResponse> Create(Type requestType)
    {
        // A void request (IRequest) is an IRequest<Unit> with an IRequestHandler<TRequest> handler.
        var dispatcherType = typeof(TResponse) == typeof(Unit) && typeof(IRequest).IsAssignableFrom(requestType)
            ? typeof(VoidRequestDispatcher<>).MakeGenericType(requestType)
            : typeof(RequestDispatcher<,>).MakeGenericType(requestType, typeof(TResponse));

        return (RequestDispatcher<TResponse>)Activator.CreateInstance(dispatcherType)!;
    }
}

/// <summary>
/// The strongly typed request pipeline: request interceptors (typed, then global), pipeline behaviors (first
/// registered is outermost), the handler, then response interceptors (typed, then global).
/// </summary>
internal abstract class RequestPipeline<TRequest, TResponse> : RequestDispatcher<TResponse>
    where TRequest : IRequest<TResponse>
{
    /// <summary>Resolves the handler, throwing <see cref="HandlerNotFoundException"/> when there is none.</summary>
    protected abstract Func<TRequest, CancellationToken, Task<TResponse>> ResolveHandler(ServiceFactory serviceFactory);

    public sealed override Task<TResponse> SendAsync(IRequest<TResponse> request, ServiceFactory serviceFactory,
        ServiceFactoryCollection serviceFactoryCollection, TimeProvider timeProvider, CancellationToken cancellationToken)
        => MediatorInstrumentation.IsRequestInstrumented
            ? SendInstrumentedAsync(request, serviceFactory, serviceFactoryCollection, timeProvider, cancellationToken)
            : SendCoreAsync(request, serviceFactory, serviceFactoryCollection, cancellationToken);

    private async Task<TResponse> SendInstrumentedAsync(IRequest<TResponse> request, ServiceFactory serviceFactory,
        ServiceFactoryCollection serviceFactoryCollection, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var activity = MediatorInstrumentation.StartActivity(TelemetryNames<TRequest>.SendSpan, MediatorInstrumentation.Send,
            MediatorInstrumentation.RequestTypeTag, TelemetryNames<TRequest>.TypeName);
        if (activity is { IsAllDataRequested: true })
            activity.SetTag(MediatorInstrumentation.ResponseTypeTag, TelemetryNames<TResponse>.TypeName);
        var startTimestamp = timeProvider.GetTimestamp();

        var outcome = MediatorInstrumentation.Error;
        Exception? failure = null;
        try
        {
            var response = await SendCoreAsync(request, serviceFactory, serviceFactoryCollection, cancellationToken);
            outcome = MediatorInstrumentation.Success;
            return response;
        }
        catch (Exception ex)
        {
            failure = ex;
            outcome = MediatorInstrumentation.Classify(ex, cancellationToken);
            throw;
        }
        finally
        {
            MediatorInstrumentation.Complete(activity, MediatorInstrumentation.RequestDuration, timeProvider, startTimestamp,
                MediatorInstrumentation.RequestTypeTag, TelemetryNames<TRequest>.TypeName, outcome, failure);
        }
    }

    private async Task<TResponse> SendCoreAsync(IRequest<TResponse> request, ServiceFactory serviceFactory,
        ServiceFactoryCollection serviceFactoryCollection, CancellationToken cancellationToken)
    {
        // The handler is resolved before anything runs, so a missing handler fails before interceptors have side effects.
        var handler = ResolveHandler(serviceFactory);

        var current = await InterceptRequestAsync((TRequest)request, serviceFactory, serviceFactoryCollection, cancellationToken);

        var behaviors = ServiceResolver.GetAll<IPipelineBehavior<TRequest, TResponse>>(serviceFactory, serviceFactoryCollection);
        RequestHandlerDelegate<TResponse> next = ct => handler(current, ct);
        for (var i = behaviors.Length - 1; i >= 0; i--)
        {
            var behavior = behaviors[i];
            var inner = next;
            next = ct => behavior.HandleAsync(current, inner, ct);
        }

        var response = await next(cancellationToken);

        return await InterceptResponseAsync(current, response, serviceFactory, serviceFactoryCollection, cancellationToken);
    }

    private static async ValueTask<TRequest> InterceptRequestAsync(TRequest request, ServiceFactory serviceFactory,
        ServiceFactoryCollection serviceFactoryCollection, CancellationToken cancellationToken)
    {
        // Interceptors are registered against the concrete request type, e.g. IRequestInterceptor<Ping, string>.
        foreach (var interceptor in ServiceResolver.GetAll<IRequestInterceptor<TRequest, TResponse>>(serviceFactory, serviceFactoryCollection))
        {
            request = await interceptor.InterceptRequestAsync(request, cancellationToken);
        }

        var globalInterceptors = ServiceResolver.GetAll<IGlobalRequestInterceptor>(serviceFactory, serviceFactoryCollection);
        if (globalInterceptors.Length == 0)
            return request;

        object current = request;
        foreach (var interceptor in globalInterceptors)
        {
            if (interceptor.ShouldIntercept(typeof(TRequest)))
                current = await interceptor.InterceptRequestAsync(current, cancellationToken);
        }

        return (TRequest)current;
    }

    private static async ValueTask<TResponse> InterceptResponseAsync(TRequest request, TResponse response,
        ServiceFactory serviceFactory, ServiceFactoryCollection serviceFactoryCollection, CancellationToken cancellationToken)
    {
        foreach (var interceptor in ServiceResolver.GetAll<IResponseInterceptor<TRequest, TResponse>>(serviceFactory, serviceFactoryCollection))
        {
            response = await interceptor.InterceptResponseAsync(request, response, cancellationToken);
        }

        var globalInterceptors = ServiceResolver.GetAll<IGlobalResponseInterceptor>(serviceFactory, serviceFactoryCollection);
        if (globalInterceptors.Length == 0)
            return response;

        var requestType = request.GetType();
        object? current = response;
        foreach (var interceptor in globalInterceptors)
        {
            if (interceptor.ShouldIntercept(requestType, typeof(TResponse)))
                current = await interceptor.InterceptResponseAsync(request, current, cancellationToken);
        }

        return (TResponse)current!;
    }
}

/// <summary>Dispatches a request handled by an <see cref="IRequestHandler{TRequest, TResponse}"/>.</summary>
internal sealed class RequestDispatcher<TRequest, TResponse> : RequestPipeline<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    protected override Func<TRequest, CancellationToken, Task<TResponse>> ResolveHandler(ServiceFactory serviceFactory)
    {
        var handler = serviceFactory(typeof(IRequestHandler<TRequest, TResponse>)) as IRequestHandler<TRequest, TResponse>
                      ?? throw new HandlerNotFoundException(typeof(IRequestHandler<TRequest, TResponse>));

        // Calls through the interface, so explicit interface implementations are honoured.
        return handler.HandleAsync;
    }
}

/// <summary>
/// Dispatches a void request (<see cref="IRequest"/>) handled by an <see cref="IRequestHandler{TRequest}"/>, running the
/// pipeline as <c>&lt;TRequest, Unit&gt;</c>. An <see cref="IRequestHandler{TRequest, TResponse}"/> of <see cref="Unit"/>
/// is used when no void handler is registered.
/// </summary>
internal sealed class VoidRequestDispatcher<TRequest> : RequestPipeline<TRequest, Unit>
    where TRequest : IRequest
{
    protected override Func<TRequest, CancellationToken, Task<Unit>> ResolveHandler(ServiceFactory serviceFactory)
    {
        if (serviceFactory(typeof(IRequestHandler<TRequest>)) is IRequestHandler<TRequest> voidHandler)
            return (request, ct) => HandleVoidAsync(voidHandler, request, ct);

        var unitHandler = serviceFactory(typeof(IRequestHandler<TRequest, Unit>)) as IRequestHandler<TRequest, Unit>
                          ?? throw new HandlerNotFoundException(typeof(IRequestHandler<TRequest>));
        return unitHandler.HandleAsync;
    }

    private static async Task<Unit> HandleVoidAsync(IRequestHandler<TRequest> handler, TRequest request, CancellationToken cancellationToken)
    {
        await handler.HandleAsync(request, cancellationToken);
        return Unit.Value;
    }
}

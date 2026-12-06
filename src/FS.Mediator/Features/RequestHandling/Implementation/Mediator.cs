using System.Runtime.CompilerServices;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Exceptions;
using FS.Mediator.Features.RequestHandling.Interceptors;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.RequestHandling.Implementation;

/// <summary>
/// Enhanced implementation of the IMediator interface with interceptor support.
/// This implementation provides a sophisticated request processing pipeline that includes:
/// 
/// 1. Request Interception: Transforms or validates requests before processing
/// 2. Pipeline Behaviors: Cross-cutting concerns like logging, retry, circuit breaking
/// 3. Handler Execution: The actual business logic processing
/// 4. Response Interception: Transforms or enriches responses before returning
/// 
/// This layered approach provides maximum flexibility while maintaining clean separation of concerns.
/// </summary>
public class Mediator(ServiceFactory serviceFactory, ServiceFactoryCollection serviceFactoryCollection) : IMediator
{
    /// <inheritdoc />
    public async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var requestType = request.GetType();
        var responseType = typeof(TResponse);
        var handlerType = typeof(IRequestHandler<,>).MakeGenericType(requestType, responseType);

        var handler = serviceFactory(handlerType);
        if (handler == null)
            throw new HandlerNotFoundException(handlerType);

        // Step 1: Execute Request Interceptors
        // These run first and can transform or validate the incoming request
        var interceptedRequest = await ExecuteRequestInterceptorsAsync(request, cancellationToken);

        // Step 2: Build and Execute Pipeline with Behaviors
        // This is where cross-cutting concerns like retry, circuit breaking, and logging happen
        var response = await ExecutePipelineAsync<TResponse>(interceptedRequest, handler, handlerType, cancellationToken);

        // Step 3: Execute Response Interceptors
        // These run last and can transform or enrich the outgoing response
        var interceptedResponse = await ExecuteResponseInterceptorsAsync(interceptedRequest, response, cancellationToken);

        return interceptedResponse;
    }

    /// <inheritdoc />
    public async Task SendAsync(IRequest<Unit> request, CancellationToken cancellationToken = default)
    {
        await SendAsync<Unit>(request, cancellationToken);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        
        var requestType = request.GetType();
        var responseType = typeof(TResponse);
        var handlerType = typeof(IStreamRequestHandler<,>).MakeGenericType(requestType, responseType);

        var handler = serviceFactory(handlerType);
        if (handler == null)
            throw new HandlerNotFoundException(handlerType);

        // Execute the streaming pipeline with behaviors
        // This is where the magic happens - streaming behaviors can now wrap around stream operations
        await foreach (var item in ExecuteStreamingPipelineAsync<TResponse>(request, handler, handlerType, cancellationToken))
        {
            yield return item;
        }
    }

    /// <inheritdoc />
    public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Resolve TResponse from the request's IStreamRequest<TResponse> interface and route through the
        // typed pipeline, so handlers are resolved as IStreamRequestHandler<TRequest, TResponse> and
        // streaming behaviors apply exactly as they do for CreateStream<TResponse>.
        var requestType = request.GetType();
        var streamInterface = requestType.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IStreamRequest<>))
            ?? throw new ArgumentException(
                $"Request type '{requestType.Name}' does not implement {typeof(IStreamRequest<>).Name}.", nameof(request));

        var responseType = streamInterface.GetGenericArguments()[0];
        var boxedStream = CreateBoxedStreamMethod.MakeGenericMethod(responseType);
        return (IAsyncEnumerable<object?>)boxedStream.InvokeUnwrapped(this, [request, cancellationToken])!;
    }

    private static readonly System.Reflection.MethodInfo CreateBoxedStreamMethod =
        typeof(Mediator).GetMethod(nameof(CreateBoxedStream),
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

    private async IAsyncEnumerable<object?> CreateBoxedStream<TResponse>(
        IStreamRequest<TResponse> request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in CreateStream(request, cancellationToken).WithCancellation(cancellationToken))
        {
            yield return item;
        }
    }

    /// <inheritdoc />
    public async Task PublishAsync(object notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
    
        var notificationType = notification.GetType();
        var handlerType = typeof(INotificationHandler<>).MakeGenericType(notificationType);

        var handlers = serviceFactoryCollection(handlerType).ToList();
    
        if (handlers.Count == 0)
        {
            // Optionally, you can choose to throw an exception or just log a warning
            // For now, we'll silently return (consistent with typical mediator behavior)
            return;
        }

        // Use reflection to call HandleAsync on each handler; the interface method dispatches to the
        // implementation, including explicit interface implementations.
        var handleMethod = handlerType.GetMethod(nameof(INotificationHandler<INotification>.HandleAsync))!;
        var tasks = handlers.Select(handler => (Task)handleMethod.InvokeUnwrapped(handler, [notification, cancellationToken])!);

        await Task.WhenAll(tasks);
    }

    /// <inheritdoc />
    public async Task PublishAsync<TNotification>(TNotification notification, CancellationToken cancellationToken = default) where TNotification : INotification
    {
        ArgumentNullException.ThrowIfNull(notification);
        
        var notificationType = typeof(TNotification);
        var handlerType = typeof(INotificationHandler<>).MakeGenericType(notificationType);

        var handlers = serviceFactoryCollection(handlerType)
            .Cast<INotificationHandler<TNotification>>()
            .ToList();

        var tasks = handlers.Select(handler => handler.HandleAsync(notification, cancellationToken));
        
        await Task.WhenAll(tasks);
    }

    /// <summary>
    /// Executes all registered request interceptors for the given request.
    /// This method provides a powerful extension point for request transformation and validation.
    /// </summary>
    private async Task<IRequest<TResponse>> ExecuteRequestInterceptorsAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken)
    {
        // Interceptors are registered against the concrete request type (IRequestInterceptor<Ping, string>),
        // so resolve them from the runtime type rather than from IRequest<TResponse>.
        var requestType = request.GetType();
        var responseType = typeof(TResponse);

        // Get typed interceptors first - these are the most specific and run first
        var typedInterceptorType = typeof(IRequestInterceptor<,>).MakeGenericType(requestType, responseType);
        var typedInterceptors = serviceFactoryCollection(typedInterceptorType);
        var interceptMethod = typedInterceptorType.GetMethod(nameof(IRequestInterceptor<IRequest<TResponse>, TResponse>.InterceptRequestAsync))!;

        var currentRequest = request;

        // Execute typed interceptors in registration order
        foreach (var interceptor in typedInterceptors)
        {
            // The method returns Task<TConcreteRequest>, which is not assignable to Task<IRequest<TResponse>>,
            // so the result is read through the task's runtime Result property.
            var task = (Task)interceptMethod.InvokeUnwrapped(interceptor, [currentRequest, cancellationToken])!;
            await task;
            currentRequest = (IRequest<TResponse>)task.GetType().GetProperty(nameof(Task<object>.Result))!.GetValue(task)!;
        }

        // Get global interceptors and execute them after typed interceptors
        var globalInterceptors = serviceFactoryCollection(typeof(IGlobalRequestInterceptor))
            .Cast<IGlobalRequestInterceptor>()
            .Where(gi => gi.ShouldIntercept(requestType));

        object currentRequestObj = currentRequest;
        foreach (var globalInterceptor in globalInterceptors)
        {
            currentRequestObj = await globalInterceptor.InterceptRequestAsync(currentRequestObj, cancellationToken);
        }

        // The global interceptors work with objects, so we need to cast back
        return (IRequest<TResponse>)currentRequestObj;
    }

    /// <summary>
    /// Executes the main processing pipeline including all registered behaviors.
    /// This is where the core mediator pattern happens, with cross-cutting concerns applied.
    /// </summary>
    private async Task<TResponse> ExecutePipelineAsync<TResponse>(
        IRequest<TResponse> request, 
        object handler, 
        Type handlerType, 
        CancellationToken cancellationToken)
    {
        var requestType = request.GetType();
        var responseType = typeof(TResponse);
        
        // Get pipeline behaviors - these provide cross-cutting concerns
        var behaviorType = typeof(IPipelineBehavior<,>).MakeGenericType(requestType, responseType);
        var behaviorObjects = serviceFactoryCollection(behaviorType).ToList();

        // Build the pipeline starting with the actual handler at the core
        var handleMethod = handlerType.GetMethod(nameof(IRequestHandler<IRequest<TResponse>, TResponse>.HandleAsync))!;
        RequestHandlerDelegate<TResponse> handlerDelegate = (ct) =>
            (Task<TResponse>)handleMethod.InvokeUnwrapped(handler, [request, ct])!;

        // Resolve HandleAsync from the behavior interface rather than the implementation type, so behaviors
        // that implement IPipelineBehavior explicitly (or overload HandleAsync) still run.
        var behaviorHandleMethod = behaviorType.GetMethod(nameof(IPipelineBehavior<object, TResponse>.HandleAsync))!;

        // Wrap the handler with behaviors in reverse order (last registered behavior wraps first)
        // This creates a nested structure where each behavior can call the next one in the chain
        foreach (var behaviorObj in behaviorObjects.AsEnumerable().Reverse())
        {
            var currentHandler = handlerDelegate;
            handlerDelegate = (ct) =>
                (Task<TResponse>)behaviorHandleMethod.InvokeUnwrapped(behaviorObj, [request, currentHandler, ct])!;
        }

        return await handlerDelegate(cancellationToken);
    }

    /// <summary>
    /// Executes all registered response interceptors for the given response.
    /// This method provides the final opportunity to transform or enrich responses.
    /// </summary>
    private async Task<TResponse> ExecuteResponseInterceptorsAsync<TResponse>(
        IRequest<TResponse> request,
        TResponse response,
        CancellationToken cancellationToken)
    {
        // As with request interceptors, resolve by the concrete request type.
        var requestType = request.GetType();
        var responseType = typeof(TResponse);
        
        // Get typed interceptors first - these are the most specific
        var typedInterceptorType = typeof(IResponseInterceptor<,>).MakeGenericType(requestType, responseType);
        var typedInterceptors = serviceFactoryCollection(typedInterceptorType);
        
        var interceptMethod = typedInterceptorType.GetMethod(nameof(IResponseInterceptor<IRequest<TResponse>, TResponse>.InterceptResponseAsync))!;

        var currentResponse = response;

        // Execute typed interceptors in registration order
        foreach (var interceptor in typedInterceptors)
        {
            currentResponse = await (Task<TResponse>)interceptMethod.InvokeUnwrapped(interceptor, [request, currentResponse, cancellationToken])!;
        }
        
        // Get global interceptors and execute them after typed interceptors
        var globalInterceptors = serviceFactoryCollection(typeof(IGlobalResponseInterceptor))
            .Cast<IGlobalResponseInterceptor>()
            .Where(gi => gi.ShouldIntercept(requestType, responseType));
        
        object? currentResponseObj = currentResponse;
        foreach (var globalInterceptor in globalInterceptors)
        {
            currentResponseObj = await globalInterceptor.InterceptResponseAsync(request, currentResponseObj, cancellationToken);
        }
        
        // Cast back from object - in production code, you'd want more robust type checking
        return (TResponse)currentResponseObj!;
    }

    /// <summary>
    /// Executes the streaming processing pipeline including all registered streaming behaviors.
    /// This is the heart of streaming operations - where cross-cutting concerns like logging,
    /// retry logic, and circuit breaking are applied to continuous data flows.
    /// 
    /// The key insight here is that streaming behaviors work fundamentally differently
    /// from regular behaviors because they operate on IAsyncEnumerable rather than single values.
    /// Each behavior in the chain can transform, filter, or enrich the stream of data
    /// as it flows through the pipeline.
    /// </summary>
    private async IAsyncEnumerable<TResponse> ExecuteStreamingPipelineAsync<TResponse>(
        IStreamRequest<TResponse> request, 
        object handler, 
        Type handlerType, 
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var requestType = request.GetType();
        var responseType = typeof(TResponse);
        
        // Get streaming pipeline behaviors - these are specialized for stream operations
        var behaviorType = typeof(IStreamPipelineBehavior<,>).MakeGenericType(requestType, responseType);
        var behaviorObjects = serviceFactoryCollection(behaviorType).ToList();

        // Build the streaming pipeline starting with the actual handler at the core
        // This creates a nested structure where each behavior wraps the next one in the chain
        var handleMethod = handlerType.GetMethod(nameof(IStreamRequestHandler<IStreamRequest<TResponse>, TResponse>.HandleAsync))!;
        StreamRequestHandlerDelegate<TResponse> handlerDelegate = (ct) =>
            (IAsyncEnumerable<TResponse>)handleMethod.InvokeUnwrapped(handler, [request, ct])!;

        // Resolve HandleAsync from the behavior interface so explicit interface implementations still run.
        var behaviorHandleMethod = behaviorType.GetMethod(nameof(IStreamPipelineBehavior<IStreamRequest<TResponse>, TResponse>.HandleAsync))!;

        // Wrap the handler with streaming behaviors in reverse order
        // This creates a chain where the outer behavior executes first and can control the inner behaviors
        // For streaming, this means outer behaviors see the complete stream and can apply transformations
        foreach (var behaviorObj in behaviorObjects.AsEnumerable().Reverse())
        {
            var currentHandler = handlerDelegate;
            handlerDelegate = (ct) =>
                (IAsyncEnumerable<TResponse>)behaviorHandleMethod.InvokeUnwrapped(behaviorObj, [request, currentHandler, ct])!;
        }

        // Execute the complete pipeline and yield each item as it becomes available
        // This is where the streaming magic happens - data flows through all behaviors
        // and reaches the caller immediately, without buffering the entire result set
        await foreach (var item in handlerDelegate(cancellationToken))
        {
            yield return item;
        }
    }
}
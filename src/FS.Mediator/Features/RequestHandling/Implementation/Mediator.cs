using System.Runtime.CompilerServices;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.NotificationHandling.Publishers;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Implementation.Dispatch;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Telemetry;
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
/// <para>
/// Dispatch is strongly typed: the first time a request, stream request or notification type is seen, a pipeline
/// closed over that type is created and cached for the lifetime of the process; later calls only look it up.
/// </para>
/// </summary>
public class Mediator : IMediator
{
    private readonly ServiceFactory _serviceFactory;
    private readonly ServiceFactoryCollection _serviceFactoryCollection;
    private readonly INotificationPublisher _notificationPublisher;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Creates a mediator that publishes notifications with the default <see cref="ParallelNotificationPublisher"/>.
    /// </summary>
    /// <param name="serviceFactory">Resolves a single service; returns null when it is not registered.</param>
    /// <param name="serviceFactoryCollection">Resolves every registration of a service.</param>
    public Mediator(ServiceFactory serviceFactory, ServiceFactoryCollection serviceFactoryCollection)
        : this(serviceFactory, serviceFactoryCollection, null)
    {
    }

    /// <summary>
    /// Creates a mediator that publishes notifications with <paramref name="notificationPublisher"/>.
    /// </summary>
    /// <param name="serviceFactory">Resolves a single service; returns null when it is not registered.</param>
    /// <param name="serviceFactoryCollection">Resolves every registration of a service.</param>
    /// <param name="notificationPublisher">Runs notification handlers; null selects <see cref="ParallelNotificationPublisher"/>.</param>
    public Mediator(ServiceFactory serviceFactory, ServiceFactoryCollection serviceFactoryCollection,
        INotificationPublisher? notificationPublisher)
        : this(serviceFactory, serviceFactoryCollection, notificationPublisher, null)
    {
    }

    /// <summary>
    /// Creates a mediator that publishes notifications with <paramref name="notificationPublisher"/> and measures the
    /// durations it reports through <see cref="MediatorTelemetry"/> with <paramref name="timeProvider"/>.
    /// </summary>
    /// <param name="serviceFactory">Resolves a single service; returns null when it is not registered.</param>
    /// <param name="serviceFactoryCollection">Resolves every registration of a service.</param>
    /// <param name="notificationPublisher">Runs notification handlers; null selects <see cref="ParallelNotificationPublisher"/>.</param>
    /// <param name="timeProvider">Clock for telemetry durations; null (or not registered) selects <see cref="TimeProvider.System"/>.</param>
    public Mediator(ServiceFactory serviceFactory, ServiceFactoryCollection serviceFactoryCollection,
        INotificationPublisher? notificationPublisher, TimeProvider? timeProvider = null)
    {
        _serviceFactory = serviceFactory;
        _serviceFactoryCollection = serviceFactoryCollection;
        _notificationPublisher = notificationPublisher ?? ParallelNotificationPublisher.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        if (request is null)
            return Task.FromException<TResponse>(new ArgumentNullException(nameof(request)));

        return RequestDispatcher<TResponse>.For(request.GetType())
            .SendAsync(request, _serviceFactory, _serviceFactoryCollection, _timeProvider, cancellationToken);
    }

    /// <inheritdoc />
    public Task SendAsync(IRequest<Unit> request, CancellationToken cancellationToken = default)
        => SendAsync<Unit>(request, cancellationToken);

    /// <inheritdoc />
    public Task SendAsync<TRequest>(TRequest request, CancellationToken cancellationToken = default)
        where TRequest : IRequest
        => SendAsync<Unit>(request, cancellationToken);

    /// <inheritdoc />
    public async IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var stream = StreamDispatcher<TResponse>.For(request.GetType())
            .CreateStream(request, _serviceFactory, _serviceFactoryCollection, _timeProvider, cancellationToken);

        await foreach (var item in stream)
        {
            yield return item;
        }
    }

    /// <inheritdoc />
    public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Routes through the typed pipeline, so handlers are resolved as IStreamRequestHandler<TRequest, TResponse>
        // and streaming behaviors apply exactly as they do for CreateStream<TResponse>.
        return BoxedStreamDispatcher.For(request.GetType()).CreateStream(this, request, cancellationToken);
    }

    /// <inheritdoc />
    public async Task PublishAsync(object notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        await NotificationDispatcher.For(notification.GetType()).PublishAsync(this, notification, cancellationToken);
    }

    /// <inheritdoc />
    public async Task PublishAsync<TNotification>(TNotification notification, CancellationToken cancellationToken = default) where TNotification : INotification
    {
        ArgumentNullException.ThrowIfNull(notification);

        // Handlers are registered for concrete notification types. When the static type is an interface or abstract
        // class (e.g. a variable typed INotification), publishing by that type would find no handler at all, so use
        // the runtime type, as PublishAsync(object) does.
        if (typeof(TNotification).IsInterface || typeof(TNotification).IsAbstract)
        {
            await NotificationDispatcher.For(notification.GetType()).PublishAsync(this, notification, cancellationToken);
            return;
        }

        await PublishCoreAsync(notification, cancellationToken);
    }

    /// <summary>
    /// Resolves the handlers registered for <typeparamref name="TNotification"/> and hands them to the publisher.
    /// Notifications without handlers complete without calling the publisher.
    /// </summary>
    internal Task PublishCoreAsync<TNotification>(TNotification notification, CancellationToken cancellationToken)
        where TNotification : INotification
    {
        var handlers = ServiceResolver.GetAll<INotificationHandler<TNotification>>(_serviceFactory, _serviceFactoryCollection);
        if (MediatorInstrumentation.IsPublishInstrumented)
            return PublishInstrumentedAsync(handlers, notification, cancellationToken);

        return handlers.Length == 0
            ? Task.CompletedTask
            : _notificationPublisher.PublishAsync(handlers, notification, cancellationToken);
    }

    private async Task PublishInstrumentedAsync<TNotification>(INotificationHandler<TNotification>[] handlers,
        TNotification notification, CancellationToken cancellationToken)
        where TNotification : INotification
    {
        var activity = MediatorInstrumentation.StartActivity(TelemetryNames<TNotification>.PublishSpan, MediatorInstrumentation.Publish,
            MediatorInstrumentation.NotificationTypeTag, TelemetryNames<TNotification>.TypeName);
        if (activity is { IsAllDataRequested: true })
            activity.SetTag(MediatorInstrumentation.HandlerCountTag, handlers.Length);
        var startTimestamp = _timeProvider.GetTimestamp();

        var outcome = MediatorInstrumentation.Error;
        Exception? failure = null;
        try
        {
            if (handlers.Length > 0)
                await _notificationPublisher.PublishAsync(handlers, notification, cancellationToken);
            outcome = MediatorInstrumentation.Success;
        }
        catch (Exception ex)
        {
            failure = ex;
            outcome = MediatorInstrumentation.Classify(ex, cancellationToken);
            throw;
        }
        finally
        {
            MediatorInstrumentation.Complete(activity, MediatorInstrumentation.NotificationDuration, _timeProvider, startTimestamp,
                MediatorInstrumentation.NotificationTypeTag, TelemetryNames<TNotification>.TypeName, outcome, failure);
        }
    }
}

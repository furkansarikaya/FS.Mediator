namespace FS.Mediator.Features.NotificationHandling.Core;

/// <summary>
/// Decides how the handlers of a published notification are run: concurrently, one after another, what happens
/// when one fails. The mediator resolves the handlers and passes them in; the publisher only invokes them.
/// <para>
/// Built-in publishers live in <c>FS.Mediator.Features.NotificationHandling.Publishers</c>:
/// <c>ParallelNotificationPublisher</c> (the default), <c>SequentialNotificationPublisher</c> and
/// <c>SequentialContinueOnExceptionNotificationPublisher</c>. Select one with
/// <c>services.AddNotificationPublisher(NotificationPublishStrategy)</c>, or register your own implementation with
/// <c>services.AddNotificationPublisher&lt;TPublisher&gt;()</c>; it is resolved from the container, so it can take
/// dependencies.
/// </para>
/// </summary>
public interface INotificationPublisher
{
    /// <summary>
    /// Runs <paramref name="handlers"/> for <paramref name="notification"/>.
    /// </summary>
    /// <typeparam name="TNotification">The notification type the handlers were resolved for.</typeparam>
    /// <param name="handlers">The registered handlers, in registration order. Never empty: the mediator does not call
    /// the publisher when a notification has no handlers.</param>
    /// <param name="notification">The notification being published.</param>
    /// <param name="cancellationToken">The token passed to <c>PublishAsync</c>; pass it on to the handlers.</param>
    /// <returns>A task that completes when publishing is done, faulted if it failed.</returns>
    Task PublishAsync<TNotification>(
        IReadOnlyList<INotificationHandler<TNotification>> handlers,
        TNotification notification,
        CancellationToken cancellationToken)
        where TNotification : INotification;
}

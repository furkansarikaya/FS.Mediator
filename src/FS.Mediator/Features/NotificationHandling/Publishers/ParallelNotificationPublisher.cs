using FS.Mediator.Features.NotificationHandling.Core;

namespace FS.Mediator.Features.NotificationHandling.Publishers;

/// <summary>
/// The default <see cref="INotificationPublisher"/>: starts every handler in registration order, then waits for all
/// of them with <see cref="Task.WhenAll(Task[])"/>.
/// <para>
/// Exceptions: a handler that fails asynchronously (a faulted task) does not stop the others; once all have finished,
/// awaiting the publish rethrows the first failure in registration order. A handler that throws synchronously, before
/// returning its task, stops the publish at that point: handlers registered after it are not started, and handlers
/// already started are not awaited.
/// </para>
/// </summary>
public sealed class ParallelNotificationPublisher : INotificationPublisher
{
    internal static readonly ParallelNotificationPublisher Instance = new();

    /// <inheritdoc />
    public Task PublishAsync<TNotification>(
        IReadOnlyList<INotificationHandler<TNotification>> handlers,
        TNotification notification,
        CancellationToken cancellationToken)
        where TNotification : INotification
    {
        ArgumentNullException.ThrowIfNull(handlers);

        var tasks = new Task[handlers.Count];
        for (var i = 0; i < tasks.Length; i++)
        {
            tasks[i] = handlers[i].HandleAsync(notification, cancellationToken);
        }

        return Task.WhenAll(tasks);
    }
}

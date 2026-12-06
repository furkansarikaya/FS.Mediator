using FS.Mediator.Features.NotificationHandling.Core;

namespace FS.Mediator.Features.NotificationHandling.Publishers;

/// <summary>
/// The default <see cref="INotificationPublisher"/>: starts every handler in registration order, then waits for all
/// of them with <see cref="Task.WhenAll(Task[])"/>.
/// <para>
/// Exceptions: a failing handler never stops the others, whether it fails asynchronously (a faulted task) or throws
/// synchronously before returning its task; a synchronous throw is turned into a faulted task, so the handlers
/// registered after it are still started. Once every handler has finished, awaiting the publish rethrows the first
/// failure in registration order; the returned task's <see cref="Task.Exception"/> holds all of them.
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
            // A handler that throws synchronously is treated like one that fails asynchronously: the remaining
            // handlers still start and Task.WhenAll observes every failure (otherwise the tasks already started were
            // left unobserved and the later handlers never ran).
            try
            {
                tasks[i] = handlers[i].HandleAsync(notification, cancellationToken);
            }
            catch (Exception ex)
            {
                tasks[i] = Task.FromException(ex);
            }
        }

        return Task.WhenAll(tasks);
    }
}

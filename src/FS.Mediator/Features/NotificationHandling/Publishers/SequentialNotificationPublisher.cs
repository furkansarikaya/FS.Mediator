using FS.Mediator.Features.NotificationHandling.Core;

namespace FS.Mediator.Features.NotificationHandling.Publishers;

/// <summary>
/// An <see cref="INotificationPublisher"/> that awaits each handler in registration order before starting the next.
/// <para>
/// Exceptions: stops at the first handler that fails, synchronously or asynchronously, and rethrows that exception
/// unchanged; later handlers do not run. Use <see cref="SequentialContinueOnExceptionNotificationPublisher"/> to run
/// every handler regardless.
/// </para>
/// </summary>
public sealed class SequentialNotificationPublisher : INotificationPublisher
{
    /// <inheritdoc />
    public async Task PublishAsync<TNotification>(
        IReadOnlyList<INotificationHandler<TNotification>> handlers,
        TNotification notification,
        CancellationToken cancellationToken)
        where TNotification : INotification
    {
        ArgumentNullException.ThrowIfNull(handlers);

        for (var i = 0; i < handlers.Count; i++)
        {
            await handlers[i].HandleAsync(notification, cancellationToken);
        }
    }
}

using FS.Mediator.Features.NotificationHandling.Core;

namespace FS.Mediator.Features.NotificationHandling.Publishers;

/// <summary>
/// An <see cref="INotificationPublisher"/> that awaits each handler in registration order and runs every handler even
/// when some fail.
/// <para>
/// Exceptions: failures (synchronous or asynchronous, including <see cref="OperationCanceledException"/>) are collected;
/// after the last handler, awaiting the publish throws one <see cref="AggregateException"/> whose
/// <see cref="AggregateException.InnerExceptions"/> hold them in registration order, even when only one handler
/// failed. Cancellation does not skip the remaining handlers; each handler observes the token itself.
/// </para>
/// </summary>
public sealed class SequentialContinueOnExceptionNotificationPublisher : INotificationPublisher
{
    /// <inheritdoc />
    public async Task PublishAsync<TNotification>(
        IReadOnlyList<INotificationHandler<TNotification>> handlers,
        TNotification notification,
        CancellationToken cancellationToken)
        where TNotification : INotification
    {
        ArgumentNullException.ThrowIfNull(handlers);

        List<Exception>? failures = null;
        for (var i = 0; i < handlers.Count; i++)
        {
            try
            {
                await handlers[i].HandleAsync(notification, cancellationToken);
            }
            catch (Exception ex)
            {
                (failures ??= []).Add(ex);
            }
        }

        if (failures is not null)
            throw new AggregateException(failures);
    }
}

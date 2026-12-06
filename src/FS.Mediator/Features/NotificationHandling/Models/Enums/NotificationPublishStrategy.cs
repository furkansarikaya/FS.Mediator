namespace FS.Mediator.Features.NotificationHandling.Models.Enums;

/// <summary>
/// Built-in strategies for running the handlers of a published notification.
/// </summary>
public enum NotificationPublishStrategy
{
    /// <summary>
    /// Starts every handler, then waits for all of them (<c>ParallelNotificationPublisher</c>, the default).
    /// </summary>
    Parallel,

    /// <summary>
    /// Awaits each handler in registration order and stops at the first exception, which is rethrown as is
    /// (<c>SequentialNotificationPublisher</c>).
    /// </summary>
    Sequential,

    /// <summary>
    /// Awaits each handler in registration order, runs all of them even when some fail, then throws an
    /// <see cref="AggregateException"/> with every failure (<c>SequentialContinueOnExceptionNotificationPublisher</c>).
    /// </summary>
    SequentialContinueOnException
}

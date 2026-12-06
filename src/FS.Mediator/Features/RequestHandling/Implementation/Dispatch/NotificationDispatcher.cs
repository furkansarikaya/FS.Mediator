using System.Runtime.CompilerServices;
using FS.Mediator.Features.NotificationHandling.Core;

namespace FS.Mediator.Features.RequestHandling.Implementation.Dispatch;

/// <summary>
/// Backs <see cref="Mediator.PublishAsync(object, CancellationToken)"/>: closes the typed publish path over the
/// notification's runtime type once per type, so publishing an untyped notification never reflects afterwards.
/// </summary>
internal abstract class NotificationDispatcher
{
    // Weak keys: a type from a collectible AssemblyLoadContext must not be kept loaded by this process-wide cache (its
    // entry, which references the type, goes away with it).
    private static readonly ConditionalWeakTable<Type, NotificationDispatcher> Cache = new();

    public abstract Task PublishAsync(Mediator mediator, object notification, CancellationToken cancellationToken);

    /// <exception cref="ArgumentException">The type does not implement <see cref="INotification"/>.</exception>
    public static NotificationDispatcher For(Type notificationType)
        => Cache.TryGetValue(notificationType, out var dispatcher)
            ? dispatcher
            : Cache.GetOrAdd(notificationType, (NotificationDispatcher)Activator.CreateInstance(
                typeof(NotificationDispatcher<>).MakeGenericType(notificationType))!);
}

internal sealed class NotificationDispatcher<TNotification> : NotificationDispatcher
    where TNotification : INotification
{
    public override Task PublishAsync(Mediator mediator, object notification, CancellationToken cancellationToken)
        => mediator.PublishCoreAsync((TNotification)notification, cancellationToken);
}

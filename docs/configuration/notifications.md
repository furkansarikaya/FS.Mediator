# Notifications

A notification is published to every registered handler of its type.

```csharp
using FS.Mediator.Features.NotificationHandling.Core;

public record UserDeactivated(int Id) : INotification;

public class SendGoodbyeEmail : INotificationHandler<UserDeactivated>
{
    public Task HandleAsync(UserDeactivated notification, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

await mediator.PublishAsync(new UserDeactivated(42), ct);
```

- Handlers are found by the `AddFSMediator` assembly scan and registered as scoped services.
- Publishing a notification that has no handlers does nothing.
- `PublishAsync<TNotification>` invokes the handlers registered for `TNotification`, the compile-time type of the
  argument. When that type is an interface or an abstract class (a variable typed `INotification`, for example), and
  for `PublishAsync(object)`, the runtime type of the notification is used instead.
- Handlers are matched on the exact notification type: a handler for a base notification is not invoked when a
  derived notification is published.
- `PublishAsync(object)` throws `ArgumentException` when the object does not implement `INotification`.
- Pipeline behaviors and interceptors do not apply to notifications.

## Publish strategies

How the handlers run is decided by an `INotificationPublisher`. Three are built in:

```csharp
using FS.Mediator.Features.NotificationHandling.Models.Enums;

services.AddNotificationPublisher(NotificationPublishStrategy.Sequential);
```

| `NotificationPublishStrategy` | Execution | When a handler fails |
|---|---|---|
| `Parallel` (default) | All handlers are started in registration order, then awaited together (`Task.WhenAll`) | The other handlers still run. Awaiting `PublishAsync` rethrows the first failure in registration order. A handler that throws synchronously is treated the same way. |
| `Sequential` | One handler at a time, in registration order | Stops at the first failure and rethrows it unchanged. Later handlers do not run. |
| `SequentialContinueOnException` | One handler at a time, in registration order | Every handler runs. Afterwards an `AggregateException` with all failures (in registration order) is thrown, even when only one handler failed. |

"Parallel" means the handlers' asynchronous work overlaps; the publisher does not move handlers to other threads. A
handler that does synchronous work before its first `await` delays the start of the next one.

`AddNotificationPublisher` can be called before or after `AddFSMediator`; the last call wins.

## Custom publisher

Implement `INotificationPublisher`. The mediator resolves the handlers and passes them in registration order; the
list is never empty.

```csharp
public class ReverseOrderPublisher : INotificationPublisher
{
    public async Task PublishAsync<TNotification>(IReadOnlyList<INotificationHandler<TNotification>> handlers,
        TNotification notification, CancellationToken cancellationToken) where TNotification : INotification
    {
        for (var i = handlers.Count - 1; i >= 0; i--)
            await handlers[i].HandleAsync(notification, cancellationToken);
    }
}

services.AddNotificationPublisher<ReverseOrderPublisher>();   // singleton by default
```

The publisher is resolved from the container, so it can take dependencies. The lifetime parameter defaults to
`ServiceLifetime.Singleton`; a singleton publisher must not depend on scoped services.

## Telemetry

Each publish produces a `publish {NotificationType}` span and a `fs.mediator.notification.duration` measurement when
a listener is attached. See [Tracing and metrics](../monitoring/metrics.md).

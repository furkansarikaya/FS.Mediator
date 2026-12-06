# Timeouts

## Request timeout

```csharp
using FS.Mediator.Features.Timeout.Models.Enums;

services.AddTimeoutBehavior(TimeoutPreset.ExternalApi);                         // 15 s
// or
services.AddTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromSeconds(45));
// or
services.AddTimeoutBehavior();                                                  // 30 s
```

The behavior passes a cancellation token to the rest of the pipeline that is cancelled when the caller's token is
cancelled or `DefaultTimeout` elapses. When the timeout fires, the resulting `OperationCanceledException` is replaced
by `MediatorTimeoutException`:

```csharp
using FS.Mediator.Features.Timeout.Exceptions;

try
{
    await mediator.SendAsync(new GetUser(42), ct);
}
catch (MediatorTimeoutException ex)
{
    Console.WriteLine($"{ex.RequestType.Name} exceeded {ex.ConfiguredTimeout}");
}
```

- `MediatorTimeoutException` derives from `TimeoutException`; `RequestType` and `ConfiguredTimeout` say what timed out.
- Cancellation by the caller is not a timeout: the `OperationCanceledException` propagates unchanged.
- **The timeout is cooperative.** It cancels a token; a handler that ignores its `CancellationToken` keeps running
  and `SendAsync` does not return until it finishes. Pass the token to everything the handler awaits.
- The timeout is the same for every request type. There is no per-request timeout attribute or interface; if some
  requests need a different limit, write a [custom behavior](custom-behaviors.md) constrained to them.

### TimeoutOptions

| Option | Default | Valid values |
|---|---|---|
| `DefaultTimeout` | 30 s | Zero or greater and at most `uint.MaxValue - 1` ms (about 49.7 days), or `Timeout.InfiniteTimeSpan` for no limit. Anything else throws `ArgumentOutOfRangeException` at registration. |

### Presets

| `TimeoutPreset` | `DefaultTimeout` |
|---|---|
| `QuickResponse` | 5 s |
| `Standard` | 30 s |
| `LongRunning` | 2 min |
| `Batch` | 10 min |
| `ExternalApi` | 15 s |

### Placement

- Inside retry (registered after it): each attempt gets the full timeout. `MediatorTimeoutException` is retried by
  the default retry predicate and by the `HttpApi` and `Database` retry presets.
- Outside retry (registered before it): one limit for all attempts and their delays.

## Streaming timeout

```csharp
services.AddStreamingTimeoutBehavior(TimeoutPreset.LongRunning);                       // 2 min
// or
services.AddStreamingTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromMinutes(5));
```

`StreamingTimeoutOptions` derives from `TimeoutOptions`; request and streaming timeouts are configured independently
and the presets carry the same values.

The streaming timeout is a budget for the **upstream** (the handler and the behaviors registered after this one):

- It limits the total time the upstream spends producing all of its items. It is **not** a time-between-items limit:
  a stream that yields one item per second runs into a 2 minute timeout after about 120 items.
- **Time spent waiting for the consumer does not count.** The clock runs only while the behavior is waiting for the
  upstream's next item and is paused while an item waits to be taken. A slow consumer never makes a fast source time
  out. To limit how long a caller may take to consume a stream, cancel the caller's token.
- When the budget is spent, the upstream is cancelled, the items already produced are delivered, and then the
  enumeration throws `MediatorTimeoutException`.
- Caller cancellation and a consumer that stops early (`break`) are not timeouts.

## Telemetry

Every timeout increments the `fs.mediator.timeouts` counter (operation `send` or `stream`). See
[Tracing and metrics](../monitoring/metrics.md).

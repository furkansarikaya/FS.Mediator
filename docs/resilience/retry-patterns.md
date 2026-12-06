# Retry

## Request retry

```csharp
using FS.Mediator.Features.Retry.Models.Enums;

services.AddRetryBehavior(RetryPreset.Database);
// or
services.AddRetryBehavior(o =>
{
    o.MaxRetryAttempts = 3;
    o.InitialDelay = TimeSpan.FromMilliseconds(200);
    o.Strategy = RetryStrategy.ExponentialBackoffWithJitter;
    o.MaxTotalRetryTime = TimeSpan.FromSeconds(10);
    o.ShouldRetryPredicate = ex => ex is HttpRequestException or TimeoutException;
});
```

When the inner pipeline throws, the behavior decides in this order:

1. `ShouldRetryPredicate(exception)` is `false` → rethrow immediately.
2. The time since the first attempt is at least `MaxTotalRetryTime` → rethrow.
3. `MaxRetryAttempts` retries have already been made → rethrow.
4. Otherwise wait for the calculated delay and run the inner pipeline again.

The exception that reaches the caller is always the original one from the last attempt; it is not wrapped. If the
caller's token is cancelled during a delay, the wait ends with `OperationCanceledException`.

### RetryPolicyOptions

| Option | Default | Meaning | Valid values |
|---|---|---|---|
| `MaxRetryAttempts` | 3 | Retries after the first attempt (3 means up to 4 executions) | ≥ 0 (0 disables retrying) |
| `InitialDelay` | 1 s | Base delay | ≥ 0 |
| `Strategy` | `ExponentialBackoff` | How the delay grows | see below |
| `MaxTotalRetryTime` | 30 s | Budget from the start of the first attempt. Checked after a failure; a running attempt is not interrupted (use a [timeout](../configuration/timeout.md) for that). | > 0 |
| `ShouldRetryPredicate` | see below | Which exceptions are retried | not null |

### Delay strategies

With `InitialDelay` = 1 s:

| `RetryStrategy` | Delay before retry 1, 2, 3 |
|---|---|
| `FixedDelay` | 1 s, 1 s, 1 s |
| `ExponentialBackoff` | 1 s, 2 s, 4 s (doubles each time) |
| `ExponentialBackoffWithJitter` | the exponential delay ± up to 25 %, chosen at random |

There is no upper bound on a single delay other than what `MaxTotalRetryTime` and `MaxRetryAttempts` imply.

### Which exceptions are retried

The default `ShouldRetryPredicate` retries:

- `HttpRequestException`, `SocketException`, `TaskCanceledException`, `OperationCanceledException`
- any exception whose type name contains `Timeout` or `Connection` (this includes `TimeoutException` and
  `MediatorTimeoutException`)
- any exception whose message contains "timeout" (case-insensitive)

Everything else (argument, validation and business exceptions, for example) is not retried.

The predicate decides by exception only; it does not know whether the request is safe to repeat. The behavior
applies to every request type, so for commands that are not idempotent, narrow the predicate or apply retry through a
[constrained custom behavior](../configuration/custom-behaviors.md#limiting-a-behavior-to-some-requests).

## Streaming retry

```csharp
services.AddStreamingRetryBehavior(o =>
{
    o.MaxRetryAttempts = 2;
    o.InitialDelay = TimeSpan.FromSeconds(2);
    o.RetryStrategy = RetryStrategy.ExponentialBackoff;
    o.ResumeStrategy = StreamingRetryStrategy.ResumeFromLastPosition;
});
```

A stream can fail after it already delivered items. When the upstream throws a retryable exception, the behavior
runs the upstream **again from its start**. `ResumeStrategy` decides what the consumer sees:

| `StreamingRetryStrategy` | Consumer sees | Use when |
|---|---|---|
| `RestartFromBeginning` (default) | Every item of the new run. **Items delivered before the failure are delivered again.** | The consumer is idempotent or de-duplicates, or the stream's content may differ between runs |
| `ResumeFromLastPosition` | Each position once: the first N items of the new run are dropped, N being the number of items already delivered | The stream produces the same items in the same order on every run |

### The duplicate caveat

With the default `RestartFromBeginning`, a stream that fails after 500 items and succeeds on retry delivers items
1–500 twice. Nothing marks the restart in the item sequence. If your consumer writes to a database or sends
messages, either make it idempotent or use `ResumeFromLastPosition`.

`ResumeFromLastPosition` is positional, not keyed: it counts items, it does not compare them. It needs no support
from the handler, but:

- It is correct only for a deterministic, stably ordered source (for example a query with a fixed `ORDER BY` over
  data that does not change). If the second run returns different or reordered items, some are lost and others are
  delivered twice.
- The handler still re-produces the skipped items on every retry; they are discarded, not avoided. The cost of a
  retry grows with the position of the failure.
- If the new run ends before reaching the position already delivered, a warning is logged and nothing more is
  delivered.

### StreamingRetryOptions

| Option | Default | Meaning | Valid values |
|---|---|---|---|
| `MaxRetryAttempts` | 2 | Retries after the first attempt | ≥ 0 |
| `InitialDelay` | 2 s | Base delay | ≥ 0 |
| `RetryStrategy` | `ExponentialBackoff` | `FixedDelay`, `ExponentialBackoff` or `ExponentialBackoffWithJitter` | |
| `MaxTotalRetryTime` | 5 min | Budget for upstream time plus retry delays | > 0 |
| `ShouldRetryPredicate` | as for requests, plus type names containing "deadlock" (any case) | Which exceptions are retried | not null |
| `ResumeStrategy` | `RestartFromBeginning` | See above | |

Differences from request retry:

- The option is called `RetryStrategy` (not `Strategy`).
- Exponential delays start one step later: with `InitialDelay` = 2 s the first retry waits 4 s, the second 8 s.
  `FixedDelay` waits `InitialDelay` every time.
- **Time spent waiting for the consumer is not charged to `MaxTotalRetryTime`.** The budget covers the time the
  upstream takes and the retry delays, so a slow consumer does not use up the retry budget.
- Failure surfaces differently:

| Outcome | What the consumer gets |
|---|---|
| Non-retryable exception | the original exception |
| Retries exhausted | `StreamingOperationException` ("Stream failed after N attempts"), original as `InnerException` |
| Budget exceeded | `StreamingOperationException` ("Stream exceeded maximum retry time …"), last failure as `InnerException` |
| Caller cancels, or the consumer stops early | no retry; the upstream is stopped |

`StreamingOperationException.StreamPosition` holds the upstream position of the last item that was delivered, and
`SuccessfulItemCount` the number of items passed to the consumer over all attempts (items received again after a
`RestartFromBeginning` retry count again).

### Combining with the streaming circuit breaker

The streaming circuit breaker reports upstream failures as `StreamingOperationException` (the original exception
is its `InnerException`). The default retry predicate does not match that type, so the order matters:

```csharp
services
    .AddStreamingCircuitBreakerBehavior()   // outside: records one result per stream, after retries
    .AddStreamingRetryBehavior();           // inside: sees the handler's original exceptions
```

With retry registered *before* (outside) the circuit breaker, retry only sees the wrapper and, with the default
predicate, does not retry. If you need that order, test `ex.InnerException` in `ShouldRetryPredicate`.
`AddStreamingResiliencePackage` and `AddStreamingPlatinumPackage` use the order shown above.

In this order the circuit breaker's `ShouldCountAsFailure` receives the retry's `StreamingOperationException` when
the retries run out (the handler's exception is its `InnerException`), and the original exception when it was not
retryable.

## Telemetry

Every retry (not the first attempt) increments `fs.mediator.retry.attempts` with the request type and the operation
(`send` or `stream`). See [Tracing and metrics](../monitoring/metrics.md).

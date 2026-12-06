# Circuit breaker

A circuit breaker stops calling a dependency that keeps failing, so callers fail fast instead of queueing up behind
timeouts, and the dependency gets room to recover.

```mermaid
stateDiagram-v2
    [*] --> Closed
    Closed --> Open: failure rate reached the threshold
    Open --> HalfOpen: DurationOfBreak elapsed, next call is a trial
    HalfOpen --> Closed: trial calls succeeded
    HalfOpen --> Open: a trial call failed
```

## Request circuit breaker

```csharp
using FS.Mediator.Features.CircuitBreaker.Models.Enums;

services.AddCircuitBreakerBehavior(CircuitBreakerPreset.ExternalApi);
// or
services.AddCircuitBreakerBehavior(o =>
{
    o.FailureThresholdPercentage = 50;
    o.MinimumThroughput = 5;
    o.SamplingDuration = TimeSpan.FromSeconds(60);
    o.DurationOfBreak = TimeSpan.FromSeconds(30);
    o.TrialRequestCount = 3;
    o.ShouldCountAsFailure = ex => ex is not ValidationException;
});
```

### How it decides

- **Closed.** Every call runs. Each result is recorded with its time; results older than `SamplingDuration` are
  forgotten. After each recorded result, the circuit opens when the window holds at least `MinimumThroughput`
  results and the share of failures is at least `FailureThresholdPercentage`.
- **Open.** Calls are rejected immediately with `CircuitBreakerOpenException`; the handler does not run.
- **Half-open.** Once `DurationOfBreak` has elapsed, the next call is let through as a trial (the transition happens
  on that call, not on a timer). At most `TrialRequestCount` trial calls are admitted; further calls are rejected
  until the trials have decided.
  A failed trial reopens the circuit. A successful trial closes it once `TrialRequestCount` trials have been admitted,
  and the recorded history is cleared.

An exception for which `ShouldCountAsFailure` returns `false` is not recorded at all, neither as a failure nor as a
success, and still propagates to the caller. In the half-open state it frees its trial slot.

```csharp
using FS.Mediator.Features.CircuitBreaker.Exceptions;

try
{
    await mediator.SendAsync(new GetUser(42), ct);
}
catch (CircuitBreakerOpenException ex)
{
    // ex.RequestType: the request type whose circuit is open
}
```

### CircuitBreakerOptions

| Option | Default | Meaning | Valid values |
|---|---|---|---|
| `FailureThresholdPercentage` | 50 | Failure share (percent) that opens the circuit | > 0 and ≤ 100 |
| `MinimumThroughput` | 5 | Results needed in the window before the circuit may open | ≥ 0 |
| `SamplingDuration` | 60 s | Length of the rolling window | > 0 |
| `DurationOfBreak` | 30 s | How long the circuit stays open before a trial | ≥ 0 |
| `TrialRequestCount` | 3 | Trial calls in the half-open state | ≥ 1 |
| `ShouldCountAsFailure` | every exception | Which exceptions count | not null |

By default every exception counts, including `ValidationException` and an `OperationCanceledException` caused by
the caller. Either exclude them in `ShouldCountAsFailure` or register validation outside the circuit breaker.

## Scope of a circuit

**One circuit per request type, shared by the whole process.** State is kept in a static table keyed by request
type, not in the container:

- All calls of `GetUser` share one circuit regardless of scope, container or arguments. There is no per-tenant or
  per-host circuit. If one request type talks to several downstreams, they trip together.
- The options in effect for a request type are the ones registered when its circuit was first used in the process.
- State is not shared between processes or instances of your service.
- In tests, state survives from one test to the next; use a distinct request type per circuit breaker scenario.

Memory: the breaker keeps one timestamped entry per call inside `SamplingDuration`. The decision itself is O(1)
per call.

## Streaming circuit breaker

```csharp
services.AddStreamingCircuitBreakerBehavior(o =>
{
    o.FailureThresholdPercentage = 60;
    o.PartialSuccessThreshold = 1000;   // a stream that delivered 1000 items before failing counts as a success
});
```

It protects stream requests the same way, with one result per **stream**, not per item:

- A stream that completes records a success; a stream whose upstream throws records a failure.
- With `PartialSuccessThreshold` > 0, a failed stream that had already produced at least that many items is recorded
  as a success. The exception still reaches the consumer.
- A stream cancelled by its caller, or abandoned by its consumer (`break`), records nothing.
- Request and streaming circuit breakers keep separate state and separate options.

What the consumer sees differs from the request variant:

| Situation | Exception |
|---|---|
| Circuit is open | `StreamingOperationException` with the message "Circuit breaker is open for {RequestType}", thrown on the first `MoveNextAsync`. (`CircuitBreakerOpenException` is used by the request variant only.) |
| Upstream failed | The items produced so far, then `StreamingOperationException` ("Circuit breaker protected stream failed for {RequestType}") with the original exception as `InnerException` and the item count in `StreamPosition` |

Because upstream failures are wrapped, behaviors registered *outside* the streaming circuit breaker (retry,
exception handling) see `StreamingOperationException`, not the original exception. See
[Retry: combining with the streaming circuit breaker](retry-patterns.md#combining-with-the-streaming-circuit-breaker).

### StreamingCircuitBreakerOptions

| Option | Default | Valid values |
|---|---|---|
| `FailureThresholdPercentage` | 60 | > 0 and ≤ 100 |
| `MinimumThroughput` | 3 | ≥ 0 |
| `SamplingDuration` | 5 min | > 0 |
| `DurationOfBreak` | 2 min | ≥ 0 |
| `TrialRequestCount` | 2 | ≥ 1 |
| `PartialSuccessThreshold` | 0 (disabled) | ≥ 0 |
| `ShouldCountAsFailure` | every exception | not null |

## Observability

- Metrics: `fs.mediator.circuit_breaker.transitions` (with the state entered) and
  `fs.mediator.circuit_breaker.rejections`; see [Tracing and metrics](../monitoring/metrics.md).
- State: `IMediatorHealthReporter.GetReport()` lists every circuit with its state, counts and `OpenUntil`; see
  [Health reporting](../monitoring/health-checks.md).
- Logs: rejections and state changes are logged at warning level, trial calls at information level.

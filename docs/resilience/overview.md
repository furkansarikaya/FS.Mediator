# Resilience overview

The resilience behaviors are ordinary pipeline behaviors: opt in with one line each, and their order in the pipeline
is the order you register them.

| Problem | Behavior | Request | Stream |
|---|---|---|---|
| A call fails now and then (network blip, deadlock) | [Retry](retry-patterns.md) | `AddRetryBehavior` | `AddStreamingRetryBehavior` |
| A dependency is down and every call waits to fail | [Circuit breaker](circuit-breaker.md) | `AddCircuitBreakerBehavior` | `AddStreamingCircuitBreakerBehavior` |
| A call hangs | [Timeout](../configuration/timeout.md) | `AddTimeoutBehavior` | `AddStreamingTimeoutBehavior` |
| The source produces faster than the consumer reads | [Backpressure](backpressure.md) | — | `AddStreamingBackpressureBehavior` |
| Memory grows during long work | [Resource management](resource-management.md) | `AddResourceManagementBehavior` | `AddStreamingResourceManagementBehavior` |
| A failure should become a fallback result | [Exception handling](../configuration/exception-handling.md) | `AddExceptionHandlingBehavior` | `AddStreamingExceptionHandlingBehavior` |

## A sensible default order

```csharp
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.Timeout.Models.Enums;

services
    .AddFSMediator(typeof(Program).Assembly)
    .AddExceptionHandlingBehavior()                        // fallback responses for whatever escapes
    .AddLoggingBehavior()
    .AddValidationBehavior()
    .AddCircuitBreakerBehavior(CircuitBreakerPreset.Balanced) // records one result per call, after retries
    .AddRetryBehavior(RetryPreset.Conservative)            // each attempt gets its own timeout
    .AddTimeoutBehavior(TimeoutPreset.Standard);
```

Why this order, and what the alternatives mean, is explained in
[Behaviors: ordering](../configuration/behaviors.md#ordering).

## What they throw

| Situation | Request pipeline | Stream pipeline |
|---|---|---|
| Timeout elapsed | `MediatorTimeoutException` | `MediatorTimeoutException`, after the items already produced |
| Circuit is open | `CircuitBreakerOpenException` | `StreamingOperationException` ("Circuit breaker is open for …") |
| Retries exhausted | the last exception, unchanged | `StreamingOperationException` with the last exception as `InnerException` |
| Retry time budget exceeded | the last exception, unchanged | `StreamingOperationException` with the last exception as `InnerException` |
| Non-retryable exception | the exception, unchanged | the exception, unchanged |

## Things to know before production

- **Circuit state is per request type and process-wide.** It is not per container, per tenant or per downstream
  host, and it is not shared between instances of your service.
- **Behaviors apply to every request type.** `AddRetryBehavior` retries all requests that fail with a retryable
  exception, including non-idempotent commands. Narrow the predicate, or put retry in a
  [custom behavior](../configuration/custom-behaviors.md#limiting-a-behavior-to-some-requests) constrained to the
  requests that are safe to repeat.
- **Timeouts are cooperative.** Handlers must honour their `CancellationToken`.
- **All timing is testable.** Every behavior takes its clock from `TimeProvider`; see [Testing](../testing.md).
- Retries, circuit transitions, rejections and timeouts are counted in
  [metrics](../monitoring/metrics.md#metrics), and circuit state is exposed through
  [`IMediatorHealthReporter`](../monitoring/health-checks.md).

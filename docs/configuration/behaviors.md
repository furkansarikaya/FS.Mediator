# Behaviors

A behavior wraps the handler: it runs code before and after it, can short-circuit it, retry it or replace its result.
FS.Mediator ships the behaviors below; none of them is active until you register it. All registration methods are
extension methods on `IServiceCollection` in `FS.Mediator.Extensions` and return the collection for chaining.

## Built-in request behaviors

| Behavior | Register with | What it does | Details |
|---|---|---|---|
| Logging | `AddLoggingBehavior()` | Logs start, success with duration, failure with duration | [Logging](../monitoring/logging.md) |
| Performance | `AddPerformanceBehavior(warningThresholdMs: 500)` | Warns when a successful request took longer than the threshold | [Logging](../monitoring/logging.md#performance-behavior) |
| Validation | `AddValidationBehavior()` | Runs every `IValidator<TRequest>`, throws `ValidationException` on errors | [Validation](validation.md) |
| Exception handling | `AddExceptionHandlingBehavior(...)` | Routes exceptions to `IExceptionHandler<,,>`, which may supply a response | [Exception handling](exception-handling.md) |
| Pre-processors | `AddRequestPreProcessorBehavior()` | Runs every `IRequestPreProcessor<TRequest>` before the handler | [Processors](processors.md) |
| Post-processors | `AddRequestPostProcessorBehavior()` | Runs every `IRequestPostProcessor<TRequest, TResponse>` after the handler | [Processors](processors.md) |
| Timeout | `AddTimeoutBehavior(...)` | Cancels the inner pipeline after `DefaultTimeout`, throws `MediatorTimeoutException` | [Timeouts](timeout.md) |
| Retry | `AddRetryBehavior(...)` | Re-runs the inner pipeline on transient failures | [Retry](../resilience/retry-patterns.md) |
| Circuit breaker | `AddCircuitBreakerBehavior(...)` | Rejects calls while a dependency keeps failing | [Circuit breaker](../resilience/circuit-breaker.md) |
| Resource management | `AddResourceManagementBehavior(...)` | Checks memory before and after the handler, runs cleanup under pressure | [Resource management](../resilience/resource-management.md) |

## Built-in streaming behaviors

| Behavior | Register with | Details |
|---|---|---|
| Logging | `AddStreamingLoggingBehavior(...)` | [Streaming behaviors](../streaming/behaviors.md#logging) |
| Performance | `AddStreamingPerformanceBehavior(...)` | [Streaming behaviors](../streaming/behaviors.md#performance) |
| Validation | `AddStreamingValidationBehavior()` | [Validation](validation.md#streaming) |
| Exception handling | `AddStreamingExceptionHandlingBehavior(...)` | [Exception handling](exception-handling.md#streaming) |
| Timeout | `AddStreamingTimeoutBehavior(...)` | [Timeouts](timeout.md#streaming-timeout) |
| Retry | `AddStreamingRetryBehavior(...)` | [Retry](../resilience/retry-patterns.md#streaming-retry) |
| Circuit breaker | `AddStreamingCircuitBreakerBehavior(...)` | [Circuit breaker](../resilience/circuit-breaker.md#streaming-circuit-breaker) |
| Backpressure | `AddStreamingBackpressureBehavior(...)` | [Backpressure](../resilience/backpressure.md) |
| Resource management | `AddStreamingResourceManagementBehavior(...)` | [Resource management](../resilience/resource-management.md#streaming) |
| Health check | `AddStreamingHealthCheckBehavior(...)` | [Stream health checks](../monitoring/stream-health.md) |

Two bundles register several streaming behaviors at once: `AddStreamingResiliencePackage()` and
`AddStreamingPlatinumPackage(...)`; see [Streaming behaviors](../streaming/behaviors.md#packages).

Request behaviors apply to `SendAsync` only and streaming behaviors to `CreateStream` only. Registering
`AddRetryBehavior` does not retry streams; register `AddStreamingRetryBehavior` for that. Options are separate too:
each variant has its own options object.

## Ordering

Behaviors run in the order they were registered. **The first one registered is the outermost**: it sees the request
first and the result (or exception) last.

```csharp
services
    .AddFSMediator(typeof(Program).Assembly)
    .AddExceptionHandlingBehavior()                           // 1: turns whatever escapes into a recovery response
    .AddLoggingBehavior()                                     // 2: logs the final outcome once
    .AddValidationBehavior()                                  // 3: invalid requests never reach the breaker or retry
    .AddCircuitBreakerBehavior(CircuitBreakerPreset.ExternalApi) // 4: counts a call as failed only after retries ran out
    .AddRetryBehavior(RetryPreset.Conservative)               // 5: retries the timeout + handler
    .AddTimeoutBehavior(TimeoutPreset.ExternalApi);           // 6: innermost, so every attempt gets its own 15 s
```

The order changes the meaning:

- **Retry outside timeout** (as above): every attempt has its own time limit. `MediatorTimeoutException` matches the
  default retry predicate (its type name contains "Timeout"), so a timed-out attempt is retried. The
  `RetryPreset.HttpApi` predicate does **not** match it; add it to `ShouldRetryPredicate` if you combine the two.
- **Timeout outside retry**: one time limit for all attempts together.
- **Circuit breaker outside retry**: one failed call is recorded after the retries are exhausted. With the breaker
  inside retry, every attempt is recorded and the retry keeps hitting an open circuit.
- **Validation outside retry**: `ValidationException` would not be retried by the default predicate anyway, but
  validating first avoids running validators once per attempt.
- **Exception handling outermost**: handlers see the exception that finally escaped, including
  `MediatorTimeoutException` and `CircuitBreakerOpenException`.

## How behaviors are created

Each `AddXxxBehavior` call does two things: it registers the behavior as an open generic transient
(`IPipelineBehavior<,>` or `IStreamPipelineBehavior<,>`) and its options object as a singleton. Consequences:

- **Register each behavior once.** A second `AddRetryBehavior` adds a second retry behavior to the pipeline, and both
  resolve the options of the *last* call.
- Options are validated when you call `AddXxxBehavior`; invalid values throw there, not at the first request. See
  [Options](../api-reference/configuration.md).
- A behavior applies to every request (or stream) type. To limit one to certain requests, write a
  [custom behavior](custom-behaviors.md) with a generic constraint or a type check.

## Next steps

- [Presets](presets.md)
- [Custom behaviors](custom-behaviors.md)
- [Resilience overview](../resilience/overview.md)

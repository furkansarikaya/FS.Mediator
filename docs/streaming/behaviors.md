# Streaming behaviors

Streaming behaviors wrap a stream handler the way request behaviors wrap a request handler. They are separate
implementations with separate options: registering `AddRetryBehavior` does nothing for streams.

Order works the same way as for requests: **the first streaming behavior registered is the outermost**.

```csharp
services
    .AddFSMediator(typeof(Program).Assembly)
    .AddStreamingLoggingBehavior()                 // outermost
    .AddStreamingValidationBehavior()
    .AddStreamingCircuitBreakerBehavior()
    .AddStreamingRetryBehavior()
    .AddStreamingTimeoutBehavior(TimeoutPreset.LongRunning);   // innermost: limits each attempt
```

All built-in streaming behaviors are [pull-driven](overview.md#pull-driven-by-design) (backpressure is the deliberate
exception) and stop their work when the consumer stops enumerating.

## Logging

```csharp
services.AddStreamingLoggingBehavior(o =>
{
    o.LogProgressEveryNItems = 10_000;
    o.LogProgressEveryNSeconds = 60;
});
```

| Event | Level | Content |
|---|---|---|
| Stream started | Information | request name, correlation id |
| Progress | Debug | item count, elapsed time, items/second; every `LogProgressEveryNItems` items or `LogProgressEveryNSeconds` seconds |
| Completed | Information | item count, duration, items/second, time spent waiting for the consumer |
| Abandoned by the consumer | Information | item count |
| Failed | Error | exception, item count, duration |

Durations and rates describe the source: time spent waiting for the consumer is excluded and reported separately in
the completion entry. A failure is rethrown unchanged after it was logged. The correlation id is generated per
stream and appears in every entry of that stream.

| Option | Default | Valid values |
|---|---|---|
| `LogProgressEveryNItems` | 1000 | ≥ 0 (0 disables item-based progress) |
| `LogProgressEveryNSeconds` | 30 | ≥ 0 (0 disables time-based progress) |

## Performance

```csharp
services.AddStreamingPerformanceBehavior(o =>
{
    o.TimeToFirstItemWarningMs = 2000;
    o.MinimumThroughputItemsPerSecond = 100;
    o.ThroughputCheckIntervalSeconds = 15;
    o.TotalDurationWarningMs = 600_000;
});
```

Logs a warning when

- the first item took longer than `TimeToFirstItemWarningMs`;
- at a periodic check (every `ThroughputCheckIntervalSeconds`, when an item arrives) the average rate is below
  `MinimumThroughputItemsPerSecond`;
- the completed stream took longer than `TotalDurationWarningMs`.

A stream that finishes within the limit is logged at debug level. Throughput and total duration leave out the time
spent waiting for the consumer, so the warnings point at the source, not at its caller. The behavior only observes:
it never fails a stream itself. When the source fails, it logs the exception at error level and rethrows it
unchanged.

| Option | Default | Valid values |
|---|---|---|
| `TimeToFirstItemWarningMs` | 5000 | ≥ 0 |
| `MinimumThroughputItemsPerSecond` | 10 | ≥ 0 |
| `ThroughputCheckIntervalSeconds` | 30 | ≥ 0 (0 checks on every item) |
| `TotalDurationWarningMs` | 300,000 (5 min) | ≥ 0 |

Memory is not measured here; use [resource management](../resilience/resource-management.md#streaming) or the
[stream health check](../monitoring/stream-health.md) for that.

## Validation, exception handling, timeout

These mirror their request counterparts and are documented with them:

- `AddStreamingValidationBehavior()` — [Validation: streaming](../configuration/validation.md#streaming)
- `AddStreamingExceptionHandlingBehavior(...)` — [Exception handling: streaming](../configuration/exception-handling.md#streaming)
- `AddStreamingTimeoutBehavior(...)` — [Timeouts: streaming](../configuration/timeout.md#streaming-timeout)

## Retry and circuit breaker

- `AddStreamingRetryBehavior(...)` — [Retry: streaming](../resilience/retry-patterns.md#streaming-retry), including
  the duplicate-items caveat and `ResumeFromLastPosition`
- `AddStreamingCircuitBreakerBehavior(...)` — [Circuit breaker: streaming](../resilience/circuit-breaker.md#streaming-circuit-breaker)

Register the circuit breaker before (outside) retry. The other way round, retry receives the circuit breaker's
`StreamingOperationException` wrapper and, with the default predicate, does not retry
([details](../resilience/retry-patterns.md#combining-with-the-streaming-circuit-breaker)).

## Backpressure, resource management, health checks

- `AddStreamingBackpressureBehavior(...)` — [Backpressure](../resilience/backpressure.md)
- `AddStreamingResourceManagementBehavior(...)` — [Resource management: streaming](../resilience/resource-management.md#streaming)
- `AddStreamingHealthCheckBehavior(...)` — [Stream health checks](../monitoring/stream-health.md)

## Packages

Two methods register a fixed set of streaming behaviors. They are shortcuts, nothing more: the same behaviors with
the same options objects as the individual methods.

### AddStreamingResiliencePackage()

Registers, in this order (outermost first):

| Behavior | Values |
|---|---|
| Logging | progress every 1000 items / 30 s |
| Circuit breaker | 60 %, `MinimumThroughput` 3, `SamplingDuration` 5 min, `DurationOfBreak` 2 min |
| Retry | 2 retries, `InitialDelay` 2 s, `ExponentialBackoff`, `MaxTotalRetryTime` 5 min |
| Performance | first item 5000 ms, minimum 10 items/s, check every 30 s |

### AddStreamingPlatinumPackage(resourcePreset, backpressurePreset)

```csharp
services.AddStreamingPlatinumPackage(
    resourcePreset: ResourceManagementPreset.Balanced,      // default
    backpressurePreset: BackpressurePreset.Balanced);       // default
```

Registers, in this order (outermost first):

| Behavior | Values |
|---|---|
| Resource management | the given `ResourceManagementPreset` |
| Backpressure | the given `BackpressurePreset` |
| Health check | `HealthCheckPreset.DataProcessing` |
| Performance | first item 3000 ms, minimum 50 items/s, check every 20 s |
| Circuit breaker | 50 %, `MinimumThroughput` 3, `SamplingDuration` 3 min, `DurationOfBreak` 1 min |
| Retry | 2 retries, `InitialDelay` 1 s, `ExponentialBackoff`, `MaxTotalRetryTime` 3 min |
| Logging | progress every 2500 items / 45 s |

### Before you use a package

- **Retry sits inside the circuit breaker in both packages**, so it sees the handler's own exceptions and retries
  transient ones with the default predicate. The circuit breaker records one result per stream, after the retries:
  a stream that recovered on a retry counts as a success, one that ran out of retries as a failure. A stream
  rejected by an open circuit is not retried. Before 11.0 the order was the other way round and the packaged retry
  never retried anything.
- A retried stream restarts from the beginning: the consumer receives the items of the failed attempt again
  (`RestartFromBeginning`, see [Retry: streaming](../resilience/retry-patterns.md#streaming-retry)).
- The platinum package includes backpressure, which adds a read-ahead buffer and, depending on the preset, may drop
  or sample items. Check the [preset table](../configuration/presets.md#backpressurepreset) before choosing one.
- Do not combine a package with individual registrations of the same behaviors: each registration adds another
  instance to the pipeline.

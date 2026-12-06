# Upgrading

## Version compatibility

Since 9.0 the major version of FS.Mediator matches the .NET version it targets. Each major version targets exactly
one framework.

| FS.Mediator | Target framework | Maintained on | Highlights |
|---|---|---|---|
| 11.x | `net11.0` | `main` | Cached reflection-free dispatch, void requests, notification publishers, stream operators, OpenTelemetry, health reporting, no package dependencies |
| 10.x | `net10.0` | `release/10.x` | Validation, exception handling, timeouts, pre/post processors |
| 9.x | `net9.0` | — | Mediator, streaming, retry, circuit breaker, backpressure, resource management, stream health checks |

Pick the package version that matches your target framework:

```xml
<PackageReference Include="FS.Mediator" Version="11.*" />   <!-- net11.0 -->
<PackageReference Include="FS.Mediator" Version="10.*" />   <!-- net10.0 -->
```

## Upgrading from 10.x to 11.0

1. **Move the project to .NET 11** (`<TargetFramework>net11.0</TargetFramework>`). FS.Mediator 11.x targets `net11.0`
   only; on .NET 10 stay on 10.x.
2. **Update the package**: `dotnet add package FS.Mediator --version 11.0.0`.
3. **Dependencies.** `Microsoft.Extensions.DependencyInjection.Abstractions` and
   `Microsoft.Extensions.Logging.Abstractions` are part of the .NET 11 shared framework, so FS.Mediator no longer
   brings them in as package dependencies. If your own project references them explicitly, the .NET 11 SDK reports
   NU1510 and you can remove the references.
4. **Build and run your tests.** Most applications compile unchanged. The changes below are the ones that can alter
   behavior.

### Breaking changes

| Change | What to do |
|---|---|
| Options are validated at registration. Invalid values (negative retry counts or delays, a failure threshold outside 0–100, a zero sampling window, a null predicate, …) throw `ArgumentOutOfRangeException` / `ArgumentNullException` from `AddXxxBehavior`. | Fix the value. Rules: [Options reference](../api-reference/configuration.md) |
| Streaming timeout, resource management and exception handling behaviors have their own options types (`StreamingTimeoutOptions`, `StreamingResourceManagementOptions`, `StreamingExceptionHandlingOptions`). Request and streaming variants no longer share one options object. | Configure lambdas compile unchanged. If you registered only one variant and relied on it configuring both, configure both. Code that constructs these behaviors directly must pass the new type. |
| `IRequest` now derives from `IRequest<Unit>`, and `IMediator` gained `SendAsync<TRequest>(TRequest)`. | Hand-written `IMediator` implementations and fakes must add the method. |
| A missing handler throws `HandlerNotFoundException` (previously the container's `InvalidOperationException`). | Update `catch` blocks and tests that expect the old type. |
| Exceptions thrown synchronously by handlers, behaviors and interceptors are no longer wrapped in `TargetInvocationException`. | Remove unwrapping code; retry predicates and exception handlers now see the original exception. |
| A stream cancelled by its caller is no longer counted as a circuit breaker failure. | Nothing. |
| Removed options that never had an effect: `StreamingLoggingOptions.LogDetailedMetrics`, `StreamingPerformanceOptions.CollectMemoryMetrics`, `BackpressureOptions.MeasurementWindowSeconds`, `BackpressureOptions.EnableAdaptiveBackpressure`, `ResourceManagementOptions.EnableDisposableResourceTracking`, `ResourceManagementOptions.MaxTrackedDisposableResources`. | Delete the assignments. Nothing else changes: no behavior read them. |
| Removed `StreamingPipelineContext` and `StreamingResult<T>` (`FS.Mediator.Features.StreamHandling.Models`). The pipeline never created, passed or read them. | Use your own types if you used them as helpers. |
| `IGarbageCollector` has a new member, `RequestLargeObjectHeapCompaction()`. | Custom implementations (test fakes) add it; an empty body is fine in tests. |
| `BackpressureStrategy.Drop` with `PreferNewerItems = true` (default; also the `HighThroughput` and `RealTime` presets) discards the **oldest buffered** item when the buffer is full instead of the incoming one. | Nothing if you want the latest data, which is what the option promised. To keep the 10.x behavior (drop the incoming item), set `PreferNewerItems = false`. |
| `AddStreamingResiliencePackage` / `AddStreamingPlatinumPackage` register the circuit breaker outside retry. In 10.x the packaged retry never retried; now transient failures are retried, and the consumer receives the items of a failed attempt again (`RestartFromBeginning`). | Make sure consumers tolerate the duplicates, or register the behaviors individually with `ResumeFromLastPosition`. |
| `RetryPreset.HttpApi` retries `TimeoutException` (including `MediatorTimeoutException`); `RetryPreset.Database` and the default streaming retry predicate match "deadlock" in any case. | Nothing; more transient failures are retried. |

### Behavior changes from bug fixes

These were defects in 10.x. If your code accidentally depended on the old behavior, it will notice:

- **Interceptors now run.** Typed `IRequestInterceptor<,>` / `IResponseInterceptor<,>` were never invoked in 10.x,
  and global interceptors received the wrong request type. Interceptors present in scanned assemblies start
  executing after the upgrade.
- **Void requests work.** `IRequest` with `IRequestHandler<TRequest>` could not be sent, scanned or invoked before.
- **`CreateStream(object)`** works for any `IStreamRequest<T>` and runs the streaming behaviors.
- **`PublishAsync`** with a variable typed as an interface or abstract class (`INotification`) silently ran no
  handler; it now dispatches by the runtime type. A notification handler that throws synchronously no longer
  prevents the remaining handlers from running.
- **Streaming behaviors are pull-driven.** Retry, timeout, circuit breaker, exception handling, logging, performance,
  resource management and health check behaviors used to buffer the whole upstream in memory when the consumer was
  slower than the source. They now read the source only as fast as it is consumed, and timeouts, retry budgets, stall
  detection and performance figures exclude the time spent waiting for the consumer. A stream that used to time out
  because of a slow consumer no longer does.
- **Streaming retry** fails with `StreamingOperationException` when `MaxTotalRetryTime` is exceeded; it used to end
  the stream silently as if it had completed.
- **Streaming behaviors stop their work when the consumer stops early** (`break`), instead of running on in the
  background.
- **Circuit breakers:** the call that moves a circuit to half-open counts as a trial, and failures excluded by
  `ShouldCountAsFailure` release their trial slot instead of leaving the circuit half-open forever.
- **Stream health checks** honour `HealthCheckBehaviorOptions` thresholds (presets were ignored before), detect
  stalls with a timer, and no longer report low throughput for fast streams.
- **Backpressure:** the buffer level counts only items actually buffered; the `Buffer` strategy no longer delivers
  items it reported as dropped; invalid options throw at registration.
- **`AddFSMediator`** skips open generic classes during scanning (they used to break `BuildServiceProvider`) and can
  be called twice without registering handlers twice.
- `StreamingOperationException.SuccessfulItemCount` is set by the behaviors that throw it; it was always 0.

### New in 11.0

| Feature | Docs |
|---|---|
| Typed dispatch resolved once per request type and cached, no reflection per call | [Performance figures](../monitoring/metrics.md#cost) |
| Void requests: `IRequest` + `IRequestHandler<TRequest>` | [Core concepts](../basic-concepts.md#requests-without-a-response) |
| Notification publish strategies and custom `INotificationPublisher` | [Notifications](../configuration/notifications.md) |
| Stream operators `BatchByCountOrTime`, `SelectParallel`, `RateLimit` | [Stream operators](../streaming/operators.md) |
| OpenTelemetry-compatible tracing and metrics, no package dependency | [Tracing and metrics](../monitoring/metrics.md) |
| `IMediatorHealthReporter` for readiness probes | [Health reporting](../monitoring/health-checks.md) |
| `StreamingRetryStrategy.ResumeFromLastPosition` | [Retry](../resilience/retry-patterns.md#streaming-retry) |
| `TimeProvider` and `IGarbageCollector` seams for deterministic tests | [Testing](../testing.md) |

The full list of fixes is in the package release notes on
[nuget.org](https://www.nuget.org/packages/FS.Mediator).

## Upgrading from 9.x to 10.x

10.x targets `net10.0` and added validation, exception handling, timeout and pre/post processor behaviors. Move the
project to .NET 10 and update the package. There are no detailed migration notes for this step; if something does
not compile, please [open an issue](https://github.com/furkansarikaya/FS.Mediator/issues).

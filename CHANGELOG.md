# Changelog

All notable changes to FS.Mediator are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/); the package major version follows the .NET version it targets.

## [11.0.0] - 2026-12-06

Targets `net11.0` only. Projects on .NET 10 keep using FS.Mediator 10.x. See the
[upgrade guide](docs/migration/upgrading.md).

### Breaking changes

- `IGarbageCollector` gained `RequestLargeObjectHeapCompaction()`; resource management no longer changes `GCSettings` directly, so custom collectors (test fakes) see that request too. Custom implementations must add the method.
- Targets net11.0 only. Projects on .NET 10 should keep using FS.Mediator 10.0.x.
- Microsoft.Extensions.DependencyInjection.Abstractions and Microsoft.Extensions.Logging.Abstractions are no longer package dependencies; they are part of the .NET 11 shared framework.
- Streaming timeout, resource management and exception handling behaviors use their own options types (StreamingTimeoutOptions, StreamingResourceManagementOptions, StreamingExceptionHandlingOptions), derived from the request options. Registering both variants no longer makes the last registration win for both. Configure lambdas compile unchanged; only code that constructs these behaviors directly must pass the new type.
- Behavior options are validated at registration and in behavior constructors; invalid values throw ArgumentOutOfRangeException (ArgumentNullException for null predicates) instead of misbehaving at runtime.
- IRequest now derives from `IRequest<Unit>`; IMediator gained `SendAsync<TRequest>(TRequest)` for void requests.
- A stream cancelled by its caller is no longer counted as a circuit breaker failure.
- Removed options that no behavior ever read: `StreamingLoggingOptions.LogDetailedMetrics`, `StreamingPerformanceOptions.CollectMemoryMetrics`, `BackpressureOptions.MeasurementWindowSeconds` and `BackpressureOptions.EnableAdaptiveBackpressure`, and the obsolete `ResourceManagementOptions.EnableDisposableResourceTracking` and `MaxTrackedDisposableResources`. Delete the assignments; behavior does not change.
- Removed `StreamingPipelineContext` and `StreamingResult<T>` (`StreamHandling.Models`): public types the pipeline never created, passed or read.
- `BackpressureStrategy.Drop` with `PreferNewerItems = true` (the default, and the `HighThroughput` and `RealTime` presets) now discards the oldest buffered item when the buffer is full and keeps the incoming one, as the option always documented; it used to discard the incoming item. Set `PreferNewerItems = false` for the old behavior.
- `AddStreamingResiliencePackage` and `AddStreamingPlatinumPackage` register the streaming circuit breaker outside the streaming retry (it was the other way round), so the packages now actually retry; the circuit breaker records one result per stream after its retries.

### Added

- Reflection-free dispatch: handlers and pipelines are resolved once per type and cached (SendAsync ~1.5 µs / 1.5 KB → ~0.13 µs / 144 B for a trivial request).
- Void requests: IRequest + `IRequestHandler<TRequest>`, sent with `SendAsync<TRequest>`, through the full pipeline.
- Notification publish strategies: INotificationPublisher, AddNotificationPublisher(Parallel | Sequential | SequentialContinueOnException) or a custom publisher.
- OpenTelemetry-compatible tracing and metrics via ActivitySource/Meter "FS.Mediator" (no package dependency).
- IMediatorHealthReporter: circuit breaker health snapshot for readiness probes (AddMediatorHealthReporting).
- Stream operators: BatchByCountOrTime, SelectParallel, RateLimit.
- StreamingRetryStrategy.ResumeFromLastPosition skips items already delivered when a stream is retried.
- Behaviors accept an optional TimeProvider (defaults to TimeProvider.System) for deterministic testing.
- IGarbageCollector / SystemGarbageCollector abstraction used by resource management and health checks.
- The package has no dependencies (Source Link and analyzers come from the SDK).

### Fixed

- Plugin assemblies loaded into a collectible `AssemblyLoadContext` can be unloaded again: dispatch, exception handler and circuit breaker registry caches no longer hold strong references to their types.
- Exceptions thrown synchronously by handlers, behaviors and interceptors are no longer wrapped in TargetInvocationException, so retry, circuit breaker and exception handlers see the original exception.
- CreateStream(object) now works for any `IStreamRequest<T>` (it previously required T to be object) and runs registered streaming pipeline behaviors.
- Typed IRequestInterceptor/IResponseInterceptor were never invoked; global interceptors received `IRequest<T>` instead of the concrete request type.
- Behaviors and handlers that implement their interface explicitly are no longer skipped.
- A missing handler now throws HandlerNotFoundException (was the container's InvalidOperationException).
- AddFSMediator: open generic classes are skipped during scanning (they broke BuildServiceProvider) and calling it twice no longer registers notification handlers, validators, processors and interceptors twice.
- Circuit breakers (request and streaming): the request that moves the circuit to half-open counts as a trial, and ignored failures release their trial slot instead of keeping the circuit half-open forever.
- Streaming retry fails with StreamingOperationException when MaxTotalRetryTime is exceeded (it used to end the stream silently).
- Streaming timeout no longer hangs when the caller's token is already cancelled.
- Backpressure, resource management and health check streams stop their producer when the consumer stops early; the Buffer strategy no longer delivers items it reported as dropped.
- Health checks honour HealthCheckBehaviorOptions thresholds (presets were ignored) and no longer report LowThroughput for fast streams.
- Health checks detect stalls with a timer while the stream is open (previously only when a new item arrived).
- Streaming retry, timeout, performance, exception handling, logging and circuit breaker behaviors stop their background producer when the consumer stops early, and no longer leak the half-open trial slot for an already cancelled token.
- Backpressure: buffer level counts only items actually buffered (items dropped or skipped by sampling no longer keep backpressure active; Block with a LowWaterMark of 0 or 1 no longer waits for its 30 s safety limit). Invalid options (MaxBufferSize < 1, SampleRate < 1, negative or NaN watermarks) throw ArgumentOutOfRangeException at registration. The ItemsSampled metric now counts kept items; skipped items are reported as ItemsSkippedBySampling.
- Circuit breakers re-scanned the whole sampling window under a lock on every call (O(window)); the decision is now O(1).
- Streaming retry, timeout, circuit breaker, exception handling, logging, performance, resource management and health check behaviors buffered the whole upstream in memory when the consumer was slower than the source (unbounded channel). They now hand items over through a one-slot channel: the source is read only as fast as it is consumed. Timeouts, retry budgets, stall detection and performance figures exclude the time spent waiting for the consumer.
- IRequest / `IRequestHandler<TRequest>` existed but could not be sent, scanned or invoked; they now work end to end.
- PublishAsync with an interface- or abstract-typed variable (e.g. INotification) silently ran no handler; it now dispatches by the runtime type, like PublishAsync(object).
- Parallel publishing: a handler that throws synchronously no longer stops the remaining handlers or leaves the started ones unobserved; it is treated like an asynchronous failure.
- The streaming resilience and platinum packages never retried: their retry ran outside the circuit breaker, which reports every failure as StreamingOperationException, and the retry predicate never matched that wrapper.
- `RetryPreset.HttpApi` retries `TimeoutException`, including `MediatorTimeoutException` from the timeout behavior (a timed-out HTTP call is the typical transient failure).
- `RetryPreset.Database` and the default streaming retry predicate match "deadlock" in exception type names case-insensitively (`DeadlockException` was missed by the `Database` preset); the `Database` preset also matches "deadlock" in the message.
- `StreamingOperationException.SuccessfulItemCount` is set by the behaviors that throw it (items passed to the consumer before the failure); it was always 0.
- XML docs corrected: `ParallelNotificationPublisher` (a synchronous throw no longer stops the publish), `ResourceCleanupStrategy` (described actions that were never implemented), `ResourceManagementOptions.ForceFullGarbageCollection`, `MonitoringIntervalSeconds` and `CollectDetailedMemoryStats`, `HealthWarningType.ResourceExhaustion` / `PerformanceDegradation` (not raised by the built-in checks), `BackpressureMetrics` rates (averages since the stream started).

## [10.0.2]

### Added

- Request Validation: `IValidator<T>` interface with severity levels, structured errors, and streaming support
- Centralized Exception Handling: `IExceptionHandler<TRequest, TResponse, TException>` with recovery responses
- Timeout Management: Request/stream timeout enforcement with presets (QuickResponse, Standard, LongRunning, Batch, ExternalApi)
- Pre/Post Processors: IRequestPreProcessor and IRequestPostProcessor hooks for authorization, logging, caching, and enrichment

## [9.0.0]

### Added

- Complete mediator pattern implementation with request/response and notification handling
- Advanced streaming capabilities with IAsyncEnumerable support
- Built-in resilience patterns: Circuit Breaker, Retry, Backpressure handling
- Comprehensive resource management and memory monitoring
- Health checking and diagnostics for streaming operations
- Performance monitoring and optimization behaviors
- Extensive logging and telemetry support
- Pipeline behaviors for cross-cutting concerns
- Request/Response interceptors
- Multiple configuration presets for common scenarios

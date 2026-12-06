# Registration methods

Every method below is an extension method on `IServiceCollection` in the namespace `FS.Mediator.Extensions`
(class `ServiceCollectionExtensions`) and returns the collection, so calls can be chained. This is the complete list.

## Core

| Method | Purpose |
|---|---|
| `AddFSMediator(params Assembly[] assemblies)` | Registers `IMediator` and scans the assemblies (the calling assembly when none is given). [Details](../basic-concepts.md#what-addfsmediator-registers) |
| `AddPipelineBehavior(Type behaviorType)` | Adds an open generic `IPipelineBehavior<,>` implementation (transient) |
| `AddStreamingPipelineBehavior(Type behaviorType)` | Adds an open generic `IStreamPipelineBehavior<,>` implementation (transient) |

## Request behaviors

| Method | Options type | Preset overload |
|---|---|---|
| `AddLoggingBehavior()` | — | — |
| `AddPerformanceBehavior(int warningThresholdMs = 500)` | — | — |
| `AddValidationBehavior()` | — | — |
| `AddExceptionHandlingBehavior(Action<ExceptionHandlingOptions>? configureOptions = null)` | `ExceptionHandlingOptions` | — |
| `AddRequestPreProcessorBehavior()` | — | — |
| `AddRequestPostProcessorBehavior()` | — | — |
| `AddTimeoutBehavior(Action<TimeoutOptions>? configureOptions = null)` | `TimeoutOptions` | `AddTimeoutBehavior(TimeoutPreset preset)` |
| `AddRetryBehavior(Action<RetryPolicyOptions>? configureOptions = null)` | `RetryPolicyOptions` | `AddRetryBehavior(RetryPreset preset)` |
| `AddCircuitBreakerBehavior(Action<CircuitBreakerOptions>? configureOptions = null)` | `CircuitBreakerOptions` | `AddCircuitBreakerBehavior(CircuitBreakerPreset preset)` |
| `AddResourceManagementBehavior(Action<ResourceManagementOptions>? configureOptions = null)` | `ResourceManagementOptions` | `AddResourceManagementBehavior(ResourceManagementPreset preset)` |

## Streaming behaviors

| Method | Options type | Preset overload |
|---|---|---|
| `AddStreamingLoggingBehavior(Action<StreamingLoggingOptions>? configureOptions = null)` | `StreamingLoggingOptions` | — |
| `AddStreamingPerformanceBehavior(Action<StreamingPerformanceOptions>? configureOptions = null)` | `StreamingPerformanceOptions` | — |
| `AddStreamingValidationBehavior()` | — | — |
| `AddStreamingExceptionHandlingBehavior(Action<StreamingExceptionHandlingOptions>? configureOptions = null)` | `StreamingExceptionHandlingOptions` | — |
| `AddStreamingTimeoutBehavior(Action<StreamingTimeoutOptions>? configureOptions = null)` | `StreamingTimeoutOptions` | `AddStreamingTimeoutBehavior(TimeoutPreset preset)` |
| `AddStreamingRetryBehavior(Action<StreamingRetryOptions>? configureOptions = null)` | `StreamingRetryOptions` | — |
| `AddStreamingCircuitBreakerBehavior(Action<StreamingCircuitBreakerOptions>? configureOptions = null)` | `StreamingCircuitBreakerOptions` | — |
| `AddStreamingBackpressureBehavior(Action<BackpressureOptions>? configureOptions = null)` | `BackpressureOptions` | `AddStreamingBackpressureBehavior(BackpressurePreset preset)` |
| `AddStreamingResourceManagementBehavior(Action<StreamingResourceManagementOptions>? configureOptions = null)` | `StreamingResourceManagementOptions` | `AddStreamingResourceManagementBehavior(ResourceManagementPreset preset)` |
| `AddStreamingHealthCheckBehavior(Action<HealthCheckBehaviorOptions>? configureOptions = null)` | `HealthCheckBehaviorOptions` | `AddStreamingHealthCheckBehavior(HealthCheckPreset preset)` |
| `AddStreamingHealthCheckBehavior<THealthReporter>(Action<HealthCheckBehaviorOptions>? configureOptions = null, ServiceLifetime reporterLifetime = ServiceLifetime.Scoped)` | `HealthCheckBehaviorOptions` | — |
| `AddStreamingHealthCheckBehavior(Func<IServiceProvider, IStreamHealthReporter> healthReporterFactory, Action<HealthCheckBehaviorOptions>? configureOptions = null, ServiceLifetime reporterLifetime = ServiceLifetime.Scoped)` | `HealthCheckBehaviorOptions` | — |

## Streaming packages

| Method | Registers |
|---|---|
| `AddStreamingResiliencePackage()` | Streaming logging, circuit breaker, retry, performance (outermost first) |
| `AddStreamingPlatinumPackage(ResourceManagementPreset resourcePreset = Balanced, BackpressurePreset backpressurePreset = Balanced)` | Streaming resource management, backpressure, health check, performance, circuit breaker, retry, logging (outermost first) |

Values and caveats: [Streaming behaviors: packages](../streaming/behaviors.md#packages).

## Interceptors

| Method | Default lifetime |
|---|---|
| `AddRequestInterceptor<TRequest, TResponse, TInterceptor>(ServiceLifetime serviceLifetime = Scoped)` | Scoped |
| `AddRequestInterceptor<TRequest, TResponse, TInterceptor>(Func<IServiceProvider, TInterceptor> factory, ServiceLifetime serviceLifetime = Scoped)` | Scoped |
| `AddResponseInterceptor<TRequest, TResponse, TInterceptor>(ServiceLifetime serviceLifetime = Scoped)` | Scoped |
| `AddResponseInterceptor<TRequest, TResponse, TInterceptor>(Func<IServiceProvider, TInterceptor> factory, ServiceLifetime serviceLifetime = Scoped)` | Scoped |
| `AddGlobalRequestInterceptor<TInterceptor>(ServiceLifetime serviceLifetime = Scoped)` | Scoped |
| `AddGlobalResponseInterceptor<TInterceptor>(ServiceLifetime serviceLifetime = Scoped)` | Scoped |

Interceptors in scanned assemblies are registered by `AddFSMediator`; these methods are for the other cases. See
[Interceptors](../configuration/interceptors.md#registration).

## Notifications

| Method | Purpose |
|---|---|
| `AddNotificationPublisher(NotificationPublishStrategy strategy)` | Selects a built-in publisher: `Parallel`, `Sequential`, `SequentialContinueOnException` |
| `AddNotificationPublisher<TPublisher>(ServiceLifetime serviceLifetime = Singleton)` | Registers a custom `INotificationPublisher` |

Both replace the current publisher; the last call wins.

## Health

| Method | Purpose |
|---|---|
| `AddMediatorHealthReporting(Action<MediatorHealthOptions>? configureOptions = null)` | Sets the status policy of `IMediatorHealthReporter` (which `AddFSMediator` already registers) |

## What does not exist

To save a search: there is no configuration lambda on `AddFSMediator` (`AddFSMediator(cfg => …)`), no
`AddFSMediatorCore`, no per-request attribute configuration, no built-in caching, authorization, rate limiting or
transaction behavior, and no metrics behavior to register (metrics are always on; see
[Tracing and metrics](../monitoring/metrics.md)). Rate limiting exists as a
[stream operator](../streaming/operators.md#ratelimit), not as a behavior.

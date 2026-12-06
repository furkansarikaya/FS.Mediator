# Options reference

Every option of every behavior, with its default and its validation rule. Option classes live in
`FS.Mediator.Features.<Feature>.Models.Options`.

## How options are validated

Options are checked **when you call the `AddXxx` method**, and again in the behavior's constructor (which matters
only if you construct a behavior yourself).

- An invalid number or duration throws `ArgumentOutOfRangeException`. Its `ParamName` is the option's property name
  and the message says what is allowed.
- A required delegate set to `null` (`ShouldRetryPredicate`, `ShouldCountAsFailure`) throws `ArgumentNullException`.
- Nothing is silently corrected or clamped.

```csharp
services.AddRetryBehavior(o => o.MaxRetryAttempts = -1);
// ArgumentOutOfRangeException: Retry MaxRetryAttempts must be zero or greater (0 = no retries).
// (Parameter 'MaxRetryAttempts')
```

Because registration normally runs at startup, a bad value stops the application from starting instead of
misbehaving under load.

The "Valid" column below lists the enforced rule; an empty cell means the value is not validated.

## Request behaviors

### PerformanceBehaviorOptions — `AddPerformanceBehavior(int warningThresholdMs = 500)`

| Option | Type | Default | Valid |
|---|---|---|---|
| `WarningThresholdMs` | `int` | 500 | ≥ 0 |

### ExceptionHandlingOptions — `AddExceptionHandlingBehavior`

| Option | Type | Default | Valid |
|---|---|---|---|
| `RethrowUnhandledExceptions` | `bool` | `true` | |
| `LogHandledExceptions` | `bool` | `true` | |
| `LogUnhandledExceptions` | `bool` | `true` | |

### TimeoutOptions — `AddTimeoutBehavior`

| Option | Type | Default | Valid |
|---|---|---|---|
| `DefaultTimeout` | `TimeSpan` | 30 s | ≥ 0 and ≤ `uint.MaxValue - 1` ms (about 49.7 days), or `Timeout.InfiniteTimeSpan` |

### RetryPolicyOptions — `AddRetryBehavior`

| Option | Type | Default | Valid |
|---|---|---|---|
| `MaxRetryAttempts` | `int` | 3 | ≥ 0 |
| `InitialDelay` | `TimeSpan` | 1 s | ≥ 0 |
| `Strategy` | `RetryStrategy` | `ExponentialBackoff` | |
| `MaxTotalRetryTime` | `TimeSpan` | 30 s | > 0 |
| `ShouldRetryPredicate` | `Func<Exception, bool>` | [transient failures](../resilience/retry-patterns.md#which-exceptions-are-retried) | not null |

`RetryStrategy`: `FixedDelay`, `ExponentialBackoff`, `ExponentialBackoffWithJitter`.

### CircuitBreakerOptions — `AddCircuitBreakerBehavior`

| Option | Type | Default | Valid |
|---|---|---|---|
| `FailureThresholdPercentage` | `double` | 50 | > 0 and ≤ 100 |
| `MinimumThroughput` | `int` | 5 | ≥ 0 |
| `SamplingDuration` | `TimeSpan` | 60 s | > 0 |
| `DurationOfBreak` | `TimeSpan` | 30 s | ≥ 0 |
| `TrialRequestCount` | `int` | 3 | ≥ 1 |
| `ShouldCountAsFailure` | `Func<Exception, bool>` | every exception | not null |

### ResourceManagementOptions — `AddResourceManagementBehavior`

| Option | Type | Default | Valid |
|---|---|---|---|
| `MaxMemoryThresholdBytes` | `long` | 512,000,000 | ≥ 0 |
| `MemoryGrowthRateThresholdBytesPerSecond` | `long` | 10,000,000 | ≥ 0 |
| `AutoTriggerGarbageCollection` | `bool` | `false` | |
| `ForceFullGarbageCollection` | `bool` | `false` | |
| `MonitoringIntervalSeconds` | `int` | 30 | ≥ 0 |
| `CleanupStrategy` | `ResourceCleanupStrategy` | `Conservative` | |
| `CollectDetailedMemoryStats` | `bool` | `false` | |
| `CustomCleanupAction` | `Action<ResourcePressureContext>?` | `null` | |
| `MaxTrackedDisposableResources` | `int` | 1000 | obsolete, no effect |
| `EnableDisposableResourceTracking` | `bool` | `true` | obsolete, no effect |

`ResourceCleanupStrategy`: `Conservative`, `Balanced`, `Aggressive`.

## Streaming behaviors

### StreamingLoggingOptions — `AddStreamingLoggingBehavior`

| Option | Type | Default | Valid |
|---|---|---|---|
| `LogProgressEveryNItems` | `int` | 1000 | ≥ 0 (0 = off) |
| `LogProgressEveryNSeconds` | `int` | 30 | ≥ 0 (0 = off) |
| `LogDetailedMetrics` | `bool` | `true` | not read by the behavior |

### StreamingPerformanceOptions — `AddStreamingPerformanceBehavior`

| Option | Type | Default | Valid |
|---|---|---|---|
| `TimeToFirstItemWarningMs` | `int` | 5000 | ≥ 0 |
| `MinimumThroughputItemsPerSecond` | `double` | 10 | ≥ 0 |
| `ThroughputCheckIntervalSeconds` | `int` | 30 | ≥ 0 |
| `TotalDurationWarningMs` | `int` | 300,000 | ≥ 0 |
| `CollectMemoryMetrics` | `bool` | `false` | not read by the behavior |

### StreamingExceptionHandlingOptions — `AddStreamingExceptionHandlingBehavior`

Derives from `ExceptionHandlingOptions`; same options and defaults.

### StreamingTimeoutOptions — `AddStreamingTimeoutBehavior`

Derives from `TimeoutOptions`; same option, default and rule.

### StreamingRetryOptions — `AddStreamingRetryBehavior`

| Option | Type | Default | Valid |
|---|---|---|---|
| `MaxRetryAttempts` | `int` | 2 | ≥ 0 |
| `InitialDelay` | `TimeSpan` | 2 s | ≥ 0 |
| `RetryStrategy` | `RetryStrategy` | `ExponentialBackoff` | |
| `MaxTotalRetryTime` | `TimeSpan` | 5 min | > 0 |
| `ShouldRetryPredicate` | `Func<Exception, bool>` | transient failures | not null |
| `ResumeStrategy` | `StreamingRetryStrategy` | `RestartFromBeginning` | |

`StreamingRetryStrategy`: `RestartFromBeginning`, `ResumeFromLastPosition`.

### StreamingCircuitBreakerOptions — `AddStreamingCircuitBreakerBehavior`

| Option | Type | Default | Valid |
|---|---|---|---|
| `FailureThresholdPercentage` | `double` | 60 | > 0 and ≤ 100 |
| `MinimumThroughput` | `int` | 3 | ≥ 0 |
| `SamplingDuration` | `TimeSpan` | 5 min | > 0 |
| `DurationOfBreak` | `TimeSpan` | 2 min | ≥ 0 |
| `TrialRequestCount` | `int` | 2 | ≥ 1 |
| `PartialSuccessThreshold` | `long` | 0 (off) | ≥ 0 |
| `ShouldCountAsFailure` | `Func<Exception, bool>` | every exception | not null |

### BackpressureOptions — `AddStreamingBackpressureBehavior`

| Option | Type | Default | Valid |
|---|---|---|---|
| `Strategy` | `BackpressureStrategy` | `Buffer` | |
| `MaxBufferSize` | `int` | 10,000 | ≥ 1 |
| `HighWaterMarkThreshold` | `double` | 0.8 | ≥ 0 (not NaN) |
| `LowWaterMarkThreshold` | `double` | 0.5 | ≥ 0 (not NaN) |
| `MaxThrottleDelayMs` | `int` | 1000 | |
| `SampleRate` | `int` | 2 | ≥ 1 |
| `CustomBackpressureTrigger` | `Func<BackpressureMetrics, bool>?` | `null` | |
| `CustomBackpressureHandler` | `Action<BackpressureContext>?` | `null` | |
| `CollectDetailedMetrics` | `bool` | `true` | |
| `PreferNewerItems` | `bool` | `true` | not read by the behavior's decisions |
| `MeasurementWindowSeconds` | `int` | 30 | not read by the behavior's decisions |
| `EnableAdaptiveBackpressure` | `bool` | `false` | not read by the behavior |

`BackpressureStrategy`: `Buffer`, `Drop`, `Throttle`, `Sample`, `Block`.

### StreamingResourceManagementOptions — `AddStreamingResourceManagementBehavior`

Derives from `ResourceManagementOptions`; same options, defaults and rules.

### HealthCheckBehaviorOptions — `AddStreamingHealthCheckBehavior`

| Option | Type | Default | Valid |
|---|---|---|---|
| `HealthCheckIntervalSeconds` | `int` | 10 | ≥ 0 |
| `StallDetectionThresholdSeconds` | `int` | 30 | ≥ 1 |
| `MemoryGrowthThresholdBytes` | `long` | 100,000,000 | ≥ 0 |
| `MinimumThroughputItemsPerSecond` | `double` | 1.0 | ≥ 0 |
| `MaximumErrorRate` | `double` | 0.1 | 0 to 1 |
| `AutoTriggerGarbageCollection` | `bool` | `false` | |
| `IncludeDetailedMemoryStats` | `bool` | `false` | |

## Health reporting

### MediatorHealthOptions — `AddMediatorHealthReporting`

| Option | Type | Default | Valid |
|---|---|---|---|
| `OpenCircuitStatus` | `MediatorHealthStatus` | `Unhealthy` | a defined enum value |
| `HalfOpenCircuitStatus` | `MediatorHealthStatus` | `Degraded` | a defined enum value |
| `CircuitFilter` | `Func<CircuitBreakerHealth, bool>?` | `null` (report all) | |

## Stream operators

Operators validate their arguments when called, not when enumerated:

| Operator | Rule | Exception |
|---|---|---|
| `BatchByCountOrTime` | `maxSize` ≥ 1; 0 < `maxWait` ≤ `uint.MaxValue - 1` ms | `ArgumentOutOfRangeException` |
| `SelectParallel` | `maxDegreeOfParallelism` ≥ 1; `selector` not null | `ArgumentOutOfRangeException` / `ArgumentNullException` |
| `RateLimit` | `maxItems` ≥ 1; 0 < `window` ≤ `uint.MaxValue - 1` ms | `ArgumentOutOfRangeException` |

## Options that currently have no effect

These properties exist and can be set, but the behaviors do not act on them. They are listed so nobody builds on
them:

| Option | Class |
|---|---|
| `LogDetailedMetrics` | `StreamingLoggingOptions` |
| `CollectMemoryMetrics` | `StreamingPerformanceOptions` |
| `PreferNewerItems`, `MeasurementWindowSeconds`, `EnableAdaptiveBackpressure` | `BackpressureOptions` |
| `EnableDisposableResourceTracking`, `MaxTrackedDisposableResources` (marked `[Obsolete]`) | `ResourceManagementOptions` |

## Presets

Preset values are listed in [Presets](../configuration/presets.md).

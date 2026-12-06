# Presets

A preset is a shortcut for a set of option values. Every preset overload calls the `Action<TOptions>` overload of the
same method with the values below; options not listed keep their [defaults](../api-reference/configuration.md).
Presets are a starting point: when one value does not fit, copy the row into a configure lambda and change it.

## RetryPreset

`services.AddRetryBehavior(RetryPreset.Database)` — namespace `FS.Mediator.Features.Retry.Models.Enums`

| Preset | `MaxRetryAttempts` | `InitialDelay` | `Strategy` | `MaxTotalRetryTime` | `ShouldRetryPredicate` |
|---|---|---|---|---|---|
| `Conservative` | 2 | 500 ms | `FixedDelay` | 10 s | default |
| `Aggressive` | 5 | 200 ms | `ExponentialBackoffWithJitter` | 2 min | default |
| `Database` | 3 | 1 s | `ExponentialBackoff` | 30 s | type name contains `Timeout`, `Connection` or `DeadLock`, or the message contains "timeout" |
| `HttpApi` | 4 | 750 ms | `ExponentialBackoffWithJitter` | 45 s | `HttpRequestException`, `TaskCanceledException`, `SocketException`, or the message contains "timeout", "503" or "502" |

The `Database` preset matches the type name case-sensitively against `DeadLock`; an exception type named
`…DeadlockException` is not matched by that term. The default predicate is described in
[Retry](../resilience/retry-patterns.md#which-exceptions-are-retried).

There is no preset overload for `AddStreamingRetryBehavior`.

## CircuitBreakerPreset

`services.AddCircuitBreakerBehavior(CircuitBreakerPreset.Balanced)` — namespace
`FS.Mediator.Features.CircuitBreaker.Models.Enums`

| Preset | `FailureThresholdPercentage` | `MinimumThroughput` | `SamplingDuration` | `DurationOfBreak` | `TrialRequestCount` | `ShouldCountAsFailure` |
|---|---|---|---|---|---|---|
| `Sensitive` | 30 | 3 | 30 s | 15 s | 2 | all exceptions |
| `Balanced` | 50 | 5 | 60 s | 30 s | 3 | all exceptions |
| `Resilient` | 70 | 10 | 2 min | 1 min | 5 | all exceptions |
| `Database` | 40 | 5 | 1 min | 45 s | 2 | not `ArgumentException`, and the type name contains neither `Business` nor `Validation` |
| `ExternalApi` | 60 | 8 | 3 min | 60 s | 3 | the message contains none of "400", "401", "403", "404" |

There is no preset overload for `AddStreamingCircuitBreakerBehavior`.

## TimeoutPreset

`services.AddTimeoutBehavior(TimeoutPreset.Standard)` and `services.AddStreamingTimeoutBehavior(TimeoutPreset.Standard)`
— namespace `FS.Mediator.Features.Timeout.Models.Enums`

| Preset | `DefaultTimeout` |
|---|---|
| `QuickResponse` | 5 s |
| `Standard` | 30 s |
| `LongRunning` | 2 min |
| `Batch` | 10 min |
| `ExternalApi` | 15 s |

## ResourceManagementPreset

`services.AddResourceManagementBehavior(ResourceManagementPreset.Balanced)` and
`services.AddStreamingResourceManagementBehavior(...)` (same values) — namespace
`FS.Mediator.Features.ResourceManagement.Models.Enums`

| Preset | `MaxMemoryThresholdBytes` | `MemoryGrowthRateThresholdBytesPerSecond` | `AutoTriggerGarbageCollection` | `ForceFullGarbageCollection` | `MonitoringIntervalSeconds` | `CleanupStrategy` | `CollectDetailedMemoryStats` |
|---|---|---|---|---|---|---|---|
| `MemoryConstrained` | 256 MB | 5 MB/s | true | true | 15 | `Aggressive` | false |
| `HighPerformance` | 1 GB | 50 MB/s | false | false | 60 | `Conservative` | false |
| `Balanced` | 512 MB | 10 MB/s | true | false | 30 | `Balanced` | false |
| `Development` | 2 GB | 100 MB/s | false | false | 10 | `Conservative` | true |

(MB and GB are decimal here: 256 MB = 256,000,000 bytes.)

## BackpressurePreset

`services.AddStreamingBackpressureBehavior(BackpressurePreset.NoDataLoss)` — namespace
`FS.Mediator.Features.Backpressure.Models.Enums`

| Preset | `Strategy` | `MaxBufferSize` | `HighWaterMarkThreshold` | `LowWaterMarkThreshold` | Other |
|---|---|---|---|---|---|
| `NoDataLoss` | `Throttle` | 50,000 | 0.9 | 0.3 | `MaxThrottleDelayMs` = 5000 |
| `HighThroughput` | `Drop` | 10,000 | 0.7 | 0.3 | — |
| `MemoryConstrained` | `Sample` | 1,000 | 0.5 | 0.2 | `SampleRate` = 2, `CollectDetailedMetrics` = false |
| `RealTime` | `Drop` | 5,000 | 0.6 | 0.2 | — |
| `Analytics` | `Sample` | 25,000 | 0.8 | 0.4 | `SampleRate` = 10 |
| `Balanced` | `Buffer` | 10,000 | 0.8 | 0.5 | — |

Some presets also set `PreferNewerItems`, `MeasurementWindowSeconds` or `EnableAdaptiveBackpressure`; those options
do not currently change the behavior (see [Backpressure](../resilience/backpressure.md#options)).

## HealthCheckPreset

`services.AddStreamingHealthCheckBehavior(HealthCheckPreset.DataProcessing)` — namespace
`FS.Mediator.Features.HealthChecking.Models.Enums`

| Preset | `HealthCheckIntervalSeconds` | `StallDetectionThresholdSeconds` | `MinimumThroughputItemsPerSecond` | `MemoryGrowthThresholdBytes` | `MaximumErrorRate` | `AutoTriggerGarbageCollection` | `IncludeDetailedMemoryStats` |
|---|---|---|---|---|---|---|---|
| `HighPerformance` | 5 | 10 | 1000 | 50 MB | 0.01 | true | false |
| `DataProcessing` | 30 | 120 | 50 | 200 MB | 0.05 | false | true |
| `LongRunning` | 60 | 300 | 10 | 500 MB | 0.1 | false | true |
| `RealTime` | 2 | 5 | 100 | 25 MB | 0.001 | true | false |
| `Development` | 10 | 30 | 1 | 100 MB | 0.2 | false | true |

## Packages

`AddStreamingResiliencePackage()` and `AddStreamingPlatinumPackage(...)` register several streaming behaviors with
fixed values; they are listed in [Streaming behaviors](../streaming/behaviors.md#packages).

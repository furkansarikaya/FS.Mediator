# Stream health checks

`AddStreamingHealthCheckBehavior` watches each running stream for stalls, low throughput, memory growth and errors,
and reports what it finds to an `IStreamHealthReporter`. It observes; it never stops or fails a stream.

For the process-level view of circuit breakers (readiness probes), see [Health reporting](health-checks.md). The two
features are independent.

## Register

```csharp
using FS.Mediator.Features.HealthChecking.Models.Enums;

services.AddStreamingHealthCheckBehavior(HealthCheckPreset.DataProcessing);
// or
services.AddStreamingHealthCheckBehavior(o =>
{
    o.HealthCheckIntervalSeconds = 10;
    o.StallDetectionThresholdSeconds = 30;
    o.MinimumThroughputItemsPerSecond = 5;
    o.MemoryGrowthThresholdBytes = 100_000_000;
    o.MaximumErrorRate = 0.05;
});
```

## What is checked

**Periodic assessment.** When an item arrives and at least `HealthCheckIntervalSeconds` have passed since the last
assessment (0 means on every item), the behavior evaluates:

| Warning (`HealthWarningType`) | Condition |
|---|---|
| `StreamStalled` | No item for longer than `StallDetectionThresholdSeconds` |
| `HighMemoryUsage` | Managed memory grew by more than `MemoryGrowthThresholdBytes` since the stream started |
| `LowThroughput` | After more than 100 items, the average rate since the first item is below `MinimumThroughputItemsPerSecond` |
| `HighErrorRate` | Errors ÷ items is above `MaximumErrorRate` |

The stream's `StreamHealthStatus` follows from the number of warnings raised in that assessment: none is `Healthy`,
one or two is `Warning`, more is `Unhealthy`. A stream whose source throws is `Failed`.

**Stall detection on a timer.** A stalled source produces no items, so stalls are also detected by a timer that runs
while the stream is open (every `min(HealthCheckIntervalSeconds, StallDetectionThresholdSeconds)` seconds, at least
every second). A stall is reported once per gap. Time an item spends waiting for the consumer is not a stall: a slow
consumer does not trigger it, and a stream that has not produced its first item yet is not reported either.

**Memory.** Memory figures are process-wide managed memory, not memory attributable to the stream. With
`AutoTriggerGarbageCollection` enabled, a full garbage collection is forced whenever an item arrives while growth is
above `MemoryGrowthThresholdBytes`; under sustained growth that can mean a collection per item, so enable it with
care.

## Reporting

The behavior calls an `IStreamHealthReporter`:

- `ReportHealthAsync(metrics)` after every periodic assessment and once more when the stream completes;
- `ReportCriticalIssueAsync(metrics, warning)` for `StreamStalled` and `HighErrorRate` warnings and when the stream
  fails (`ErrorOccurred`).

The default reporter, `LoggingHealthReporter`, writes to `ILogger`:

| Status | Level |
|---|---|
| `Healthy` | Debug |
| `Warning` | Warning |
| `Unhealthy` | Error |
| `Failed` | Critical |
| critical issue | Critical |

### Custom reporter

```csharp
using FS.Mediator.Features.HealthChecking.Models;
using FS.Mediator.Features.HealthChecking.Services;

public class PagerHealthReporter : IStreamHealthReporter
{
    public Task ReportHealthAsync(StreamHealthMetrics metrics, CancellationToken cancellationToken = default)
    {
        Console.WriteLine($"{metrics.RequestTypeName} {metrics.HealthStatus}: {metrics.TotalItems} items, {metrics.CurrentThroughput:F1}/s");
        return Task.CompletedTask;
    }

    public Task ReportCriticalIssueAsync(StreamHealthMetrics metrics, HealthWarning warning, CancellationToken cancellationToken = default)
    {
        Console.WriteLine($"{warning.Type}: {warning.Message}");
        return Task.CompletedTask;
    }
}

// by type (scoped unless you pass another lifetime)
services.AddStreamingHealthCheckBehavior<PagerHealthReporter>(o => o.StallDetectionThresholdSeconds = 60);

// or by factory
services.AddStreamingHealthCheckBehavior(sp => new PagerHealthReporter(),
    o => o.MaximumErrorRate = 0.01, ServiceLifetime.Singleton);
```

Use one of the overloads, once. The overload without a reporter registers `LoggingHealthReporter` only if no
`IStreamHealthReporter` is registered yet.

`StreamHealthMetrics` exposes, among others: `CorrelationId`, `RequestTypeName`, `HealthStatus`, `HealthWarnings`,
`TotalItems`, `CurrentThroughput`, `PeakThroughput`, `StreamStartTime`, `FirstItemTime`, `LastItemTime`,
`TimeSinceLastItem`, `StartMemoryUsage`, `CurrentMemoryUsage`, `PeakMemoryUsage`, `GarbageCollectionCount`,
`ErrorCount` and `CustomProperties`. `HealthWarning` has `Timestamp`, `Type`, `Message`, `Details` and
`Recommendation`.

## Options

| Option | Default | Valid values |
|---|---|---|
| `HealthCheckIntervalSeconds` | 10 | ≥ 0 |
| `StallDetectionThresholdSeconds` | 30 | ≥ 1 |
| `MemoryGrowthThresholdBytes` | 100,000,000 | ≥ 0 |
| `MinimumThroughputItemsPerSecond` | 1.0 | ≥ 0 |
| `MaximumErrorRate` | 0.1 | 0 to 1 |
| `AutoTriggerGarbageCollection` | `false` | |
| `IncludeDetailedMemoryStats` | `false` | Logs generation counts at debug level with each assessment |

Presets: see [Presets: HealthCheckPreset](../configuration/presets.md#healthcheckpreset).

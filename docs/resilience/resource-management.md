# Resource management

The resource management behaviors watch the process's managed memory while requests and streams run. When memory
crosses a threshold they log it, optionally trigger a garbage collection, and call your cleanup callback.

They are a monitoring and mitigation aid. They do not limit concurrency, queue requests or reject work, and forcing
garbage collections is rarely a fix for a real leak; treat their warnings as a signal to investigate.

## Request behavior

```csharp
using FS.Mediator.Features.ResourceManagement.Models.Enums;

services.AddResourceManagementBehavior(ResourceManagementPreset.Balanced);
// or
services.AddResourceManagementBehavior(o =>
{
    o.MaxMemoryThresholdBytes = 512_000_000;
    o.MemoryGrowthRateThresholdBytesPerSecond = 10_000_000;
    o.AutoTriggerGarbageCollection = true;
    o.CleanupStrategy = ResourceCleanupStrategy.Balanced;
    o.CustomCleanupAction = context =>
        Console.WriteLine($"{context.CurrentMemoryUsage} bytes, growing {context.MemoryGrowthRate} B/s");
});
```

For every request the behavior reads total managed memory before the handler and again after it (also when the
handler threw). A check reports **resource pressure** when either

- total memory is above `MaxMemoryThresholdBytes`, or
- memory grew faster than `MemoryGrowthRateThresholdBytesPerSecond` since the request started.

On pressure it logs a warning, applies the cleanup strategy, then calls `CustomCleanupAction` (if set) and logs how
much memory was reclaimed. The request itself is never failed or delayed by the check beyond the time the cleanup
takes; exceptions from the custom action are logged and swallowed.

Memory is process-wide, so the figures include everything else running in the process, not just the current request.

## Cleanup strategies

Garbage collection happens only when `AutoTriggerGarbageCollection` is `true`. With the default (`false`), a
cleanup waits for pending finalizers, logs, and calls `CustomCleanupAction`; nothing is collected.

The strategies build on each other:

| `ResourceCleanupStrategy` | With `AutoTriggerGarbageCollection` |
|---|---|
| `Conservative` (default) | Generation 0 collection, then a wait for pending finalizers |
| `Balanced` | `Conservative`, then a generation 0–1 collection; with `ForceFullGarbageCollection` it also requests a one-time large object heap compaction |
| `Aggressive` | `Balanced`, then a full collection, finalizers, and a second full collection |

Each step is followed by a short pause (25–200 ms) to let the collector work, so a cleanup adds that much latency to
the request or stream it runs in.

`Aggressive` pauses the process noticeably; use it for batch work, not for latency-sensitive services.

## Streaming

```csharp
services.AddStreamingResourceManagementBehavior(ResourceManagementPreset.MemoryConstrained);
// or
services.AddStreamingResourceManagementBehavior(o => o.MonitoringIntervalSeconds = 15);
```

`StreamingResourceManagementOptions` derives from `ResourceManagementOptions`; the request and streaming variants are
configured independently.

A stream can run for a long time, so the streaming variant checks while items flow:

- **Every 1,000 items** it applies the same two thresholds (the growth-rate check starts after 100 items) and runs
  the cleanup on pressure.
- **Periodically**, when an item arrives and at least `MonitoringIntervalSeconds` have passed since the last periodic
  check (0 means on every item), it logs a status line at debug level and warns when memory growth per item exceeds
  1 KB (after 1,000 items) or when more than 10 garbage collections happened within a minute.

When the stream ends it logs a final assessment (items processed, memory figures, an efficiency score) at
information level. The behavior does not buffer the stream: items pass through one at a time, at the consumer's pace,
and upstream exceptions are rethrown unchanged.

## Options

| Option | Default | Meaning | Valid values |
|---|---|---|---|
| `MaxMemoryThresholdBytes` | 512,000,000 | Total managed memory that counts as pressure | ≥ 0 |
| `MemoryGrowthRateThresholdBytesPerSecond` | 10,000,000 | Growth rate that counts as pressure | ≥ 0 |
| `AutoTriggerGarbageCollection` | `false` | Allow the cleanup strategy to collect | |
| `ForceFullGarbageCollection` | `false` | Despite the name, does not run a full collection: makes `Balanced` and `Aggressive` request a one-time large object heap compaction (streaming: only for streams older than 10 minutes) | |
| `MonitoringIntervalSeconds` | 30 | Streaming: minimum time between periodic checks. Request behavior: interval of its maintenance pass (drops stale sessions, logs a summary) | ≥ 0 |
| `CleanupStrategy` | `Conservative` | See above | |
| `CollectDetailedMemoryStats` | `false` | Logs generation counts and other details at debug level on each check. In the request behavior, reading them forces a full collection on every request; keep it off in production. | |
| `CustomCleanupAction` | `null` | `Action<ResourcePressureContext>` called on pressure | |

`ResourcePressureContext` carries `CurrentMemoryUsage`, `BaselineMemoryUsage`, `MemoryGrowthRate`,
`GarbageCollectionCount`, `CurrentRequestType`, `PressureDetectedAt` and `Properties`.

Presets: see [Presets: ResourceManagementPreset](../configuration/presets.md#resourcemanagementpreset).

## Testing

Memory readings and collections go through `IGarbageCollector`, so tests can script memory pressure without
allocating anything. See [Testing](../testing.md#controlling-memory-igarbagecollector).

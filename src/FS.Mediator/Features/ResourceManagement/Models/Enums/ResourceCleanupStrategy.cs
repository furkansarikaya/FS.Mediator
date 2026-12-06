namespace FS.Mediator.Features.ResourceManagement.Models.Enums;

/// <summary>
/// Defines what the resource management behaviors do when memory pressure is detected (memory above
/// <c>MaxMemoryThresholdBytes</c> or growing faster than <c>MemoryGrowthRateThresholdBytesPerSecond</c>).
/// Each level includes the actions of the previous one. The garbage collections only run when
/// <c>AutoTriggerGarbageCollection</c> is true; without it every strategy only waits for pending finalizers.
/// <c>CustomCleanupAction</c> runs after the strategy in all cases.
/// </summary>
public enum ResourceCleanupStrategy
{
    /// <summary>
    /// Lowest impact: a generation 0 collection (the streaming behavior uses
    /// <see cref="System.GCCollectionMode.Optimized"/>), then a wait for pending finalizers.
    ///
    /// Best for: production systems where latency matters more than reclaimed memory.
    /// </summary>
    Conservative,

    /// <summary>
    /// <see cref="Conservative"/>, then a generation 0-1 collection. With <c>ForceFullGarbageCollection</c> it also
    /// asks the runtime to compact the large object heap at the next full collection (the streaming behavior does so
    /// only for streams running longer than 10 minutes).
    ///
    /// Best for: most applications where a short extra pause is acceptable.
    /// </summary>
    Balanced,

    /// <summary>
    /// <see cref="Balanced"/>, then a full blocking collection of all generations, a wait for pending finalizers and a
    /// second full collection to reclaim what the finalizers released.
    ///
    /// Best for: memory-constrained environments or batch processing where reclaiming memory matters more than
    /// pauses.
    /// </summary>
    Aggressive
}

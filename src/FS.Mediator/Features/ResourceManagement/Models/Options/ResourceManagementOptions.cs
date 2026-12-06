using FS.Mediator.Internal;
using FS.Mediator.Features.ResourceManagement.Models.Enums;

namespace FS.Mediator.Features.ResourceManagement.Models.Options;

/// <summary>
/// Configuration options for resource management behavior.
/// 
/// Resource management in distributed systems is like being a careful homeowner -
/// you need to monitor your resources (memory, connections, handles) and clean up
/// before things get out of control. This behavior helps prevent memory leaks,
/// resource exhaustion, and performance degradation.
/// 
/// Think of this as your "resource watchdog" that keeps an eye on what your
/// application is consuming and takes action when necessary.
/// </summary>
public class ResourceManagementOptions
{
    /// <summary>
    /// Gets or sets the maximum memory usage threshold in bytes before triggering cleanup.
    /// When memory usage exceeds this limit, the behavior will attempt various cleanup strategies.
    /// Default is 512MB.
    /// 
    /// Set this based on your application's memory constraints:
    /// - Containerized apps: 50-80% of container memory limit
    /// - Server applications: 1-2GB depending on available RAM
    /// - Desktop applications: 256-512MB for responsive UI
    /// </summary>
    public long MaxMemoryThresholdBytes { get; set; } = 512_000_000; // 512MB
    
    /// <summary>
    /// Gets or sets the memory growth rate threshold (bytes per second) that triggers warnings.
    /// This helps detect memory leaks by monitoring how quickly memory usage is growing.
    /// Default is 10MB/second.
    /// 
    /// Rapid memory growth often indicates:
    /// - Memory leaks in request handlers
    /// - Unbounded caching
    /// - Large object accumulation
    /// - Resource handles not being disposed
    /// </summary>
    public long MemoryGrowthRateThresholdBytesPerSecond { get; set; } = 10_000_000; // 10MB/s
    
    /// <summary>
    /// Gets or sets whether to automatically trigger garbage collection when memory pressure is detected.
    /// This can help reclaim memory but may impact performance due to GC pauses.
    /// Default is false - let the GC handle its own timing.
    /// 
    /// Enable this for:
    /// - Memory-constrained environments
    /// - Long-running batch operations
    /// - Applications with predictable memory patterns
    /// 
    /// Keep disabled for:
    /// - High-performance scenarios requiring consistent latency
    /// - Applications with unpredictable workloads
    /// </summary>
    public bool AutoTriggerGarbageCollection { get; set; } = false;
    
    /// <summary>
    /// Gets or sets whether the <see cref="ResourceCleanupStrategy.Balanced"/> and
    /// <see cref="ResourceCleanupStrategy.Aggressive"/> strategies ask the runtime to compact the large object heap at
    /// the next full collection (the streaming behavior only for streams running longer than 10 minutes). It does not
    /// itself run a full collection: only <see cref="ResourceCleanupStrategy.Aggressive"/> does. Only applies when
    /// <see cref="AutoTriggerGarbageCollection"/> is true; <see cref="ResourceCleanupStrategy.Conservative"/> ignores it.
    /// Default is false.
    /// </summary>
    public bool ForceFullGarbageCollection { get; set; } = false;
    
    /// <summary>
    /// Gets or sets the interval for monitoring resource usage (in seconds).
    /// The streaming behavior runs its periodic check (status log, growth-per-item and GC-frequency warnings) at most
    /// once per interval while items flow (0 = on every item); its pressure check runs every 1,000 items regardless.
    /// The request behavior checks every request before and after the handler and uses the interval only for its
    /// periodic maintenance (dropping stale sessions and logging a summary).
    /// Default is 30 seconds.
    /// 
    /// Adjust based on your needs:
    /// - Critical applications: 10-15 seconds
    /// - Standard applications: 30-60 seconds
    /// - Background services: 60-300 seconds
    /// </summary>
    public int MonitoringIntervalSeconds { get; set; } = 30;
    
    /// <summary>
    /// Gets or sets the cleanup strategy to use when resource thresholds are exceeded.
    /// Different strategies have different trade-offs between aggressiveness and performance impact.
    /// Default is Conservative.
    /// </summary>
    public ResourceCleanupStrategy CleanupStrategy { get; set; } = ResourceCleanupStrategy.Conservative;
    
    /// <summary>
    /// Gets or sets whether to collect detailed memory statistics for diagnostics.
    /// This provides valuable debugging information but adds overhead.
    /// Default is false - only enable for troubleshooting.
    /// 
    /// Logged at Debug level on every check: managed memory, collection counts per generation, working set, the
    /// session's memory growth and duration (streams: also items processed, memory per item and items per second).
    /// The request behavior also reports memory after a full collection, so with this option every check forces a
    /// full blocking collection.
    /// </summary>
    public bool CollectDetailedMemoryStats { get; set; } = false;
    
    /// <summary>
    /// Gets or sets a custom action to execute when resource pressure is detected.
    /// This allows you to implement custom cleanup logic beyond the standard strategies.
    /// 
    /// Example uses:
    /// - Clear application-specific caches
    /// - Close idle database connections
    /// - Flush buffers to disk
    /// - Notify monitoring systems
    /// </summary>
    public Action<ResourcePressureContext>? CustomCleanupAction { get; set; }

    /// <summary>
    /// Throws when <see cref="MaxMemoryThresholdBytes"/> or <see cref="MemoryGrowthRateThresholdBytesPerSecond"/> is
    /// negative (every check would report pressure) or <see cref="MonitoringIntervalSeconds"/> is negative
    /// (0 = check on every item).
    /// </summary>
    internal void Validate()
    {
        OptionGuard.AtLeast(MaxMemoryThresholdBytes, 0, nameof(MaxMemoryThresholdBytes),
            "Resource management MaxMemoryThresholdBytes must be zero or greater.");
        OptionGuard.AtLeast(MemoryGrowthRateThresholdBytesPerSecond, 0, nameof(MemoryGrowthRateThresholdBytesPerSecond),
            "Resource management MemoryGrowthRateThresholdBytesPerSecond must be zero or greater.");
        OptionGuard.AtLeast(MonitoringIntervalSeconds, 0, nameof(MonitoringIntervalSeconds),
            "Resource management MonitoringIntervalSeconds must be zero (check on every item) or greater.");
    }
}

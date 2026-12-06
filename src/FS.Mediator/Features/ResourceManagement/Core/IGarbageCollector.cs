using System.Diagnostics.CodeAnalysis;

namespace FS.Mediator.Features.ResourceManagement.Core;

/// <summary>
/// Abstraction over the runtime garbage collector used by the resource management and
/// health checking behaviors. Register a custom implementation to observe or simulate
/// memory pressure (for example in tests); by default <see cref="SystemGarbageCollector"/> is used.
/// </summary>
public interface IGarbageCollector
{
    /// <summary>Gets the maximum generation supported by the collector.</summary>
    int MaxGeneration { get; }

    /// <summary>Returns the number of bytes thought to be allocated. See <see cref="GC.GetTotalMemory(bool)"/>.</summary>
    long GetTotalMemory(bool forceFullCollection);

    /// <summary>Returns how many times collection has occurred for a generation. See <see cref="GC.CollectionCount(int)"/>.</summary>
    int CollectionCount(int generation);

    /// <summary>Forces an immediate collection of all generations. See <see cref="GC.Collect()"/>.</summary>
    void Collect();

    /// <summary>Forces a collection up to the given generation. See <see cref="GC.Collect(int, GCCollectionMode, bool)"/>.</summary>
    void Collect(int generation, GCCollectionMode mode = GCCollectionMode.Default, bool blocking = true);

    /// <summary>Suspends the current thread until finalizers have run. See <see cref="GC.WaitForPendingFinalizers"/>.</summary>
    void WaitForPendingFinalizers();

    /// <summary>
    /// Asks the runtime to compact the large object heap during the next blocking full collection.
    /// See <see cref="System.Runtime.GCSettings.LargeObjectHeapCompactionMode"/>.
    /// </summary>
    void RequestLargeObjectHeapCompaction();
}

/// <summary>Default <see cref="IGarbageCollector"/> that delegates to <see cref="GC"/>.</summary>
public sealed class SystemGarbageCollector : IGarbageCollector
{
    /// <summary>The shared instance.</summary>
    public static SystemGarbageCollector Instance { get; } = new();

    private SystemGarbageCollector() { }

    /// <inheritdoc />
    public int MaxGeneration => GC.MaxGeneration;

    /// <inheritdoc />
    public long GetTotalMemory(bool forceFullCollection) => GC.GetTotalMemory(forceFullCollection);

    /// <inheritdoc />
    public int CollectionCount(int generation) => GC.CollectionCount(generation);

    /// <inheritdoc />
    [ExcludeFromCodeCoverage(Justification = "Thin passthrough to GC; calling it in tests would make durations nondeterministic")]
    public void Collect() => GC.Collect();

    /// <inheritdoc />
    [ExcludeFromCodeCoverage(Justification = "Thin passthrough to GC; calling it in tests would make durations nondeterministic")]
    public void Collect(int generation, GCCollectionMode mode = GCCollectionMode.Default, bool blocking = true)
        => GC.Collect(generation, mode, blocking);

    /// <inheritdoc />
    [ExcludeFromCodeCoverage(Justification = "Thin passthrough to GC; calling it in tests would make durations nondeterministic")]
    public void WaitForPendingFinalizers() => GC.WaitForPendingFinalizers();

    /// <inheritdoc />
    [ExcludeFromCodeCoverage(Justification = "Thin passthrough to GCSettings; changing process-wide GC settings in tests would affect other tests")]
    public void RequestLargeObjectHeapCompaction()
        => System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
}

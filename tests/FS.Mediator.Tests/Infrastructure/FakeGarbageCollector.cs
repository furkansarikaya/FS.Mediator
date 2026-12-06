using FS.Mediator.Features.ResourceManagement.Core;

namespace FS.Mediator.Tests.Infrastructure;

/// <summary>Scriptable <see cref="IGarbageCollector"/>: tests set memory and collection counts explicitly.</summary>
public sealed class FakeGarbageCollector : IGarbageCollector
{
    private readonly int[] _collectionCounts = new int[3];
    private long _totalMemory;

    /// <summary>Bytes reported by <see cref="GetTotalMemory"/>.</summary>
    public long TotalMemory
    {
        get => Interlocked.Read(ref _totalMemory);
        set => Interlocked.Exchange(ref _totalMemory, value);
    }

    /// <summary>Memory reported after a collection; null keeps <see cref="TotalMemory"/> unchanged.</summary>
    public long? MemoryAfterCollect { get; set; }

    /// <summary>Optional hook evaluated on every memory read (e.g. to grow memory per item).</summary>
    public Func<long, long>? OnMemoryRead { get; set; }

    public int CollectCalls { get; private set; }
    public int WaitForPendingFinalizersCalls { get; private set; }
    public List<(int Generation, GCCollectionMode Mode, bool Blocking)> GenerationCollects { get; } = [];

    public int MaxGeneration => 2;

    public long GetTotalMemory(bool forceFullCollection)
    {
        if (forceFullCollection) Collect();
        if (OnMemoryRead is { } hook) TotalMemory = hook(TotalMemory);
        return TotalMemory;
    }

    public int CollectionCount(int generation) => Volatile.Read(ref _collectionCounts[generation]);

    public void SetCollectionCount(int generation, int count) => Volatile.Write(ref _collectionCounts[generation], count);

    public void Collect()
    {
        CollectCalls++;
        for (var g = 0; g <= MaxGeneration; g++) Interlocked.Increment(ref _collectionCounts[g]);
        if (MemoryAfterCollect is { } after) TotalMemory = after;
    }

    public void Collect(int generation, GCCollectionMode mode = GCCollectionMode.Default, bool blocking = true)
    {
        CollectCalls++;
        GenerationCollects.Add((generation, mode, blocking));
        for (var g = 0; g <= Math.Min(generation, MaxGeneration); g++) Interlocked.Increment(ref _collectionCounts[g]);
        if (MemoryAfterCollect is { } after) TotalMemory = after;
    }

    public void WaitForPendingFinalizers() => WaitForPendingFinalizersCalls++;

    public int LohCompactionRequests { get; private set; }

    public void RequestLargeObjectHeapCompaction() => LohCompactionRequests++;
}

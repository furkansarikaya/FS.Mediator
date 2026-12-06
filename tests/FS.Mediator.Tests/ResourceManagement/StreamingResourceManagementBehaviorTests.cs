using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FS.Mediator.Features.ResourceManagement.Behaviors.Streaming;
using FS.Mediator.Features.ResourceManagement.Models;
using FS.Mediator.Features.ResourceManagement.Models.Enums;
using FS.Mediator.Features.ResourceManagement.Models.Options;
using FS.Mediator.Features.StreamHandling.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.ResourceManagement;

public sealed record ResourceStreamRequest : IStreamRequest<int>;

/// <summary>
/// Tests for <see cref="StreamingResourceManagementBehavior{TRequest,TResponse}"/>. The upstream stream is a scripted
/// async iterator: before each item it may wait on virtual time or change the fake memory, so every check the
/// behavior performs (periodic, every 1000 items, final assessment) happens at a known virtual time.
/// </summary>
public class StreamingResourceManagementBehaviorTests
{
    private const long Mb = 1_000_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Fixture
    {
        public TestTimeProvider Time { get; } = new();
        public FakeGarbageCollector Gc { get; } = new();
        public LogCapture Log { get; } = new();
        public List<ResourcePressureContext> Contexts { get; } = [];
        public List<int> Received { get; } = [];
        public StreamingResourceManagementBehavior<ResourceStreamRequest, int> Behavior { get; }

        public Fixture(Action<StreamingResourceManagementOptions>? configure = null)
        {
            var options = new StreamingResourceManagementOptions { CustomCleanupAction = Contexts.Add };
            configure?.Invoke(options);
            Behavior = new StreamingResourceManagementBehavior<ResourceStreamRequest, int>(
                Log.For<StreamingResourceManagementBehavior<ResourceStreamRequest, int>>(), options, Time, Gc);
        }

        /// <summary>Upstream of <paramref name="count"/> items; <paramref name="beforeItem"/> runs before item i (1-based).</summary>
        public StreamRequestHandlerDelegate<int> Source(int count, Func<int, CancellationToken, Task>? beforeItem = null)
            => ct => Items(count, beforeItem, ct);

        public Task Delay(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, Time, ct);

        public async Task ConsumeAsync(StreamRequestHandlerDelegate<int> next, CancellationToken cancellationToken)
        {
            await foreach (var item in Behavior.HandleAsync(new ResourceStreamRequest(), next, cancellationToken))
                Received.Add(item);
        }

        /// <summary>Consumes the stream, advancing virtual time by <paramref name="step"/> whenever the code waits.</summary>
        public Task RunAsync(StreamRequestHandlerDelegate<int> next, TimeSpan? step = null)
            => Time.RunAsync(ConsumeAsync(next, Ct), step ?? TimeSpan.FromSeconds(1));

        public double EfficiencyScore()
        {
            var entry = Log.Single("Final streaming resource assessment");
            var match = Regex.Match(entry.Message, @"ResourceEfficiencyScore = ([0-9.,E+-]+)");
            Assert.True(match.Success, entry.Message);
            return double.Parse(match.Groups[1].Value, CultureInfo.CurrentCulture);
        }

        private static async IAsyncEnumerable<int> Items(int count, Func<int, CancellationToken, Task>? beforeItem,
            [EnumeratorCancellation] CancellationToken ct)
        {
            for (var i = 1; i <= count; i++)
            {
                if (beforeItem is not null) await beforeItem(i, ct);
                yield return i;
            }
        }
    }

    [Fact]
    public async Task Healthy_stream_passes_items_through_and_scores_full_efficiency()
    {
        var f = new Fixture();
        f.Gc.TotalMemory = 100 * Mb;

        // Five items over one virtual second: 5 items/s, no memory growth
        await f.RunAsync(f.Source(5, (i, ct) => i == 1 ? f.Delay(TimeSpan.FromSeconds(1), ct) : Task.CompletedTask));

        Assert.Equal([1, 2, 3, 4, 5], f.Received);
        Assert.Empty(f.Contexts);
        Assert.Equal(0, f.Gc.CollectCalls);
        Assert.True(f.Log.Contains(LogLevel.Information, "Starting streaming resource management for ResourceStreamRequest"));
        Assert.True(f.Log.Contains(LogLevel.Information, "Items processed: 5, Final memory: 100MB"));
        Assert.Equal(100, f.EfficiencyScore());
    }

    [Fact]
    public async Task Empty_stream_completes_with_final_assessment()
    {
        var f = new Fixture();

        await f.ConsumeAsync(f.Source(0), Ct);

        Assert.Empty(f.Received);
        Assert.Contains("ItemsProcessed = 0", f.Log.Single("Final streaming resource assessment").Message);
    }

    [Fact]
    public async Task Stream_finishing_in_no_measurable_time_is_not_penalised_for_low_throughput()
    {
        // Regression: a duration of zero made the throughput 0 items/s, so the fastest possible stream
        // lost the full 20-point low-throughput penalty and scored 80.
        var f = new Fixture();

        await f.ConsumeAsync(f.Source(5), Ct);

        Assert.Contains("TotalDurationMinutes = 0,", f.Log.Single("Final streaming resource assessment").Message);
        Assert.Equal(100, f.EfficiencyScore());
    }

    [Fact]
    public async Task Efficiency_score_penalises_memory_per_item_total_growth_and_low_throughput()
    {
        var f = new Fixture(o => o.MaxMemoryThresholdBytes = long.MaxValue);

        // 10 items over 100s (0.1 items/s), each adding 30MB (300MB total growth)
        await f.RunAsync(f.Source(10, async (i, ct) =>
        {
            if (i == 1) await f.Delay(TimeSpan.FromSeconds(100), ct);
            f.Gc.TotalMemory += 30 * Mb;
        }), TimeSpan.FromSeconds(100));

        // 100 - 30 (memory per item, capped) - 20 ((300MB - 100MB) / 10) - 18 ((1 - 0.1) * 20)
        Assert.Equal(32, f.EfficiencyScore(), 6);
    }

    [Fact]
    public async Task Periodic_checks_log_details_and_flag_high_gc_activity_only_over_a_full_minute()
    {
        var f = new Fixture(o =>
        {
            o.MonitoringIntervalSeconds = 30;
            o.CollectDetailedMemoryStats = true;
        });
        var waits = new Dictionary<int, (int Seconds, int Gen0)>
        {
            [2] = (30, 0),  // check 1: records the GC baseline
            [3] = (30, 20), // check 2: +20 collections but only 30s apart -> no warning
            [4] = (60, 40), // check 3: +20 collections in one minute -> warning
            [5] = (60, 40), // check 4: no new collections -> no warning
        };

        await f.RunAsync(f.Source(5, async (i, ct) =>
        {
            if (!waits.TryGetValue(i, out var wait)) return;
            f.Gc.SetCollectionCount(0, wait.Gen0);
            await f.Delay(TimeSpan.FromSeconds(wait.Seconds), ct);
        }), TimeSpan.FromSeconds(30));

        Assert.Equal(4, f.Log.Count(LogLevel.Debug, "Periodic resource check for streaming session"));
        Assert.Equal(4, f.Log.Count(LogLevel.Debug, "Detailed streaming memory stats"));
        var warning = f.Log.Single("High garbage collection activity");
        Assert.Contains("20 collections in 1.0 minutes", warning.Message.Replace(',', '.'));
        Assert.False(f.Log.Contains(LogLevel.Warning, "High memory consumption per item"));
    }

    [Fact]
    public async Task Periodic_check_flags_high_memory_per_item_after_a_thousand_items()
    {
        var f = new Fixture(o => o.MonitoringIntervalSeconds = 1);

        await f.RunAsync(f.Source(1003, async (i, ct) =>
        {
            if (i == 1003) f.Gc.TotalMemory += 2 * Mb; // ~2KB per item at the third check
            if (i >= 1002) await f.Delay(TimeSpan.FromSeconds(1), ct);
        }));

        Assert.Equal(1003, f.Received.Count);
        Assert.Equal(2, f.Log.Count(LogLevel.Debug, "Periodic resource check for streaming session"));
        Assert.Equal(1, f.Log.Count(LogLevel.Warning, "High memory consumption per item"));
    }

    [Fact]
    public async Task Conservative_pressure_at_the_thousandth_item_collects_generation_zero_optimized()
    {
        var f = new Fixture(o =>
        {
            o.CleanupStrategy = ResourceCleanupStrategy.Conservative;
            o.AutoTriggerGarbageCollection = true;
        });
        f.Gc.TotalMemory = 600 * Mb;

        await f.RunAsync(f.Source(1000));

        Assert.Equal(1000, f.Received.Count);
        Assert.Equal([(0, GCCollectionMode.Optimized, true)], f.Gc.GenerationCollects);
        Assert.Equal(1, f.Gc.WaitForPendingFinalizersCalls);
        Assert.True(f.Log.Contains(LogLevel.Warning, "Current memory 600MB exceeds threshold 512MB"));
        Assert.True(f.Log.Contains(LogLevel.Debug, "Conservative streaming cleanup applied"));
        Assert.True(f.Log.Contains(LogLevel.Debug, "Custom streaming cleanup action executed"));

        var context = Assert.Single(f.Contexts);
        // Regression: the context used to report the memory of the last periodic check (0 when none ran yet)
        Assert.Equal(600 * Mb, context.CurrentMemoryUsage);
        Assert.Equal(600 * Mb, context.BaselineMemoryUsage);
        Assert.Equal(typeof(ResourceStreamRequest), context.CurrentRequestType);
        Assert.Equal(1000L, context.Properties["ItemsProcessed"]);
        Assert.Equal(TimeSpan.Zero, context.Properties["StreamDuration"]);
        Assert.Equal(f.Time.Start.UtcDateTime, context.PressureDetectedAt);
    }

    [Fact]
    public async Task Conservative_pressure_without_auto_gc_does_not_collect()
    {
        var f = new Fixture(o => o.AutoTriggerGarbageCollection = false);
        f.Gc.TotalMemory = 600 * Mb;

        await f.RunAsync(f.Source(1000));

        Assert.Equal(0, f.Gc.CollectCalls);
        Assert.Equal(1, f.Gc.WaitForPendingFinalizersCalls);
        Assert.Single(f.Contexts);
    }

    [Fact]
    public async Task Balanced_pressure_on_a_short_stream_collects_generations_zero_and_one()
    {
        var f = new Fixture(o =>
        {
            o.CleanupStrategy = ResourceCleanupStrategy.Balanced;
            o.AutoTriggerGarbageCollection = true;
            o.ForceFullGarbageCollection = true;
        });
        f.Gc.TotalMemory = 600 * Mb;
        f.Gc.MemoryAfterCollect = 450 * Mb;

        await f.RunAsync(f.Source(1000));

        Assert.Equal([(0, GCCollectionMode.Optimized, true), (1, GCCollectionMode.Optimized, true)], f.Gc.GenerationCollects);
        Assert.True(f.Log.Contains(LogLevel.Debug, "Balanced streaming cleanup applied"));
        Assert.True(f.Log.Contains(LogLevel.Information, "Memory reclaimed: 150MB"));
        Assert.Equal(0, f.Gc.LohCompactionRequests); // the stream has not been running for 10 minutes yet
    }

    [Fact]
    public async Task Balanced_pressure_on_a_long_running_stream_also_requests_loh_compaction()
    {
        var f = new Fixture(o =>
        {
            o.CleanupStrategy = ResourceCleanupStrategy.Balanced;
            o.AutoTriggerGarbageCollection = true;
            o.ForceFullGarbageCollection = true;
            o.MonitoringIntervalSeconds = int.MaxValue;
        });
        f.Gc.TotalMemory = 600 * Mb;

        await f.RunAsync(f.Source(1000, (i, ct) => i == 1000 ? f.Delay(TimeSpan.FromMinutes(11), ct) : Task.CompletedTask),
            TimeSpan.FromMinutes(11));

        Assert.Equal([0, 1], f.Gc.GenerationCollects.Select(c => c.Generation));
        Assert.Equal(TimeSpan.FromMinutes(11), Assert.Single(f.Contexts).Properties["StreamDuration"]);
        Assert.Equal(1, f.Gc.LohCompactionRequests);
    }

    [Fact]
    public async Task Aggressive_pressure_forces_a_full_blocking_collection()
    {
        var f = new Fixture(o =>
        {
            o.CleanupStrategy = ResourceCleanupStrategy.Aggressive;
            o.AutoTriggerGarbageCollection = true;
        });
        f.Gc.TotalMemory = 600 * Mb;

        await f.RunAsync(f.Source(1000));

        Assert.Equal(
            [(0, GCCollectionMode.Optimized, true), (1, GCCollectionMode.Optimized, true), (2, GCCollectionMode.Forced, true)],
            f.Gc.GenerationCollects);
        Assert.Equal(4, f.Gc.CollectCalls);
        Assert.Equal(2, f.Gc.WaitForPendingFinalizersCalls);
        Assert.True(f.Log.Contains(LogLevel.Warning, "Aggressive streaming cleanup applied"));
    }

    [Fact]
    public async Task Aggressive_pressure_without_auto_gc_only_waits_for_finalizers()
    {
        var f = new Fixture(o =>
        {
            o.CleanupStrategy = ResourceCleanupStrategy.Aggressive;
            o.AutoTriggerGarbageCollection = false;
        });
        f.Gc.TotalMemory = 600 * Mb;

        await f.RunAsync(f.Source(1000));

        Assert.Equal(0, f.Gc.CollectCalls);
        Assert.Equal(1, f.Gc.WaitForPendingFinalizersCalls);
        Assert.True(f.Log.Contains(LogLevel.Warning, "Aggressive streaming cleanup applied"));
    }

    [Fact]
    public async Task Failing_custom_cleanup_action_is_logged_and_the_stream_continues()
    {
        var f = new Fixture(o => o.CustomCleanupAction = _ => throw new InvalidOperationException("cleanup broke"));
        f.Gc.TotalMemory = 600 * Mb;

        await f.RunAsync(f.Source(1001));

        Assert.Equal(1001, f.Received.Count);
        var error = Assert.Single(f.Log.Entries, e => e.Level == LogLevel.Error);
        Assert.Equal("cleanup broke", error.Exception!.Message);
    }

    [Fact]
    public async Task High_growth_rate_triggers_cleanup_below_the_memory_threshold()
    {
        var f = new Fixture(o => o.MemoryGrowthRateThresholdBytesPerSecond = 10 * Mb);
        f.Gc.TotalMemory = 100 * Mb;

        await f.RunAsync(f.Source(1000, async (i, ct) =>
        {
            if (i != 500) return;
            await f.Delay(TimeSpan.FromSeconds(1), ct);
            f.Gc.TotalMemory += 20 * Mb;
        }));

        Assert.True(f.Log.Contains(LogLevel.Warning, "High memory growth rate detected"));
        Assert.False(f.Log.Contains(LogLevel.Warning, "exceeds threshold 512MB"));
        var context = Assert.Single(f.Contexts);
        Assert.Equal(120 * Mb, context.CurrentMemoryUsage);
        // Regression: the context used to carry the growth rate of the last periodic check (none ran here)
        Assert.Equal(20 * Mb, context.MemoryGrowthRate);
    }

    [Fact]
    public async Task Upstream_failure_is_rethrown_after_cleanup()
    {
        var f = new Fixture(o => o.AutoTriggerGarbageCollection = true);
        var boom = new InvalidOperationException("upstream failed");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => f.RunAsync(f.Source(3, (i, _) =>
            i == 3 ? throw boom : Task.CompletedTask)));

        Assert.Same(boom, thrown);
        Assert.Equal([1, 2], f.Received);
        Assert.Equal([(0, GCCollectionMode.Default, true)], f.Gc.GenerationCollects);
        var error = Assert.Single(f.Log.Entries, e => e.Level == LogLevel.Error);
        Assert.Same(boom, error.Exception);
        Assert.Contains("Items processed: 2", error.Message);
    }

    [Fact]
    public async Task Caller_cancellation_ends_the_stream_and_cleans_up()
    {
        var f = new Fixture(o => o.AutoTriggerGarbageCollection = true);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var never = new TaskCompletionSource();

        var consume = f.ConsumeAsync(f.Source(2, (i, ct) => i == 2 ? never.Task.WaitAsync(ct) : Task.CompletedTask), cts.Token);
        await TestTimeProvider.WaitUntilAsync(() => f.Received.Count == 1, "first item");
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => consume);
        await f.Time.AdvanceWhenWaitingAsync(TimeSpan.FromMilliseconds(50)); // cleanup's gen 0 GC pause
        await f.Log.WaitForAsync(LogLevel.Information, "cancelled for session");

        Assert.Contains("after processing 1 items", f.Log.Single("cancelled for session").Message);
        Assert.Equal([(0, GCCollectionMode.Default, true)], f.Gc.GenerationCollects);
    }

    [Fact]
    public async Task Consumer_leaving_early_cancels_the_upstream_stream()
    {
        // Regression: the background producer used the caller's token only, so a consumer that stopped
        // enumerating left it draining the upstream (possibly endless) stream into an unbounded channel.
        var f = new Fixture();
        var never = new TaskCompletionSource();

        await foreach (var item in f.Behavior.HandleAsync(new ResourceStreamRequest(),
                           f.Source(3, (i, ct) => i == 3 ? never.Task.WaitAsync(ct) : Task.CompletedTask), Ct))
        {
            if (item == 2) break;
        }

        await f.Log.WaitForAsync(LogLevel.Information, "cancelled for session");
        Assert.Equal(0, f.Gc.CollectCalls);
    }

    [Fact]
    public async Task Unknown_cleanup_strategy_applies_no_gc_but_still_runs_the_custom_action()
    {
        var f = new Fixture(o =>
        {
            o.CleanupStrategy = (ResourceCleanupStrategy)99;
            o.AutoTriggerGarbageCollection = true;
        });
        f.Gc.TotalMemory = 600 * Mb;

        await f.RunAsync(f.Source(1000));

        Assert.Equal(0, f.Gc.CollectCalls);
        Assert.Equal(0, f.Gc.WaitForPendingFinalizersCalls);
        Assert.Single(f.Contexts);
    }

    [Fact]
    public async Task Zero_monitoring_interval_checks_every_item_including_at_stream_start()
    {
        var f = new Fixture(o =>
        {
            o.MonitoringIntervalSeconds = 0;
            o.CollectDetailedMemoryStats = true;
        });

        await f.ConsumeAsync(f.Source(2), Ct);

        Assert.Equal(2, f.Log.Count(LogLevel.Debug, "Periodic resource check for streaming session"));
        Assert.True(f.Log.Contains(LogLevel.Debug, "ItemsPerSecond = 0"));
    }

    [Fact]
    public async Task Defaults_to_the_system_clock_and_garbage_collector()
    {
        // Thresholds no real process can reach: the real providers are only read, never waited on
        var options = new StreamingResourceManagementOptions
        {
            MaxMemoryThresholdBytes = long.MaxValue,
            MemoryGrowthRateThresholdBytesPerSecond = long.MaxValue
        };
        var behavior = new StreamingResourceManagementBehavior<ResourceStreamRequest, int>(
            NullLogger<StreamingResourceManagementBehavior<ResourceStreamRequest, int>>.Instance, options);
        var f = new Fixture();

        Assert.Equal([1, 2, 3], await behavior.HandleAsync(new ResourceStreamRequest(), f.Source(3), Ct).ToListAsync(Ct));
    }

    [Fact]
    public void Constructor_rejects_null_arguments()
    {
        var logger = NullLogger<StreamingResourceManagementBehavior<ResourceStreamRequest, int>>.Instance;

        Assert.Throws<ArgumentNullException>("logger",
            () => new StreamingResourceManagementBehavior<ResourceStreamRequest, int>(null!, new StreamingResourceManagementOptions()));
        Assert.Throws<ArgumentNullException>("options",
            () => new StreamingResourceManagementBehavior<ResourceStreamRequest, int>(logger, null!));
    }
}

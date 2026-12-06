using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.ResourceManagement.Behaviors;
using FS.Mediator.Features.ResourceManagement.Models;
using FS.Mediator.Features.ResourceManagement.Models.Enums;
using FS.Mediator.Features.ResourceManagement.Models.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.ResourceManagement;

/// <summary>
/// Tests for <see cref="ResourceManagementBehavior{TRequest,TResponse}"/>. The behavior keeps static state per
/// closed generic type (active sessions, last global maintenance), so every test uses its own request type.
/// </summary>
public class ResourceManagementBehaviorTests
{
    private const long Mb = 1_000_000;
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Quiet;
    private sealed record QuietUntracked;
    private sealed record ConservativeAuto;
    private sealed record ConservativeManual;
    private sealed record BalancedFull;
    private sealed record BalancedPartial;
    private sealed record AggressiveAuto;
    private sealed record AggressiveManualTracked;
    private sealed record AggressiveManualUntracked;
    private sealed record CustomActionFails;
    private sealed record GrowthRate;
    private sealed record Failing;
    private sealed record Detailed;
    private sealed record StaleSessions;
    private sealed record FreshSessions;
    private sealed record NullArgs;
    private sealed record UnknownStrategy;
    private sealed record SystemProviders;

    private sealed class Fixture<TRequest> where TRequest : notnull
    {
        public TestTimeProvider Time { get; } = new();
        public FakeGarbageCollector Gc { get; } = new();
        public LogCapture Log { get; } = new();
        public List<ResourcePressureContext> Contexts { get; } = [];
        public ResourceManagementOptions Options { get; }
        public ResourceManagementBehavior<TRequest, int> Behavior { get; }

        public Fixture(Action<ResourceManagementOptions>? configure = null)
        {
            Options = new ResourceManagementOptions { CustomCleanupAction = Contexts.Add };
            configure?.Invoke(Options);
            Behavior = new ResourceManagementBehavior<TRequest, int>(
                Log.For<ResourceManagementBehavior<TRequest, int>>(), Options, Time, Gc);
        }

        public Task<int> Handle(TRequest request, RequestHandlerDelegate<int>? next = null)
            => Behavior.HandleAsync(request, next ?? (_ => Task.FromResult(42)), Ct);

        public Task<int> Run(TRequest request, RequestHandlerDelegate<int>? next = null, TimeSpan? step = null)
            => Time.RunAsync(Handle(request, next), step ?? Step);
    }

    [Fact]
    public async Task No_pressure_passes_the_response_through_without_cleanup()
    {
        var f = new Fixture<Quiet>();
        f.Gc.TotalMemory = 100 * Mb;

        Assert.Equal(42, await f.Handle(new Quiet()));

        Assert.Empty(f.Contexts);
        Assert.Equal(0, f.Gc.CollectCalls);
        Assert.Equal(0, f.Gc.WaitForPendingFinalizersCalls);
        Assert.True(f.Log.Contains(LogLevel.Debug, "Starting resource monitoring for Quiet"));
        Assert.False(f.Log.Contains(LogLevel.Warning, "Resource pressure detected"));
    }

    [Fact]
    public async Task No_pressure_without_disposable_tracking_skips_session_cleanup()
    {
        var f = new Fixture<QuietUntracked>(o => o.EnableDisposableResourceTracking = false);

        Assert.Equal(42, await f.Handle(new QuietUntracked()));

        Assert.False(f.Log.Contains(LogLevel.Debug, "Session cleanup completed"));
    }

    [Fact]
    public async Task Conservative_with_auto_gc_collects_generation_zero_at_both_checkpoints()
    {
        var f = new Fixture<ConservativeAuto>(o =>
        {
            o.CleanupStrategy = ResourceCleanupStrategy.Conservative;
            o.AutoTriggerGarbageCollection = true;
        });
        f.Gc.TotalMemory = 600 * Mb;

        Assert.Equal(42, await f.Run(new ConservativeAuto()));

        Assert.Equal([(0, GCCollectionMode.Default, true), (0, GCCollectionMode.Default, true)], f.Gc.GenerationCollects);
        Assert.Equal(2, f.Gc.WaitForPendingFinalizersCalls);
        Assert.Equal(2, f.Log.Count(LogLevel.Warning, "Resource pressure detected"));
        Assert.Equal(2, f.Log.Count(LogLevel.Information, "Applying Conservative cleanup strategy"));
        Assert.Equal(2, f.Log.Count(LogLevel.Debug, "Custom cleanup action executed successfully"));

        Assert.Equal(["Pre-execution", "Post-execution"], f.Contexts.Select(c => c.Properties["Checkpoint"]));
        var pre = f.Contexts[0];
        Assert.Equal(600 * Mb, pre.CurrentMemoryUsage);
        Assert.Equal(600 * Mb, pre.BaselineMemoryUsage);
        Assert.Equal(0, pre.MemoryGrowthRate);
        Assert.Equal(typeof(ConservativeAuto), pre.CurrentRequestType);
        Assert.Equal(f.Time.Start.UtcDateTime, pre.PressureDetectedAt);
        Assert.Equal(TimeSpan.Zero, pre.Properties["RequestDuration"]);
        Assert.IsType<string>(pre.Properties["SessionId"]);
        // Pre-execution pressure handling waited 50ms (gen 0 GC) + 100ms (settle) of virtual time
        Assert.Equal(f.Time.Start.UtcDateTime.AddSeconds(2), f.Contexts[1].PressureDetectedAt);
    }

    [Fact]
    public async Task Conservative_without_auto_gc_only_waits_for_finalizers()
    {
        var f = new Fixture<ConservativeManual>(o => o.AutoTriggerGarbageCollection = false);
        f.Gc.TotalMemory = 600 * Mb;
        f.Gc.MemoryAfterCollect = 1; // would show up if any collection ran

        Assert.Equal(42, await f.Run(new ConservativeManual()));

        Assert.Equal(0, f.Gc.CollectCalls);
        Assert.Equal(2, f.Gc.WaitForPendingFinalizersCalls);
        Assert.Equal(2, f.Log.Count(LogLevel.Information, "Memory reclaimed: 0MB"));
    }

    [Fact]
    public async Task Balanced_with_full_gc_collects_generations_zero_and_one()
    {
        var f = new Fixture<BalancedFull>(o =>
        {
            o.CleanupStrategy = ResourceCleanupStrategy.Balanced;
            o.AutoTriggerGarbageCollection = true;
            o.ForceFullGarbageCollection = true;
        });
        f.Gc.TotalMemory = 600 * Mb;
        f.Gc.MemoryAfterCollect = 300 * Mb;

        Assert.Equal(42, await f.Run(new BalancedFull()));

        // The pre-execution cleanup brings memory under the threshold, so the post-execution check is clean
        Assert.Equal([0, 1], f.Gc.GenerationCollects.Select(c => c.Generation));
        Assert.Equal(1, f.Log.Count(LogLevel.Debug, "Balanced cleanup applied"));
        Assert.True(f.Log.Contains(LogLevel.Information, "Memory reclaimed: 300MB"));
        Assert.Equal("Pre-execution", Assert.Single(f.Contexts).Properties["Checkpoint"]);
    }

    [Fact]
    public async Task Balanced_without_auto_gc_does_not_collect()
    {
        var f = new Fixture<BalancedPartial>(o =>
        {
            o.CleanupStrategy = ResourceCleanupStrategy.Balanced;
            o.AutoTriggerGarbageCollection = false;
        });
        f.Gc.TotalMemory = 600 * Mb;

        Assert.Equal(42, await f.Run(new BalancedPartial()));

        Assert.Equal(0, f.Gc.CollectCalls);
        Assert.Equal(2, f.Log.Count(LogLevel.Debug, "Balanced cleanup applied"));
    }

    [Fact]
    public async Task Aggressive_with_auto_gc_runs_full_collections()
    {
        var f = new Fixture<AggressiveAuto>(o =>
        {
            o.CleanupStrategy = ResourceCleanupStrategy.Aggressive;
            o.AutoTriggerGarbageCollection = true;
        });
        f.Gc.TotalMemory = 600 * Mb;

        Assert.Equal(42, await f.Run(new AggressiveAuto()));

        // Per checkpoint: gen 0 + gen 1 (balanced) and two full collections
        Assert.Equal([0, 1, 0, 1], f.Gc.GenerationCollects.Select(c => c.Generation));
        Assert.Equal(8, f.Gc.CollectCalls);
        Assert.Equal(4, f.Gc.WaitForPendingFinalizersCalls);
        Assert.Equal(2, f.Log.Count(LogLevel.Debug, "Aggressive cleanup applied"));
    }

    [Fact]
    public async Task Aggressive_without_auto_gc_still_sweeps_tracked_disposables()
    {
        var f = new Fixture<AggressiveManualTracked>(o =>
        {
            o.CleanupStrategy = ResourceCleanupStrategy.Aggressive;
            o.AutoTriggerGarbageCollection = false;
            o.EnableDisposableResourceTracking = true;
        });
        f.Gc.TotalMemory = 600 * Mb;

        Assert.Equal(42, await f.Run(new AggressiveManualTracked()));

        Assert.Equal(0, f.Gc.CollectCalls);
        Assert.Equal(2, f.Log.Count(LogLevel.Debug, "Aggressive cleanup applied"));
        Assert.False(f.Log.Contains(LogLevel.Information, "abandoned disposable resources"));
    }

    [Fact]
    public async Task Aggressive_without_tracking_skips_disposable_sweep()
    {
        var f = new Fixture<AggressiveManualUntracked>(o =>
        {
            o.CleanupStrategy = ResourceCleanupStrategy.Aggressive;
            o.EnableDisposableResourceTracking = false;
        });
        f.Gc.TotalMemory = 600 * Mb;

        Assert.Equal(42, await f.Run(new AggressiveManualUntracked()));

        Assert.Equal(2, f.Log.Count(LogLevel.Debug, "Aggressive cleanup applied"));
    }

    [Fact]
    public async Task Failing_custom_cleanup_action_is_logged_and_does_not_fail_the_request()
    {
        var f = new Fixture<CustomActionFails>(o => o.CustomCleanupAction = _ => throw new InvalidOperationException("cleanup broke"));
        f.Gc.TotalMemory = 600 * Mb;

        Assert.Equal(42, await f.Run(new CustomActionFails()));

        var errors = f.Log.Entries.Where(e => e.Level == LogLevel.Error).ToList();
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Equal("cleanup broke", e.Exception!.Message));
    }

    [Fact]
    public async Task High_growth_rate_triggers_cleanup_below_the_memory_threshold()
    {
        var f = new Fixture<GrowthRate>(o => o.MemoryGrowthRateThresholdBytesPerSecond = 10 * Mb);
        f.Gc.TotalMemory = 100 * Mb;

        var response = await f.Run(new GrowthRate(), async ct =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2), f.Time, ct);
            f.Gc.TotalMemory += 50 * Mb;
            return 7;
        });

        Assert.Equal(7, response);
        var context = Assert.Single(f.Contexts);
        Assert.Equal("Post-execution", context.Properties["Checkpoint"]);
        Assert.Equal(150 * Mb, context.CurrentMemoryUsage);
        Assert.Equal(100 * Mb, context.BaselineMemoryUsage);
        Assert.Equal(25 * Mb, context.MemoryGrowthRate);
        Assert.Equal(TimeSpan.FromSeconds(2), context.Properties["RequestDuration"]);
    }

    [Fact]
    public async Task Handler_failure_is_rethrown_after_a_post_exception_check()
    {
        var f = new Fixture<Failing>();
        f.Gc.TotalMemory = 600 * Mb;
        var boom = new InvalidOperationException("handler failed");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.Run(new Failing(), _ => throw boom));

        Assert.Same(boom, thrown);
        Assert.Equal(["Pre-execution", "Post-exception"], f.Contexts.Select(c => c.Properties["Checkpoint"]));
        Assert.True(f.Log.Contains(LogLevel.Warning, "Request Failing failed in session"));
    }

    [Fact]
    public async Task Detailed_memory_stats_are_logged_at_every_checkpoint()
    {
        var f = new Fixture<Detailed>(o => o.CollectDetailedMemoryStats = true);
        f.Gc.TotalMemory = 100 * Mb;
        f.Gc.SetCollectionCount(0, 3);

        Assert.Equal(42, await f.Handle(new Detailed()));

        Assert.Equal(2, f.Log.Count(LogLevel.Debug, "Detailed memory stats for session"));
        // The forced collection behind TotalMemoryWithGCMB runs before the generation counts are read
        Assert.True(f.Log.Contains(LogLevel.Debug, "Gen0Collections = 4"));
        // GetTotalMemory(forceFullCollection: true) is part of the detailed stats
        Assert.Equal(2, f.Gc.CollectCalls);
    }

    [Fact]
    public async Task Global_maintenance_removes_sessions_older_than_ten_minutes()
    {
        var f = new Fixture<StaleSessions>(o => o.MonitoringIntervalSeconds = 30);

        var response = await f.Run(new StaleSessions(), async ct =>
        {
            await Task.Delay(TimeSpan.FromMinutes(11), f.Time, ct);
            return 1;
        }, TimeSpan.FromMinutes(11));

        Assert.Equal(1, response);
        var maintenance = f.Log.Single("Global maintenance performed");
        Assert.Contains("0 active sessions, 1 sessions cleaned up", maintenance.Message);
    }

    [Fact]
    public async Task Global_maintenance_runs_once_per_interval_and_keeps_recent_sessions()
    {
        var f = new Fixture<FreshSessions>(o => o.MonitoringIntervalSeconds = 30);
        RequestHandlerDelegate<int> slow = async ct =>
        {
            await Task.Delay(TimeSpan.FromSeconds(31), f.Time, ct);
            return 1;
        };

        await f.Run(new FreshSessions(), slow, TimeSpan.FromSeconds(31));
        await f.Handle(new FreshSessions()); // within the interval: no second maintenance

        var maintenance = f.Log.Single("Global maintenance performed");
        Assert.Contains("1 active sessions, 0 sessions cleaned up", maintenance.Message);
    }

    [Fact]
    public async Task Unknown_cleanup_strategy_applies_no_gc_but_still_runs_the_custom_action()
    {
        var f = new Fixture<UnknownStrategy>(o =>
        {
            o.CleanupStrategy = (ResourceCleanupStrategy)99;
            o.AutoTriggerGarbageCollection = true;
        });
        f.Gc.TotalMemory = 600 * Mb;

        Assert.Equal(42, await f.Run(new UnknownStrategy()));

        Assert.Equal(0, f.Gc.CollectCalls);
        Assert.Equal(0, f.Gc.WaitForPendingFinalizersCalls);
        Assert.Equal(2, f.Contexts.Count);
    }

    [Fact]
    public async Task Defaults_to_the_system_clock_and_garbage_collector()
    {
        // Thresholds no real process can reach: the real providers are only read, never waited on
        var options = new ResourceManagementOptions
        {
            MaxMemoryThresholdBytes = long.MaxValue,
            MemoryGrowthRateThresholdBytesPerSecond = long.MaxValue
        };
        var behavior = new ResourceManagementBehavior<SystemProviders, int>(
            NullLogger<ResourceManagementBehavior<SystemProviders, int>>.Instance, options);

        Assert.Equal(42, await behavior.HandleAsync(new SystemProviders(), _ => Task.FromResult(42), Ct));
    }

    [Fact]
    public void Constructor_rejects_null_arguments()
    {
        var logger = NullLogger<ResourceManagementBehavior<NullArgs, int>>.Instance;

        Assert.Throws<ArgumentNullException>("logger", () => new ResourceManagementBehavior<NullArgs, int>(null!, new ResourceManagementOptions()));
        Assert.Throws<ArgumentNullException>("options", () => new ResourceManagementBehavior<NullArgs, int>(logger, null!));
    }
}

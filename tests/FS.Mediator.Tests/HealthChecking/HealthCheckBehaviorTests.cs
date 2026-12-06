using System.Runtime.CompilerServices;
using FS.Mediator.Features.HealthChecking.Behaviors.Streaming.Diagnostics;
using FS.Mediator.Features.HealthChecking.Models;
using FS.Mediator.Features.HealthChecking.Models.Enums;
using FS.Mediator.Features.HealthChecking.Models.Options;
using FS.Mediator.Features.HealthChecking.Services;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Tests.ResourceManagement;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Tests.HealthChecking;

public sealed record HealthStreamRequest : IStreamRequest<int>;

/// <summary>Reporter that records what the behavior reports, optionally reacting to health reports.</summary>
public sealed class RecordingHealthReporter : IStreamHealthReporter
{
    private readonly object _gate = new();

    public List<(StreamHealthStatus Status, long Items)> Reports { get; } = [];
    public List<(StreamHealthStatus Status, HealthWarning Warning)> CriticalIssues { get; } = [];
    public StreamHealthMetrics? LastMetrics { get; private set; }
    public Action<StreamHealthMetrics>? OnReport { get; set; }
    public Exception? CriticalIssueFailure { get; set; }

    public Task ReportHealthAsync(StreamHealthMetrics metrics, CancellationToken cancellationToken = default)
    {
        OnReport?.Invoke(metrics);
        lock (_gate)
        {
            LastMetrics = metrics;
            Reports.Add((metrics.HealthStatus, metrics.TotalItems));
        }
        return Task.CompletedTask;
    }

    public Task ReportCriticalIssueAsync(StreamHealthMetrics metrics, HealthWarning warning, CancellationToken cancellationToken = default)
    {
        if (CriticalIssueFailure is { } failure) throw failure;
        lock (_gate)
        {
            LastMetrics = metrics;
            CriticalIssues.Add((metrics.HealthStatus, warning));
        }
        return Task.CompletedTask;
    }
}

/// <summary>
/// Tests for <see cref="HealthCheckBehavior{TRequest,TResponse}"/> driven by a scripted upstream stream,
/// virtual time and a fake garbage collector.
/// </summary>
public class HealthCheckBehaviorTests
{
    private const long Mb = 1_000_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Fixture
    {
        public TestTimeProvider Time { get; } = new();
        public FakeGarbageCollector Gc { get; } = new();
        public LogCapture Log { get; } = new();
        public RecordingHealthReporter Reporter { get; } = new();
        public List<int> Received { get; } = [];
        public HealthCheckBehaviorOptions Options { get; } = new();
        public HealthCheckBehavior<HealthStreamRequest, int> Behavior { get; }

        public Fixture(Action<HealthCheckBehaviorOptions>? configure = null)
        {
            configure?.Invoke(Options);
            Behavior = new HealthCheckBehavior<HealthStreamRequest, int>(
                Log.For<HealthCheckBehavior<HealthStreamRequest, int>>(), Options, Reporter, Time, Gc);
        }

        /// <summary>
        /// Upstream of <paramref name="count"/> items; <paramref name="beforeItem"/> runs before item i (1-based) and
        /// <paramref name="afterLast"/> after the last item, before the stream completes.
        /// </summary>
        public StreamRequestHandlerDelegate<int> Source(int count, Func<int, CancellationToken, Task>? beforeItem = null,
            Func<CancellationToken, Task>? afterLast = null)
            => ct => Items(count, beforeItem, afterLast, ct);

        public Task Delay(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, Time, ct);

        public async Task ConsumeAsync(StreamRequestHandlerDelegate<int> next, CancellationToken cancellationToken)
        {
            await foreach (var item in Behavior.HandleAsync(new HealthStreamRequest(), next, cancellationToken))
                Received.Add(item);
        }

        /// <summary>
        /// Consumes the stream, advancing virtual time by <paramref name="step"/> whenever the upstream waits on a timer.
        /// The behavior's stall-detection timer is armed for the whole stream, so time only moves once a second timer
        /// (the upstream's delay) is pending as well.
        /// </summary>
        public async Task RunAsync(StreamRequestHandlerDelegate<int> next, TimeSpan? step = null)
        {
            var consume = ConsumeAsync(next, Ct);
            while (!consume.IsCompleted)
            {
                await TestTimeProvider.WaitUntilAsync(() => consume.IsCompleted || Time.ActiveTimers > 1, "stream completion or an upstream timer");
                if (!consume.IsCompleted) Time.Advance(step ?? TimeSpan.FromSeconds(1));
            }

            await consume;
        }

        // Stall checks run inside Time.Advance on the test thread, so reading the list afterwards needs no locking
        public List<HealthWarning> StallIssues()
            => Reporter.CriticalIssues.Select(c => c.Warning).Where(w => w.Type == HealthWarningType.StreamStalled).ToList();

        private static async IAsyncEnumerable<int> Items(int count, Func<int, CancellationToken, Task>? beforeItem,
            Func<CancellationToken, Task>? afterLast, [EnumeratorCancellation] CancellationToken ct)
        {
            for (var i = 1; i <= count; i++)
            {
                if (beforeItem is not null) await beforeItem(i, ct);
                yield return i;
            }

            if (afterLast is not null) await afterLast(ct);
        }
    }

    [Fact]
    public async Task Healthy_stream_passes_items_through_and_sends_a_final_report()
    {
        var f = new Fixture();

        await f.ConsumeAsync(f.Source(5), Ct);

        Assert.Equal([1, 2, 3, 4, 5], f.Received);
        Assert.Equal([(StreamHealthStatus.Healthy, 5L)], f.Reporter.Reports);
        Assert.Empty(f.Reporter.CriticalIssues);
        Assert.Equal(nameof(HealthStreamRequest), f.Reporter.LastMetrics!.RequestTypeName);
        Assert.True(f.Log.Contains(LogLevel.Information, "Starting health monitoring for stream HealthStreamRequest"));
        Assert.True(f.Log.Contains(LogLevel.Information, "Final health report for stream"));
        Assert.True(f.Log.Contains(LogLevel.Information, "Final status: Healthy, Items processed: 5"));
        // The stall-detection timer does not outlive the stream
        Assert.Equal(0, f.Time.ActiveTimers);
    }

    [Fact]
    public async Task Empty_stream_sends_a_final_report_with_zero_error_rate()
    {
        var f = new Fixture();

        await f.ConsumeAsync(f.Source(0), Ct);

        Assert.Empty(f.Received);
        Assert.Equal([(StreamHealthStatus.Healthy, 0L)], f.Reporter.Reports);
        Assert.Contains("ErrorRate = 0", f.Log.Single("Final health report for stream").Message);
    }

    [Fact]
    public async Task Defaults_to_the_system_clock_and_garbage_collector()
    {
        var reporter = new RecordingHealthReporter();
        var behavior = new HealthCheckBehavior<HealthStreamRequest, int>(
            new LogCapture().For<HealthCheckBehavior<HealthStreamRequest, int>>(), new HealthCheckBehaviorOptions(), reporter);
        var f = new Fixture();

        Assert.Equal([1, 2, 3], await behavior.HandleAsync(new HealthStreamRequest(), f.Source(3), Ct).ToListAsync(Ct));
        // Status depends on real process memory, so only the report itself is asserted
        Assert.Equal(3L, Assert.Single(reporter.Reports).Items);
    }

    [Fact]
    public async Task Fast_stream_over_a_hundred_items_is_not_reported_as_low_throughput()
    {
        // Regression: throughput reads 0 during the first second, which used to be flagged as LowThroughput,
        // so every fast stream of more than 100 items finished with a Warning status.
        var f = new Fixture();

        await f.ConsumeAsync(f.Source(150), Ct);

        Assert.Equal([(StreamHealthStatus.Healthy, 150L)], f.Reporter.Reports);
        Assert.DoesNotContain(f.Reporter.LastMetrics!.HealthWarnings, w => w.Type == HealthWarningType.LowThroughput);
    }

    [Theory]
    [InlineData(1000.0, StreamHealthStatus.Warning)]
    [InlineData(1.0, StreamHealthStatus.Healthy)]
    public async Task Minimum_throughput_option_drives_the_low_throughput_warning(double minimum, StreamHealthStatus expected)
    {
        // Regression: the thresholds in HealthCheckBehaviorOptions used to be ignored in favour of hard-coded values
        var f = new Fixture(o => o.MinimumThroughputItemsPerSecond = minimum);

        // 102 items over 2 virtual seconds: 51 items/s
        await f.RunAsync(f.Source(102, (i, ct) => i == 102 ? f.Delay(TimeSpan.FromSeconds(2), ct) : Task.CompletedTask),
            TimeSpan.FromSeconds(2));

        Assert.Equal(expected, f.Reporter.Reports[^1].Status);
    }

    [Theory]
    [InlineData(10, StreamHealthStatus.Warning)]
    [InlineData(30, StreamHealthStatus.Healthy)]
    public async Task Stall_threshold_option_drives_the_stalled_warning(int stallSeconds, StreamHealthStatus expected)
    {
        var f = new Fixture(o => o.StallDetectionThresholdSeconds = stallSeconds);

        // The last item arrives, then the upstream takes 11 virtual seconds to complete
        await f.RunAsync(f.Source(1, afterLast: ct => f.Delay(TimeSpan.FromSeconds(11), ct)), TimeSpan.FromSeconds(11));

        Assert.Equal(expected, f.Reporter.Reports[^1].Status);
    }

    [Theory]
    [InlineData(10 * Mb, StreamHealthStatus.Warning)]
    [InlineData(100 * Mb, StreamHealthStatus.Healthy)]
    public async Task Memory_growth_option_drives_the_high_memory_warning(long threshold, StreamHealthStatus expected)
    {
        var f = new Fixture(o => o.MemoryGrowthThresholdBytes = threshold);

        await f.ConsumeAsync(f.Source(1, afterLast: _ =>
        {
            f.Gc.TotalMemory += 20 * Mb;
            return Task.CompletedTask;
        }), Ct);

        Assert.Equal(expected, f.Reporter.Reports[^1].Status);
    }

    [Fact]
    public async Task Periodic_health_check_reports_and_escalates_only_recent_critical_warnings()
    {
        var f = new Fixture(o =>
        {
            o.HealthCheckIntervalSeconds = 10;
            o.IncludeDetailedMemoryStats = true;
        });
        var injected = false;
        f.Reporter.OnReport = metrics =>
        {
            if (injected) return;
            injected = true;
            var now = f.Time.GetUtcNow().UtcDateTime;
            foreach (var type in new[]
                     {
                         HealthWarningType.ResourceExhaustion, HealthWarningType.HighErrorRate, HealthWarningType.StreamStalled,
                         HealthWarningType.PerformanceDegradation, HealthWarningType.HighMemoryUsage
                     })
            {
                metrics.HealthWarnings.Add(new HealthWarning { Type = type, Timestamp = now, Message = type.ToString() });
            }
            // Older than two check intervals: not escalated again
            metrics.HealthWarnings.Add(new HealthWarning { Type = HealthWarningType.StreamStalled, Timestamp = now.AddMinutes(-1), Message = "old" });
        };

        await f.RunAsync(f.Source(2, (i, ct) => i == 2 ? f.Delay(TimeSpan.FromSeconds(10), ct) : Task.CompletedTask),
            TimeSpan.FromSeconds(10));

        // One periodic report (at item 2) and the final report
        Assert.Equal([2L, 2L], f.Reporter.Reports.Select(r => r.Items));
        // HealthWarnings is a ConcurrentBag, so compare without relying on its enumeration order
        Assert.Equal(
            ["HighErrorRate", "ResourceExhaustion", "StreamStalled"],
            f.Reporter.CriticalIssues.Select(c => c.Warning.Message).Order(StringComparer.Ordinal));
        Assert.Equal(1, f.Log.Count(LogLevel.Debug, "Detailed memory statistics for stream"));
    }

    [Fact]
    public async Task Auto_gc_collects_only_when_memory_growth_exceeds_the_threshold()
    {
        var f = new Fixture(o =>
        {
            o.AutoTriggerGarbageCollection = true;
            o.MemoryGrowthThresholdBytes = 50 * Mb;
        });
        f.Gc.TotalMemory = 100 * Mb;
        f.Gc.MemoryAfterCollect = 110 * Mb;

        await f.RunAsync(f.Source(3, (i, _) =>
        {
            if (i == 2) f.Gc.TotalMemory = 180 * Mb;
            return Task.CompletedTask;
        }));

        Assert.Equal([1, 2, 3], f.Received);
        Assert.Equal(2, f.Gc.CollectCalls);
        Assert.Equal(1, f.Gc.WaitForPendingFinalizersCalls);
        Assert.True(f.Log.Contains(LogLevel.Warning, "80MB growth. Triggering garbage collection"));
        // Regression: the reclaimed amount used to be computed from two post-collection readings (always ~0)
        Assert.True(f.Log.Contains(LogLevel.Information, "Memory reclaimed: 70MB"));
    }

    [Fact]
    public async Task Upstream_failure_is_reported_as_critical_and_rethrown()
    {
        var f = new Fixture();
        var boom = new InvalidOperationException("upstream failed");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => f.ConsumeAsync(f.Source(3, (i, _) =>
            i == 3 ? throw boom : Task.CompletedTask), Ct));

        Assert.Same(boom, thrown);
        Assert.Equal([1, 2], f.Received);
        var (status, warning) = Assert.Single(f.Reporter.CriticalIssues);
        Assert.Equal(StreamHealthStatus.Failed, status);
        Assert.Equal(HealthWarningType.ErrorOccurred, warning.Type);
        Assert.Equal("Stream processing failed with unhandled exception", warning.Message);
        Assert.Contains("upstream failed", warning.Details);
        Assert.NotNull(warning.Recommendation);
        Assert.Equal(f.Time.Start.UtcDateTime, warning.Timestamp);
        Assert.Equal(1, f.Reporter.LastMetrics!.ErrorCount);
        Assert.Same(boom, Assert.Single(f.Log.Entries, e => e.Level == LogLevel.Error).Exception);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_treated_as_a_health_issue()
    {
        var f = new Fixture();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var never = new TaskCompletionSource();

        var consume = f.ConsumeAsync(f.Source(2, (i, ct) => i == 2 ? never.Task.WaitAsync(ct) : Task.CompletedTask), cts.Token);
        await TestTimeProvider.WaitUntilAsync(() => f.Received.Count == 1, "first item");
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => consume);
        await f.Log.WaitForAsync(LogLevel.Information, "was cancelled after processing 1 items");
        Assert.Empty(f.Reporter.Reports);
        Assert.Empty(f.Reporter.CriticalIssues);
    }

    [Fact]
    public async Task Consumer_leaving_early_cancels_the_upstream_stream()
    {
        // Regression: the background monitor used the caller's token only, so a consumer that stopped
        // enumerating left it draining the upstream (possibly endless) stream into an unbounded channel.
        var f = new Fixture();
        var never = new TaskCompletionSource();

        await foreach (var item in f.Behavior.HandleAsync(new HealthStreamRequest(),
                           f.Source(3, (i, ct) => i == 3 ? never.Task.WaitAsync(ct) : Task.CompletedTask), Ct))
        {
            if (item == 2) break;
        }

        await f.Log.WaitForAsync(LogLevel.Information, "was cancelled after processing");
        Assert.Empty(f.Reporter.Reports);
    }

    [Fact]
    public async Task Stall_is_detected_while_the_upstream_is_waiting_and_reported_once()
    {
        // Regression: stall detection only ran when a new item arrived, so a stream that stopped producing
        // (the very case it exists for) was never reported.
        var f = new Fixture(o =>
        {
            o.StallDetectionThresholdSeconds = 10;
            o.HealthCheckIntervalSeconds = 1;
        });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var never = new TaskCompletionSource();
        var consume = f.ConsumeAsync(f.Source(2, (i, ct) => i == 2 ? never.Task.WaitAsync(ct) : Task.CompletedTask), cts.Token);
        await TestTimeProvider.WaitUntilAsync(() => f.Received.Count == 1, "first item");

        // Below the threshold: checked every second, nothing reported
        f.Time.Advance(TimeSpan.FromSeconds(9));
        Assert.Empty(f.StallIssues());
        Assert.False(f.Log.Contains(LogLevel.Warning, "stalled"));

        // At the threshold
        f.Time.Advance(TimeSpan.FromSeconds(1));
        var warning = Assert.Single(f.StallIssues());
        Assert.Equal("No items processed for 10.0 seconds", warning.Message);
        Assert.Equal(f.Time.Start.UtcDateTime.AddSeconds(10), warning.Timestamp);
        Assert.NotNull(warning.Recommendation);
        Assert.Equal(StreamHealthStatus.Warning, f.Reporter.CriticalIssues.Single().Status);
        Assert.Contains(warning, f.Reporter.LastMetrics!.HealthWarnings);
        Assert.True(f.Log.Contains(LogLevel.Warning, "has stalled: no items for 10 seconds (threshold 10s)"));

        // The same stall is not reported again on later checks
        f.Time.Advance(TimeSpan.FromSeconds(20));
        Assert.Single(f.StallIssues());

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => consume);
        // Leaving early disposes the stall-detection timer
        Assert.Equal(0, f.Time.ActiveTimers);
    }

    [Fact]
    public async Task Each_stall_after_new_items_is_reported_and_status_is_not_downgraded()
    {
        var f = new Fixture(o => o.StallDetectionThresholdSeconds = 5);
        var gates = Enumerable.Range(0, 3).Select(_ => new TaskCompletionSource()).ToArray();
        var consume = f.ConsumeAsync(f.Source(3, (i, ct) => i > 1 ? gates[i - 2].Task.WaitAsync(ct) : Task.CompletedTask), Ct);

        await TestTimeProvider.WaitUntilAsync(() => f.Received.Count == 1, "first item");
        f.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Single(f.StallIssues());

        // A new item ends the stall; the next one is reported again
        gates[0].SetResult();
        await TestTimeProvider.WaitUntilAsync(() => f.Received.Count == 2, "second item");
        f.Reporter.LastMetrics!.HealthStatus = StreamHealthStatus.Unhealthy;
        f.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(2, f.StallIssues().Count);
        // A worse status set by an earlier assessment is kept
        Assert.Equal(StreamHealthStatus.Unhealthy, f.Reporter.CriticalIssues[^1].Status);

        gates[1].SetResult();
        await consume;
        Assert.Equal([1, 2, 3], f.Received);
        Assert.Equal(0, f.Time.ActiveTimers);
    }

    [Fact]
    public async Task Stall_detection_waits_for_the_first_item()
    {
        var f = new Fixture(o => o.StallDetectionThresholdSeconds = 5);
        var first = new TaskCompletionSource();
        var consume = f.ConsumeAsync(f.Source(1, (_, ct) => first.Task.WaitAsync(ct)), Ct);

        // Startup latency is not a stall
        f.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Empty(f.StallIssues());

        first.SetResult();
        await consume;
        Assert.Equal([1], f.Received);
    }

    [Fact]
    public async Task Failing_stall_report_is_logged_and_the_stream_continues()
    {
        var f = new Fixture(o => o.StallDetectionThresholdSeconds = 5);
        f.Reporter.CriticalIssueFailure = new InvalidOperationException("reporter down");
        var gate = new TaskCompletionSource();
        var consume = f.ConsumeAsync(f.Source(2, (i, ct) => i == 2 ? gate.Task.WaitAsync(ct) : Task.CompletedTask), Ct);
        await TestTimeProvider.WaitUntilAsync(() => f.Received.Count == 1, "first item");

        f.Time.Advance(TimeSpan.FromSeconds(5));

        var error = Assert.Single(f.Log.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("Failed to report stall", error.Message);
        Assert.Equal("reporter down", error.Exception!.Message);
        gate.SetResult();
        await consume;
        Assert.Equal([1, 2], f.Received);
    }
}

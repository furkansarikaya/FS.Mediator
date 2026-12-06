using FS.Mediator.Features.Backpressure.Behaviors.Streaming;
using FS.Mediator.Features.Backpressure.Models;
using FS.Mediator.Features.Backpressure.Models.Enums;
using FS.Mediator.Features.Backpressure.Models.Options;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Tests.Backpressure;

/// <summary>
/// Strategy and monitoring tests. Every scenario uses MaxBufferSize = 10, high watermark 4 and low watermark 2
/// unless stated otherwise. After <see cref="BackpressureScenario.StartAsync"/> one item has been produced and
/// consumed, so pushing item k without consuming leaves an estimated buffer of k - 1 when item k is evaluated:
/// items 2-4 flow normally and item 5 is the first one that triggers backpressure.
/// </summary>
public class StreamingBackpressureBehaviorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Action<BackpressureOptions> Configure(BackpressureStrategy strategy, Action<BackpressureOptions>? more = null)
        => o =>
        {
            o.Strategy = strategy;
            o.MaxBufferSize = 10;
            o.HighWaterMarkThreshold = 0.4;
            o.LowWaterMarkThreshold = 0.2;
            more?.Invoke(o);
        };

    [Fact]
    public async Task Items_flow_through_unchanged_when_buffer_stays_below_high_watermark()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Drop), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4);

        Assert.Equal([1, 2, 3, 4], await s.CompleteAndDrainAsync());
        Assert.False(s.Log.Contains("Backpressure triggered"));
        Assert.Equal(0L, s.Completion("ItemsDropped"));
    }

    [Fact]
    public async Task Detailed_metrics_record_consumer_latency_in_final_statistics()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Buffer), Ct);
        await s.StartAsync();                     // latency 0
        await s.PushAsync(2);
        s.Advance(TimeSpan.FromSeconds(3));  // item 2 waits 3s in the buffer
        await s.TakeAsync();
        await s.PushAsync(3);
        await s.TakeAsync();                      // latency 0, below the max

        await s.CompleteAndDrainAsync();

        Assert.Equal(3000.0, s.Final("PerformanceMetrics.MaxLatencyMs"));
        Assert.Equal(1000.0, s.Final("PerformanceMetrics.AverageLatencyMs"));
        Assert.Equal(0.0, s.Final("PerformanceMetrics.BackpressureActivePercentage"));
        Assert.Equal(1.0, s.Final("Summary.SuccessRate"));
        Assert.Equal(100.0, s.Completion("EffectivenessScore"));
        Assert.Equal(3.0, s.Completion("TotalDurationSeconds"));
    }

    [Fact]
    public async Task Without_detailed_metrics_final_statistics_omit_performance_metrics()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Buffer, o => o.CollectDetailedMetrics = false), Ct);
        await s.StartAsync();
        s.Advance(TimeSpan.FromSeconds(6));
        await s.PushAsync(2); // monitoring runs again, but without the detailed debug log

        Assert.Equal([1, 2], await s.CompleteAndDrainAsync());
        Assert.Null(s.Final("PerformanceMetrics"));
        Assert.False(s.Log.Contains("Backpressure monitoring"));
    }

    [Theory]
    [InlineData(true, "preferring newer items in buffer")]
    [InlineData(false, "preferring current item")]
    public async Task Drop_strategy_drops_items_once_buffer_is_full(bool preferNewer, string expectedLog)
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Drop, o => o.PreferNewerItems = preferNewer), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4, 5, 6, 7, 8, 9, 10); // items 5..10 pass under backpressure (buffer 4..9 < 10)
        await s.PushAsync(11, 12);                     // buffer estimate 10 and 11: dropped

        Assert.Equal(Enumerable.Range(1, 10), await s.CompleteAndDrainAsync());
        Assert.Contains("buffer size 4 exceeded high watermark 4", s.Log.Single("Backpressure triggered"));
        Assert.Equal(2, s.Log.Messages.Count(m => m.Contains(expectedLog)));
        Assert.Equal(2L, s.Completion("ItemsDropped"));
        Assert.Equal(2.0 / 12, s.Final("StrategySpecificMetrics.DropRate"));
        Assert.Equal(preferNewer, s.Final("StrategySpecificMetrics.PreferNewerItems"));
    }

    [Fact]
    public async Task Backpressure_is_relieved_below_low_watermark_and_long_episodes_lower_effectiveness()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Drop), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4, 5); // item 5 triggers backpressure at t=0
        Assert.True(s.Log.Contains("Backpressure triggered"));

        s.Advance(TimeSpan.FromSeconds(10));
        for (var i = 0; i < 4; i++) await s.TakeAsync(); // consumer catches up: buffer empty
        await s.PushAsync(6);                             // estimate 1 <= low watermark 2: relief

        Assert.Contains("buffer size 1 dropped below low watermark 2", s.Log.Single("Backpressure relief"));
        Assert.Contains("duration 10000ms", s.Log.Single("Backpressure episode completed"));
        Assert.Equal([1, 2, 3, 4, 5, 6], await s.CompleteAndDrainAsync());
        // 100% of the session spent in backpressure: 20 point stability penalty
        Assert.Equal(80.0, s.Completion("EffectivenessScore"));
        Assert.Equal(10.0, s.Completion("BackpressureActiveTime"));
        Assert.Equal(100.0, s.Final("PerformanceMetrics.BackpressureActivePercentage"));
    }

    [Fact]
    public async Task Backpressure_stays_active_between_the_watermarks()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Sample, o => o.SampleRate = 1), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4, 5); // triggered, estimate 4
        await s.TakeAsync();
        await s.TakeAsync();           // consumed 3
        await s.PushAsync(6);          // estimate 3: between low (2) and high (4) -> still active

        Assert.False(s.Log.Contains("Backpressure relief"));
        Assert.Equal([1, 2, 3, 4, 5, 6], await s.CompleteAndDrainAsync());
    }

    [Fact]
    public async Task Buffer_strategy_writes_while_there_is_room()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Buffer), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4, 5, 6);

        Assert.Equal([1, 2, 3, 4, 5, 6], await s.CompleteAndDrainAsync());
        Assert.Equal(0, s.Time.ActiveTimers);
        Assert.Equal(0L, s.Completion("ItemsDropped"));
    }

    /// <summary>
    /// Regression: the Buffer strategy used Task.WhenAny(write, delay) and left the write pending after the
    /// timeout, so an item counted as dropped was still delivered later (and the delay timer kept running).
    /// </summary>
    [Fact]
    public async Task Buffer_strategy_drops_item_after_one_second_without_room_and_never_delivers_it()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Buffer), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4, 5, 6, 7, 8, 9, 10, 11); // channel now holds 10 items: full

        s.Source.Push(12);
        await s.Time.WaitForTimersAsync(1);                 // producer waits for room
        s.Advance(TimeSpan.FromMilliseconds(999));
        Assert.Equal(1, s.Time.ActiveTimers);               // not yet timed out
        s.Advance(TimeSpan.FromMilliseconds(1));
        await s.Source.WaitUntilIdleAsync();

        Assert.True(s.Log.Contains("Buffer strategy timeout"));
        Assert.Equal(Enumerable.Range(1, 11), await s.CompleteAndDrainAsync());
        Assert.Equal(0, s.Time.ActiveTimers);
        Assert.Equal(1L, s.Completion("ItemsDropped"));
        Assert.Equal(100.0 - (double)1 / 12 * 50, s.Completion("EffectivenessScore")); // unexpected data loss penalty
    }

    [Fact]
    public async Task Buffer_strategy_delivers_item_when_room_frees_up_before_the_timeout()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Buffer), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4, 5, 6, 7, 8, 9, 10, 11); // full

        s.Source.Push(12);
        await s.Time.WaitForTimersAsync(1);
        await s.TakeAsync();                                 // frees one slot: the pending write completes
        await s.Source.WaitUntilIdleAsync();

        Assert.Equal(0, s.Time.ActiveTimers);                // timeout timer disposed, not left running
        Assert.False(s.Log.Contains("Buffer strategy timeout"));
        Assert.Equal(Enumerable.Range(1, 12), await s.CompleteAndDrainAsync());
        Assert.Equal(0L, s.Completion("ItemsDropped"));
    }

    [Fact]
    public async Task Disposing_a_stream_that_was_never_started_does_nothing()
    {
        var s = new BackpressureScenario(Configure(BackpressureStrategy.Buffer), Ct);

        await s.DisposeAsync();

        Assert.Equal(0, s.Source.Requested);
        Assert.Empty(s.Log.Entries);
    }

    [Fact]
    public async Task Throttle_strategy_delays_producer_in_proportion_to_buffer_pressure()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Throttle), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4);

        s.Source.Push(5);                               // pressure 4/10 -> 400ms of the 1000ms maximum
        await s.Time.WaitForTimersAsync(1);
        s.Advance(TimeSpan.FromMilliseconds(399));
        Assert.Equal(1, s.Time.ActiveTimers);
        s.Advance(TimeSpan.FromMilliseconds(1));
        await s.Source.WaitUntilIdleAsync();

        Assert.Contains("throttle delay of 400ms", s.Log.Single("Applying throttle delay"));
        Assert.Equal([1, 2, 3, 4, 5], await s.CompleteAndDrainAsync());
        Assert.Equal(0.4, s.Final("StrategySpecificMetrics.TotalThrottleDelaySeconds"));
        Assert.Equal(1000, s.Final("StrategySpecificMetrics.MaxThrottleDelayMs"));
        Assert.Equal(80.0, s.Final("StrategySpecificMetrics.AverageDelayPerItem"));
    }

    [Fact]
    public async Task Throttle_strategy_without_a_maximum_delay_does_not_wait()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Throttle, o => o.MaxThrottleDelayMs = 0), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4, 5, 6);

        Assert.Equal([1, 2, 3, 4, 5, 6], await s.CompleteAndDrainAsync());
        Assert.False(s.Log.Contains("Applying throttle delay"));
        Assert.Equal(0.0, s.Final("StrategySpecificMetrics.TotalThrottleDelaySeconds"));
    }

    [Fact]
    public async Task Sample_strategy_keeps_only_every_nth_item_under_pressure()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Sample, o => o.SampleRate = 2), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4, 5, 6, 7, 8);

        Assert.Equal([1, 2, 3, 4, 6, 8], await s.CompleteAndDrainAsync());
        Assert.Equal(2, s.Log.Messages.Count(m => m.Contains("Sampling: skipping item")));
        Assert.Equal(2L, s.Final("StrategySpecificMetrics.ItemsSampled"));
        Assert.Equal(2, s.Final("StrategySpecificMetrics.SampleRate"));
        Assert.Equal(0.25, s.Final("StrategySpecificMetrics.EffectiveSamplePercentage"));
        // Sampling loses data by design: no data-loss penalty
        Assert.Equal(100.0, s.Completion("EffectivenessScore"));
    }

    [Fact]
    public async Task Block_strategy_holds_producer_until_consumer_drains_below_low_watermark()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Block), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4);

        s.Source.Push(5);                    // estimate 4 >= low watermark 2: block
        await s.Time.WaitForTimersAsync(1);
        await s.TakeAsync();
        await s.TakeAsync();
        await s.TakeAsync();                 // consumed 4: estimate 1
        s.Advance(TimeSpan.FromMilliseconds(100));
        await s.Source.WaitUntilIdleAsync();
        await s.PushAsync(6);                // estimate 2 <= low watermark: relief

        Assert.True(s.Log.Contains("Blocking producer"));
        Assert.False(s.Log.Contains("Block strategy timeout"));
        Assert.True(s.Log.Contains("Backpressure relief"));
        Assert.Equal([1, 2, 3, 4, 5, 6], await s.CompleteAndDrainAsync());
        Assert.Equal(0.1, s.Final("StrategySpecificMetrics.TotalBlockTimeSeconds"));
        Assert.Equal("Multiple", s.Final("StrategySpecificMetrics.BlockEvents"));
    }

    [Fact]
    public async Task Block_strategy_gives_up_after_thirty_seconds()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Block), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4);

        s.Source.Push(5);
        // Each 100ms poll is released with a 10s step: 10, 20, 30 (not yet over), 40 -> timeout
        await s.Clock.RunAsync(s.Source.WaitUntilIdleAsync(), TimeSpan.FromSeconds(10));

        Assert.Equal(4, s.Log.Messages.Count(m => m.Contains("Blocking producer")));
        Assert.True(s.Log.Contains("Block strategy timeout"));
        Assert.Equal([1, 2, 3, 4, 5], await s.CompleteAndDrainAsync());
        Assert.Equal(40.0, s.Final("StrategySpecificMetrics.TotalBlockTimeSeconds"));
    }

    [Fact]
    public async Task Block_strategy_without_blocking_reports_no_block_events()
    {
        // Low watermark 0 is reached only after the 30s safety limit, so use a high one instead:
        // the producer is never blocked because the estimate is below the low watermark.
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Block, o => o.LowWaterMarkThreshold = 0.9), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4, 5); // item 5 triggers backpressure, estimate 4 < low watermark 9

        Assert.Equal([1, 2, 3, 4, 5], await s.CompleteAndDrainAsync());
        Assert.False(s.Log.Contains("Blocking producer"));
        Assert.Equal("None", s.Final("StrategySpecificMetrics.BlockEvents"));
    }

    [Fact]
    public async Task Unknown_strategy_falls_back_to_buffering()
    {
        await using var s = new BackpressureScenario(Configure((BackpressureStrategy)42), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4, 5, 6);

        Assert.Equal([1, 2, 3, 4, 5, 6], await s.CompleteAndDrainAsync());
        Assert.Equal("42", s.Final("StrategySpecificMetrics.Strategy"));
    }

    [Fact]
    public async Task Custom_trigger_receives_metrics_and_can_activate_backpressure()
    {
        var seen = new List<BackpressureMetrics>();
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Drop, o =>
        {
            o.HighWaterMarkThreshold = 0.6; // 6
            o.LowWaterMarkThreshold = 0.1;  // 1
            o.CustomBackpressureTrigger = m =>
            {
                seen.Add(m);
                return m.CurrentBufferSize >= 2;
            };
        }), Ct);
        s.Gc.TotalMemory = 4096;

        await s.StartAsync();                    // t=0, estimate 1: trigger declines
        s.Advance(TimeSpan.FromSeconds(2));
        await s.PushAsync(2);                    // estimate 1: declines
        await s.PushAsync(3);                    // estimate 2: activates
        await s.PushAsync(4);                    // estimate 3 (> low watermark): already active

        Assert.Single(s.Log.Messages, m => m.Contains("Custom backpressure trigger activated"));
        Assert.Equal(4, seen.Count);
        Assert.Equal(0, seen[0].ProducerRate);
        Assert.Equal(0, seen[0].ConsumerRate);
        Assert.Equal(1.5, seen[2].ProducerRate);
        Assert.Equal(0.5, seen[2].ConsumerRate);
        Assert.Null(seen[2].BackpressureDuration);
        Assert.Equal(TimeSpan.Zero, seen[3].BackpressureDuration);
        Assert.All(seen, m => Assert.Equal(4096, m.MemoryUsage));
        Assert.Equal(3, seen[3].CurrentBufferSize);
        Assert.Equal(10, seen[3].MaxBufferSize);
        Assert.Equal("Drop", seen[3].CustomMetrics["Strategy"]);
        Assert.Equal(0L, seen[3].CustomMetrics["ItemsDropped"]);
        Assert.Equal([1, 2, 3, 4], await s.CompleteAndDrainAsync());
    }

    [Fact]
    public async Task Periodic_monitoring_invokes_custom_handler_every_five_seconds_while_active()
    {
        var contexts = new List<BackpressureContext>();
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Buffer,
            o => o.CustomBackpressureHandler = contexts.Add), Ct);
        s.Gc.TotalMemory = 1234;
        var start = s.Time.GetUtcNow().UtcDateTime;

        await s.StartAsync();                    // monitoring at t=0, backpressure inactive
        await s.PushAsync(2, 3, 4, 5);           // triggered at t=0; monitoring skipped (< 5s)
        Assert.Empty(contexts);

        s.Advance(TimeSpan.FromSeconds(5));
        await s.PushAsync(6);

        var context = Assert.Single(contexts);
        Assert.Equal(BackpressureStrategy.Buffer, context.Strategy);
        Assert.Equal(typeof(BackpressureControlledStream), context.RequestType);
        Assert.Equal(start, context.TriggeredAt);
        Assert.Equal(5, context.Metrics.CurrentBufferSize);
        Assert.Equal(TimeSpan.FromSeconds(5), context.Metrics.BackpressureDuration);
        Assert.Equal(1.2, context.Metrics.ProducerRate, 3);
        Assert.Equal(0.2, context.Metrics.ConsumerRate, 3);
        Assert.Equal(1234, context.Metrics.MemoryUsage);
        Assert.Equal(2, s.Log.Messages.Count(m => m.Contains("Backpressure monitoring")));
        Assert.Contains("Buffer=5/10", s.Log.Messages.Last(m => m.Contains("Backpressure monitoring")));

        Assert.Equal([1, 2, 3, 4, 5, 6], await s.CompleteAndDrainAsync());
    }

    [Fact]
    public async Task Failing_custom_handler_is_logged_and_does_not_break_the_stream()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Buffer,
            o => o.CustomBackpressureHandler = _ => throw new InvalidOperationException("handler failed")), Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4, 5);
        s.Advance(TimeSpan.FromSeconds(5));
        await s.PushAsync(6);

        var error = Assert.Single(s.Log.Entries, e => e.Message.Contains("Custom backpressure handler failed"));
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Equal("handler failed", error.Exception?.Message);
        Assert.Equal([1, 2, 3, 4, 5, 6], await s.CompleteAndDrainAsync());
    }

    [Fact]
    public async Task Producer_failure_is_logged_and_rethrown_after_buffered_items()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Buffer), Ct);
        await s.StartAsync();
        await s.PushAsync(2);
        s.Source.Fail(new InvalidOperationException("source failed"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            while (await s.MoveNextAsync()) { }
        });

        Assert.Equal("source failed", ex.Message);
        Assert.Contains(s.Log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("Backpressure producer failed"));
        Assert.False(s.Log.Contains("Final backpressure statistics"));
    }

    [Fact]
    public async Task Caller_cancellation_stops_both_consumer_and_producer()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Buffer), cts.Token);
        await s.StartAsync();

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await s.MoveNextAsync());
        Assert.Contains("after producing 1 items", s.Log.Single("Backpressure producer cancelled"));
        Assert.True(s.Source.Disposed);
    }

    /// <summary>
    /// Regression: when the consumer stopped early (break out of await foreach) the producer kept running on the
    /// caller's token, blocked on a full buffer forever and never released the handler's stream.
    /// </summary>
    [Fact]
    public async Task Abandoning_the_stream_stops_a_producer_blocked_on_a_full_buffer()
    {
        // High watermark above capacity: backpressure never triggers, the producer simply blocks on the channel
        var s = new BackpressureScenario(o =>
        {
            o.MaxBufferSize = 2;
            o.HighWaterMarkThreshold = 10;
        }, Ct);
        await s.StartAsync();
        await s.PushAsync(2, 3);   // buffer full
        s.Source.Push(4);          // producer blocks writing item 4

        await s.DisposeAsync();

        Assert.True(s.Source.Disposed);
        Assert.True(s.Log.Contains("Backpressure producer cancelled"));
        Assert.Equal([1], s.Received);
    }

    [Fact]
    public async Task Empty_stream_logs_zero_rates()
    {
        await using var s = new BackpressureScenario(Configure(BackpressureStrategy.Throttle), Ct);
        var drained = s.CompleteAndDrainAsync();

        Assert.Empty(await drained);
        Assert.Equal(0.0, s.Final("Summary.SuccessRate"));
        Assert.Equal(0.0, s.Final("PerformanceMetrics.AverageLatencyMs"));
        Assert.Equal(0.0, s.Final("PerformanceMetrics.BackpressureActivePercentage"));
        Assert.Equal(0.0, s.Final("StrategySpecificMetrics.AverageDelayPerItem"));
        Assert.Equal(100.0, s.Completion("EffectivenessScore"));
    }

    [Theory]
    [InlineData(BackpressureStrategy.Drop, "DropRate")]
    [InlineData(BackpressureStrategy.Sample, "EffectiveSamplePercentage")]
    [InlineData(BackpressureStrategy.Block, "AverageBlockDelay")]
    public async Task Empty_stream_reports_zero_strategy_metrics(BackpressureStrategy strategy, string metric)
    {
        await using var s = new BackpressureScenario(Configure(strategy), Ct);

        Assert.Empty(await s.CompleteAndDrainAsync());
        Assert.Equal(0.0, s.Final("StrategySpecificMetrics." + metric));
    }
}

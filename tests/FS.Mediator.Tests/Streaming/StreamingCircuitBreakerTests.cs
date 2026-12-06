using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.CircuitBreaker.Behaviors.Streaming;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.CircuitBreaker.Models.Streaming;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.StreamHandling.Exceptions;
using FS.Mediator.Features.StreamHandling.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Streaming;

// Streaming circuit state is static per request type: every test below uses its own request type.
public record BreakerLifecycleStream(bool Fail) : IStreamRequest<int>;

public class BreakerLifecycleStreamHandler(CallLog log) : IStreamRequestHandler<BreakerLifecycleStream, int>
{
    public IAsyncEnumerable<int> HandleAsync(BreakerLifecycleStream request, CancellationToken cancellationToken = default)
        => BreakerStreams.Run(log, request.Fail, cancellationToken);
}

public record BreakerReopenStream(bool Fail) : IStreamRequest<int>;

public class BreakerReopenStreamHandler(CallLog log) : IStreamRequestHandler<BreakerReopenStream, int>
{
    public IAsyncEnumerable<int> HandleAsync(BreakerReopenStream request, CancellationToken cancellationToken = default)
        => BreakerStreams.Run(log, request.Fail, cancellationToken);
}

internal static class BreakerStreams
{
    /// <summary>Yields 1, 2 and then either completes or throws <see cref="InvalidOperationException"/>.</summary>
    public static async IAsyncEnumerable<int> Run(CallLog log, bool fail, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        log.Add(fail ? "fail" : "ok");
        foreach (var item in new[] { 1, 2 })
        {
            await Task.Yield();
            yield return item;
        }

        if (fail) throw new InvalidOperationException("downstream down");
    }
}

/// <summary>Request type used only by direct behavior tests; the tag type makes each test's circuit unique.</summary>
public record BreakerProbe<TTag> : IStreamRequest<int>;

public class StreamingCircuitBreakerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Through the mediator ----

    [Fact]
    public async Task Circuit_opens_rejects_then_recovers_through_half_open()
    {
        var host = TestHost.Build(s => s.AddStreamingCircuitBreakerBehavior(o =>
        {
            o.MinimumThroughput = 2;
            o.FailureThresholdPercentage = 50;
            o.DurationOfBreak = TimeSpan.FromMinutes(1);
            o.TrialRequestCount = 1;
        }));
        var mediator = host.Mediator;

        // Closed -> Open: two failing streams; items produced before the failure still reach the consumer.
        for (var i = 0; i < 2; i++)
        {
            var delivered = new List<int>();
            var failure = await Assert.ThrowsAsync<StreamingOperationException>(
                () => mediator.CreateStream(new BreakerLifecycleStream(Fail: true), Ct).CollectIntoAsync(delivered, Ct));

            Assert.Equal("Circuit breaker protected stream failed for BreakerLifecycleStream", failure.Message);
            Assert.Equal("downstream down", Assert.IsType<InvalidOperationException>(failure.InnerException).Message);
            Assert.Equal(2, failure.StreamPosition);
            Assert.Equal(2, failure.SuccessfulItemCount);
            Assert.Equal(host.Time.GetUtcNow().UtcDateTime, failure.FailureTime);
            Assert.Equal([1, 2], delivered);
        }

        // Open: rejected without running the handler.
        var rejected = await Assert.ThrowsAsync<StreamingOperationException>(
            () => mediator.CreateStream(new BreakerLifecycleStream(Fail: false), Ct).ToListAsync(Ct));
        Assert.Equal("Circuit breaker is open for BreakerLifecycleStream", rejected.Message);
        Assert.Equal(0, rejected.StreamPosition);
        Assert.Equal(0, rejected.SuccessfulItemCount);
        Assert.Equal(host.Time.GetUtcNow().UtcDateTime, rejected.FailureTime);
        Assert.Equal(["fail", "fail"], host.Log.Entries);

        // Still open just before the break ends.
        host.Time.Advance(TimeSpan.FromMinutes(1) - TimeSpan.FromTicks(1));
        await Assert.ThrowsAsync<StreamingOperationException>(
            () => mediator.CreateStream(new BreakerLifecycleStream(Fail: false), Ct).ToListAsync(Ct));

        // Half-open: the trial stream succeeds and closes the circuit.
        host.Time.Advance(TimeSpan.FromTicks(1));
        Assert.Equal([1, 2], await mediator.CreateStream(new BreakerLifecycleStream(Fail: false), Ct).ToListAsync(Ct));

        // Closed with fresh statistics: one failure is below the minimum throughput, so the next stream runs.
        await Assert.ThrowsAsync<StreamingOperationException>(
            () => mediator.CreateStream(new BreakerLifecycleStream(Fail: true), Ct).ToListAsync(Ct));
        Assert.Equal([1, 2], await mediator.CreateStream(new BreakerLifecycleStream(Fail: false), Ct).ToListAsync(Ct));
        Assert.Equal(["fail", "fail", "ok", "fail", "ok"], host.Log.Entries);
    }

    [Fact]
    public async Task Failed_trial_stream_reopens_the_circuit()
    {
        var host = TestHost.Build(s => s.AddStreamingCircuitBreakerBehavior(o =>
        {
            o.MinimumThroughput = 1;
            o.FailureThresholdPercentage = 100;
            o.DurationOfBreak = TimeSpan.FromSeconds(30);
        }));
        var mediator = host.Mediator;

        await Assert.ThrowsAsync<StreamingOperationException>(
            () => mediator.CreateStream(new BreakerReopenStream(Fail: true), Ct).ToListAsync(Ct));

        host.Time.Advance(TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<StreamingOperationException>(
            () => mediator.CreateStream(new BreakerReopenStream(Fail: true), Ct).ToListAsync(Ct)); // trial fails

        var rejected = await Assert.ThrowsAsync<StreamingOperationException>(
            () => mediator.CreateStream(new BreakerReopenStream(Fail: false), Ct).ToListAsync(Ct));
        Assert.Equal("Circuit breaker is open for BreakerReopenStream", rejected.Message);
        Assert.Equal(["fail", "fail"], host.Log.Entries);
    }

    // ---- Behavior used directly (each test has a unique tag type) ----

    private sealed class IgnoredInHalfOpenTag;
    private sealed class PartialSuccessTag;
    private sealed class BelowThresholdTag;
    private sealed class DefaultClockTag;

    private static StreamingCircuitBreakerBehavior<BreakerProbe<TTag>, int> Breaker<TTag>(
        StreamingCircuitBreakerOptions options, TimeProvider? time) =>
        new(NullLogger<StreamingCircuitBreakerBehavior<BreakerProbe<TTag>, int>>.Instance, options, time);

    private static Task<List<int>> Run<TTag>(StreamingCircuitBreakerBehavior<BreakerProbe<TTag>, int> breaker,
        int items, Exception? failure = null) =>
        breaker.HandleAsync(new BreakerProbe<TTag>(),
            ct => StreamTestExtensions.Source(Enumerable.Range(0, items), failure, ct), Ct).ToListAsync(Ct);

    [Fact]
    public async Task Ignored_failure_during_half_open_frees_the_trial_slot()
    {
        // Regression: an exception excluded by ShouldCountAsFailure used to keep its trial slot,
        // leaving the circuit half-open and rejecting every later stream.
        var time = new TestTimeProvider();
        var breaker = Breaker<IgnoredInHalfOpenTag>(new StreamingCircuitBreakerOptions
        {
            MinimumThroughput = 1,
            FailureThresholdPercentage = 100,
            DurationOfBreak = TimeSpan.FromSeconds(10),
            TrialRequestCount = 1,
            ShouldCountAsFailure = ex => ex is not ArgumentException
        }, time);

        await Assert.ThrowsAsync<StreamingOperationException>(() => Run(breaker, 0, new InvalidOperationException()));
        time.Advance(TimeSpan.FromSeconds(10));

        for (var i = 0; i < 2; i++)
        {
            var ignored = await Assert.ThrowsAsync<StreamingOperationException>(() => Run(breaker, 1, new ArgumentException("bad input")));
            Assert.IsType<ArgumentException>(ignored.InnerException);
        }

        Assert.Equal([0, 1], await Run(breaker, 2)); // the next trial is admitted and closes the circuit
        Assert.Equal([0], await Run(breaker, 1));
    }

    [Fact]
    public async Task Streams_reaching_the_partial_success_threshold_do_not_trip_the_circuit()
    {
        var breaker = Breaker<PartialSuccessTag>(new StreamingCircuitBreakerOptions
        {
            MinimumThroughput = 1,
            FailureThresholdPercentage = 1,
            PartialSuccessThreshold = 3
        }, new TestTimeProvider());

        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<StreamingOperationException>(() => Run(breaker, 3, new InvalidOperationException()));

        Assert.Equal([0], await Run(breaker, 1)); // still closed

        await Assert.ThrowsAsync<StreamingOperationException>(() => Run(breaker, 2, new InvalidOperationException()));
        var rejected = await Assert.ThrowsAsync<StreamingOperationException>(() => Run(breaker, 1));
        Assert.StartsWith("Circuit breaker is open", rejected.Message);
    }

    [Fact]
    public async Task Failures_below_the_threshold_keep_the_circuit_closed()
    {
        var breaker = Breaker<BelowThresholdTag>(new StreamingCircuitBreakerOptions
        {
            MinimumThroughput = 3,
            FailureThresholdPercentage = 60
        }, new TestTimeProvider());

        await Run(breaker, 1);
        await Assert.ThrowsAsync<StreamingOperationException>(() => Run(breaker, 0, new InvalidOperationException()));
        await Run(breaker, 1);
        await Assert.ThrowsAsync<StreamingOperationException>(() => Run(breaker, 0, new InvalidOperationException())); // 50% < 60%

        Assert.Equal([0, 1, 2], await Run(breaker, 3));
    }

    [Fact]
    public async Task Behavior_defaults_to_the_system_clock()
    {
        var breaker = Breaker<DefaultClockTag>(new StreamingCircuitBreakerOptions(), time: null);

        Assert.Equal([0, 1], await Run(breaker, 2));
    }

    // ---- State machine ----

    private static StreamingOperationMetrics Metrics(long items = 0, bool ended = true) => new()
    {
        StartTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        EndTime = ended ? new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc) : null,
        ItemCount = items
    };

    private static (StreamingCircuitBreakerState State, TestTimeProvider Time) OpenCircuit(int trialCount)
    {
        var time = new TestTimeProvider();
        var state = new StreamingCircuitBreakerState(new StreamingCircuitBreakerOptions
        {
            MinimumThroughput = 1,
            FailureThresholdPercentage = 100,
            DurationOfBreak = TimeSpan.FromSeconds(5),
            TrialRequestCount = trialCount
        }, time);
        state.RecordStreamResult(false, Metrics(), new InvalidOperationException());
        Assert.Equal(CircuitState.Open, state.CurrentState);
        return (state, time);
    }

    [Fact]
    public void Open_circuit_rejects_until_the_break_has_elapsed()
    {
        var (state, time) = OpenCircuit(trialCount: 1);

        Assert.False(state.ShouldAllowStream());
        time.Advance(TimeSpan.FromSeconds(5));

        Assert.True(state.ShouldAllowStream());
        Assert.Equal(CircuitState.HalfOpen, state.CurrentState);
    }

    [Fact]
    public void Half_open_admits_exactly_TrialRequestCount_streams()
    {
        // Regression: the stream that moved the circuit to half-open was not counted, so one extra
        // trial was admitted and one extra success was needed to close.
        var (state, time) = OpenCircuit(trialCount: 2);
        time.Advance(TimeSpan.FromSeconds(5));

        Assert.True(state.ShouldAllowStream());
        Assert.True(state.ShouldAllowStream());
        Assert.False(state.ShouldAllowStream());

        state.RecordStreamResult(true, Metrics(items: 1));
        Assert.Equal(CircuitState.Closed, state.CurrentState);
    }

    [Fact]
    public void Single_successful_trial_closes_the_circuit_when_one_trial_is_configured()
    {
        var (state, time) = OpenCircuit(trialCount: 1);
        time.Advance(TimeSpan.FromSeconds(5));

        Assert.True(state.ShouldAllowStream());
        Assert.False(state.ShouldAllowStream());

        state.RecordStreamResult(true, Metrics());

        Assert.Equal(CircuitState.Closed, state.CurrentState);
        Assert.True(state.ShouldAllowStream());
    }

    [Fact]
    public void Successful_trial_stays_half_open_until_all_trials_were_admitted()
    {
        var (state, time) = OpenCircuit(trialCount: 2);
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.True(state.ShouldAllowStream());

        state.RecordStreamResult(true, Metrics());

        Assert.Equal(CircuitState.HalfOpen, state.CurrentState);
    }

    [Fact]
    public void Failed_trial_reopens_and_restarts_the_break()
    {
        var (state, time) = OpenCircuit(trialCount: 1);
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.True(state.ShouldAllowStream());

        state.RecordStreamResult(false, Metrics(ended: false), new InvalidOperationException());

        Assert.Equal(CircuitState.Open, state.CurrentState);
        time.Advance(TimeSpan.FromSeconds(4));
        Assert.False(state.ShouldAllowStream());
    }

    [Fact]
    public void Results_recorded_while_open_do_not_change_the_state()
    {
        var (state, _) = OpenCircuit(trialCount: 1);

        state.RecordStreamResult(true, Metrics());
        state.RecordStreamResult(false, Metrics(), new InvalidOperationException());

        Assert.Equal(CircuitState.Open, state.CurrentState);
    }

    [Fact]
    public void Ignored_failures_are_not_recorded_while_closed()
    {
        var state = new StreamingCircuitBreakerState(new StreamingCircuitBreakerOptions
        {
            MinimumThroughput = 1,
            FailureThresholdPercentage = 1,
            ShouldCountAsFailure = _ => false
        }, new TestTimeProvider());

        state.RecordStreamResult(false, Metrics(), new InvalidOperationException());

        Assert.Equal(CircuitState.Closed, state.CurrentState);
    }

    [Fact]
    public void Failures_outside_the_sampling_window_are_forgotten()
    {
        var time = new TestTimeProvider();
        var state = new StreamingCircuitBreakerState(new StreamingCircuitBreakerOptions
        {
            MinimumThroughput = 2,
            FailureThresholdPercentage = 100,
            SamplingDuration = TimeSpan.FromMinutes(1)
        }, time);

        state.RecordStreamResult(false, Metrics(), new InvalidOperationException());
        time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromTicks(1));
        Assert.True(state.ShouldAllowStream()); // cleanup drops the old failure
        state.RecordStreamResult(false, Metrics(), new InvalidOperationException());

        Assert.Equal(CircuitState.Closed, state.CurrentState);

        state.RecordStreamResult(false, Metrics(), new InvalidOperationException());
        Assert.Equal(CircuitState.Open, state.CurrentState);
    }

    [Fact]
    public void Successes_outside_the_sampling_window_no_longer_dilute_the_failure_rate()
    {
        var time = new TestTimeProvider();
        var state = new StreamingCircuitBreakerState(new StreamingCircuitBreakerOptions
        {
            MinimumThroughput = 2,
            FailureThresholdPercentage = 60,
            SamplingDuration = TimeSpan.FromMinutes(1)
        }, time);

        state.RecordStreamResult(true, Metrics());
        state.RecordStreamResult(true, Metrics());
        time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromTicks(1));
        state.RecordStreamResult(false, Metrics(), new InvalidOperationException());
        state.RecordStreamResult(false, Metrics(), new InvalidOperationException());

        Assert.Equal(CircuitState.Open, state.CurrentState); // 2 of 2 in the window; with the old successes it would be 50%
    }

    [Fact]
    public void Expired_failures_stop_counting_towards_the_failure_rate()
    {
        var time = new TestTimeProvider();
        var state = new StreamingCircuitBreakerState(new StreamingCircuitBreakerOptions
        {
            MinimumThroughput = 2,
            FailureThresholdPercentage = 50,
            SamplingDuration = TimeSpan.FromMinutes(1)
        }, time);

        state.RecordStreamResult(false, Metrics(), new InvalidOperationException());
        time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromTicks(1));
        state.RecordStreamResult(true, Metrics());
        state.RecordStreamResult(true, Metrics());

        Assert.Equal(CircuitState.Closed, state.CurrentState); // a still-counted expired failure would read 50%
    }

    [Fact]
    public void Recovery_resets_the_failure_count_with_the_history()
    {
        var time = new TestTimeProvider();
        var state = new StreamingCircuitBreakerState(new StreamingCircuitBreakerOptions
        {
            MinimumThroughput = 2,
            FailureThresholdPercentage = 50,
            DurationOfBreak = TimeSpan.FromSeconds(10),
            TrialRequestCount = 1
        }, time);
        state.RecordStreamResult(false, Metrics(), new InvalidOperationException());
        state.RecordStreamResult(false, Metrics(), new InvalidOperationException());
        Assert.Equal(CircuitState.Open, state.CurrentState);

        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(state.ShouldAllowStream());
        state.RecordStreamResult(true, Metrics());
        Assert.Equal(CircuitState.Closed, state.CurrentState);

        state.RecordStreamResult(true, Metrics());
        state.RecordStreamResult(true, Metrics());
        Assert.Equal(CircuitState.Closed, state.CurrentState); // a stale failure count would read 2 of 2 failed
    }

    [Fact]
    public void State_defaults_to_the_system_clock_and_starts_closed()
    {
        var state = new StreamingCircuitBreakerState(new StreamingCircuitBreakerOptions());

        Assert.Equal(CircuitState.Closed, state.CurrentState);
        Assert.True(state.ShouldAllowStream());
    }

    [Fact]
    public void Options_have_documented_defaults()
    {
        var options = new StreamingCircuitBreakerOptions();

        Assert.Equal(60.0, options.FailureThresholdPercentage);
        Assert.Equal(3, options.MinimumThroughput);
        Assert.Equal(TimeSpan.FromMinutes(5), options.SamplingDuration);
        Assert.Equal(TimeSpan.FromMinutes(2), options.DurationOfBreak);
        Assert.Equal(2, options.TrialRequestCount);
        Assert.Equal(0, options.PartialSuccessThreshold);
        Assert.True(options.ShouldCountAsFailure(new Exception()));
    }
}

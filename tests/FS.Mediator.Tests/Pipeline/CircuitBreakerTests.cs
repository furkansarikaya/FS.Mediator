using FS.Mediator.Extensions;
using FS.Mediator.Features.CircuitBreaker.Behaviors;
using FS.Mediator.Features.CircuitBreaker.Exceptions;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Tests.Pipeline.Support;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Pipeline;

public sealed class BreakerFailure() : Exception("breaker failure");

public sealed class IgnoredBreakerFailure() : Exception("ignored failure");

/// <summary>What a circuit breaker probe request should do.</summary>
public enum Outcome { Succeed, Fail, FailIgnored }

/// <summary>
/// Circuit breaker state is static per request type, so every test uses its own probe type. The handler base is
/// abstract (the assembly scan skips it); each probe type gets a one-line concrete handler.
/// </summary>
public abstract record BreakerProbe(Outcome Outcome, TaskCompletionSource? Gate) : IRequest<int>;

public interface IBreakerProbe<out TSelf> where TSelf : BreakerProbe
{
    static abstract TSelf Create(Outcome outcome, TaskCompletionSource? gate);
}

public abstract class BreakerProbeHandler<TProbe>(CallLog log) : IRequestHandler<TProbe, int> where TProbe : BreakerProbe
{
    public async Task<int> HandleAsync(TProbe request, CancellationToken cancellationToken = default)
    {
        log.Add(request.Outcome.ToString());
        if (request.Gate != null)
            await request.Gate.Task;
        return request.Outcome switch
        {
            Outcome.Fail => throw new BreakerFailure(),
            Outcome.FailIgnored => throw new IgnoredBreakerFailure(),
            _ => 1
        };
    }
}

public sealed record RecoveryProbe(Outcome Outcome, TaskCompletionSource? Gate) : BreakerProbe(Outcome, Gate), IBreakerProbe<RecoveryProbe>
{ public static RecoveryProbe Create(Outcome outcome, TaskCompletionSource? gate) => new(outcome, gate); }
public sealed class RecoveryProbeHandler(CallLog log) : BreakerProbeHandler<RecoveryProbe>(log);

public sealed record ReopenProbe(Outcome Outcome, TaskCompletionSource? Gate) : BreakerProbe(Outcome, Gate), IBreakerProbe<ReopenProbe>
{ public static ReopenProbe Create(Outcome outcome, TaskCompletionSource? gate) => new(outcome, gate); }
public sealed class ReopenProbeHandler(CallLog log) : BreakerProbeHandler<ReopenProbe>(log);

public sealed record IgnoredProbe(Outcome Outcome, TaskCompletionSource? Gate) : BreakerProbe(Outcome, Gate), IBreakerProbe<IgnoredProbe>
{ public static IgnoredProbe Create(Outcome outcome, TaskCompletionSource? gate) => new(outcome, gate); }
public sealed class IgnoredProbeHandler(CallLog log) : BreakerProbeHandler<IgnoredProbe>(log);

public sealed record IgnoredInHalfOpenProbe(Outcome Outcome, TaskCompletionSource? Gate) : BreakerProbe(Outcome, Gate), IBreakerProbe<IgnoredInHalfOpenProbe>
{ public static IgnoredInHalfOpenProbe Create(Outcome outcome, TaskCompletionSource? gate) => new(outcome, gate); }
public sealed class IgnoredInHalfOpenProbeHandler(CallLog log) : BreakerProbeHandler<IgnoredInHalfOpenProbe>(log);

public sealed record SamplingProbe(Outcome Outcome, TaskCompletionSource? Gate) : BreakerProbe(Outcome, Gate), IBreakerProbe<SamplingProbe>
{ public static SamplingProbe Create(Outcome outcome, TaskCompletionSource? gate) => new(outcome, gate); }
public sealed class SamplingProbeHandler(CallLog log) : BreakerProbeHandler<SamplingProbe>(log);
public sealed record ExpiredSuccessProbe(Outcome Outcome, TaskCompletionSource? Gate) : BreakerProbe(Outcome, Gate), IBreakerProbe<ExpiredSuccessProbe>
{ public static ExpiredSuccessProbe Create(Outcome outcome, TaskCompletionSource? gate) => new(outcome, gate); }
public sealed class ExpiredSuccessProbeHandler(CallLog log) : BreakerProbeHandler<ExpiredSuccessProbe>(log);
public sealed record RecoveredCountsProbe(Outcome Outcome, TaskCompletionSource? Gate) : BreakerProbe(Outcome, Gate), IBreakerProbe<RecoveredCountsProbe>
{ public static RecoveredCountsProbe Create(Outcome outcome, TaskCompletionSource? gate) => new(outcome, gate); }
public sealed class RecoveredCountsProbeHandler(CallLog log) : BreakerProbeHandler<RecoveredCountsProbe>(log);
public sealed record ExpiredFailureProbe(Outcome Outcome, TaskCompletionSource? Gate) : BreakerProbe(Outcome, Gate), IBreakerProbe<ExpiredFailureProbe>
{ public static ExpiredFailureProbe Create(Outcome outcome, TaskCompletionSource? gate) => new(outcome, gate); }
public sealed class ExpiredFailureProbeHandler(CallLog log) : BreakerProbeHandler<ExpiredFailureProbe>(log);

public sealed record TrialLimitProbe(Outcome Outcome, TaskCompletionSource? Gate) : BreakerProbe(Outcome, Gate), IBreakerProbe<TrialLimitProbe>
{ public static TrialLimitProbe Create(Outcome outcome, TaskCompletionSource? gate) => new(outcome, gate); }
public sealed class TrialLimitProbeHandler(CallLog log) : BreakerProbeHandler<TrialLimitProbe>(log);

public sealed record StaleResultProbe(Outcome Outcome, TaskCompletionSource? Gate) : BreakerProbe(Outcome, Gate), IBreakerProbe<StaleResultProbe>
{ public static StaleResultProbe Create(Outcome outcome, TaskCompletionSource? gate) => new(outcome, gate); }
public sealed class StaleResultProbeHandler(CallLog log) : BreakerProbeHandler<StaleResultProbe>(log);

public class CircuitBreakerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TestHarness Host, CapturingLoggerProvider Logs) Build(Action<CircuitBreakerOptions> configure)
        => PipelineHost.BuildWithLogs(s => s
            .AddCircuitBreakerBehavior(o =>
            {
                o.MinimumThroughput = 2;
                o.FailureThresholdPercentage = 50;
                o.SamplingDuration = TimeSpan.FromSeconds(60);
                o.DurationOfBreak = TimeSpan.FromSeconds(30);
                o.TrialRequestCount = 1;
                o.ShouldCountAsFailure = ex => ex is not IgnoredBreakerFailure;
                configure(o);
            }));

    private static Task<int> Send<TProbe>(TestHarness host, Outcome outcome, TaskCompletionSource? gate = null)
        where TProbe : BreakerProbe, IBreakerProbe<TProbe>
        => host.Mediator.SendAsync(TProbe.Create(outcome, gate), Ct);

    private static async Task Trip<TProbe>(TestHarness host) where TProbe : BreakerProbe, IBreakerProbe<TProbe>
    {
        await Assert.ThrowsAsync<BreakerFailure>(() => Send<TProbe>(host, Outcome.Fail));
        await Assert.ThrowsAsync<BreakerFailure>(() => Send<TProbe>(host, Outcome.Fail));
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() => Send<TProbe>(host, Outcome.Succeed));
    }

    [Fact]
    public async Task Closed_to_open_to_half_open_to_closed()
    {
        var (host, logs) = Build(o => o.TrialRequestCount = 2);

        Assert.Equal(1, await Send<RecoveryProbe>(host, Outcome.Succeed));
        Assert.Equal(1, await Send<RecoveryProbe>(host, Outcome.Succeed));
        await Assert.ThrowsAsync<BreakerFailure>(() => Send<RecoveryProbe>(host, Outcome.Fail)); // 1 of 3 failed: below 50%
        await Assert.ThrowsAsync<BreakerFailure>(() => Send<RecoveryProbe>(host, Outcome.Fail)); // 2 of 4: trips

        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() => Send<RecoveryProbe>(host, Outcome.Succeed));
        host.Time.Advance(TimeSpan.FromSeconds(30) - TimeSpan.FromTicks(1));
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() => Send<RecoveryProbe>(host, Outcome.Succeed));

        host.Time.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(1, await Send<RecoveryProbe>(host, Outcome.Succeed)); // trial 1 of 2: still half-open
        Assert.Equal(1, await Send<RecoveryProbe>(host, Outcome.Succeed)); // trial 2 of 2: closes

        // Closed again with a fresh history: the earlier failures are gone, so one failure is below the minimum
        // throughput and the circuit only trips once a second request makes it 1 failure in 2.
        await Assert.ThrowsAsync<BreakerFailure>(() => Send<RecoveryProbe>(host, Outcome.Fail));
        Assert.Equal(1, await Send<RecoveryProbe>(host, Outcome.Succeed));
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() => Send<RecoveryProbe>(host, Outcome.Succeed));

        Assert.Equal(8, host.Log.Entries.Count); // the rejected calls never reached the handler
        var messages = logs.For("FS.Mediator.Features.CircuitBreaker").Select(e => e.Message).ToList();
        Assert.Contains(messages, m => m.Contains("transitioned from Closed to Open"));
        Assert.Equal(2, messages.Count(m => m.Contains("is half-open. Testing service recovery")));
        Assert.Equal(2, messages.Count(m => m.Contains("Trial request for") && m.Contains("succeeded")));
    }

    [Fact]
    public async Task Failed_trial_request_reopens_the_circuit()
    {
        var (host, logs) = Build(_ => { });

        await Trip<ReopenProbe>(host);
        host.Time.Advance(TimeSpan.FromSeconds(30));

        await Assert.ThrowsAsync<BreakerFailure>(() => Send<ReopenProbe>(host, Outcome.Fail));
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() => Send<ReopenProbe>(host, Outcome.Succeed));

        Assert.Contains(logs.Entries, e => e.Message.Contains("transitioned from HalfOpen to Open"));
    }

    [Fact]
    public async Task Exceptions_not_counted_as_failures_never_trip_the_circuit()
    {
        var (host, _) = Build(_ => { });

        for (var i = 0; i < 5; i++)
            await Assert.ThrowsAsync<IgnoredBreakerFailure>(() => Send<IgnoredProbe>(host, Outcome.FailIgnored));

        Assert.Equal(1, await Send<IgnoredProbe>(host, Outcome.Succeed));
    }

    [Fact]
    public async Task Ignored_failure_of_a_trial_request_frees_its_trial_slot()
    {
        var (host, logs) = Build(o => o.TrialRequestCount = 1);

        await Trip<IgnoredInHalfOpenProbe>(host);
        host.Time.Advance(TimeSpan.FromSeconds(30));

        await Assert.ThrowsAsync<IgnoredBreakerFailure>(() => Send<IgnoredInHalfOpenProbe>(host, Outcome.FailIgnored));

        // Regression: the ignored trial kept its slot, so with TrialRequestCount = 1 the circuit stayed half-open
        // and rejected every request forever.
        Assert.Equal(1, await Send<IgnoredInHalfOpenProbe>(host, Outcome.Succeed));
        await Assert.ThrowsAsync<BreakerFailure>(() => Send<IgnoredInHalfOpenProbe>(host, Outcome.Fail));
        Assert.Contains(logs.Entries, e => e.Message.Contains("Trial request for") && e.Message.Contains("failed"));
    }

    [Fact]
    public async Task Failures_older_than_the_sampling_duration_are_forgotten()
    {
        var (host, _) = Build(o => o.SamplingDuration = TimeSpan.FromSeconds(10));

        await Assert.ThrowsAsync<BreakerFailure>(() => Send<SamplingProbe>(host, Outcome.Fail));
        host.Time.Advance(TimeSpan.FromSeconds(11));
        await Assert.ThrowsAsync<BreakerFailure>(() => Send<SamplingProbe>(host, Outcome.Fail)); // the first one expired

        Assert.Equal(1, await Send<SamplingProbe>(host, Outcome.Succeed)); // 1 failure of 2 within the window: trips at 50%
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() => Send<SamplingProbe>(host, Outcome.Succeed));
    }

    [Fact]
    public async Task Successes_older_than_the_sampling_duration_no_longer_dilute_the_failure_rate()
    {
        var (host, _) = Build(o =>
        {
            o.SamplingDuration = TimeSpan.FromSeconds(10);
            o.FailureThresholdPercentage = 60;
        });

        Assert.Equal(1, await Send<ExpiredSuccessProbe>(host, Outcome.Succeed));
        Assert.Equal(1, await Send<ExpiredSuccessProbe>(host, Outcome.Succeed));
        host.Time.Advance(TimeSpan.FromSeconds(11));
        await Assert.ThrowsAsync<BreakerFailure>(() => Send<ExpiredSuccessProbe>(host, Outcome.Fail));
        await Assert.ThrowsAsync<BreakerFailure>(() => Send<ExpiredSuccessProbe>(host, Outcome.Fail));

        // 2 of 2 within the window failed (100% >= 60%); counting the expired successes would give 50% and stay closed.
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() => Send<ExpiredSuccessProbe>(host, Outcome.Succeed));
    }

    [Fact]
    public async Task Expired_failures_stop_counting_towards_the_failure_rate()
    {
        var (host, _) = Build(o => o.SamplingDuration = TimeSpan.FromSeconds(10));

        await Assert.ThrowsAsync<BreakerFailure>(() => Send<ExpiredFailureProbe>(host, Outcome.Fail));
        host.Time.Advance(TimeSpan.FromSeconds(11));
        Assert.Equal(1, await Send<ExpiredFailureProbe>(host, Outcome.Succeed));
        Assert.Equal(1, await Send<ExpiredFailureProbe>(host, Outcome.Succeed));

        // 0 of 2 failed within the window; an expired failure still counted would read 50% and trip the circuit.
        Assert.Equal(1, await Send<ExpiredFailureProbe>(host, Outcome.Succeed));
    }

    [Fact]
    public async Task Recovery_resets_the_failure_count_with_the_history()
    {
        var (host, _) = Build(_ => { });
        await Trip<RecoveredCountsProbe>(host);
        host.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(1, await Send<RecoveredCountsProbe>(host, Outcome.Succeed)); // trial closes the circuit

        // A failure count left over from before the recovery would make these successes look like a 100% failure rate.
        Assert.Equal(1, await Send<RecoveredCountsProbe>(host, Outcome.Succeed));
        Assert.Equal(1, await Send<RecoveredCountsProbe>(host, Outcome.Succeed));
        Assert.Equal(1, await Send<RecoveredCountsProbe>(host, Outcome.Succeed));
    }

    [Fact]
    public async Task Half_open_circuit_admits_only_TrialRequestCount_concurrent_requests()
    {
        var (host, _) = Build(o => o.TrialRequestCount = 2);
        await Trip<TrialLimitProbe>(host);
        host.Time.Advance(TimeSpan.FromSeconds(30));

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Send<TrialLimitProbe>(host, Outcome.Succeed, gate);
        var second = Send<TrialLimitProbe>(host, Outcome.Succeed, gate);

        // Regression: the request that moved the circuit to half-open was not counted, so a third trial got through.
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() => Send<TrialLimitProbe>(host, Outcome.Succeed));

        gate.SetResult();
        var results = await Task.WhenAll(first, second);
        Assert.Equal([1, 1], results);
        Assert.Equal(1, await Send<TrialLimitProbe>(host, Outcome.Succeed)); // closed again
    }

    [Fact]
    public async Task Result_of_a_request_that_finishes_after_the_circuit_opened_does_not_change_state()
    {
        var (host, _) = Build(_ => { });

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = Send<StaleResultProbe>(host, Outcome.Succeed, gate); // admitted while closed
        await Trip<StaleResultProbe>(host);

        gate.SetResult();
        Assert.Equal(1, await slow);
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() => Send<StaleResultProbe>(host, Outcome.Succeed));
    }

    [Fact]
    public void State_returns_released_trial_slots_only_while_some_are_taken()
    {
        var time = new TestTimeProvider();
        var state = new CircuitBreakerState(new CircuitBreakerOptions
        {
            MinimumThroughput = 1,
            DurationOfBreak = TimeSpan.FromSeconds(10),
            TrialRequestCount = 1,
            ShouldCountAsFailure = ex => ex is not IgnoredBreakerFailure
        }, time);

        Assert.True(state.ShouldAllowRequest());
        state.RecordResult(false, new BreakerFailure());
        Assert.Equal(CircuitState.Open, state.CurrentState);

        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(state.ShouldAllowRequest());          // trial slot taken
        Assert.Equal(CircuitState.HalfOpen, state.CurrentState);
        Assert.False(state.ShouldAllowRequest());

        state.RecordResult(false, new IgnoredBreakerFailure()); // trial ends without a verdict: slot freed
        state.RecordResult(false, new IgnoredBreakerFailure()); // a late, ignored result: nothing left to free
        Assert.True(state.ShouldAllowRequest());
        Assert.False(state.ShouldAllowRequest());

        state.RecordResult(true);
        Assert.Equal(CircuitState.Closed, state.CurrentState);
    }

    [Fact]
    public void Ignored_trial_results_never_leave_the_half_open_circuit_without_free_trial_slots()
    {
        // Regression: ignored failures kept their trial slot. With TrialRequestCount = 1, two ignored trials used
        // up every slot and the circuit stayed half-open, rejecting all requests, forever.
        var time = new TestTimeProvider();
        var state = new CircuitBreakerState(new CircuitBreakerOptions
        {
            MinimumThroughput = 1,
            DurationOfBreak = TimeSpan.FromSeconds(10),
            TrialRequestCount = 1,
            ShouldCountAsFailure = ex => ex is not IgnoredBreakerFailure
        }, time);
        state.RecordResult(false, new BreakerFailure());
        time.Advance(TimeSpan.FromSeconds(10));

        for (var trial = 0; trial < 3; trial++)
        {
            Assert.True(state.ShouldAllowRequest());
            state.RecordResult(false, new IgnoredBreakerFailure());
            Assert.Equal(CircuitState.HalfOpen, state.CurrentState);
        }
    }

    [Fact]
    public void Constructors_reject_null_dependencies_and_default_to_the_system_clock()
    {
        var logger = NullLogger<CircuitBreakerBehavior<RecoveryProbe, int>>.Instance;

        Assert.Throws<ArgumentNullException>(() => new CircuitBreakerState(null!));
        Assert.Throws<ArgumentNullException>(
            () => new CircuitBreakerBehavior<RecoveryProbe, int>(null!, new CircuitBreakerOptions()));
        Assert.Throws<ArgumentNullException>(
            () => new CircuitBreakerBehavior<RecoveryProbe, int>(logger, null!));

        var state = new CircuitBreakerState(new CircuitBreakerOptions());
        Assert.True(state.ShouldAllowRequest());
        Assert.NotNull(new CircuitBreakerBehavior<RecoveryProbe, int>(logger, new CircuitBreakerOptions()));
    }
}

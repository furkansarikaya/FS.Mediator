using System.Net.Sockets;
using FS.Mediator.Extensions;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.Retry.Behaviors;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.Retry.Models.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Pipeline;

public sealed class RetryProbeException(string message = "transient") : Exception(message);

/// <summary>Fails <see cref="Failures"/> times, then succeeds. Each attempt is logged with the virtual time it ran at.</summary>
public sealed record RetryProbe(int Failures, TimeSpan WorkPerAttempt = default) : IRequest<string>;

public sealed class RetryProbeHandler(CallLog log, TestTimeProvider time) : IRequestHandler<RetryProbe, string>
{
    public Task<string> HandleAsync(RetryProbe request, CancellationToken cancellationToken = default)
    {
        log.Add($"attempt@{(time.GetUtcNow() - TestStart).TotalMilliseconds}");
        if (request.WorkPerAttempt > TimeSpan.Zero)
            time.Advance(request.WorkPerAttempt); // a slow attempt
        var attempts = log.Entries.Count;
        return attempts <= request.Failures
            ? Task.FromException<string>(new RetryProbeException())
            : Task.FromResult($"ok:{attempts}");
    }

    private static readonly DateTimeOffset TestStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
}

/// <summary>Random whose NextDouble returns a fixed sequence, so jittered delays are exact.</summary>
public sealed class SequenceRandom(params double[] values) : Random
{
    private int _next;

    public override double NextDouble() => values[_next++ % values.Length];
}

public class RetryBehaviorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TestHarness Build(Action<RetryPolicyOptions> configure, Random? random = null)
        => TestHost.Build(s =>
        {
            s.AddRetryBehavior(o =>
            {
                o.ShouldRetryPredicate = ex => ex is RetryProbeException;
                configure(o);
            });
            if (random != null) s.AddSingleton(random);
        });

    /// <summary>
    /// Asserts the behavior waits exactly <paramref name="delay"/> before the next attempt: one tick earlier nothing
    /// happens, at <paramref name="delay"/> the next attempt runs.
    /// </summary>
    private static async Task ExpectRetryAfterAsync(TestHarness host, TimeSpan delay)
    {
        var attempts = host.Log.Entries.Count;
        await host.Time.WaitForTimersAsync();

        host.Time.Advance(delay - TimeSpan.FromTicks(1));
        Assert.Equal(attempts, host.Log.Entries.Count);
        Assert.Equal(1, host.Time.ActiveTimers);

        host.Time.Advance(TimeSpan.FromTicks(1));
        await TestTimeProvider.WaitUntilAsync(() => host.Log.Entries.Count == attempts + 1, "next retry attempt");
    }

    [Fact]
    public async Task FixedDelay_waits_the_initial_delay_between_attempts()
    {
        var host = Build(o =>
        {
            o.Strategy = RetryStrategy.FixedDelay;
            o.InitialDelay = TimeSpan.FromMilliseconds(100);
            o.MaxRetryAttempts = 3;
        });

        var send = host.Mediator.SendAsync(new RetryProbe(Failures: 2), Ct);
        await ExpectRetryAfterAsync(host, TimeSpan.FromMilliseconds(100));
        await ExpectRetryAfterAsync(host, TimeSpan.FromMilliseconds(100));

        Assert.Equal("ok:3", await send);
        Assert.Equal(["attempt@0", "attempt@100", "attempt@200"], host.Log.Entries);
    }

    [Fact]
    public async Task ExponentialBackoff_doubles_the_delay_each_attempt()
    {
        var host = Build(o =>
        {
            o.Strategy = RetryStrategy.ExponentialBackoff;
            o.InitialDelay = TimeSpan.FromMilliseconds(100);
            o.MaxRetryAttempts = 3;
        });

        var send = host.Mediator.SendAsync(new RetryProbe(Failures: 3), Ct);
        await ExpectRetryAfterAsync(host, TimeSpan.FromMilliseconds(100));
        await ExpectRetryAfterAsync(host, TimeSpan.FromMilliseconds(200));
        await ExpectRetryAfterAsync(host, TimeSpan.FromMilliseconds(400));

        Assert.Equal("ok:4", await send);
    }

    [Fact]
    public async Task ExponentialBackoffWithJitter_applies_up_to_25_percent_jitter()
    {
        // NextDouble 0.0 -> -25%, 1.0 -> +25%, 0.5 -> no jitter
        var host = Build(o =>
        {
            o.Strategy = RetryStrategy.ExponentialBackoffWithJitter;
            o.InitialDelay = TimeSpan.FromMilliseconds(100);
            o.MaxRetryAttempts = 3;
        }, new SequenceRandom(0.0, 1.0, 0.5));

        var send = host.Mediator.SendAsync(new RetryProbe(Failures: 3), Ct);
        await ExpectRetryAfterAsync(host, TimeSpan.FromMilliseconds(75));  // 100ms - 25%
        await ExpectRetryAfterAsync(host, TimeSpan.FromMilliseconds(250)); // 200ms + 25%
        await ExpectRetryAfterAsync(host, TimeSpan.FromMilliseconds(400)); // 400ms

        Assert.Equal("ok:4", await send);
    }

    [Fact]
    public async Task Unknown_strategy_falls_back_to_the_initial_delay()
    {
        var host = Build(o =>
        {
            o.Strategy = (RetryStrategy)42;
            o.InitialDelay = TimeSpan.FromMilliseconds(30);
            o.MaxRetryAttempts = 1;
        });

        var send = host.Mediator.SendAsync(new RetryProbe(Failures: 1), Ct);
        await ExpectRetryAfterAsync(host, TimeSpan.FromMilliseconds(30));

        Assert.Equal("ok:2", await send);
    }

    [Fact]
    public async Task Gives_up_once_the_total_retry_time_is_spent()
    {
        var host = Build(o =>
        {
            o.Strategy = RetryStrategy.FixedDelay;
            o.InitialDelay = TimeSpan.FromMilliseconds(10);
            o.MaxRetryAttempts = 5;
            o.MaxTotalRetryTime = TimeSpan.FromSeconds(5);
        });

        // The first attempt alone takes 6s, which is over the 5s budget.
        await Assert.ThrowsAsync<RetryProbeException>(
            () => host.Mediator.SendAsync(new RetryProbe(Failures: 10, WorkPerAttempt: TimeSpan.FromSeconds(6)), Ct));

        Assert.Single(host.Log.Entries);
        Assert.Equal(0, host.Time.ActiveTimers);
    }

    [Fact]
    public async Task Caller_cancellation_during_the_delay_stops_retrying()
    {
        var host = Build(o =>
        {
            o.Strategy = RetryStrategy.FixedDelay;
            o.InitialDelay = TimeSpan.FromSeconds(1);
            o.MaxRetryAttempts = 3;
        });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var send = host.Mediator.SendAsync(new RetryProbe(Failures: 3), cts.Token);
        await host.Time.WaitForTimersAsync();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        Assert.Single(host.Log.Entries);
    }

    [Fact]
    public void Negative_max_attempts_is_rejected_at_registration()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ServiceCollection().AddRetryBehavior(o => o.MaxRetryAttempts = -1));

        Assert.Equal(nameof(RetryPolicyOptions.MaxRetryAttempts), ex.ParamName);
    }

    [Fact]
    public async Task Max_attempts_made_negative_after_construction_runs_nothing_and_reports_the_misconfiguration()
    {
        // The options object is mutable, so validation at construction cannot rule this out entirely
        var options = new RetryPolicyOptions();
        var behavior = new RetryBehavior<RetryProbe, string>(NullLogger<RetryBehavior<RetryProbe, string>>.Instance, options);
        options.MaxRetryAttempts = -1;
        var calls = 0;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            behavior.HandleAsync(new RetryProbe(0), _ => { calls++; return Task.FromResult("ok"); }, Ct));

        Assert.Contains("without success or exception", ex.Message);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Constructor_rejects_null_dependencies()
    {
        var logger = NullLogger<RetryBehavior<RetryProbe, string>>.Instance;

        Assert.Throws<ArgumentNullException>(() => new RetryBehavior<RetryProbe, string>(null!, new RetryPolicyOptions()));
        Assert.Throws<ArgumentNullException>(() => new RetryBehavior<RetryProbe, string>(logger, null!));
    }

    [Fact]
    public async Task Defaults_to_the_system_clock_and_random_when_none_are_supplied()
    {
        var behavior = new RetryBehavior<RetryProbe, string>(
            NullLogger<RetryBehavior<RetryProbe, string>>.Instance, new RetryPolicyOptions());

        Assert.Equal("ok", await behavior.HandleAsync(new RetryProbe(0), _ => Task.FromResult("ok"), Ct));
    }

    public static TheoryData<Exception, bool> DefaultPredicateCases => new()
    {
        { new HttpRequestException("down"), true },
        { new SocketException(), true },
        { new TaskCanceledException(), true },
        { new OperationCanceledException(), true },
        { new TimeoutException("slow"), true },              // type name contains "Timeout"
        { new DbConnectionLostException(), true },           // type name contains "Connection"
        { new InvalidOperationException("Gateway TIMEOUT"), true }, // message contains "timeout"
        { new InvalidOperationException("boom"), false },
        { new ArgumentException("bad input"), false },
    };

    [Theory]
    [MemberData(nameof(DefaultPredicateCases))]
    public void Default_retry_predicate_only_retries_transient_failures(Exception exception, bool expected)
        => Assert.Equal(expected, new RetryPolicyOptions().ShouldRetryPredicate(exception));

    public sealed class DbConnectionLostException() : Exception("lost");
}

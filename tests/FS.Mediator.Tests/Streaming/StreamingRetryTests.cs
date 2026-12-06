using System.Net.Sockets;
using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.Retry.Behaviors.Streaming;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.Retry.Models.Options;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.StreamHandling.Exceptions;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Streaming;

/// <summary>
/// Fails the first <see cref="FailingAttempts"/> enumerations (after yielding <see cref="ItemsBeforeFailure"/> items),
/// then yields 0..Count-1. Attempts are counted per <see cref="Key"/> in the shared <see cref="CallLog"/>.
/// </summary>
public record FlakyStream(string Key, int FailingAttempts, int ItemsBeforeFailure = 0, int Count = 3) : IStreamRequest<int>;

public class FlakyStreamHandler(CallLog log) : IStreamRequestHandler<FlakyStream, int>
{
    public async IAsyncEnumerable<int> HandleAsync(FlakyStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        log.Add(request.Key);
        var attempt = log.Entries.Count(e => e == request.Key);
        var failing = attempt <= request.FailingAttempts;

        for (var i = 0; i < (failing ? request.ItemsBeforeFailure : request.Count); i++)
        {
            await Task.Yield();
            yield return i;
        }

        if (failing) throw new TransientStreamException($"attempt {attempt}");
    }
}

public class DbConnectionBrokenException : Exception;

public class DeadlockVictimException : Exception;

public class SqlDeadLockException : Exception;

public class StreamingRetryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TestHarness Build(Action<StreamingRetryOptions> configure) =>
        TestHost.Build(s => s.AddStreamingRetryBehavior(o =>
        {
            o.ShouldRetryPredicate = ex => ex is TransientStreamException;
            configure(o);
        }));

    private static int Attempts(TestHarness host, string key) => host.Log.Entries.Count(e => e == key);

    [Fact]
    public async Task Stream_without_failures_passes_through_without_waiting()
    {
        var host = Build(_ => { });

        var items = await host.Mediator.CreateStream(new FlakyStream("ok", FailingAttempts: 0), Ct).ToListAsync(Ct);

        Assert.Equal([0, 1, 2], items);
        Assert.Equal(1, Attempts(host, "ok"));
        Assert.Equal(0, host.Time.ActiveTimers);
    }

    [Fact]
    public async Task FixedDelay_waits_the_initial_delay_before_every_retry()
    {
        var host = Build(o =>
        {
            o.RetryStrategy = RetryStrategy.FixedDelay;
            o.InitialDelay = TimeSpan.FromMilliseconds(100);
            o.MaxRetryAttempts = 3;
        });
        var start = host.Time.GetUtcNow();

        var items = await host.Time.RunAsync(
            host.Mediator.CreateStream(new FlakyStream("fixed", FailingAttempts: 2), Ct).ToListAsync(Ct),
            TimeSpan.FromMilliseconds(100));

        Assert.Equal([0, 1, 2], items);
        Assert.Equal(3, Attempts(host, "fixed"));
        Assert.Equal(TimeSpan.FromMilliseconds(200), host.Time.GetUtcNow() - start); // 2 retries x 100ms
    }

    [Fact]
    public async Task ExponentialBackoff_doubles_the_delay_per_attempt()
    {
        var host = Build(o =>
        {
            o.RetryStrategy = RetryStrategy.ExponentialBackoff;
            o.InitialDelay = TimeSpan.FromMilliseconds(100);
            o.MaxRetryAttempts = 3;
        });
        var start = host.Time.GetUtcNow();

        var items = await host.Time.RunAsync(
            host.Mediator.CreateStream(new FlakyStream("exp", FailingAttempts: 2), Ct).ToListAsync(Ct),
            TimeSpan.FromMilliseconds(100));

        Assert.Equal([0, 1, 2], items);
        Assert.Equal(TimeSpan.FromMilliseconds(200 + 400), host.Time.GetUtcNow() - start); // 100*2^1 + 100*2^2
    }

    [Fact]
    public async Task ExponentialBackoffWithJitter_waits_within_25_percent_of_the_exponential_delay()
    {
        var host = Build(o =>
        {
            o.RetryStrategy = RetryStrategy.ExponentialBackoffWithJitter;
            o.InitialDelay = TimeSpan.FromMilliseconds(100);
            o.MaxRetryAttempts = 1;
        });

        var run = host.Mediator.CreateStream(new FlakyStream("jitter", FailingAttempts: 1), Ct).ToListAsync(Ct);

        // First retry: base 100ms * 2^1 = 200ms, jitter keeps it within [150ms, 250ms].
        await host.Time.WaitForTimersAsync();
        host.Time.Advance(TimeSpan.FromMilliseconds(149));
        Assert.Equal(1, host.Time.ActiveTimers);
        Assert.Equal(1, Attempts(host, "jitter"));

        host.Time.Advance(TimeSpan.FromMilliseconds(101));

        Assert.Equal([0, 1, 2], await run);
        Assert.Equal(2, Attempts(host, "jitter"));
    }

    [Fact]
    public async Task Unknown_strategy_falls_back_to_the_initial_delay()
    {
        var host = Build(o =>
        {
            o.RetryStrategy = (RetryStrategy)42;
            o.InitialDelay = TimeSpan.FromMilliseconds(100);
            o.MaxRetryAttempts = 2;
        });
        var start = host.Time.GetUtcNow();

        await host.Time.RunAsync(
            host.Mediator.CreateStream(new FlakyStream("unknown", FailingAttempts: 2), Ct).ToListAsync(Ct),
            TimeSpan.FromMilliseconds(100));

        Assert.Equal(TimeSpan.FromMilliseconds(200), host.Time.GetUtcNow() - start);
    }

    [Fact]
    public async Task RestartFromBeginning_replays_items_of_the_failed_attempt()
    {
        var host = Build(o =>
        {
            o.RetryStrategy = RetryStrategy.FixedDelay;
            o.InitialDelay = TimeSpan.FromMilliseconds(10);
        });

        var items = await host.Time.RunAsync(
            host.Mediator.CreateStream(new FlakyStream("partial", FailingAttempts: 1, ItemsBeforeFailure: 2), Ct).ToListAsync(Ct),
            TimeSpan.FromMilliseconds(10));

        Assert.Equal([0, 1, 0, 1, 2], items);
    }

    [Fact]
    public async Task Gives_up_after_max_attempts_with_StreamingOperationException()
    {
        var host = Build(o =>
        {
            o.RetryStrategy = RetryStrategy.FixedDelay;
            o.InitialDelay = TimeSpan.FromMilliseconds(10);
            o.MaxRetryAttempts = 2;
        });
        var delivered = new List<int>();

        var ex = await Assert.ThrowsAsync<StreamingOperationException>(() => host.Time.RunAsync(
            host.Mediator.CreateStream(new FlakyStream("exhaust", FailingAttempts: 100, ItemsBeforeFailure: 1), Ct)
                .CollectIntoAsync(delivered, Ct),
            TimeSpan.FromMilliseconds(10)));

        Assert.Equal("Stream failed after 3 attempts", ex.Message);
        Assert.Equal("attempt 3", Assert.IsType<TransientStreamException>(ex.InnerException).Message);
        Assert.Equal(1, ex.StreamPosition);
        Assert.Equal(3, ex.SuccessfulItemCount); // item 0 delivered once per attempt
        Assert.Equal(host.Time.GetUtcNow().UtcDateTime, ex.FailureTime);
        Assert.Equal(3, Attempts(host, "exhaust"));
        Assert.Equal([0, 0, 0], delivered);
    }

    [Fact]
    public async Task Non_retryable_exception_is_rethrown_without_retrying()
    {
        var host = Build(o =>
        {
            o.MaxRetryAttempts = 5;
            o.ShouldRetryPredicate = _ => false;
        });

        await Assert.ThrowsAsync<TransientStreamException>(() =>
            host.Mediator.CreateStream(new FlakyStream("fatal", FailingAttempts: 1), Ct).ToListAsync(Ct));

        Assert.Equal(1, Attempts(host, "fatal"));
        Assert.Equal(0, host.Time.ActiveTimers);
    }

    [Fact]
    public async Task Exceeding_max_total_retry_time_fails_the_stream()
    {
        // Regression: the behavior used to `return` here, ending the stream as if it had succeeded.
        var host = Build(o =>
        {
            o.RetryStrategy = RetryStrategy.FixedDelay;
            o.InitialDelay = TimeSpan.FromSeconds(1);
            o.MaxTotalRetryTime = TimeSpan.FromSeconds(1);
            o.MaxRetryAttempts = 5;
        });

        var ex = await Assert.ThrowsAsync<StreamingOperationException>(() => host.Time.RunAsync(
            host.Mediator.CreateStream(new FlakyStream("budget", FailingAttempts: 100, ItemsBeforeFailure: 2), Ct).ToListAsync(Ct),
            TimeSpan.FromSeconds(1)));

        Assert.Equal("Stream exceeded maximum retry time of 1000ms after 1 attempts", ex.Message);
        Assert.IsType<TransientStreamException>(ex.InnerException);
        Assert.Equal(2, ex.StreamPosition);
        Assert.Equal(2, ex.SuccessfulItemCount);
        Assert.Equal(host.Time.GetUtcNow().UtcDateTime, ex.FailureTime);
        Assert.Equal(1, Attempts(host, "budget"));
    }

    [Fact]
    public async Task Caller_cancellation_during_retry_delay_stops_retrying()
    {
        var host = Build(o =>
        {
            o.RetryStrategy = RetryStrategy.FixedDelay;
            o.InitialDelay = TimeSpan.FromSeconds(1);
            o.MaxRetryAttempts = 3;
        });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var run = host.Mediator.CreateStream(new FlakyStream("cancel", FailingAttempts: 100), cts.Token).ToListAsync(cts.Token);
        await host.Time.WaitForTimersAsync();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(1, Attempts(host, "cancel"));
    }

    [Fact]
    public async Task Behavior_can_be_constructed_without_a_time_provider()
    {
        var behavior = new StreamingRetryBehavior<FlakyStream, int>(
            NullLogger<StreamingRetryBehavior<FlakyStream, int>>.Instance, new StreamingRetryOptions());

        var items = await behavior
            .HandleAsync(new FlakyStream("direct", 0), ct => StreamTestExtensions.Source([7, 8], cancellationToken: ct), Ct)
            .ToListAsync(Ct);

        Assert.Equal([7, 8], items);
    }

    [Fact]
    public void Options_have_documented_defaults()
    {
        var options = new StreamingRetryOptions();

        Assert.Equal(2, options.MaxRetryAttempts);
        Assert.Equal(TimeSpan.FromSeconds(2), options.InitialDelay);
        Assert.Equal(RetryStrategy.ExponentialBackoff, options.RetryStrategy);
        Assert.Equal(TimeSpan.FromMinutes(5), options.MaxTotalRetryTime);
        Assert.Equal(StreamingRetryStrategy.RestartFromBeginning, options.ResumeStrategy);

        options.ResumeStrategy = StreamingRetryStrategy.ResumeFromLastPosition;
        Assert.Equal(StreamingRetryStrategy.ResumeFromLastPosition, options.ResumeStrategy);
    }

    private static Exception Create(string kind) => kind switch
    {
        "http" => new HttpRequestException(),
        "socket" => new SocketException(),
        "task-canceled" => new TaskCanceledException(),
        "canceled" => new OperationCanceledException(),
        "timeout-type" => new TimeoutException(),
        "connection-type" => new DbConnectionBrokenException(),
        "deadlock-type" => new DeadlockVictimException(),
        "deadlock-type-other-case" => new SqlDeadLockException(),
        "timeout-message" => new InvalidOperationException("Operation TIMEOUT expired"),
        "business" => new InvalidOperationException("boom"),
        _ => new ArgumentException("bad argument"),
    };

    [Theory]
    [InlineData("http", true)]
    [InlineData("socket", true)]
    [InlineData("task-canceled", true)]
    [InlineData("canceled", true)]
    [InlineData("timeout-type", true)]
    [InlineData("connection-type", true)]
    [InlineData("deadlock-type", true)]
    [InlineData("deadlock-type-other-case", true)]
    [InlineData("timeout-message", true)]
    [InlineData("business", false)]
    [InlineData("argument", false)]
    public void Default_predicate_retries_only_transient_exceptions(string kind, bool expected)
    {
        Assert.Equal(expected, new StreamingRetryOptions().ShouldRetryPredicate(Create(kind)));
    }
}

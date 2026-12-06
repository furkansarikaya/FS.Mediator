using System.Runtime.CompilerServices;
using FS.Mediator.Features.CircuitBreaker.Behaviors.Streaming;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.ExceptionHandling.Behaviors.Streaming;
using FS.Mediator.Features.ExceptionHandling.Models.Options;
using FS.Mediator.Features.Logging.Behaviors.Streaming;
using FS.Mediator.Features.Performance.Behaviors.Streaming;
using FS.Mediator.Features.Performance.Models.Options;
using FS.Mediator.Features.Retry.Behaviors.Streaming;
using FS.Mediator.Features.Retry.Models.Options;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.StreamHandling.Exceptions;
using FS.Mediator.Features.Timeout.Behaviors.Streaming;
using FS.Mediator.Features.Timeout.Models.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Streaming;

public record EarlyExitProbe : IStreamRequest<int>;

/// <summary>
/// Upstream stream that yields <c>itemsBeforeStall</c> items and then waits until its token is cancelled
/// (a stand-in for an endless or very long source). It records whether it saw the cancellation and was disposed.
/// </summary>
internal sealed class StallingSource(int itemsBeforeStall)
{
    private int _starts;
    private volatile bool _cancelled;
    private volatile bool _disposed;

    public int Starts => Volatile.Read(ref _starts);
    public bool Cancelled => _cancelled;
    public bool Disposed => _disposed;

    public async IAsyncEnumerable<int> Run([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _starts);
        try
        {
            for (var i = 0; i < itemsBeforeStall; i++)
            {
                await Task.Yield();
                yield return i;
            }

            try
            {
                // Never completes on its own: only cancellation ends the wait (no clock involved).
                await new TaskCompletionSource().Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _cancelled = true;
                throw;
            }
        }
        finally
        {
            _disposed = true;
        }
    }
}

/// <summary>
/// Regression tests: channel-based streaming behaviors run the upstream stream in a background producer. When the
/// consumer stopped early (break / dispose) that producer was never cancelled, so it kept reading the upstream stream
/// (and buffering into an unbounded channel) forever. The fixed behaviors cancel the producer and wait for it in the
/// iterator's finally block, so by the time the consumer's <c>await foreach</c> has left, the upstream is cancelled
/// and disposed. That is why the assertions below need no waiting at all; on the old code they fail immediately.
/// </summary>
public class EarlyExitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly EarlyExitProbe Probe = new();

    /// <summary>Takes <paramref name="count"/> items and leaves the stream with <c>break</c>.</summary>
    private static async Task<List<int>> TakeAsync(IAsyncEnumerable<int> stream, int count)
    {
        var items = new List<int>();
        await foreach (var item in stream)
        {
            items.Add(item);
            if (items.Count == count) break;
        }

        return items;
    }

    private static void AssertUpstreamStopped(StallingSource source)
    {
        Assert.True(source.Cancelled, "upstream should see the producer's cancellation");
        Assert.True(source.Disposed, "upstream enumerator should be disposed");
    }

    private static IReadOnlyList<(LogLevel Level, string Category, string Message)> Errors(CapturingLoggerProvider logs)
        => logs.Entries.Where(e => e.Level >= LogLevel.Error).ToList();

    [Fact]
    public async Task Retry_stops_the_producer_when_the_consumer_leaves_early()
    {
        var source = new StallingSource(itemsBeforeStall: 2);
        // The default predicate retries OperationCanceledException: stopping the producer must not count as a failure.
        var behavior = new StreamingRetryBehavior<EarlyExitProbe, int>(
            NullLogger<StreamingRetryBehavior<EarlyExitProbe, int>>.Instance, new StreamingRetryOptions(), new TestTimeProvider());

        var items = await TakeAsync(behavior.HandleAsync(Probe, source.Run, Ct), 2);

        Assert.Equal([0, 1], items);
        AssertUpstreamStopped(source);
        Assert.Equal(1, source.Starts); // not retried
    }

    [Fact]
    public async Task Timeout_stops_the_producer_when_the_consumer_leaves_early()
    {
        var source = new StallingSource(itemsBeforeStall: 2);
        var logs = new CapturingLoggerProvider();
        var behavior = new StreamingTimeoutBehavior<EarlyExitProbe, int>(
            logs.CreateLogger<StreamingTimeoutBehavior<EarlyExitProbe, int>>(),
            new StreamingTimeoutOptions { DefaultTimeout = TimeSpan.FromMinutes(1) }, new TestTimeProvider());

        var items = await TakeAsync(behavior.HandleAsync(Probe, source.Run, Ct), 2);

        Assert.Equal([0, 1], items);
        AssertUpstreamStopped(source);
        Assert.DoesNotContain(logs.Entries, e => e.Message.Contains("timed out")); // leaving is not a timeout
    }

    [Fact]
    public async Task Performance_stops_the_producer_when_the_consumer_leaves_early()
    {
        var source = new StallingSource(itemsBeforeStall: 2);
        var logs = new CapturingLoggerProvider();
        var behavior = new StreamingPerformanceBehavior<EarlyExitProbe, int>(
            logs.CreateLogger<StreamingPerformanceBehavior<EarlyExitProbe, int>>(), new StreamingPerformanceOptions(), new TestTimeProvider());

        var items = await TakeAsync(behavior.HandleAsync(Probe, source.Run, Ct), 2);

        Assert.Equal([0, 1], items);
        AssertUpstreamStopped(source);
        Assert.Empty(Errors(logs));
        Assert.Contains(logs.Entries, e => e.Message == "Stream EarlyExitProbe abandoned by its consumer after 2 items");
    }

    [Fact]
    public async Task ExceptionHandling_stops_the_producer_when_the_consumer_leaves_early()
    {
        var source = new StallingSource(itemsBeforeStall: 2);
        var logs = new CapturingLoggerProvider();
        var behavior = new StreamingExceptionHandlingBehavior<EarlyExitProbe, int>(
            new ServiceCollection().BuildServiceProvider(),
            logs.CreateLogger<StreamingExceptionHandlingBehavior<EarlyExitProbe, int>>(),
            new StreamingExceptionHandlingOptions());

        var items = await TakeAsync(behavior.HandleAsync(Probe, source.Run, Ct), 2);

        Assert.Equal([0, 1], items);
        AssertUpstreamStopped(source);
        Assert.Empty(Errors(logs)); // stopping the producer is not reported as a stream exception
    }

    [Fact]
    public async Task Logging_stops_the_producer_when_the_consumer_leaves_early()
    {
        var source = new StallingSource(itemsBeforeStall: 2);
        var logs = new CapturingLoggerProvider();
        var behavior = new StreamingLoggingBehavior<EarlyExitProbe, int>(
            logs.CreateLogger<StreamingLoggingBehavior<EarlyExitProbe, int>>(), timeProvider: new TestTimeProvider());

        var items = await TakeAsync(behavior.HandleAsync(Probe, source.Run, Ct), 2);

        Assert.Equal([0, 1], items);
        AssertUpstreamStopped(source);
        Assert.Empty(Errors(logs));
        Assert.Contains(logs.Entries, e => e.Message.StartsWith("Stream EarlyExitProbe abandoned by its consumer after 2 items"));
    }

    // ---- Circuit breaker (state is static per request type: every test has its own tag type) ----

    private sealed class AbandonClosedTag;
    private sealed class AbandonHalfOpenTag;
    private sealed class PreCancelledHalfOpenTag;

    private static StreamingCircuitBreakerBehavior<BreakerProbe<TTag>, int> Breaker<TTag>(TestTimeProvider time) =>
        new(NullLogger<StreamingCircuitBreakerBehavior<BreakerProbe<TTag>, int>>.Instance, new StreamingCircuitBreakerOptions
        {
            MinimumThroughput = 1,
            FailureThresholdPercentage = 100,
            DurationOfBreak = TimeSpan.FromSeconds(10),
            TrialRequestCount = 1
        }, time);

    private static Task<List<int>> Run<TTag>(StreamingCircuitBreakerBehavior<BreakerProbe<TTag>, int> breaker,
        int items, Exception? failure = null) =>
        breaker.HandleAsync(new BreakerProbe<TTag>(),
            ct => StreamTestExtensions.Source(Enumerable.Range(0, items), failure, ct), Ct).ToListAsync(Ct);

    /// <summary>Opens the circuit with one failing stream and lets the break elapse: the next stream is the trial.</summary>
    private static async Task MoveToHalfOpenAsync<TTag>(StreamingCircuitBreakerBehavior<BreakerProbe<TTag>, int> breaker, TestTimeProvider time)
    {
        await Assert.ThrowsAsync<StreamingOperationException>(() => Run(breaker, 0, new InvalidOperationException("down")));
        var rejected = await Assert.ThrowsAsync<StreamingOperationException>(() => Run(breaker, 1));
        Assert.StartsWith("Circuit breaker is open", rejected.Message);
        time.Advance(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task CircuitBreaker_stops_the_producer_when_the_consumer_leaves_early_without_tripping()
    {
        var time = new TestTimeProvider();
        var breaker = Breaker<AbandonClosedTag>(time);
        var source = new StallingSource(itemsBeforeStall: 2);

        var items = await TakeAsync(breaker.HandleAsync(new BreakerProbe<AbandonClosedTag>(), source.Run, Ct), 2);

        Assert.Equal([0, 1], items);
        AssertUpstreamStopped(source);
        // One recorded failure would open this circuit (threshold 100% of 1): leaving early must not count.
        Assert.Equal([0, 1], await Run(breaker, 2));
    }

    [Fact]
    public async Task CircuitBreaker_abandoned_trial_stream_frees_its_half_open_slot()
    {
        var time = new TestTimeProvider();
        var breaker = Breaker<AbandonHalfOpenTag>(time);
        await MoveToHalfOpenAsync(breaker, time);
        var source = new StallingSource(itemsBeforeStall: 1);

        var items = await TakeAsync(breaker.HandleAsync(new BreakerProbe<AbandonHalfOpenTag>(), source.Run, Ct), 1);

        Assert.Equal([0], items);
        AssertUpstreamStopped(source);
        // The single trial slot was given back: the next stream runs as the trial and closes the circuit.
        Assert.Equal([0, 1], await Run(breaker, 2));
        Assert.Equal([0], await Run(breaker, 1));
    }

    [Fact]
    public async Task CircuitBreaker_pre_cancelled_trial_stream_frees_its_half_open_slot_and_does_not_hang()
    {
        // Regression: the producer was started with Task.Run(..., cancellationToken). With an already cancelled token
        // the delegate never ran, so the trial slot taken by ShouldAllowStream was never given back and the circuit
        // stayed half-open, rejecting every later stream.
        var time = new TestTimeProvider();
        var breaker = Breaker<PreCancelledHalfOpenTag>(time);
        await MoveToHalfOpenAsync(breaker, time);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var upstreamInvoked = false;

        var run = breaker.HandleAsync(new BreakerProbe<PreCancelledHalfOpenTag>(), ct =>
        {
            upstreamInvoked = true;
            return StreamTestExtensions.Source([1], cancellationToken: ct);
        }, cancelled.Token).ToListAsync(Ct);

        // Bounded wait (yield loop, no clock): a hanging consumer fails here instead of blocking the run.
        await TestTimeProvider.WaitUntilAsync(() => run.IsCompleted, "pre-cancelled stream to finish");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.False(upstreamInvoked);

        Assert.Equal([0, 1], await Run(breaker, 2)); // admitted as the trial: the slot did not leak
        Assert.Equal([0], await Run(breaker, 1));    // and its success closed the circuit
    }

    // ---- Caller cancellation mid-stream keeps its existing semantics (these pass before and after the fix) ----

    private static async Task CancelMidStreamAsync(Func<CancellationToken, IAsyncEnumerable<int>> stream, StallingSource source)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var items = new List<int>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var item in stream(cts.Token))
            {
                items.Add(item);
                if (items.Count == 2) await cts.CancelAsync();
            }
        });

        Assert.Equal([0, 1], items);
        await TestTimeProvider.WaitUntilAsync(() => source.Disposed, "upstream to be disposed");
        Assert.True(source.Cancelled);
    }

    [Fact]
    public async Task Caller_cancellation_mid_stream_is_still_reported_by_performance_logging_and_exception_handling()
    {
        var performanceLogs = new CapturingLoggerProvider();
        var performance = new StreamingPerformanceBehavior<EarlyExitProbe, int>(
            performanceLogs.CreateLogger<StreamingPerformanceBehavior<EarlyExitProbe, int>>(), new StreamingPerformanceOptions(), new TestTimeProvider());
        var performanceSource = new StallingSource(2);
        await CancelMidStreamAsync(ct => performance.HandleAsync(Probe, performanceSource.Run, ct), performanceSource);
        Assert.Contains(performanceLogs.Entries, e => e.Message == "Performance monitoring failed for stream EarlyExitProbe");

        var loggingLogs = new CapturingLoggerProvider();
        var logging = new StreamingLoggingBehavior<EarlyExitProbe, int>(
            loggingLogs.CreateLogger<StreamingLoggingBehavior<EarlyExitProbe, int>>(), timeProvider: new TestTimeProvider());
        var loggingSource = new StallingSource(2);
        await CancelMidStreamAsync(ct => logging.HandleAsync(Probe, loggingSource.Run, ct), loggingSource);
        Assert.Contains(loggingLogs.Entries, e => e.Level == LogLevel.Error && e.Message.StartsWith("Stream EarlyExitProbe failed after processing 2 items"));

        var handlingLogs = new CapturingLoggerProvider();
        var handling = new StreamingExceptionHandlingBehavior<EarlyExitProbe, int>(
            new ServiceCollection().BuildServiceProvider(),
            handlingLogs.CreateLogger<StreamingExceptionHandlingBehavior<EarlyExitProbe, int>>(),
            new StreamingExceptionHandlingOptions());
        var handlingSource = new StallingSource(2);
        await CancelMidStreamAsync(ct => handling.HandleAsync(Probe, handlingSource.Run, ct), handlingSource);
        Assert.Contains(handlingLogs.Entries, e => e.Level == LogLevel.Error && e.Message.StartsWith("Exception in streaming request EarlyExitProbe"));
    }

    [Fact]
    public async Task An_OperationCanceledException_thrown_by_the_upstream_itself_is_still_a_stream_failure()
    {
        // Only a cancellation of the producer's own token means "the consumer left"; an upstream that throws
        // OperationCanceledException on its own is reported like any other failure.
        IAsyncEnumerable<int> Upstream(CancellationToken ct) =>
            StreamTestExtensions.Source([1], new OperationCanceledException("upstream gave up"), ct);

        var performanceLogs = new CapturingLoggerProvider();
        var performance = new StreamingPerformanceBehavior<EarlyExitProbe, int>(
            performanceLogs.CreateLogger<StreamingPerformanceBehavior<EarlyExitProbe, int>>(), new StreamingPerformanceOptions(), new TestTimeProvider());
        var delivered = new List<int>();
        var failure = await Assert.ThrowsAsync<OperationCanceledException>(
            () => performance.HandleAsync(Probe, Upstream, Ct).CollectIntoAsync(delivered, Ct));
        Assert.Equal("upstream gave up", failure.Message);
        Assert.Equal([1], delivered);
        Assert.Contains(performanceLogs.Entries, e => e.Message == "Performance monitoring failed for stream EarlyExitProbe");

        var loggingLogs = new CapturingLoggerProvider();
        var logging = new StreamingLoggingBehavior<EarlyExitProbe, int>(
            loggingLogs.CreateLogger<StreamingLoggingBehavior<EarlyExitProbe, int>>(), timeProvider: new TestTimeProvider());
        failure = await Assert.ThrowsAsync<OperationCanceledException>(() => logging.HandleAsync(Probe, Upstream, Ct).ToListAsync(Ct));
        Assert.Equal("upstream gave up", failure.Message);
        Assert.Contains(loggingLogs.Entries, e => e.Level == LogLevel.Error && e.Message.StartsWith("Stream EarlyExitProbe failed after processing 1 items"));

        var handlingLogs = new CapturingLoggerProvider();
        var handling = new StreamingExceptionHandlingBehavior<EarlyExitProbe, int>(
            new ServiceCollection().BuildServiceProvider(),
            handlingLogs.CreateLogger<StreamingExceptionHandlingBehavior<EarlyExitProbe, int>>(),
            new StreamingExceptionHandlingOptions());
        failure = await Assert.ThrowsAsync<OperationCanceledException>(() => handling.HandleAsync(Probe, Upstream, Ct).ToListAsync(Ct));
        Assert.Equal("upstream gave up", failure.Message);
        Assert.Contains(handlingLogs.Entries, e => e.Level == LogLevel.Error && e.Message.StartsWith("Exception in streaming request EarlyExitProbe"));
    }
}

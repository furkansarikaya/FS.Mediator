using FS.Mediator.Features.CircuitBreaker.Behaviors.Streaming;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.ExceptionHandling.Behaviors.Streaming;
using FS.Mediator.Features.ExceptionHandling.Models.Options;
using FS.Mediator.Features.HealthChecking.Behaviors.Streaming.Diagnostics;
using FS.Mediator.Features.HealthChecking.Models;
using FS.Mediator.Features.HealthChecking.Models.Enums;
using FS.Mediator.Features.HealthChecking.Models.Options;
using FS.Mediator.Features.Logging.Behaviors.Streaming;
using FS.Mediator.Features.Performance.Behaviors.Streaming;
using FS.Mediator.Features.Performance.Models.Options;
using FS.Mediator.Features.ResourceManagement.Behaviors.Streaming;
using FS.Mediator.Features.ResourceManagement.Models.Options;
using FS.Mediator.Features.Retry.Behaviors.Streaming;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.Retry.Models.Options;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Timeout.Behaviors.Streaming;
using FS.Mediator.Features.Timeout.Exceptions;
using FS.Mediator.Features.Timeout.Models.Options;
using FS.Mediator.Tests.HealthChecking;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Streaming;

public sealed record PullProbe : IStreamRequest<int>;

/// <summary>Own request type: circuit state is static per request type.</summary>
public sealed record PullBreakerProbe : IStreamRequest<int>;

/// <summary>
/// The channel-based streaming behaviors run the upstream in a background producer. They used an unbounded channel, so
/// with a slow consumer the producer read the whole upstream into memory. The channel now holds one item and the
/// producer waits for room: it is at most two items ahead of the consumer (one in the channel, one being handed over).
/// </summary>
public class PullDrivenStreamingTests
{
    private const int Taken = 3; // items the consumer takes before it stops pulling

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Safety net only: a producer that ignores cancellation fails the test instead of hanging the run.</summary>
    private static readonly TimeSpan SafetyLimit = TimeSpan.FromSeconds(10);

    public static TheoryData<string, bool> Behaviors()
    {
        var data = new TheoryData<string, bool>();
        foreach (var name in BehaviorFactories.Keys)
        {
            data.Add(name, false);
            data.Add(name, true);
        }

        return data;
    }

    private static readonly Dictionary<string, Func<Func<StreamRequestHandlerDelegate<int>, CancellationToken, IAsyncEnumerable<int>>>> BehaviorFactories = new()
    {
        ["Retry"] = () => new StreamingRetryBehavior<PullProbe, int>(
            NullLogger<StreamingRetryBehavior<PullProbe, int>>.Instance, new StreamingRetryOptions(), new TestTimeProvider())
            .Handle(),
        ["Timeout"] = () => new StreamingTimeoutBehavior<PullProbe, int>(
            NullLogger<StreamingTimeoutBehavior<PullProbe, int>>.Instance,
            new StreamingTimeoutOptions { DefaultTimeout = TimeSpan.FromMinutes(1) }, new TestTimeProvider())
            .Handle(),
        ["HealthCheck"] = () => new HealthCheckBehavior<PullProbe, int>(
            NullLogger<HealthCheckBehavior<PullProbe, int>>.Instance, new HealthCheckBehaviorOptions(),
            new RecordingHealthReporter(), new TestTimeProvider(), new FakeGarbageCollector())
            .Handle(),
        ["ResourceManagement"] = () => new StreamingResourceManagementBehavior<PullProbe, int>(
            NullLogger<StreamingResourceManagementBehavior<PullProbe, int>>.Instance,
            new StreamingResourceManagementOptions(), new TestTimeProvider(), new FakeGarbageCollector())
            .Handle(),
        ["Performance"] = () => new StreamingPerformanceBehavior<PullProbe, int>(
            NullLogger<StreamingPerformanceBehavior<PullProbe, int>>.Instance, new StreamingPerformanceOptions(), new TestTimeProvider())
            .Handle(),
        ["ExceptionHandling"] = () => new StreamingExceptionHandlingBehavior<PullProbe, int>(
            new ServiceCollection().BuildServiceProvider(),
            NullLogger<StreamingExceptionHandlingBehavior<PullProbe, int>>.Instance, new StreamingExceptionHandlingOptions())
            .Handle(),
        ["CircuitBreaker"] = () =>
        {
            var breaker = new StreamingCircuitBreakerBehavior<PullBreakerProbe, int>(
                NullLogger<StreamingCircuitBreakerBehavior<PullBreakerProbe, int>>.Instance,
                new StreamingCircuitBreakerOptions(), new TestTimeProvider());
            return (next, ct) => breaker.HandleAsync(new PullBreakerProbe(), next, ct);
        },
        ["Logging"] = () => new StreamingLoggingBehavior<PullProbe, int>(
            NullLogger<StreamingLoggingBehavior<PullProbe, int>>.Instance, timeProvider: new TestTimeProvider())
            .Handle(),
    };

    [Theory]
    [MemberData(nameof(Behaviors))]
    public async Task Producer_reads_the_upstream_only_as_fast_as_the_consumer_takes_items(string behavior, bool endByCallerCancellation)
    {
        // Endless upstream: request Taken + 2 is held at a gate, every other request yields at once (only far beyond
        // the bound does the upstream block again, so an unbounded producer is still stopped and the test ends).
        var upstream = new GatedUpstream(n => n == Taken + 2 || n > Taken + 50 ? UpstreamStep.Gate : UpstreamStep.Yield);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var stream = BehaviorFactories[behavior]()(upstream.Stream, caller.Token).GetAsyncEnumerator(Ct);

        for (var i = 1; i <= Taken; i++)
        {
            Assert.True(await stream.MoveNextAsync());
            Assert.Equal(i, stream.Current);
        }

        // The consumer stops pulling. The producer fetches ahead until it asks for item Taken + 2 ...
        await upstream.AskedAsync(Taken + 2);
        // ... and, once it has that item, runs until it can go no further.
        await upstream.ReleaseAsync(Taken + 2);

        // Item Taken + 1 waits in the channel, item Taken + 2 waits to be written: nothing more was read.
        // (An unbounded channel lets the producer read on to the next gate, request Taken + 51.)
        Assert.Equal(Taken + 2, upstream.Requested);

        // The producer blocked on the full channel still observes its token: leaving or cancelling stops it and
        // disposes the upstream.
        if (endByCallerCancellation)
        {
            await caller.CancelAsync();
            await upstream.Disposed.Task.WaitAsync(SafetyLimit, Ct);
            try { await stream.DisposeAsync(); }
            catch (OperationCanceledException) { } // a cancelled stream may report it on disposal
        }
        else
        {
            await stream.DisposeAsync();
            await upstream.Disposed.Task.WaitAsync(SafetyLimit, Ct);
        }

        Assert.Equal(Taken + 2, upstream.Requested);
    }

    // ---- Time-based behaviors: waiting for the consumer is not upstream time ----

    /// <summary>
    /// Shared scenario: the upstream takes <paramref name="firstItemTime"/> for item 1 and yields item 2 at once. The
    /// consumer takes item 1 and stops; the producer then holds item 3 (gated, released at once) and waits for room.
    /// Returns when the producer is parked on the full channel; the caller then lets <paramref name="consumerPause"/>
    /// pass and the consumer resumes.
    /// </summary>
    private static async Task<IAsyncEnumerator<int>> StartWithSlowConsumerAsync(
        GatedUpstream upstream, IAsyncEnumerable<int> stream, TestTimeProvider time, TimeSpan firstItemTime, TimeSpan consumerPause)
    {
        var enumerator = stream.GetAsyncEnumerator(Ct);
        var first = enumerator.MoveNextAsync();

        await upstream.AskedAsync(1);
        time.Advance(firstItemTime);
        await upstream.ReleaseAsync(1);
        Assert.True(await first);
        Assert.Equal(1, enumerator.Current);

        // Item 2 goes into the channel; item 3 can only wait for room
        await upstream.AskedAsync(3);
        await upstream.ReleaseAsync(3);
        Assert.Equal(3, upstream.Requested);

        time.Advance(consumerPause); // the consumer is busy elsewhere
        return enumerator;
    }

    private static async Task<List<int>> DrainAsync(IAsyncEnumerator<int> enumerator)
    {
        var items = new List<int>();
        while (await enumerator.MoveNextAsync()) items.Add(enumerator.Current);
        await enumerator.DisposeAsync();
        return items;
    }

    private static UpstreamStep GatesAtOneAndThree(int n, int end) =>
        n == 1 || n == 3 ? UpstreamStep.Gate : n >= end ? UpstreamStep.End : UpstreamStep.Yield;

    [Fact]
    public async Task Timeout_slow_consumer_does_not_use_up_the_upstream_budget()
    {
        var time = new TestTimeProvider();
        var behavior = new StreamingTimeoutBehavior<PullProbe, int>(NullLogger<StreamingTimeoutBehavior<PullProbe, int>>.Instance,
            new StreamingTimeoutOptions { DefaultTimeout = TimeSpan.FromSeconds(10) }, time);
        var upstream = new GatedUpstream(n => GatesAtOneAndThree(n, end: 4));

        var stream = await StartWithSlowConsumerAsync(upstream, behavior.HandleAsync(new PullProbe(), upstream.Stream, Ct),
            time, firstItemTime: TimeSpan.FromSeconds(4), consumerPause: TimeSpan.FromMinutes(1));

        Assert.Equal(0, time.ActiveTimers); // the meter is paused while the producer waits for the consumer
        Assert.Equal([2, 3], await DrainAsync(stream)); // a minute of consumer time, 4s of upstream time: no timeout
    }

    [Fact]
    public async Task Timeout_slow_upstream_still_times_out_on_its_accumulated_time()
    {
        var time = new TestTimeProvider();
        var timeout = TimeSpan.FromSeconds(10);
        var logs = new CapturingLoggerProvider();
        var behavior = new StreamingTimeoutBehavior<PullProbe, int>(logs.CreateLogger<StreamingTimeoutBehavior<PullProbe, int>>(),
            new StreamingTimeoutOptions { DefaultTimeout = timeout }, time);
        var upstream = new GatedUpstream(n => n is 1 or 3 or 4 ? UpstreamStep.Gate : UpstreamStep.Yield);

        var stream = await StartWithSlowConsumerAsync(upstream, behavior.HandleAsync(new PullProbe(), upstream.Stream, Ct),
            time, firstItemTime: TimeSpan.FromSeconds(4), consumerPause: TimeSpan.FromMinutes(1));

        // The consumer resumes; the producer hands over item 3 and asks the (now slow) upstream for item 4
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal(2, stream.Current);
        await upstream.AskedAsync(4);

        // 4s were used on item 1: 6s are left, whatever the consumer did meanwhile
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.DoesNotContain(logs.Entries, e => e.Message.Contains("timed out"));
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.True(await stream.MoveNextAsync()); // items produced in time are still delivered
        Assert.Equal(3, stream.Current);
        var ex = await Assert.ThrowsAsync<MediatorTimeoutException>(async () => await stream.MoveNextAsync());
        Assert.Equal(timeout, ex.ConfiguredTimeout);
        await stream.DisposeAsync();
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public async Task HealthCheck_slow_consumer_is_not_reported_as_an_upstream_stall()
    {
        var time = new TestTimeProvider();
        var reporter = new RecordingHealthReporter();
        var behavior = new HealthCheckBehavior<PullProbe, int>(NullLogger<HealthCheckBehavior<PullProbe, int>>.Instance,
            new HealthCheckBehaviorOptions { StallDetectionThresholdSeconds = 5 }, reporter, time, new FakeGarbageCollector());
        var upstream = new GatedUpstream(n => n is 1 or 3 or 4 ? UpstreamStep.Gate : n >= 5 ? UpstreamStep.End : UpstreamStep.Yield);
        List<HealthWarning> Stalls() => reporter.CriticalIssues.Select(c => c.Warning)
            .Where(w => w.Type == HealthWarningType.StreamStalled).ToList();

        // A minute without new items, all of it spent waiting for the consumer: not a stall
        var stream = await StartWithSlowConsumerAsync(upstream, behavior.HandleAsync(new PullProbe(), upstream.Stream, Ct),
            time, firstItemTime: TimeSpan.Zero, consumerPause: TimeSpan.FromMinutes(1));
        Assert.Empty(Stalls());

        // The consumer takes item 2, so item 3 is handed over and the upstream is asked for item 4: a real stall of the
        // upstream is measured from that moment
        Assert.True(await stream.MoveNextAsync());
        await upstream.AskedAsync(4);
        time.Advance(TimeSpan.FromSeconds(4));
        Assert.Empty(Stalls());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("No items processed for 5.0 seconds", Assert.Single(Stalls()).Message);

        await upstream.ReleaseAsync(4);
        Assert.Equal([3, 4], await DrainAsync(stream));
        // The final assessment does not see the consumer wait as a stall either: only the real one is recorded
        Assert.Single(reporter.LastMetrics!.HealthWarnings, w => w.Type == HealthWarningType.StreamStalled);
    }

    [Fact]
    public async Task Performance_measures_the_upstream_and_leaves_out_the_consumer_wait()
    {
        var time = new TestTimeProvider();
        var logs = new CapturingLoggerProvider();
        var behavior = new StreamingPerformanceBehavior<PullProbe, int>(logs.CreateLogger<StreamingPerformanceBehavior<PullProbe, int>>(),
            new StreamingPerformanceOptions { TotalDurationWarningMs = 10_000, MinimumThroughputItemsPerSecond = 1 }, time);
        var upstream = new GatedUpstream(n => GatesAtOneAndThree(n, end: 4));

        var stream = await StartWithSlowConsumerAsync(upstream, behavior.HandleAsync(new PullProbe(), upstream.Stream, Ct),
            time, firstItemTime: TimeSpan.FromMilliseconds(500), consumerPause: TimeSpan.FromMinutes(1));

        Assert.Equal([2, 3], await DrainAsync(stream));
        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Debug && e.Message == "Stream PullProbe completed: 500ms, 3 items, 6.0 items/sec");
    }

    [Fact]
    public async Task Logging_reports_upstream_duration_and_consumer_wait_separately()
    {
        var time = new TestTimeProvider();
        var logs = new CapturingLoggerProvider();
        var behavior = new StreamingLoggingBehavior<PullProbe, int>(logs.CreateLogger<StreamingLoggingBehavior<PullProbe, int>>(), timeProvider: time);
        var upstream = new GatedUpstream(n => GatesAtOneAndThree(n, end: 4));

        var stream = await StartWithSlowConsumerAsync(upstream, behavior.HandleAsync(new PullProbe(), upstream.Stream, Ct),
            time, firstItemTime: TimeSpan.FromMilliseconds(500), consumerPause: TimeSpan.FromMinutes(1));

        Assert.Equal([2, 3], await DrainAsync(stream));
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Information
            && e.Message.StartsWith("Stream PullProbe completed successfully: 3 items in 500ms (6.0 items/sec), consumer wait 60000ms - Correlation: "));
    }

    // ---- Retry ----

    private static StreamingRetryBehavior<PullProbe, int> Retry(TestTimeProvider time) => new(
        NullLogger<StreamingRetryBehavior<PullProbe, int>>.Instance,
        new StreamingRetryOptions
        {
            ResumeStrategy = StreamingRetryStrategy.ResumeFromLastPosition,
            RetryStrategy = RetryStrategy.FixedDelay,
            InitialDelay = TimeSpan.Zero,
            MaxRetryAttempts = 1,
            MaxTotalRetryTime = TimeSpan.FromSeconds(10),
            ShouldRetryPredicate = ex => ex is TransientStreamException
        }, time);

    [Fact]
    public async Task Retry_time_budget_leaves_out_the_consumer_wait()
    {
        var time = new TestTimeProvider();
        var upstream = new GatedUpstream(n => n is 1 or 3 or 4 ? UpstreamStep.Gate : UpstreamStep.Yield);
        var runs = 0;
        IAsyncEnumerable<int> Next(CancellationToken ct) =>
            runs++ == 0 ? upstream.Stream(ct) : StreamTestExtensions.Source([1, 2, 3, 4, 5], cancellationToken: ct);

        var stream = await StartWithSlowConsumerAsync(upstream, Retry(time).HandleAsync(new PullProbe(), Next, Ct),
            time, firstItemTime: TimeSpan.Zero, consumerPause: TimeSpan.FromMinutes(1));

        // The consumer resumes, then the first run fails. A minute has passed, but none of it on the upstream or on
        // retry delays: the 10s budget allows the retry.
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal(2, stream.Current);
        await upstream.AskedAsync(4);
        await upstream.ReleaseAsync(4, new TransientStreamException());

        Assert.Equal([3, 4, 5], await DrainAsync(stream));
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Retry_resume_counts_an_item_still_in_the_channel_as_delivered()
    {
        // When the upstream fails, item 2 is still in the channel (the consumer has only taken item 1). It is delivered
        // before the outcome, so the resumed run skips it: every position arrives exactly once.
        var time = new TestTimeProvider();
        var upstream = new GatedUpstream(n => n == 3 ? UpstreamStep.Gate : UpstreamStep.Yield);
        var runs = 0;
        IAsyncEnumerable<int> Next(CancellationToken ct) =>
            runs++ == 0 ? upstream.Stream(ct) : StreamTestExtensions.Source([1, 2, 3, 4], cancellationToken: ct);

        var stream = Retry(time).HandleAsync(new PullProbe(), Next, Ct).GetAsyncEnumerator(Ct);
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal(1, stream.Current);
        await upstream.AskedAsync(3);
        await upstream.ReleaseAsync(3, new TransientStreamException());

        Assert.Equal([2, 3, 4], await DrainAsync(stream));
    }
}

internal static class PipelineExtensions
{
    /// <summary>Adapts a behavior over <see cref="PullProbe"/> to the theory's pipeline shape.</summary>
    public static Func<StreamRequestHandlerDelegate<int>, CancellationToken, IAsyncEnumerable<int>> Handle(
        this IStreamPipelineBehavior<PullProbe, int> behavior) =>
        (next, ct) => behavior.HandleAsync(new PullProbe(), next, ct);
}

using System.Runtime.CompilerServices;
using FS.Mediator.Features.Retry.Behaviors.Streaming;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.Retry.Models.Options;
using FS.Mediator.Features.StreamHandling.Exceptions;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Tests.Streaming;

/// <summary>
/// Upstream whose every run is scripted: run <c>n</c> yields positions <c>0..Items-1</c> and then fails or completes.
/// Runs past the end of the script complete with <see cref="FinalItems"/> items. Every run yields the same item at the
/// same position, i.e. the deterministic stream <see cref="StreamingRetryStrategy.ResumeFromLastPosition"/> requires.
/// </summary>
internal sealed class ScriptedUpstream(params (int Items, bool Fails)[] runs)
{
    private int _runs;
    private int _disposedRuns;
    private volatile bool _cancelled;

    public int FinalItems { get; init; } = 5;

    /// <summary>When set, the unscripted run waits for cancellation after its items instead of completing.</summary>
    public bool FinalRunStalls { get; init; }

    public int Runs => Volatile.Read(ref _runs);
    public int DisposedRuns => Volatile.Read(ref _disposedRuns);
    public bool Cancelled => _cancelled;

    public async IAsyncEnumerable<int> Run([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var run = Interlocked.Increment(ref _runs);
        var (items, fails) = run <= runs.Length ? runs[run - 1] : (FinalItems, false);
        try
        {
            for (var i = 0; i < items; i++)
            {
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                yield return i;
            }

            if (fails) throw new TransientStreamException($"run {run}");

            if (run > runs.Length && FinalRunStalls)
            {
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
        }
        finally
        {
            Interlocked.Increment(ref _disposedRuns);
        }
    }
}

/// <summary>
/// <see cref="StreamingRetryOptions.ResumeStrategy"/>: a retry always runs the upstream again; RestartFromBeginning
/// passes the replayed items on (duplicates), ResumeFromLastPosition drops the positions already delivered.
/// </summary>
public class StreamingRetryResumeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly FlakyStream Request = new("resume", FailingAttempts: 0);

    private sealed record Setup(StreamingRetryBehavior<FlakyStream, int> Behavior, CapturingLoggerProvider Logs, TestTimeProvider Time);

    private static Setup Create(StreamingRetryStrategy strategy, Action<StreamingRetryOptions>? configure = null)
    {
        var options = new StreamingRetryOptions
        {
            ResumeStrategy = strategy,
            RetryStrategy = RetryStrategy.FixedDelay,
            InitialDelay = TimeSpan.Zero, // no timer: retries run back to back
            MaxRetryAttempts = 3,
            ShouldRetryPredicate = ex => ex is TransientStreamException,
        };
        configure?.Invoke(options);
        var logs = new CapturingLoggerProvider();
        var time = new TestTimeProvider();
        return new Setup(
            new StreamingRetryBehavior<FlakyStream, int>(logs.CreateLogger<StreamingRetryBehavior<FlakyStream, int>>(), options, time),
            logs, time);
    }

    private static List<string> Messages(CapturingLoggerProvider logs, LogLevel level, string fragment) =>
        logs.Entries.Where(e => e.Level == level && e.Message.Contains(fragment)).Select(e => e.Message).ToList();

    [Theory]
    [InlineData(StreamingRetryStrategy.RestartFromBeginning, new[] { 0, 1, 0, 1, 2, 3, 4 })]
    [InlineData(StreamingRetryStrategy.ResumeFromLastPosition, new[] { 0, 1, 2, 3, 4 })]
    public async Task Retry_after_a_partial_run_delivers_duplicates_only_with_restart(StreamingRetryStrategy strategy, int[] expected)
    {
        var upstream = new ScriptedUpstream((2, true));
        var setup = Create(strategy);

        var items = await setup.Behavior.HandleAsync(Request, upstream.Run, Ct).ToListAsync(Ct);

        Assert.Equal(expected, items);
        Assert.Equal(2, upstream.Runs);
    }

    [Fact]
    public async Task Restart_is_the_default_and_logs_no_skipping()
    {
        Assert.Equal(StreamingRetryStrategy.RestartFromBeginning, new StreamingRetryOptions().ResumeStrategy);
        var upstream = new ScriptedUpstream((3, true));
        var setup = Create(new StreamingRetryOptions().ResumeStrategy);

        var items = await setup.Behavior.HandleAsync(Request, upstream.Run, Ct).ToListAsync(Ct);

        Assert.Equal([0, 1, 2, 0, 1, 2, 3, 4], items);
        Assert.Empty(Messages(setup.Logs, LogLevel.Debug, "skipping"));
    }

    [Fact]
    public async Task Resume_skips_the_delivered_items_on_every_retry()
    {
        var upstream = new ScriptedUpstream((2, true), (4, true)) { FinalItems = 6 };
        var setup = Create(StreamingRetryStrategy.ResumeFromLastPosition);

        var items = await setup.Behavior.HandleAsync(Request, upstream.Run, Ct).ToListAsync(Ct);

        Assert.Equal([0, 1, 2, 3, 4, 5], items);
        Assert.Equal(3, upstream.Runs);
        Assert.Equal(
            ["Resuming stream FlakyStream: skipping the first 2 items already delivered",
             "Resuming stream FlakyStream: skipping the first 4 items already delivered"],
            Messages(setup.Logs, LogLevel.Debug, "skipping"));
        Assert.Contains(Messages(setup.Logs, LogLevel.Information, "succeeded"), m => m.Contains("processed 6 items"));
    }

    [Fact]
    public async Task Failure_while_skipping_keeps_the_delivered_position()
    {
        // Run 2 fails after 1 item, before reaching position 3: nothing new is delivered and run 3 still skips 3.
        var upstream = new ScriptedUpstream((3, true), (1, true));
        var setup = Create(StreamingRetryStrategy.ResumeFromLastPosition);

        var items = await setup.Behavior.HandleAsync(Request, upstream.Run, Ct).ToListAsync(Ct);

        Assert.Equal([0, 1, 2, 3, 4], items);
        Assert.Equal(3, upstream.Runs);
        Assert.Equal(2, Messages(setup.Logs, LogLevel.Debug, "skipping the first 3 items").Count);
    }

    [Fact]
    public async Task Exhausted_resume_reports_the_delivered_position()
    {
        var upstream = new ScriptedUpstream((2, true), (3, true), (1, true));
        var setup = Create(StreamingRetryStrategy.ResumeFromLastPosition, o => o.MaxRetryAttempts = 2);
        var delivered = new List<int>();

        var ex = await Assert.ThrowsAsync<StreamingOperationException>(() =>
            setup.Behavior.HandleAsync(Request, upstream.Run, Ct).CollectIntoAsync(delivered, Ct));

        Assert.Equal("Stream failed after 3 attempts", ex.Message);
        Assert.Equal(3, ex.StreamPosition); // positions 0..2 reached the consumer
        Assert.Equal(3, ex.SuccessfulItemCount);
        Assert.Equal([0, 1, 2], delivered);
        Assert.Equal(3, upstream.Runs);
    }

    [Fact]
    public async Task Resumed_run_that_ends_early_logs_a_warning()
    {
        // A stream that is not repeatable: the second run is shorter than what was already delivered.
        var upstream = new ScriptedUpstream((3, true)) { FinalItems = 1 };
        var setup = Create(StreamingRetryStrategy.ResumeFromLastPosition);

        var items = await setup.Behavior.HandleAsync(Request, upstream.Run, Ct).ToListAsync(Ct);

        Assert.Equal([0, 1, 2], items);
        Assert.Equal(
            ["Resumed stream FlakyStream completed after 1 items, before the 3 items already delivered; nothing new was delivered"],
            Messages(setup.Logs, LogLevel.Warning, "Resumed stream"));
    }

    [Fact]
    public async Task Caller_cancellation_during_the_retry_delay_stops_resuming()
    {
        var upstream = new ScriptedUpstream((2, true));
        var setup = Create(StreamingRetryStrategy.ResumeFromLastPosition, o => o.InitialDelay = TimeSpan.FromSeconds(1));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var delivered = new List<int>();

        var run = setup.Behavior.HandleAsync(Request, upstream.Run, cts.Token).CollectIntoAsync(delivered, cts.Token);
        await setup.Time.WaitForTimersAsync(); // the producer is waiting before the second run
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal([0, 1], delivered);
        Assert.Equal(1, upstream.Runs);
    }

    [Fact]
    public async Task Consumer_leaving_during_a_resumed_run_stops_the_upstream()
    {
        var upstream = new ScriptedUpstream((2, true)) { FinalItems = 4, FinalRunStalls = true };
        var setup = Create(StreamingRetryStrategy.ResumeFromLastPosition);
        var items = new List<int>();

        await foreach (var item in setup.Behavior.HandleAsync(Request, upstream.Run, Ct))
        {
            items.Add(item);
            if (items.Count == 4) break;
        }

        Assert.Equal([0, 1, 2, 3], items);
        Assert.Equal(2, upstream.Runs);
        Assert.True(upstream.Cancelled, "the resumed run should see the producer's cancellation");
        Assert.Equal(2, upstream.DisposedRuns); // both runs' enumerators were released
    }
}

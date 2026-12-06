using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.Logging.Behaviors;
using FS.Mediator.Features.Logging.Behaviors.Streaming;
using FS.Mediator.Features.Logging.Models.Options;
using FS.Mediator.Features.Performance.Behaviors;
using FS.Mediator.Features.Performance.Behaviors.Streaming;
using FS.Mediator.Features.Performance.Models.Options;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.StreamHandling.Exceptions;
using FS.Mediator.Tests.Pipeline.Support;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Pipeline;

public sealed class TimedWorkFailure() : Exception("work failed");

/// <summary>A request whose handler "takes" <see cref="Work"/> of virtual time, then optionally fails.</summary>
public sealed record TimedWork(TimeSpan Work, bool Fail = false) : IRequest<string>;

public sealed class TimedWorkHandler(TestTimeProvider time) : IRequestHandler<TimedWork, string>
{
    public Task<string> HandleAsync(TimedWork request, CancellationToken cancellationToken = default)
    {
        time.Advance(request.Work);
        return request.Fail ? Task.FromException<string>(new TimedWorkFailure()) : Task.FromResult("done");
    }
}

/// <summary>
/// A stream of <see cref="Count"/> items. Before item i it spends <see cref="FirstItemDelay"/> (i = 1) or
/// <see cref="PerItem"/> (i > 1) of virtual time; it fails instead of producing item <see cref="FailAt"/>.
/// </summary>
public sealed record TimedStream(int Count, TimeSpan PerItem = default, TimeSpan FirstItemDelay = default, int FailAt = 0)
    : IStreamRequest<int>;

public sealed class TimedStreamHandler(TestTimeProvider time) : IStreamRequestHandler<TimedStream, int>
{
    public async IAsyncEnumerable<int> HandleAsync(TimedStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 1; i <= request.Count; i++)
        {
            await Task.Yield();
            time.Advance(i == 1 ? request.FirstItemDelay : request.PerItem);
            if (i == request.FailAt)
                throw new TimedWorkFailure();
            yield return i;
        }
    }
}

internal static class StreamExtensions
{
    public static async Task<List<T>> ToListAsync<T>(this IAsyncEnumerable<T> source)
    {
        var items = new List<T>();
        await foreach (var item in source)
            items.Add(item);
        return items;
    }
}

public class LoggingBehaviorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Logs_start_and_success_with_elapsed_time()
    {
        var (host, logs) = PipelineHost.BuildWithLogs(s => s.AddLoggingBehavior());

        Assert.Equal("done", await host.Mediator.SendAsync(new TimedWork(TimeSpan.FromMilliseconds(250)), Ct));

        var messages = logs.For("FS.Mediator.Features.Logging").Select(e => (e.Level, e.Message)).ToList();
        Assert.Equal([
            (LogLevel.Information, "Handling request TimedWork"),
            (LogLevel.Information, "Request TimedWork handled successfully in 250ms")
        ], messages);
    }

    [Fact]
    public async Task Logs_failure_with_elapsed_time_and_rethrows()
    {
        var (host, logs) = PipelineHost.BuildWithLogs(s => s.AddLoggingBehavior());

        await Assert.ThrowsAsync<TimedWorkFailure>(
            () => host.Mediator.SendAsync(new TimedWork(TimeSpan.FromMilliseconds(40), Fail: true), Ct));

        var error = Assert.Single(logs.For("FS.Mediator.Features.Logging"), e => e.Level == LogLevel.Error);
        Assert.Equal("Request TimedWork failed after 40ms", error.Message);
        Assert.IsType<TimedWorkFailure>(error.Exception);
    }

    [Fact]
    public async Task Defaults_to_the_system_clock()
    {
        var behavior = new LoggingBehavior<TimedWork, string>(NullLogger<LoggingBehavior<TimedWork, string>>.Instance);

        Assert.Equal("x", await behavior.HandleAsync(new TimedWork(TimeSpan.Zero), _ => Task.FromResult("x"), Ct));
    }
}

public class PerformanceBehaviorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(499, false)]
    [InlineData(500, false)]
    [InlineData(501, true)]
    public async Task Warns_only_when_the_request_takes_longer_than_the_threshold(int workMs, bool warns)
    {
        var (host, logs) = PipelineHost.BuildWithLogs(s => s.AddPerformanceBehavior(warningThresholdMs: 500));

        Assert.Equal("done", await host.Mediator.SendAsync(new TimedWork(TimeSpan.FromMilliseconds(workMs)), Ct));

        var warnings = logs.For("FS.Mediator.Features.Performance").Where(e => e.Level == LogLevel.Warning).Select(e => e.Message);
        string[] expected = warns ? [$"Long running request detected: TimedWork took {workMs}ms"] : [];
        Assert.Equal(expected, warnings);
    }

    [Fact]
    public async Task Failure_propagates_without_a_performance_warning()
    {
        var (host, logs) = PipelineHost.BuildWithLogs(s => s.AddPerformanceBehavior(warningThresholdMs: 10));

        await Assert.ThrowsAsync<TimedWorkFailure>(
            () => host.Mediator.SendAsync(new TimedWork(TimeSpan.FromSeconds(1), Fail: true), Ct));

        Assert.Empty(logs.For("FS.Mediator.Features.Performance"));
    }

    [Fact]
    public async Task Constructor_rejects_null_dependencies_and_defaults_to_the_system_clock()
    {
        var logger = NullLogger<PerformanceBehavior<TimedWork, string>>.Instance;

        Assert.Throws<ArgumentNullException>(() => new PerformanceBehavior<TimedWork, string>(null!, new PerformanceBehaviorOptions()));
        Assert.Throws<ArgumentNullException>(() => new PerformanceBehavior<TimedWork, string>(logger, null!));

        var behavior = new PerformanceBehavior<TimedWork, string>(logger, new PerformanceBehaviorOptions());
        Assert.Equal("x", await behavior.HandleAsync(new TimedWork(TimeSpan.Zero), _ => Task.FromResult("x"), Ct));
    }
}

public class StreamingLoggingBehaviorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TestHarness Host, CapturingLoggerProvider Logs) Build(Action<StreamingLoggingOptions> configure)
        => PipelineHost.BuildWithLogs(s => s.AddStreamingLoggingBehavior(configure));

    private static List<string> Messages(CapturingLoggerProvider logs, LogLevel level)
        => logs.For("FS.Mediator.Features.Logging").Where(e => e.Level == level).Select(e => e.Message).ToList();

    [Fact]
    public async Task Logs_progress_every_n_items_and_completion()
    {
        var (host, logs) = Build(o =>
        {
            o.LogProgressEveryNItems = 2;
            o.LogProgressEveryNSeconds = 0;
        });

        var items = await host.Mediator.CreateStream(new TimedStream(5, PerItem: TimeSpan.FromMilliseconds(100)), Ct).ToListAsync();

        Assert.Equal([1, 2, 3, 4, 5], items);
        var progress = Messages(logs, LogLevel.Debug);
        Assert.Equal(2, progress.Count);
        Assert.StartsWith("Stream TimedStream progress: 2 items processed in 100ms (20.0 items/sec)", progress[0]);
        Assert.StartsWith("Stream TimedStream progress: 4 items processed in 300ms", progress[1]);

        var info = Messages(logs, LogLevel.Information);
        Assert.StartsWith("Starting stream processing for TimedStream with correlation ", info[0]);
        Assert.StartsWith("Stream TimedStream completed successfully: 5 items in 400ms (12.5 items/sec)", info[1]);
    }

    [Fact]
    public async Task Logs_progress_when_the_time_interval_has_passed()
    {
        var (host, logs) = Build(o =>
        {
            o.LogProgressEveryNItems = 0;
            o.LogProgressEveryNSeconds = 10;
        });

        // Items arrive at 4s, 8s, 12s, 16s, 20s and 24s: progress is due at 12s and again at 24s.
        await host.Mediator.CreateStream(new TimedStream(6, PerItem: TimeSpan.FromSeconds(4), FirstItemDelay: TimeSpan.FromSeconds(4)), Ct).ToListAsync();

        var progress = Messages(logs, LogLevel.Debug);
        Assert.Equal(2, progress.Count);
        Assert.StartsWith("Stream TimedStream progress: 3 items processed in 12000ms", progress[0]);
        Assert.StartsWith("Stream TimedStream progress: 6 items processed in 24000ms", progress[1]);
    }

    [Fact]
    public async Task Empty_stream_completes_with_zero_rate()
    {
        var (host, logs) = Build(_ => { });

        Assert.Empty(await host.Mediator.CreateStream(new TimedStream(0), Ct).ToListAsync());

        Assert.Contains(Messages(logs, LogLevel.Information), m => m.StartsWith("Stream TimedStream completed successfully: 0 items in 0ms (0.0 items/sec)"));
        Assert.Empty(Messages(logs, LogLevel.Debug));
    }

    [Fact]
    public async Task Failure_is_logged_and_rethrown_after_the_items_produced_before_it()
    {
        var (host, logs) = Build(_ => { });

        var items = new List<int>();
        await Assert.ThrowsAsync<TimedWorkFailure>(async () =>
        {
            await foreach (var item in host.Mediator.CreateStream(new TimedStream(5, PerItem: TimeSpan.FromMilliseconds(10), FailAt: 3), Ct))
                items.Add(item);
        });

        Assert.Equal([1, 2], items);
        var error = Assert.Single(logs.For("FS.Mediator.Features.Logging"), e => e.Level == LogLevel.Error);
        Assert.StartsWith("Stream TimedStream failed after processing 2 items in 20ms", error.Message);
    }

    [Fact]
    public async Task Failure_of_the_processing_task_itself_is_wrapped_in_StreamingOperationException()
    {
        var (host, logs) = Build(_ => { });
        logs.ThrowWhen = e => e.Level == LogLevel.Error; // the error log inside the processing task fails too

        var ex = await Assert.ThrowsAsync<StreamingOperationException>(
            () => host.Mediator.CreateStream(new TimedStream(3, FailAt: 2), Ct).ToListAsync());

        Assert.Equal("Stream processing task failed for TimedStream", ex.Message);
        Assert.Equal(1, ex.StreamPosition);
        Assert.Equal(1, ex.SuccessfulItemCount);
        Assert.Equal(host.Time.GetUtcNow().UtcDateTime, ex.FailureTime);
        Assert.NotNull(ex.InnerException);
    }

    [Fact]
    public async Task Missing_options_and_clock_use_the_defaults()
    {
        var behavior = new StreamingLoggingBehavior<CountTo, int>(NullLogger<StreamingLoggingBehavior<CountTo, int>>.Instance);
        var host = TestHost.Build();

        var items = await behavior.HandleAsync(new CountTo(3), ct => host.Mediator.CreateStream(new CountTo(3), ct), Ct).ToListAsync();

        Assert.Equal([1, 2, 3], items);
    }
}

public class StreamingPerformanceBehaviorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TestHarness Host, CapturingLoggerProvider Logs) Build(Action<StreamingPerformanceOptions> configure)
        => PipelineHost.BuildWithLogs(s => s.AddStreamingPerformanceBehavior(configure));

    private static List<string> Messages(CapturingLoggerProvider logs, LogLevel level)
        => logs.For("FS.Mediator.Features.Performance").Where(e => e.Level == level).Select(e => e.Message).ToList();

    [Fact]
    public async Task Warns_about_slow_first_item_low_throughput_and_long_duration()
    {
        var (host, logs) = Build(o =>
        {
            o.TimeToFirstItemWarningMs = 100;
            o.ThroughputCheckIntervalSeconds = 1;
            o.MinimumThroughputItemsPerSecond = 10;
            o.TotalDurationWarningMs = 1_000;
        });

        // First item after 200ms, then one every 500ms: 4 items in 1.7s.
        var items = await host.Mediator.CreateStream(
            new TimedStream(4, PerItem: TimeSpan.FromMilliseconds(500), FirstItemDelay: TimeSpan.FromMilliseconds(200)), Ct).ToListAsync();

        Assert.Equal([1, 2, 3, 4], items);
        Assert.Equal([
            "Slow time to first item for TimedStream: 200ms",
            "Low throughput detected for TimedStream: 2.5 items/sec (minimum: 10)", // 3 items at 1.2s
            "Long-running stream detected for TimedStream: 1700ms, 4 items, 2.4 items/sec"
        ], Messages(logs, LogLevel.Warning));
    }

    [Fact]
    public async Task Healthy_stream_only_logs_a_debug_summary()
    {
        var (host, logs) = Build(o =>
        {
            o.TimeToFirstItemWarningMs = 100;
            o.ThroughputCheckIntervalSeconds = 1;
            o.MinimumThroughputItemsPerSecond = 1;
            o.TotalDurationWarningMs = 10_000;
        });

        await host.Mediator.CreateStream(
            new TimedStream(4, PerItem: TimeSpan.FromMilliseconds(500), FirstItemDelay: TimeSpan.FromMilliseconds(50)), Ct).ToListAsync();

        Assert.Empty(Messages(logs, LogLevel.Warning));
        Assert.Equal(["Stream TimedStream completed: 1550ms, 4 items, 2.6 items/sec"], Messages(logs, LogLevel.Debug));
    }

    [Fact]
    public async Task Empty_stream_reports_zero_throughput()
    {
        var (host, logs) = Build(_ => { });

        Assert.Empty(await host.Mediator.CreateStream(new TimedStream(0), Ct).ToListAsync());

        Assert.Equal(["Stream TimedStream completed: 0ms, 0 items, 0.0 items/sec"], Messages(logs, LogLevel.Debug));
    }

    [Fact]
    public async Task Failure_is_logged_and_rethrown()
    {
        var (host, logs) = Build(_ => { });

        await Assert.ThrowsAsync<TimedWorkFailure>(() => host.Mediator.CreateStream(new TimedStream(3, FailAt: 2), Ct).ToListAsync());

        var error = Assert.Single(logs.For("FS.Mediator.Features.Performance"), e => e.Level == LogLevel.Error);
        Assert.Equal("Performance monitoring failed for stream TimedStream", error.Message);
        Assert.IsType<TimedWorkFailure>(error.Exception);
    }

    [Fact]
    public async Task Missing_clock_uses_the_system_clock()
    {
        var behavior = new StreamingPerformanceBehavior<CountTo, int>(
            NullLogger<StreamingPerformanceBehavior<CountTo, int>>.Instance, new StreamingPerformanceOptions());
        var host = TestHost.Build();

        var items = await behavior.HandleAsync(new CountTo(2), ct => host.Mediator.CreateStream(new CountTo(2), ct), Ct).ToListAsync();

        Assert.Equal([1, 2], items);
    }
}

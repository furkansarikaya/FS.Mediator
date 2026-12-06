using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.StreamHandling.Core;

namespace FS.Mediator.Tests.Streaming;

// One request type per package: circuit breaker state is process-wide and keyed by request type.
public record ResiliencePackageStream(string Key) : IStreamRequest<int>;

public record PlatinumPackageStream(string Key) : IStreamRequest<int>;

/// <summary>
/// Yields 1, 2, 3; the first enumeration per key fails after item 1 with a <see cref="TimeoutException"/>, an exception
/// the default streaming retry predicate treats as transient.
/// </summary>
public abstract class FailsOnceStreamHandler<TRequest>(CallLog log) : IStreamRequestHandler<TRequest, int>
    where TRequest : IStreamRequest<int>
{
    protected abstract string KeyOf(TRequest request);

    public async IAsyncEnumerable<int> HandleAsync(TRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var key = KeyOf(request);
        log.Add(key);
        var firstAttempt = log.Entries.Count(e => e == key) == 1;

        for (var i = 1; i <= 3; i++)
        {
            await Task.Yield();
            yield return i;
            if (firstAttempt) throw new TimeoutException("upstream timed out");
        }
    }
}

public class ResiliencePackageStreamHandler(CallLog log) : FailsOnceStreamHandler<ResiliencePackageStream>(log)
{
    protected override string KeyOf(ResiliencePackageStream request) => request.Key;
}

public class PlatinumPackageStreamHandler(CallLog log) : FailsOnceStreamHandler<PlatinumPackageStream>(log)
{
    protected override string KeyOf(PlatinumPackageStream request) => request.Key;
}

/// <summary>
/// The packages must retry transient failures. They used to register the retry outside the circuit breaker, which
/// reports every failure as a StreamingOperationException; the retry predicate never matched it, so no package ever
/// retried.
/// </summary>
public class StreamingPackageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Waits until the retry is waiting out its delay, or until the stream has already ended: without a retry the
    /// failure surfaces at once (awaiting the run then fails the test with it) instead of after the wait limit.
    /// </summary>
    private static Task WaitForRetryDelayAsync(TestHarness host, Task run, int timers) =>
        TestTimeProvider.WaitUntilAsync(() => run.IsCompleted || host.Time.ActiveTimers >= timers,
            $"{timers} active timer(s) or the end of the stream");

    [Fact]
    public async Task Resilience_package_retries_a_transient_stream_failure()
    {
        var host = TestHost.Build(s => s.AddStreamingResiliencePackage());

        var run = host.Mediator.CreateStream(new ResiliencePackageStream("resilience"), Ct).ToListAsync(Ct);
        await WaitForRetryDelayAsync(host, run, timers: 1); // 2 s initial, doubled for the first retry
        host.Time.Advance(TimeSpan.FromSeconds(4));
        var items = await run;

        // Restarted from the beginning after the failure: item 1 is received twice.
        Assert.Equal([1, 1, 2, 3], items);
        Assert.Equal(2, host.Log.Entries.Count(e => e == "resilience"));
    }

    [Fact]
    public async Task Platinum_package_retries_a_transient_stream_failure()
    {
        var host = TestHost.Build(s => s.AddStreamingPlatinumPackage());

        var run = host.Mediator.CreateStream(new PlatinumPackageStream("platinum"), Ct).ToListAsync(Ct);
        // The health check's stall timer (30 s period) plus the retry delay (1 s initial, doubled for the first
        // retry). Advancing exactly the retry delay never fires the stall timer.
        await WaitForRetryDelayAsync(host, run, timers: 2);
        host.Time.Advance(TimeSpan.FromSeconds(2));
        var items = await run;

        Assert.Equal([1, 1, 2, 3], items);
        Assert.Equal(2, host.Log.Entries.Count(e => e == "platinum"));
    }
}

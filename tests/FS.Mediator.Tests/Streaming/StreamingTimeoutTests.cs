using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Timeout.Behaviors.Streaming;
using FS.Mediator.Features.Timeout.Exceptions;
using FS.Mediator.Features.Timeout.Models.Options;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Streaming;

/// <summary>Yields 0..Count-1, waiting <see cref="Interval"/> on the injected clock before each item.</summary>
public record TickingStream(int Count, TimeSpan Interval, bool FailAtEnd = false) : IStreamRequest<int>;

public class TickingStreamHandler(TimeProvider time) : IStreamRequestHandler<TickingStream, int>
{
    public async IAsyncEnumerable<int> HandleAsync(TickingStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < request.Count; i++)
        {
            await Task.Delay(request.Interval, time, cancellationToken);
            yield return i;
        }

        if (request.FailAtEnd) throw new InvalidOperationException("producer failed");
    }
}

public class StreamingTimeoutTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private static TestHarness Build(TimeSpan timeout) =>
        TestHost.Build(s => s.AddStreamingTimeoutBehavior(o => o.DefaultTimeout = timeout));

    /// <summary>Lets the handler's next delay elapse: waits for the timeout timer plus the handler's delay timer.</summary>
    private static async Task TickAsync(TestHarness host, TimeSpan amount)
    {
        await host.Time.WaitForTimersAsync(2);
        host.Time.Advance(amount);
    }

    [Fact]
    public async Task Stream_finishing_within_the_timeout_yields_every_item()
    {
        var host = Build(TimeSpan.FromSeconds(10));

        var run = host.Mediator.CreateStream(new TickingStream(3, Second), Ct).ToListAsync(Ct);
        for (var i = 0; i < 3; i++) await TickAsync(host, Second);

        Assert.Equal([0, 1, 2], await run);
        Assert.Equal(0, host.Time.ActiveTimers); // timeout timer disposed with the stream
    }

    [Fact]
    public async Task Timeout_delivers_items_produced_so_far_then_throws_MediatorTimeoutException()
    {
        var timeout = TimeSpan.FromMilliseconds(2500);
        var host = Build(timeout);
        var delivered = new List<int>();

        var run = host.Mediator.CreateStream(new TickingStream(5, Second), Ct).CollectIntoAsync(delivered, Ct);
        await TickAsync(host, Second);
        await TickAsync(host, Second);
        await TickAsync(host, TimeSpan.FromMilliseconds(500)); // only the stream timeout is due

        var ex = await Assert.ThrowsAsync<MediatorTimeoutException>(() => run);
        Assert.Equal(typeof(TickingStream), ex.RequestType);
        Assert.Equal(timeout, ex.ConfiguredTimeout);
        Assert.Equal([0, 1], delivered);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reported_as_a_timeout()
    {
        var host = Build(TimeSpan.FromSeconds(30));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var run = host.Mediator.CreateStream(new TickingStream(3, Second), cts.Token).ToListAsync(cts.Token);
        await host.Time.WaitForTimersAsync(2);
        await cts.CancelAsync();

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.IsNotType<MediatorTimeoutException>(ex);
    }

    [Fact]
    public async Task Producer_exception_propagates_after_delivered_items()
    {
        var host = Build(TimeSpan.FromSeconds(10));
        var delivered = new List<int>();

        var run = host.Mediator.CreateStream(new TickingStream(1, Second, FailAtEnd: true), Ct).CollectIntoAsync(delivered, Ct);
        await TickAsync(host, Second);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => run);
        Assert.Equal("producer failed", ex.Message);
        Assert.Equal([0], delivered);
    }

    [Fact]
    public async Task Already_expired_timeout_fails_the_stream_instead_of_hanging()
    {
        // Regression: the producer was started with Task.Run(..., timeoutToken). When the token was already
        // cancelled the task never ran, the channel was never completed and the consumer waited forever.
        var host = Build(TimeSpan.Zero);

        var run = host.Mediator.CreateStream(new TickingStream(1, Second), Ct).ToListAsync(Ct);
        await TestTimeProvider.WaitUntilAsync(() => run.IsCompleted, "stream to finish");

        await Assert.ThrowsAsync<MediatorTimeoutException>(() => run);
    }

    [Fact]
    public async Task Behavior_defaults_to_the_system_clock()
    {
        var behavior = new StreamingTimeoutBehavior<TickingStream, int>(
            NullLogger<StreamingTimeoutBehavior<TickingStream, int>>.Instance, new StreamingTimeoutOptions());

        var items = await behavior
            .HandleAsync(new TickingStream(0, Second), ct => StreamTestExtensions.Source([1, 2], cancellationToken: ct), Ct)
            .ToListAsync(Ct);

        Assert.Equal([1, 2], items);
    }

    [Fact]
    public void Constructor_rejects_missing_dependencies()
    {
        var logger = NullLogger<StreamingTimeoutBehavior<TickingStream, int>>.Instance;

        Assert.Throws<ArgumentNullException>("logger", () => new StreamingTimeoutBehavior<TickingStream, int>(null!, new StreamingTimeoutOptions()));
        Assert.Throws<ArgumentNullException>("options", () => new StreamingTimeoutBehavior<TickingStream, int>(logger, null!));
    }
}

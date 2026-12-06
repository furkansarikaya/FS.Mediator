using System.Linq;
using System.Runtime.CompilerServices;
using FS.Mediator.Features.StreamProcessing.Operators;

namespace FS.Mediator.Tests.StreamProcessing;

public class RateLimitTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(100);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Allows_a_burst_of_max_items_then_spaces_the_rest_by_the_window()
    {
        var time = new TestTimeProvider();
        var start = time.GetUtcNow();

        var emitted = await time.RunAsync(
            EmissionTimesAsync(Enumerable.Range(0, 5).ToAsyncEnumerable().RateLimit(2, Second, time), time, start), Step);

        Assert.Equal([0, 0, 1000, 1000, 2000], emitted.Select(e => e.AtMs));
        Assert.Equal([0, 1, 2, 3, 4], emitted.Select(e => e.Item));
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public async Task Never_exceeds_max_items_in_any_window_for_irregular_arrivals()
    {
        var time = new TestTimeProvider();
        var start = time.GetUtcNow();
        int[] arrivalsMs = [0, 900, 1000, 1000, 1000, 2500, 2600, 2700];

        var emitted = await time.RunAsync(
            EmissionTimesAsync(ArrivingAt(time, arrivalsMs).RateLimit(2, Second, time), time, start), Step);

        // Sliding window: an item waits until the item two places before it is one window old.
        Assert.Equal([0, 900, 1000, 1900, 2000, 2900, 3000, 3900], emitted.Select(e => e.AtMs));
        for (var i = 2; i < emitted.Count; i++)
            Assert.True(emitted[i].AtMs - emitted[i - 2].AtMs >= 1000, $"items {i - 2}..{i} within one window");
    }

    [Fact]
    public async Task Items_under_the_limit_pass_through_without_waiting()
    {
        var time = new TestTimeProvider();

        var items = await Enumerable.Range(0, 3).ToAsyncEnumerable().RateLimit(3, Second, time).ToListAsync(Ct);

        Assert.Equal([0, 1, 2], items);
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public async Task Cancellation_stops_the_wait()
    {
        var time = new TestTimeProvider();
        var source = new ControlledSource<int>();
        source.Push(1, 2);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var items = source.Read().RateLimit(1, TimeSpan.FromHours(1), time).GetAsyncEnumerator(cts.Token);

        Assert.True(await items.MoveNextAsync());
        var next = items.MoveNextAsync().AsTask();
        await time.WaitForTimersAsync(1);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
        Assert.Equal(0, time.ActiveTimers);
        Assert.True(source.Finished);
        await items.DisposeAsync();
    }

    [Fact]
    public async Task Source_failure_propagates_after_the_items_before_it()
    {
        var source = new ControlledSource<int>();
        source.Push(1, 2);
        source.Fail(new StreamProcessingTestException());
        var items = new List<int>();

        await Assert.ThrowsAsync<StreamProcessingTestException>(async () =>
        {
            await foreach (var item in source.Read().RateLimit(5, Second, new TestTimeProvider()).WithCancellation(Ct))
                items.Add(item);
        });

        Assert.Equal([1, 2], items);
    }

    [Fact]
    public async Task Early_exit_disposes_the_source()
    {
        var source = new ControlledSource<int>();
        source.Push(1, 2, 3);

        await foreach (var item in source.Read().RateLimit(1, Second, new TestTimeProvider()).WithCancellation(Ct))
        {
            Assert.Equal(1, item);
            break;
        }

        Assert.True(source.Finished);
    }

    [Fact]
    public void Validates_arguments_eagerly()
    {
        var source = AsyncEnumerable.Empty<int>();

        Assert.Throws<ArgumentNullException>("source", () => ((IAsyncEnumerable<int>)null!).RateLimit(1, Second));
        Assert.Throws<ArgumentOutOfRangeException>("maxItems", () => source.RateLimit(0, Second));
        Assert.Throws<ArgumentOutOfRangeException>("window", () => source.RateLimit(1, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>("window", () => source.RateLimit(1, TimeSpan.FromDays(50)));
        Assert.NotNull(source.RateLimit(1, Second));
    }

    private static async Task<List<(int Item, double AtMs)>> EmissionTimesAsync(IAsyncEnumerable<int> stream,
        TimeProvider time, DateTimeOffset start)
    {
        var emitted = new List<(int, double)>();
        await foreach (var item in stream.WithCancellation(Ct))
            emitted.Add((item, (time.GetUtcNow() - start).TotalMilliseconds));
        return emitted;
    }

    /// <summary>Yields item i at <c>arrivalsMs[i]</c> milliseconds of fake time after enumeration starts.</summary>
    private static IAsyncEnumerable<int> ArrivingAt(TimeProvider time, int[] arrivalsMs) =>
        ArrivingAtCore(time, arrivalsMs);

    private static async IAsyncEnumerable<int> ArrivingAtCore(TimeProvider time, int[] arrivalsMs,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var start = time.GetTimestamp();
        for (var i = 0; i < arrivalsMs.Length; i++)
        {
            var wait = TimeSpan.FromMilliseconds(arrivalsMs[i]) - time.GetElapsedTime(start);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, time, cancellationToken);
            yield return i;
        }
    }
}

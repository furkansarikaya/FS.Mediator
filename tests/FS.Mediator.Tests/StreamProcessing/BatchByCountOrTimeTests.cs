using System.Linq;
using FS.Mediator.Features.StreamProcessing.Operators;

namespace FS.Mediator.Tests.StreamProcessing;

public class BatchByCountOrTimeTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Emits_full_batches_and_flushes_the_remainder_on_completion()
    {
        var time = new TestTimeProvider();

        var batches = await Enumerable.Range(0, 7).ToAsyncEnumerable()
            .BatchByCountOrTime(3, TimeSpan.FromHours(1), time)
            .ToListAsync(Ct);

        Assert.Equal([[0, 1, 2], [3, 4, 5], [6]], batches);
        Assert.Equal(0, time.ActiveTimers); // the open batch's timer is released, none leaks
    }

    [Fact]
    public async Task Max_size_one_emits_each_item_without_a_timer()
    {
        var time = new TestTimeProvider();
        var source = new ControlledSource<int>();
        source.Push(1, 2);
        source.Complete();

        var batches = await source.Read().BatchByCountOrTime(1, Wait, time).ToListAsync(Ct);

        Assert.Equal([[1], [2]], batches);
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public async Task Empty_source_emits_no_batch()
    {
        var batches = await AsyncEnumerable.Empty<int>().BatchByCountOrTime(5, Wait, new TestTimeProvider()).ToListAsync(Ct);

        Assert.Empty(batches);
    }

    [Fact]
    public async Task Partial_batch_is_emitted_when_max_wait_elapsed_since_its_first_item()
    {
        var time = new TestTimeProvider();
        var source = new ControlledSource<int>();
        await using var batches = source.Read().BatchByCountOrTime(10, Wait, time).GetAsyncEnumerator(Ct);

        source.Push(0);
        var next = batches.MoveNextAsync().AsTask();
        await TestTimeProvider.WaitUntilAsync(() => source.Reads == 2, "item 0 buffered");
        await time.WaitForTimersAsync(1);

        time.Advance(TimeSpan.FromMilliseconds(600));
        source.Push(1);
        await TestTimeProvider.WaitUntilAsync(() => source.Reads == 3, "item 1 buffered");

        // The deadline counts from the first item (t=0), not from the latest one (t=600 ms).
        time.Advance(TimeSpan.FromMilliseconds(399));
        Assert.False(next.IsCompleted);
        time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.True(await next);
        Assert.Equal([0, 1], batches.Current);

        // The read that was pending when the deadline fired delivers the next item into a new batch.
        source.Push(2);
        source.Complete();
        Assert.True(await batches.MoveNextAsync());
        Assert.Equal([2], batches.Current);
        Assert.False(await batches.MoveNextAsync());
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public async Task Deadline_reached_while_items_arrive_synchronously_closes_the_batch()
    {
        var time = new TestTimeProvider();

        var batches = await AdvancingSource(time).BatchByCountOrTime(10, Wait, time).ToListAsync(Ct);

        Assert.Equal([[0, 1], [2]], batches);
    }

    [Fact]
    public async Task Source_failure_emits_the_buffered_items_before_rethrowing()
    {
        var time = new TestTimeProvider();
        var source = new ControlledSource<int>();
        source.Push(1, 2, 3);
        source.Fail(new StreamProcessingTestException());
        var batches = new List<int[]>();

        await Assert.ThrowsAsync<StreamProcessingTestException>(async () =>
        {
            await foreach (var batch in source.Read().BatchByCountOrTime(2, Wait, time).WithCancellation(Ct))
                batches.Add(batch);
        });

        Assert.Equal([[1, 2], [3]], batches);
        Assert.True(source.Finished);
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public async Task Source_failure_with_nothing_buffered_emits_no_empty_batch()
    {
        var source = new ControlledSource<int>();
        source.Push(1, 2);
        source.Fail(new StreamProcessingTestException());
        var batches = new List<int[]>();

        await Assert.ThrowsAsync<StreamProcessingTestException>(async () =>
        {
            await foreach (var batch in source.Read().BatchByCountOrTime(2, Wait, new TestTimeProvider()).WithCancellation(Ct))
                batches.Add(batch);
        });

        Assert.Equal([[1, 2]], batches);
    }

    [Fact]
    public async Task Source_failure_while_waiting_for_the_deadline_flushes_then_rethrows()
    {
        var time = new TestTimeProvider();
        var source = new ControlledSource<int>();
        await using var batches = source.Read().BatchByCountOrTime(10, Wait, time).GetAsyncEnumerator(Ct);

        source.Push(7);
        var next = batches.MoveNextAsync().AsTask();
        await TestTimeProvider.WaitUntilAsync(() => source.Reads == 2, "item 7 buffered");
        source.Fail(new StreamProcessingTestException());

        Assert.True(await next);
        Assert.Equal([7], batches.Current);
        await Assert.ThrowsAsync<StreamProcessingTestException>(() => batches.MoveNextAsync().AsTask());
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public async Task Consumer_cancellation_drops_the_partial_batch_and_cancels_the_source()
    {
        var time = new TestTimeProvider();
        var source = new ControlledSource<int>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var batches = source.Read().BatchByCountOrTime(10, Wait, time).GetAsyncEnumerator(cts.Token);

        source.Push(1);
        var next = batches.MoveNextAsync().AsTask();
        await TestTimeProvider.WaitUntilAsync(() => source.Reads == 2, "item 1 buffered");
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
        Assert.True(source.SawCancellation);
        Assert.True(source.Finished);
        Assert.Equal(0, time.ActiveTimers);
        await batches.DisposeAsync();
    }

    [Fact]
    public async Task Consumer_cancellation_with_no_open_batch_cancels_the_source()
    {
        var source = new ControlledSource<int>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var batches = source.Read().BatchByCountOrTime(10, Wait, new TestTimeProvider()).GetAsyncEnumerator(cts.Token);

        var next = batches.MoveNextAsync().AsTask();
        await TestTimeProvider.WaitUntilAsync(() => source.Reads == 1, "source waiting");
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
        Assert.True(source.SawCancellation);
        Assert.True(source.Finished);
        await batches.DisposeAsync();
    }

    [Fact]
    public async Task Cancellation_waits_for_a_source_that_ignores_its_token_before_completing()
    {
        var time = new TestTimeProvider();
        var source = new ControlledSource<int>(honorCancellation: false);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var batches = source.Read().BatchByCountOrTime(10, Wait, time).GetAsyncEnumerator(cts.Token);

        source.Push(1);
        var next = batches.MoveNextAsync().AsTask();
        await TestTimeProvider.WaitUntilAsync(() => source.Reads == 2, "item 1 buffered");
        await cts.CancelAsync();

        // The pending read only ends when the source produces; the operator never abandons it.
        source.Push(2);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
        Assert.False(source.SawCancellation);
        Assert.True(source.Finished);
        await batches.DisposeAsync();
    }

    [Fact]
    public async Task Early_exit_cancels_the_pending_read_and_disposes_the_source()
    {
        var time = new TestTimeProvider();
        var source = new ControlledSource<int>();
        var batches = source.Read().BatchByCountOrTime(10, Wait, time).GetAsyncEnumerator(Ct);

        source.Push(1);
        var next = batches.MoveNextAsync().AsTask();
        await TestTimeProvider.WaitUntilAsync(() => source.Reads == 2, "item 1 buffered");
        await time.WaitForTimersAsync(1);
        time.Advance(Wait);
        Assert.True(await next);
        Assert.Equal([1], batches.Current);

        await batches.DisposeAsync(); // a read is pending at this point

        Assert.True(source.SawCancellation);
        Assert.True(source.Finished);
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public async Task Break_after_a_full_batch_disposes_the_source()
    {
        var time = new TestTimeProvider();
        var source = new ControlledSource<int>();
        source.Push(1, 2, 3);

        await foreach (var batch in source.Read().BatchByCountOrTime(2, Wait, time).WithCancellation(Ct))
        {
            Assert.Equal([1, 2], batch);
            break;
        }

        Assert.True(source.Finished);
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public async Task Works_alongside_System_Linq_operators_without_ambiguity()
    {
        var sums = await Enumerable.Range(1, 10).ToAsyncEnumerable()
            .Where(x => x % 2 == 0)
            .BatchByCountOrTime(2, Wait, new TestTimeProvider())
            .Select(batch => batch.Sum())
            .ToListAsync(Ct);

        Assert.Equal([6, 14, 10], sums);
    }

    [Fact]
    public void Validates_arguments_eagerly()
    {
        var source = AsyncEnumerable.Empty<int>();

        Assert.Throws<ArgumentNullException>("source", () => ((IAsyncEnumerable<int>)null!).BatchByCountOrTime(1, Wait));
        Assert.Throws<ArgumentOutOfRangeException>("maxSize", () => source.BatchByCountOrTime(0, Wait));
        Assert.Throws<ArgumentOutOfRangeException>("maxWait", () => source.BatchByCountOrTime(1, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>("maxWait", () => source.BatchByCountOrTime(1, TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>("maxWait", () => source.BatchByCountOrTime(1, Timeout.InfiniteTimeSpan));
        Assert.Throws<ArgumentOutOfRangeException>("maxWait", () => source.BatchByCountOrTime(1, TimeSpan.FromDays(50)));
        Assert.NotNull(source.BatchByCountOrTime(1, TimeSpan.FromMilliseconds(uint.MaxValue - 1.0)));
    }

    /// <summary>
    /// Synchronous source that moves the fake clock past the batch deadline between two items, so the deadline is
    /// already due when the operator next looks at it.
    /// </summary>
    private static async IAsyncEnumerable<int> AdvancingSource(TestTimeProvider time)
    {
        await Task.CompletedTask;
        yield return 0;
        time.Advance(Wait);
        yield return 1;
        yield return 2;
    }
}

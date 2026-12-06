using System.Linq;
using FS.Mediator.Features.StreamProcessing.Operators;

namespace FS.Mediator.Tests.StreamProcessing;

public class SelectParallelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Preserves_source_order_when_calls_complete_in_reverse()
    {
        var selector = new GatedSelector();
        var results = Enumerable.Range(0, 4).ToAsyncEnumerable().SelectParallel(selector.Invoke, 4).ToListAsync(Ct).AsTask();

        await selector.WhenStarted(4);
        selector.Release(3);
        selector.Release(2);
        selector.Release(1);
        Assert.False(results.IsCompleted);
        selector.Release(0);

        Assert.Equal([0, 10, 20, 30], await results);
        Assert.Equal(4, selector.MaxRunning);
    }

    [Fact]
    public async Task Emits_in_completion_order_when_order_is_not_preserved()
    {
        var selector = new GatedSelector();
        await using var results = Enumerable.Range(0, 3).ToAsyncEnumerable()
            .SelectParallel(selector.Invoke, 3, preserveOrder: false)
            .GetAsyncEnumerator(Ct);

        var next = results.MoveNextAsync().AsTask();
        await selector.WhenStarted(3);

        selector.Release(2);
        Assert.True(await next);
        Assert.Equal(20, results.Current);

        next = results.MoveNextAsync().AsTask();
        selector.Release(0);
        Assert.True(await next);
        Assert.Equal(0, results.Current);

        next = results.MoveNextAsync().AsTask();
        selector.Release(1);
        Assert.True(await next);
        Assert.Equal(10, results.Current);

        Assert.False(await results.MoveNextAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Runs_at_most_max_degree_calls_and_does_not_read_ahead(bool preserveOrder)
    {
        var selector = new GatedSelector();
        var source = new ControlledSource<int>();
        source.Push(0, 1, 2, 3, 4, 5);
        source.Complete();
        var results = source.Read().SelectParallel(selector.Invoke, 2, preserveOrder).ToListAsync(Ct).AsTask();

        await selector.WhenStarted(2);
        Assert.Equal(2, source.Reads); // the window is full: no third item is read

        for (var i = 0; i < 6; i++)
        {
            var expectedStarted = Math.Min(i + 2, 6);
            await selector.WhenStarted(expectedStarted);
            Assert.True(selector.Running <= 2);
            selector.Release(i);
        }

        // Gates 4 and 5 are released back to back and their calls finish on the thread pool, so without
        // preserveOrder either may complete (and be emitted) first; only the ordered mode fixes the sequence.
        var emitted = await results;
        Assert.Equal([0, 10, 20, 30, 40, 50], preserveOrder ? emitted : emitted.Order());
        Assert.Equal(2, selector.MaxRunning);
        Assert.True(source.Finished);
    }

    [Fact]
    public void Waits_only_on_running_calls_so_a_slow_head_does_not_spin_the_loop()
    {
        // Regression: the wait set held every call in the window, including finished calls queued behind a slow head
        // (source order). Task.WhenAny then returned at once and the loop spun a core at 100% until the head finished.
        var head = new TaskCompletionSource<int>();
        var finishedBehindHead = Task.FromResult(1);
        var running = new TaskCompletionSource<int>().Task;
        var pendingRead = new TaskCompletionSource<bool>().Task;
        var waitSet = new List<Task> { Task.CompletedTask }; // stale content is replaced

        Assert.True(StreamParallelExtensions.FillPendingWaitSet(waitSet, [head.Task, finishedBehindHead, running], pendingRead, preserveOrder: true));

        Assert.Equal<Task>([head.Task, running, pendingRead], waitSet);
        Assert.False(Task.WhenAny(waitSet).IsCompleted); // the loop really waits

        Assert.True(StreamParallelExtensions.FillPendingWaitSet(waitSet, [head.Task], pendingMove: null, preserveOrder: true));
        Assert.Equal<Task>([head.Task], waitSet);
    }

    [Theory]
    [InlineData(true, "head")]
    [InlineData(false, "behind head")]
    [InlineData(true, "failed behind head")]
    [InlineData(true, "source read")]
    public void Nothing_is_waited_for_when_a_call_finished_after_the_loop_looked(bool preserveOrder, string finished)
    {
        // Regression: the loop looked for a ready call, then built the wait set from the calls still running. A call that
        // finished in between was in neither: with nothing else running the set was empty and Task.WhenAny threw
        // ("The tasks argument contains no tasks"), otherwise the ready result was held back until another task finished.
        var running = new TaskCompletionSource<int>().Task;
        var done = Task.FromResult(1);
        var pendingRead = new TaskCompletionSource<bool>().Task;
        var (window, read) = finished switch
        {
            "head" => (new List<Task<int>> { done }, pendingRead),
            "behind head" => ([running, done], pendingRead),
            "failed behind head" => ([running, Task.FromException<int>(new StreamProcessingTestException())], pendingRead),
            _ => ([running], Task.FromResult(true))
        };
        var waitSet = new List<Task>();

        Assert.False(StreamParallelExtensions.FillPendingWaitSet(waitSet, window, read, preserveOrder));
    }

    [ThreadStatic] private static bool _insideMoveNext;

    [Fact]
    public async Task Selectors_never_run_inline_on_the_consumer_thread()
    {
        // Regression: calls were started inline on the enumerating thread, so a selector that never awaits (CPU-bound
        // work) ran one at a time, blocking the consumer. A call that runs inside MoveNextAsync's synchronous part would
        // see the thread-static flag set by the consumer around that call.
        var inlineCalls = 0;
        await using var e = Enumerable.Range(0, 8).ToAsyncEnumerable().SelectParallel((item, _) =>
        {
            if (_insideMoveNext) Interlocked.Increment(ref inlineCalls);
            return ValueTask.FromResult(item);
        }, maxDegreeOfParallelism: 4).GetAsyncEnumerator(Ct);

        var results = new List<int>();
        while (true)
        {
            _insideMoveNext = true;
            var move = e.MoveNextAsync();
            _insideMoveNext = false;
            if (!await move) break;
            results.Add(e.Current);
        }

        Assert.Equal(Enumerable.Range(0, 8), results);
        Assert.Equal(0, inlineCalls);
    }

    [Fact]
    public async Task Synchronous_source_and_selector_produce_every_result_in_order()
    {
        var results = await Enumerable.Range(0, 100).ToAsyncEnumerable()
            .Where(x => x % 2 == 0)
            .SelectParallel((x, _) => ValueTask.FromResult(x * 2), 4)
            .Chunk(10)
            .Select(chunk => chunk.Sum())
            .ToListAsync(Ct);

        Assert.Equal(Enumerable.Range(0, 100).Where(x => x % 2 == 0).Select(x => x * 2).Chunk(10).Select(c => c.Sum()), results);
    }

    [Fact]
    public async Task Items_and_completion_arriving_on_a_pending_read_are_handled()
    {
        var selector = new GatedSelector();
        var source = new ControlledSource<int>();
        await using var results = source.Read().SelectParallel(selector.Invoke, 2).GetAsyncEnumerator(Ct);

        var next = results.MoveNextAsync().AsTask();
        await TestTimeProvider.WaitUntilAsync(() => source.Reads == 1, "read pending on an empty source");
        source.Push(5);
        await selector.WhenStarted(1);
        selector.Release(5);

        Assert.True(await next);
        Assert.Equal(50, results.Current);

        next = results.MoveNextAsync().AsTask();
        await TestTimeProvider.WaitUntilAsync(() => source.Reads == 2, "next read pending");
        source.Complete();
        Assert.False(await next);
        Assert.True(source.Finished);
    }

    [Fact]
    public async Task Empty_source_produces_no_results()
    {
        var results = await AsyncEnumerable.Empty<int>().SelectParallel((x, _) => ValueTask.FromResult(x), 2).ToListAsync(Ct);

        Assert.Empty(results);
    }

    [Fact]
    public async Task Selector_failure_cancels_the_other_calls_and_is_rethrown()
    {
        var selector = new GatedSelector();
        var source = new ControlledSource<int>();
        source.Push(0, 1, 2);
        var results = source.Read().SelectParallel(selector.Invoke, 3).ToListAsync(Ct).AsTask();

        await selector.WhenStarted(3);
        var failure = new StreamProcessingTestException();
        selector.Fail(1, failure);

        Assert.Same(failure, await Assert.ThrowsAsync<StreamProcessingTestException>(() => results));
        Assert.Equal(2, selector.Cancelled); // calls 0 and 2 were cancelled and awaited before the rethrow
        Assert.Equal(0, selector.Running);
        Assert.True(source.Finished);
    }

    [Fact]
    public async Task Synchronous_selector_exception_is_rethrown()
    {
        var results = Enumerable.Range(0, 3).ToAsyncEnumerable()
            .SelectParallel<int, int>((x, _) => x == 1 ? throw new StreamProcessingTestException() : ValueTask.FromResult(x), 2)
            .ToListAsync(Ct);

        await Assert.ThrowsAsync<StreamProcessingTestException>(() => results.AsTask());
    }

    [Fact]
    public async Task Source_failure_cancels_running_calls_and_is_rethrown()
    {
        var selector = new GatedSelector();
        var source = new ControlledSource<int>();
        source.Push(0);
        var results = source.Read().SelectParallel(selector.Invoke, 2).ToListAsync(Ct).AsTask();

        await selector.WhenStarted(1);
        await TestTimeProvider.WaitUntilAsync(() => source.Reads == 2, "call 0 running, read pending");
        source.Fail(new StreamProcessingTestException());

        await Assert.ThrowsAsync<StreamProcessingTestException>(() => results);
        Assert.Equal(1, selector.Cancelled);
        Assert.True(source.Finished);
    }

    [Fact]
    public async Task Synchronous_source_failure_is_rethrown()
    {
        var source = new ControlledSource<int>();
        source.Push(0);
        source.Fail(new StreamProcessingTestException());

        var results = source.Read().SelectParallel((x, _) => ValueTask.FromResult(x), 2).ToListAsync(Ct);

        await Assert.ThrowsAsync<StreamProcessingTestException>(() => results.AsTask());
        Assert.True(source.Finished);
    }

    [Fact]
    public async Task Early_exit_cancels_running_calls_and_the_pending_read()
    {
        var selector = new GatedSelector();
        var source = new ControlledSource<int>();
        source.Push(0, 1);
        var results = source.Read().SelectParallel(selector.Invoke, 3).GetAsyncEnumerator(Ct);

        var next = results.MoveNextAsync().AsTask();
        await selector.WhenStarted(2);
        await TestTimeProvider.WaitUntilAsync(() => source.Reads == 3, "2 calls running, read pending");
        selector.Release(0);
        Assert.True(await next);
        Assert.Equal(0, results.Current);

        await results.DisposeAsync();

        Assert.Equal(1, selector.Cancelled);
        Assert.Equal(0, selector.Running);
        Assert.True(source.SawCancellation);
        Assert.True(source.Finished);
    }

    [Fact]
    public async Task Break_after_the_last_read_disposes_the_source()
    {
        var source = new ControlledSource<int>();
        source.Push(1, 2, 3);

        await foreach (var result in source.Read().SelectParallel((x, _) => ValueTask.FromResult(x), 1).WithCancellation(Ct))
        {
            Assert.Equal(1, result);
            break;
        }

        Assert.True(source.Finished);
    }

    [Fact]
    public async Task Consumer_cancellation_cancels_the_calls()
    {
        var selector = new GatedSelector();
        var source = new ControlledSource<int>();
        source.Push(0, 1);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var results = source.Read().SelectParallel(selector.Invoke, 2).ToListAsync(cts.Token).AsTask();

        await selector.WhenStarted(2);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => results);
        Assert.Equal(2, selector.Cancelled);
        Assert.True(source.Finished);
    }

    [Fact]
    public void Validates_arguments_eagerly()
    {
        var source = AsyncEnumerable.Empty<int>();
        Func<int, CancellationToken, ValueTask<int>> selector = (x, _) => ValueTask.FromResult(x);

        Assert.Throws<ArgumentNullException>("source", () => ((IAsyncEnumerable<int>)null!).SelectParallel(selector, 1));
        Assert.Throws<ArgumentNullException>("selector", () => source.SelectParallel<int, int>(null!, 1));
        Assert.Throws<ArgumentOutOfRangeException>("maxDegreeOfParallelism", () => source.SelectParallel(selector, 0));
    }
}

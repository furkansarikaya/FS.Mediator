using System.Linq;
using FS.Mediator.Features.StreamProcessing.Operators;

[assembly: AssemblyFixture(typeof(FS.Mediator.Tests.StreamProcessing.StreamProcessingWarmUp))]

namespace FS.Mediator.Tests.StreamProcessing;

/// <summary>
/// Pushes success, failure and cancellation paths of every stream processing operator through once before tests
/// start (the same idea as <see cref="AssemblyWarmUp"/>): loading System.Linq.AsyncEnumerable and
/// System.Threading.Channels and compiling the operators' iterators would otherwise be charged to whichever test
/// runs first.
/// </summary>
public sealed class StreamProcessingWarmUp : IAsyncLifetime
{
    public async ValueTask InitializeAsync()
    {
        var time = new TestTimeProvider();

        var source = new ControlledSource<int>();
        source.Push(1, 2, 3);
        source.Complete();
        await source.Read()
            .Where(x => x > 0)
            .BatchByCountOrTime(2, TimeSpan.FromSeconds(1), time)
            .Select(batch => batch.Length)
            .Chunk(2)
            .ToListAsync();

        await Enumerable.Range(0, 8).ToAsyncEnumerable()
            .SelectParallel((x, _) => ValueTask.FromResult(x), 2)
            .SelectParallel((x, _) => ValueTask.FromResult(x), 2, preserveOrder: false)
            .RateLimit(100, TimeSpan.FromSeconds(1), time)
            .ToListAsync();

        var selector = new GatedSelector();
        selector.Release(0);
        selector.Fail(1, new StreamProcessingTestException());
        await IgnoreFailure(Enumerable.Range(0, 2).ToAsyncEnumerable().SelectParallel(selector.Invoke, 2));

        var failing = new ControlledSource<int>();
        failing.Push(1);
        failing.Fail(new StreamProcessingTestException());
        await IgnoreFailure(failing.Read().BatchByCountOrTime(5, TimeSpan.FromSeconds(1), time));

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await IgnoreFailure(Enumerable.Range(0, 2).ToAsyncEnumerable().RateLimit(1, TimeSpan.FromSeconds(1), time), cts.Token);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static async Task IgnoreFailure<T>(IAsyncEnumerable<T> stream, CancellationToken cancellationToken = default)
    {
        try
        {
            await foreach (var _ in stream.WithCancellation(cancellationToken)) { }
        }
        catch (Exception)
        {
            // Failure paths are warmed on purpose.
        }
    }
}

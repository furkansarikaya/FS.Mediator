using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace FS.Mediator.Tests.StreamProcessing;

/// <summary>
/// A source stream the test feeds item by item. It records how often it was asked for an item, whether it saw its
/// cancellation token fire and whether its <c>finally</c> block ran (the enumerator was disposed or ended).
/// </summary>
internal sealed class ControlledSource<T>(bool honorCancellation = true)
{
    private readonly Channel<T> _channel = Channel.CreateUnbounded<T>();
    private Exception? _failure;
    private int _reads;
    private volatile bool _sawCancellation;
    private volatile bool _finished;

    /// <summary>
    /// Number of MoveNextAsync calls that reached the source. Once an operator has asked for item n+1, it has
    /// finished processing item n.
    /// </summary>
    public int Reads => Volatile.Read(ref _reads);

    public bool SawCancellation => _sawCancellation;

    public bool Finished => _finished;

    public void Push(params T[] items)
    {
        foreach (var item in items) _channel.Writer.TryWrite(item);
    }

    public void Complete() => _channel.Writer.TryComplete();

    /// <summary>Makes the source throw <paramref name="failure"/> once the items pushed so far are read.</summary>
    public void Fail(Exception failure)
    {
        _failure = failure;
        _channel.Writer.TryComplete();
    }

    /// <summary>The stream; the enumeration's token is the one the source honors (unless told to ignore it).</summary>
    public IAsyncEnumerable<T> Read() => ReadCore();

    private async IAsyncEnumerable<T> ReadCore([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        try
        {
            while (true)
            {
                Interlocked.Increment(ref _reads);
                T? item;
                while (!_channel.Reader.TryRead(out item))
                {
                    bool more;
                    try
                    {
                        more = await _channel.Reader.WaitToReadAsync(honorCancellation ? cancellationToken : CancellationToken.None);
                    }
                    catch (OperationCanceledException)
                    {
                        _sawCancellation = true;
                        throw;
                    }

                    if (!more)
                    {
                        if (_failure != null) throw _failure;
                        yield break;
                    }
                }

                yield return item!;
            }
        }
        finally
        {
            _finished = true;
        }
    }
}

/// <summary>
/// Selector for SelectParallel tests: the call for item <c>i</c> waits until the test releases (or fails) gate
/// <c>i</c>, so the order in which calls complete is decided by the test, not by timing. Records concurrency.
/// </summary>
internal sealed class GatedSelector
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<int>> _gates = new();
    private int _running;
    private int _maxRunning;
    private int _started;
    private int _cancelled;

    public int Started => Volatile.Read(ref _started);
    public int Running => Volatile.Read(ref _running);
    public int MaxRunning => Volatile.Read(ref _maxRunning);
    public int Cancelled => Volatile.Read(ref _cancelled);

    public void Release(int item) => Gate(item).TrySetResult(item * 10);

    public void Fail(int item, Exception failure) => Gate(item).TrySetException(failure);

    public async ValueTask<int> Invoke(int item, CancellationToken cancellationToken)
    {
        var running = Interlocked.Increment(ref _running);
        int seen;
        while (running > (seen = Volatile.Read(ref _maxRunning)) &&
               Interlocked.CompareExchange(ref _maxRunning, running, seen) != seen)
        {
        }

        Interlocked.Increment(ref _started);
        try
        {
            return await Gate(item).Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            Interlocked.Increment(ref _cancelled);
            throw;
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }

    private TaskCompletionSource<int> Gate(int item) =>
        _gates.GetOrAdd(item, _ => new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously));
}

/// <summary>Exception the stream processing tests use as the source's or selector's failure.</summary>
public sealed class StreamProcessingTestException(string message = "boom") : Exception(message);

using System.Runtime.CompilerServices;
using System.Threading.Channels;
using FS.Mediator.Extensions;
using FS.Mediator.Features.Backpressure.Models.Enums;
using FS.Mediator.Features.Backpressure.Models.Options;
using FS.Mediator.Features.StreamHandling.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Tests.Backpressure;

// ---- Requests used only by the backpressure tests ----

/// <summary>Stream request whose items are pushed one by one by the test.</summary>
public record BackpressureControlledStream(ControlledSource Source) : IStreamRequest<int>;

public class BackpressureControlledStreamHandler : IStreamRequestHandler<BackpressureControlledStream, int>
{
    public IAsyncEnumerable<int> HandleAsync(BackpressureControlledStream request, CancellationToken cancellationToken = default)
        => request.Source.Stream(cancellationToken);
}

/// <summary>Plain stream request yielding 1..Count.</summary>
public record BackpressureNumbers(int Count) : IStreamRequest<int>;

public class BackpressureNumbersHandler : IStreamRequestHandler<BackpressureNumbers, int>
{
    public async IAsyncEnumerable<int> HandleAsync(BackpressureNumbers request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 1; i <= request.Count; i++)
        {
            await Task.Yield();
            yield return i;
        }
    }
}

/// <summary>
/// Stream source driven by the test. The producer inside the behavior pulls items from it; <see cref="Requested"/>
/// counts the pulls, so once it exceeds the number of pushed items the producer has fully processed every pushed
/// item (strategy, monitoring) and is parked waiting for the next one. That makes every interleaving explicit.
/// </summary>
public sealed class ControlledSource
{
    private readonly Channel<int> _items = Channel.CreateUnbounded<int>();
    private Exception? _failure;
    private int _requested;
    private int _pushed;
    private int _disposed;

    public int Requested => Volatile.Read(ref _requested);

    public bool Disposed => Volatile.Read(ref _disposed) == 1;

    /// <summary>True once the producer has processed every pushed item and asks for the next one.</summary>
    public bool Idle => Requested > Volatile.Read(ref _pushed);

    public async IAsyncEnumerable<int> Stream([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        try
        {
            while (true)
            {
                Interlocked.Increment(ref _requested);
                if (!await _items.Reader.WaitToReadAsync(cancellationToken))
                {
                    if (_failure is not null) throw _failure;
                    yield break;
                }

                yield return await _items.Reader.ReadAsync(cancellationToken);
            }
        }
        finally
        {
            Volatile.Write(ref _disposed, 1);
        }
    }

    /// <summary>Hands one item to the producer without waiting for it to be processed.</summary>
    public void Push(int item)
    {
        Interlocked.Increment(ref _pushed);
        _items.Writer.TryWrite(item);
    }

    /// <summary>Waits until the producer has processed every pushed item and asks for the next one.</summary>
    public Task WaitUntilIdleAsync()
    {
        var pushed = Volatile.Read(ref _pushed);
        return TestTimeProvider.WaitUntilAsync(() => Requested > pushed, $"producer idle after {pushed} item(s)");
    }

    /// <summary>
    /// Waits until the producer has either processed every pushed item or is waiting on a timer (Throttle delay,
    /// Block poll, Buffer timeout). Lets a test assert that the producer did not wait without hanging if it does.
    /// </summary>
    public Task WaitUntilIdleOrWaitingAsync(TestTimeProvider time)
    {
        var pushed = Volatile.Read(ref _pushed);
        return TestTimeProvider.WaitUntilAsync(() => Requested > pushed || time.ActiveTimers > 0,
            $"producer idle after {pushed} item(s) or waiting on a timer");
    }

    public void Complete() => _items.Writer.Complete();

    public void Fail(Exception exception)
    {
        _failure = exception;
        _items.Writer.Complete();
    }
}

public sealed record LogEntry(LogLevel Level, string Message, Exception? Exception, IReadOnlyList<KeyValuePair<string, object?>> State);

/// <summary>Logger provider that keeps every message logged by the backpressure behavior.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly List<LogEntry> _entries = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get { lock (_entries) return _entries.ToArray(); }
    }

    public IEnumerable<string> Messages => Entries.Select(e => e.Message);

    public bool Contains(string fragment) => Messages.Any(m => m.Contains(fragment, StringComparison.Ordinal));

    public string Single(string fragment) => Assert.Single(Messages, m => m.Contains(fragment, StringComparison.Ordinal));

    /// <summary>
    /// Reads a value from the structured object (the <c>{@...}</c> argument) of the single message containing
    /// <paramref name="fragment"/>. <paramref name="path"/> is a dotted property path, e.g. "Summary.ItemsProduced".
    /// Reading the object rather than the text keeps assertions independent of the current culture.
    /// </summary>
    public object? Stat(string fragment, string path)
    {
        var entry = Assert.Single(Entries, e => e.Message.Contains(fragment, StringComparison.Ordinal));
        var value = Assert.Single(entry.State, kv => kv.Key.StartsWith('@')).Value;
        foreach (var name in path.Split('.'))
        {
            Assert.NotNull(value);
            var property = value.GetType().GetProperty(name);
            Assert.True(property is not null, $"No property '{name}' on {value.GetType().Name}");
            value = property.GetValue(value);
        }
        return value;
    }

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

    public void Dispose() { }

    private void Add(LogEntry entry)
    {
        lock (_entries) _entries.Add(entry);
    }

    /// <summary>Logger usable where an <see cref="ILogger{T}"/> is constructed by hand.</summary>
    public ILogger<T> CreateLogger<T>() => new TypedLogger<T>(new CapturingLogger(this, typeof(T).FullName!));

    private sealed class CapturingLogger(CapturingLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (category.Contains("StreamingBackpressureBehavior", StringComparison.Ordinal))
                owner.Add(new LogEntry(logLevel, formatter(state, exception), exception,
                    state as IReadOnlyList<KeyValuePair<string, object?>> ?? []));
        }
    }

    private sealed class TypedLogger<T>(ILogger inner) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => inner.Log(logLevel, eventId, state, exception, formatter);
    }
}

/// <summary>
/// A backpressure-enabled mediator streaming from a <see cref="ControlledSource"/>. The test plays both sides:
/// it pushes items into the producer and pulls them out as the consumer, so buffer levels are exact.
/// </summary>
public sealed class BackpressureScenario : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts;
    private readonly IAsyncEnumerator<int> _consumer;
    private Task<bool>? _pendingMove;

    public BackpressureScenario(Action<BackpressureOptions> configure, CancellationToken cancellationToken)
    {
        Host = TestHost.Build(s =>
        {
            s.AddStreamingBackpressureBehavior(configure);
            s.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(Log));
        });
        Options = Host.Services.GetRequiredService<BackpressureOptions>();
        // Own token so that disposing a scenario with a consumer still waiting (a failed assertion) unwinds the
        // stream instead of failing with NotSupportedException and hiding the assertion.
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _consumer = Host.Mediator.CreateStream(new BackpressureControlledStream(Source), _cts.Token)
            .GetAsyncEnumerator(CancellationToken.None);
    }

    public TestHarness Host { get; }
    /// <summary>The fake clock injected into the behavior.</summary>
    public TestTimeProvider Time => Host.Time;

    public void Advance(TimeSpan amount) => Time.Advance(amount);
    public FakeGarbageCollector Gc => Host.Gc;
    public BackpressureOptions Options { get; }
    public ControlledSource Source { get; } = new();
    public CapturingLoggerProvider Log { get; } = new();
    public List<int> Received { get; } = [];

    /// <summary>Starts the stream: item <paramref name="first"/> is produced and immediately consumed.</summary>
    public async Task StartAsync(int first = 1)
    {
        var take = TakeAsync();
        await PushAsync(first);
        await take;
    }

    /// <summary>
    /// Pushes items one at a time, each fully processed by the producer before the next. Fails at once (instead of
    /// timing out) if the producer starts waiting on a timer, i.e. throttles or blocks the item.
    /// </summary>
    public async Task PushAsync(params int[] items)
    {
        foreach (var item in items)
        {
            Source.Push(item);
            await Source.WaitUntilIdleOrWaitingAsync(Time);
            Assert.True(Source.Idle, $"Producer is waiting on a timer while processing item {item}.");
        }
    }

    /// <summary>Consumes exactly one item.</summary>
    public async Task<int> TakeAsync()
    {
        Assert.True(await MoveNextAsync());
        Received.Add(_consumer.Current);
        return _consumer.Current;
    }

    /// <summary>Ends the source and consumes everything left; returns every item received by the consumer.</summary>
    public async Task<List<int>> CompleteAndDrainAsync()
    {
        Source.Complete();
        while (await MoveNextAsync()) Received.Add(_consumer.Current);
        return Received;
    }

    /// <summary>Value from the "Backpressure producer completed" statistics.</summary>
    public object? Completion(string path) => Log.Stat("Backpressure producer completed", path);

    /// <summary>Value from the "Final backpressure statistics".</summary>
    public object? Final(string path) => Log.Stat("Final backpressure statistics", path);

    public ValueTask<bool> MoveNextAsync()
    {
        var move = _consumer.MoveNextAsync().AsTask();
        _pendingMove = move;
        return new ValueTask<bool>(move);
    }

    public async ValueTask DisposeAsync()
    {
        if (_pendingMove is { IsCompleted: false } pending)
        {
            await _cts.CancelAsync();
            try { await pending; } catch (OperationCanceledException) { }
        }
        await _consumer.DisposeAsync();
        _cts.Dispose();
    }
}

/// <summary>
/// Runs one throw-away backpressure stream before a test class starts. The first stream in a process pays for
/// JIT compilation and type loading (DI container, mediator dispatch, channels, logging): about 75-100ms, charged
/// to whichever test happens to run first, or to any test run on its own. Paying it in the class fixture keeps
/// every test's duration the same whatever the order or filter.
/// </summary>
public sealed class BackpressureWarmUp : IAsyncLifetime
{
    public async ValueTask InitializeAsync()
    {
        await using var s = new BackpressureScenario(o =>
        {
            o.Strategy = BackpressureStrategy.Sample;
            o.MaxBufferSize = 4;
            o.HighWaterMarkThreshold = 0.5;
            o.LowWaterMarkThreshold = 0;
        }, CancellationToken.None);
        await s.StartAsync();
        await s.PushAsync(2, 3, 4, 5);
        await s.CompleteAndDrainAsync();
        _ = s.Completion("ItemsSampled");
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

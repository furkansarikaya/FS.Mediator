using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Tests.Streaming;

/// <summary>Helpers for driving async streams from tests.</summary>
internal static class StreamTestExtensions
{
    /// <summary>Enumerates the whole stream into a list (wrap in a Task to hand it to TestTimeProvider.RunAsync).</summary>
    public static async Task<List<T>> ToListAsync<T>(this IAsyncEnumerable<T> source, CancellationToken cancellationToken = default)
    {
        var items = new List<T>();
        await foreach (var item in source.WithCancellation(cancellationToken))
            items.Add(item);
        return items;
    }

    /// <summary>
    /// Enumerates the stream into <paramref name="sink"/>; the returned task faults with the stream's exception,
    /// while the items delivered before the failure stay in the sink.
    /// </summary>
    public static async Task CollectIntoAsync<T>(this IAsyncEnumerable<T> source, List<T> sink, CancellationToken cancellationToken = default)
    {
        await foreach (var item in source.WithCancellation(cancellationToken))
        {
            lock (sink) sink.Add(item);
        }
    }

    /// <summary>A stream of <paramref name="items"/> that then throws <paramref name="failure"/> (if any).</summary>
    public static async IAsyncEnumerable<T> Source<T>(IEnumerable<T> items, Exception? failure = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var item in items)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }

        if (failure != null) throw failure;
    }
}

/// <summary>Exception the streaming tests treat as transient.</summary>
public sealed class TransientStreamException(string message = "transient") : Exception(message);

/// <summary>Logger provider that records every log entry (all levels enabled).</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly List<(LogLevel Level, string Category, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Category, string Message)> Entries
    {
        get { lock (_entries) return _entries.ToArray(); }
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public ILogger<T> CreateLogger<T>() => new Logger<T>(new SingleProviderFactory(this));

    public void Dispose() { }

    private sealed class SingleProviderFactory(CapturingLoggerProvider provider) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => provider.CreateLogger(categoryName);
        public void AddProvider(ILoggerProvider loggerProvider) { }
        public void Dispose() { }
    }

    private sealed class Logger(CapturingLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (owner._entries) owner._entries.Add((logLevel, category, formatter(state, exception)));
        }
    }
}

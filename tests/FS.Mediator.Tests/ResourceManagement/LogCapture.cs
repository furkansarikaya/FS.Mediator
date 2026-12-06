using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Tests.ResourceManagement;

/// <summary>One captured log call.</summary>
public sealed record LogEntry(string Category, LogLevel Level, string Message, Exception? Exception);

/// <summary>
/// Logger provider that records every message at every level, so tests can assert on log output
/// (including Debug/Trace) without depending on console or timing.
/// </summary>
public sealed class LogCapture : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => _entries.ToArray();

    public ILoggerFactory Factory => LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(this));

    public ILogger<T> For<T>() => Factory.CreateLogger<T>();

    public bool Contains(LogLevel level, string fragment)
        => _entries.Any(e => e.Level == level && e.Message.Contains(fragment, StringComparison.Ordinal));

    public int Count(LogLevel level, string fragment)
        => _entries.Count(e => e.Level == level && e.Message.Contains(fragment, StringComparison.Ordinal));

    public LogEntry Single(string fragment)
        => Assert.Single(_entries, e => e.Message.Contains(fragment, StringComparison.Ordinal));

    /// <summary>Waits (yielding only, no real delay) until a matching entry has been written.</summary>
    public Task WaitForAsync(LogLevel level, string fragment)
        => TestTimeProvider.WaitUntilAsync(() => Contains(level, fragment), $"{level} log containing '{fragment}'");

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(LogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => owner._entries.Enqueue(new LogEntry(category, logLevel, formatter(state, exception), exception));
    }
}

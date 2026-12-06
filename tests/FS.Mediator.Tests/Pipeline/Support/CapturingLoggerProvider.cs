using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Tests.Pipeline.Support;

/// <summary>A single captured log call, with the message already formatted.</summary>
public sealed record LogEntry(string Category, LogLevel Level, string Message, Exception? Exception);

/// <summary>
/// Logger provider that records every log call at every level (<see cref="ILogger.IsEnabled"/> always returns true),
/// so tests can assert on the exact messages a behavior writes.
/// </summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    /// <summary>When set, a log call whose entry matches throws <see cref="LoggerFailureException"/> after being recorded.</summary>
    public Func<LogEntry, bool>? ThrowWhen { get; set; }

    public IReadOnlyList<LogEntry> Entries => _entries.ToArray();

    /// <summary>Entries written by loggers whose category starts with <paramref name="categoryPrefix"/>.</summary>
    public IReadOnlyList<LogEntry> For(string categoryPrefix)
        => _entries.Where(e => e.Category.StartsWith(categoryPrefix, StringComparison.Ordinal)).ToArray();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

    public void Dispose() { }

    private void Record(LogEntry entry)
    {
        _entries.Enqueue(entry);
        if (ThrowWhen?.Invoke(entry) == true)
            throw new LoggerFailureException();
    }

    private sealed class CapturingLogger(CapturingLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => owner.Record(new LogEntry(category, logLevel, formatter(state, exception), exception));
    }
}

public sealed class LoggerFailureException() : Exception("logger failure");

internal static class PipelineHost
{
    /// <summary>
    /// <see cref="TestHost.Build"/> plus a <see cref="CapturingLoggerProvider"/> that receives every log level.
    /// </summary>
    public static (TestHarness Host, CapturingLoggerProvider Logs) BuildWithLogs(Action<IServiceCollection>? configure = null)
    {
        var logs = new CapturingLoggerProvider();
        var host = TestHost.Build(services =>
        {
            services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
            configure?.Invoke(services);
        });
        return (host, logs);
    }
}

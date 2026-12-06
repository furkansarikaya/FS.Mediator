using FS.Mediator.Extensions;
using FS.Mediator.Features.ExceptionHandling.Behaviors.Streaming;
using FS.Mediator.Features.ExceptionHandling.Core;
using FS.Mediator.Features.ExceptionHandling.Models;
using FS.Mediator.Features.ExceptionHandling.Models.Options;
using FS.Mediator.Features.StreamHandling.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Streaming;

/// <summary>Yields 1..Items and then throws the exception named by <see cref="Failure"/> (none for "").</summary>
public record FaultyStream(int Items, string Failure) : IStreamRequest<int>;

public class FaultyStreamHandler : IStreamRequestHandler<FaultyStream, int>
{
    public IAsyncEnumerable<int> HandleAsync(FaultyStream request, CancellationToken cancellationToken = default)
        => StreamTestExtensions.Source(Enumerable.Range(1, request.Items), Create(request.Failure), cancellationToken);

    private static Exception? Create(string failure) => failure switch
    {
        "" => null,
        "recoverable" => new RecoverableStreamException(),
        "observed" => new ObservedStreamException(),
        "argument-null" => new ArgumentNullException("value"),
        _ => new InvalidOperationException(failure)
    };
}

public class RecoverableStreamException : Exception;

public class ObservedStreamException : Exception;

/// <summary>Marks the failure as handled: the stream ends normally after the items already delivered.</summary>
public class RecoverableStreamExceptionHandler(CallLog log) : IExceptionHandler<FaultyStream, object, RecoverableStreamException>
{
    public Task HandleAsync(ExceptionHandlingContext<FaultyStream, object> context, RecoverableStreamException exception,
        CancellationToken cancellationToken = default)
    {
        log.Add($"recovered:{context.Request.Items}");
        context.SetResponse(new object());
        return Task.CompletedTask;
    }
}

/// <summary>Observes the failure without handling it, so it is still rethrown.</summary>
public class ObservedStreamExceptionHandler(CallLog log) : IExceptionHandler<FaultyStream, object, ObservedStreamException>
{
    public Task HandleAsync(ExceptionHandlingContext<FaultyStream, object> context, ObservedStreamException exception,
        CancellationToken cancellationToken = default)
    {
        log.Add("observed");
        return Task.CompletedTask;
    }
}

/// <summary>Registered for <see cref="ArgumentException"/>: reached by walking up from <see cref="ArgumentNullException"/>.</summary>
public class ArgumentStreamExceptionHandler(CallLog log) : IExceptionHandler<FaultyStream, object, ArgumentException>
{
    public Task HandleAsync(ExceptionHandlingContext<FaultyStream, object> context, ArgumentException exception,
        CancellationToken cancellationToken = default)
    {
        log.Add($"argument:{exception.GetType().Name}");
        context.SetResponse(new object());
        return Task.CompletedTask;
    }
}

public class StreamingExceptionHandlingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TestHarness Host, CapturingLoggerProvider Logs) Build(Action<ExceptionHandlingOptions>? configure = null)
    {
        var logs = new CapturingLoggerProvider();
        var host = TestHost.Build(s =>
        {
            s.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
            s.AddStreamingExceptionHandlingBehavior(configure);
        });
        return (host, logs);
    }

    private static string[] Messages(CapturingLoggerProvider logs, LogLevel level) =>
        logs.Entries.Where(e => e.Level == level && e.Category.Contains("StreamingExceptionHandlingBehavior"))
            .Select(e => e.Message).ToArray();

    [Fact]
    public async Task Successful_stream_passes_through_untouched()
    {
        var (host, logs) = Build();

        Assert.Equal([1, 2, 3], await host.Mediator.CreateStream(new FaultyStream(3, ""), Ct).ToListAsync(Ct));
        Assert.Empty(Messages(logs, LogLevel.Error));
    }

    [Fact]
    public async Task Handled_exception_ends_the_stream_after_delivered_items()
    {
        var (host, logs) = Build();

        var items = await host.Mediator.CreateStream(new FaultyStream(2, "recoverable"), Ct).ToListAsync(Ct);

        Assert.Equal([1, 2], items);
        Assert.Equal(["recovered:2"], host.Log.Entries);
        Assert.Single(Messages(logs, LogLevel.Error)); // the failure itself is logged as unhandled first
        Assert.Equal(["Streaming exception handled for FaultyStream by RecoverableStreamException handler"],
            Messages(logs, LogLevel.Warning));
    }

    [Fact]
    public async Task Handler_for_a_base_exception_type_is_found_by_walking_the_hierarchy()
    {
        var (host, _) = Build();

        var items = await host.Mediator.CreateStream(new FaultyStream(1, "argument-null"), Ct).ToListAsync(Ct);

        Assert.Equal([1], items);
        Assert.Equal(["argument:ArgumentNullException"], host.Log.Entries);
    }

    [Fact]
    public async Task Observed_but_unhandled_exception_is_rethrown_after_delivered_items()
    {
        var (host, _) = Build();
        var delivered = new List<int>();

        await Assert.ThrowsAsync<ObservedStreamException>(
            () => host.Mediator.CreateStream(new FaultyStream(2, "observed"), Ct).CollectIntoAsync(delivered, Ct));

        Assert.Equal([1, 2], delivered);
        Assert.Equal(["observed"], host.Log.Entries);
    }

    [Fact]
    public async Task Exception_without_a_handler_is_rethrown_and_logged()
    {
        var (host, logs) = Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Mediator.CreateStream(new FaultyStream(1, "boom"), Ct).ToListAsync(Ct));

        Assert.Equal("boom", ex.Message);
        Assert.Equal(["Exception in streaming request FaultyStream: InvalidOperationException"], Messages(logs, LogLevel.Error));
    }

    [Fact]
    public async Task Unhandled_exception_is_swallowed_when_rethrow_is_disabled()
    {
        var (host, _) = Build(o => o.RethrowUnhandledExceptions = false);

        Assert.Equal([1], await host.Mediator.CreateStream(new FaultyStream(1, "boom"), Ct).ToListAsync(Ct));
    }

    [Fact]
    public async Task Logging_can_be_disabled()
    {
        var (host, logs) = Build(o =>
        {
            o.LogHandledExceptions = false;
            o.LogUnhandledExceptions = false;
        });

        await host.Mediator.CreateStream(new FaultyStream(1, "recoverable"), Ct).ToListAsync(Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Mediator.CreateStream(new FaultyStream(1, "boom"), Ct).ToListAsync(Ct));

        Assert.Empty(Messages(logs, LogLevel.Error));
        Assert.Empty(Messages(logs, LogLevel.Warning));
    }

    [Fact]
    public async Task Options_default_to_rethrowing_and_logging()
    {
        var options = new ExceptionHandlingOptions();
        Assert.True(options.RethrowUnhandledExceptions);
        Assert.True(options.LogHandledExceptions);
        Assert.True(options.LogUnhandledExceptions);

        // No options argument: the behavior uses the defaults and rethrows.
        var behavior = new StreamingExceptionHandlingBehavior<FaultyStream, int>(
            new ServiceCollection().BuildServiceProvider(),
            NullLogger<StreamingExceptionHandlingBehavior<FaultyStream, int>>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => behavior
            .HandleAsync(new FaultyStream(0, "x"), ct => StreamTestExtensions.Source([1], new InvalidOperationException(), ct), Ct)
            .ToListAsync(Ct));
    }

    [Fact]
    public void Constructor_rejects_missing_dependencies()
    {
        var logger = NullLogger<StreamingExceptionHandlingBehavior<FaultyStream, int>>.Instance;
        var services = new ServiceCollection().BuildServiceProvider();

        Assert.Throws<ArgumentNullException>("serviceProvider",
            () => new StreamingExceptionHandlingBehavior<FaultyStream, int>(null!, logger));
        Assert.Throws<ArgumentNullException>("logger",
            () => new StreamingExceptionHandlingBehavior<FaultyStream, int>(services, null!));
    }
}

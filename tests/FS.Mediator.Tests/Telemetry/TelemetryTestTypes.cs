using System.Diagnostics;
using System.Runtime.CompilerServices;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.StreamHandling.Core;

namespace FS.Mediator.Tests.Telemetry;

// Listeners are process-global: every test owns its request types, so captures never see another test's telemetry.

/// <summary>Logs the current span's name ("none" without one) under <paramref name="label"/>.</summary>
internal static class SpanLog
{
    public static void Add(CallLog log, string label) => log.Add($"{label}:{Activity.Current?.DisplayName ?? "none"}");
}

public record TelemetrySlowPing(TimeSpan Delay) : IRequest<string>;

public class TelemetrySlowPingHandler(TimeProvider time, CallLog log) : IRequestHandler<TelemetrySlowPing, string>
{
    public async Task<string> HandleAsync(TelemetrySlowPing request, CancellationToken cancellationToken = default)
    {
        SpanLog.Add(log, "handler");
        await Task.Delay(request.Delay, time, cancellationToken);
        return "pong";
    }
}

public record TelemetryFailingPing : IRequest<string>;

public class TelemetryFailingPingHandler : IRequestHandler<TelemetryFailingPing, string>
{
    public static readonly InvalidOperationException Failure = new("ping failed");

    public Task<string> HandleAsync(TelemetryFailingPing request, CancellationToken cancellationToken = default)
        => Task.FromException<string>(Failure);
}

public record TelemetryCanceledPing : IRequest<string>;

public class TelemetryCanceledPingHandler : IRequestHandler<TelemetryCanceledPing, string>
{
    public Task<string> HandleAsync(TelemetryCanceledPing request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult("not canceled");
    }
}

/// <summary>Sends <see cref="TelemetryChildPing"/> from inside its handler.</summary>
public record TelemetryParentPing : IRequest<string>;

public class TelemetryParentPingHandler(IMediator mediator) : IRequestHandler<TelemetryParentPing, string>
{
    public Task<string> HandleAsync(TelemetryParentPing request, CancellationToken cancellationToken = default)
        => mediator.SendAsync(new TelemetryChildPing(), cancellationToken);
}

public record TelemetryChildPing : IRequest<string>;

public class TelemetryChildPingHandler : IRequestHandler<TelemetryChildPing, string>
{
    public Task<string> HandleAsync(TelemetryChildPing request, CancellationToken cancellationToken = default) => Task.FromResult("child");
}

public record TelemetryUnobservedPing : IRequest<string>;

public class TelemetryUnobservedPingHandler(CallLog log) : IRequestHandler<TelemetryUnobservedPing, string>
{
    public Task<string> HandleAsync(TelemetryUnobservedPing request, CancellationToken cancellationToken = default)
    {
        SpanLog.Add(log, "handler");
        return Task.FromResult("pong");
    }
}

public record TelemetryVoidCommand : IRequest;

public class TelemetryVoidCommandHandler : IRequestHandler<TelemetryVoidCommand>
{
    public Task HandleAsync(TelemetryVoidCommand request, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public record TelemetryGenericPing<T>(T Value) : IRequest<T>;

public class TelemetryGenericPingHandler : IRequestHandler<TelemetryGenericPing<int>, int>
{
    public Task<int> HandleAsync(TelemetryGenericPing<int> request, CancellationToken cancellationToken = default)
        => Task.FromResult(request.Value);
}

public static class TelemetryHolder<T>
{
    public record NestedPing : IRequest<string>;
}

public class TelemetryNestedPingHandler : IRequestHandler<TelemetryHolder<string>.NestedPing, string>
{
    public Task<string> HandleAsync(TelemetryHolder<string>.NestedPing request, CancellationToken cancellationToken = default)
        => Task.FromResult("nested");
}

public record TelemetryRetryPing(string Key) : IRequest<string>;

public class TelemetryRetryPingHandler(CallLog log) : IRequestHandler<TelemetryRetryPing, string>
{
    public Task<string> HandleAsync(TelemetryRetryPing request, CancellationToken cancellationToken = default)
    {
        log.Add(request.Key);
        return log.Entries.Count(e => e == request.Key) <= 2
            ? Task.FromException<string>(new TransientTestException())
            : Task.FromResult("recovered");
    }
}

public record TelemetryBreakerPing(bool Fail) : IRequest<string>;

public class TelemetryBreakerPingHandler : IRequestHandler<TelemetryBreakerPing, string>
{
    public Task<string> HandleAsync(TelemetryBreakerPing request, CancellationToken cancellationToken = default)
        => request.Fail ? Task.FromException<string>(new TransientTestException()) : Task.FromResult("ok");
}

/// <summary>Waits on the injected clock for an hour: only a timeout ends it in tests.</summary>
public record TelemetryHangingPing : IRequest<string>;

public class TelemetryHangingPingHandler(TimeProvider time) : IRequestHandler<TelemetryHangingPing, string>
{
    public async Task<string> HandleAsync(TelemetryHangingPing request, CancellationToken cancellationToken = default)
    {
        await Task.Delay(TimeSpan.FromHours(1), time, cancellationToken);
        return "late";
    }
}

// ---- Streams ----

/// <summary>Yields 1..Count, each after <see cref="Interval"/> on the injected clock; then throws if <see cref="Fail"/>.</summary>
public record TelemetryNumbers(int Count, TimeSpan Interval, bool Fail = false) : IStreamRequest<int>;

public class TelemetryNumbersHandler(TimeProvider time, CallLog log) : IStreamRequestHandler<TelemetryNumbers, int>
{
    public async IAsyncEnumerable<int> HandleAsync(TelemetryNumbers request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 1; i <= request.Count; i++)
        {
            if (request.Interval > TimeSpan.Zero) await Task.Delay(request.Interval, time, cancellationToken);
            else await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            SpanLog.Add(log, $"item{i}");
            yield return i;
        }

        if (request.Fail) throw new InvalidOperationException("stream failed");
    }
}

public record TelemetryEarlyExitStream : IStreamRequest<int>;

public class TelemetryEarlyExitStreamHandler : IStreamRequestHandler<TelemetryEarlyExitStream, int>
{
    public async IAsyncEnumerable<int> HandleAsync(TelemetryEarlyExitStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 1; ; i++)
        {
            await Task.Yield();
            yield return i;
        }
    }
}

public record TelemetryFailingStream : IStreamRequest<int>;

public class TelemetryFailingStreamHandler(TimeProvider time) : IStreamRequestHandler<TelemetryFailingStream, int>
{
    public IAsyncEnumerable<int> HandleAsync(TelemetryFailingStream request, CancellationToken cancellationToken = default)
        => new TelemetryNumbersHandler(time, new CallLog()).HandleAsync(new TelemetryNumbers(2, TimeSpan.Zero, Fail: true), cancellationToken);
}

public record TelemetryCanceledStream : IStreamRequest<int>;

public class TelemetryCanceledStreamHandler(TimeProvider time) : IStreamRequestHandler<TelemetryCanceledStream, int>
{
    public IAsyncEnumerable<int> HandleAsync(TelemetryCanceledStream request, CancellationToken cancellationToken = default)
        => new TelemetryNumbersHandler(time, new CallLog()).HandleAsync(new TelemetryNumbers(10, TimeSpan.Zero), cancellationToken);
}

/// <summary>No handler is registered for this stream.</summary>
public record TelemetryUnhandledStream : IStreamRequest<int>;

/// <summary>Its handler throws while being disposed, after the consumer stopped early.</summary>
public record TelemetryDisposeFailsStream : IStreamRequest<int>;

public class TelemetryDisposeFailsStreamHandler : IStreamRequestHandler<TelemetryDisposeFailsStream, int>
{
    public async IAsyncEnumerable<int> HandleAsync(TelemetryDisposeFailsStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        try
        {
            await Task.Yield();
            yield return 1;
            yield return 2;
        }
        finally
        {
            throw new InvalidOperationException("dispose failed");
        }
    }
}

public record TelemetryBoxedStream : IStreamRequest<string>;

public class TelemetryBoxedStreamHandler : IStreamRequestHandler<TelemetryBoxedStream, string>
{
    public async IAsyncEnumerable<string> HandleAsync(TelemetryBoxedStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        yield return "a";
        yield return "b";
    }
}

public record TelemetryRetryStream(string Key) : IStreamRequest<int>;

public class TelemetryRetryStreamHandler(CallLog log) : IStreamRequestHandler<TelemetryRetryStream, int>
{
    public async IAsyncEnumerable<int> HandleAsync(TelemetryRetryStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        log.Add(request.Key);
        await Task.Yield();
        if (log.Entries.Count(e => e == request.Key) <= 2) throw new TransientTestException();
        yield return 1;
    }
}

public record TelemetryBreakerStream(bool Fail) : IStreamRequest<int>;

public class TelemetryBreakerStreamHandler : IStreamRequestHandler<TelemetryBreakerStream, int>
{
    public async IAsyncEnumerable<int> HandleAsync(TelemetryBreakerStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        if (request.Fail) throw new InvalidOperationException("stream down");
        yield return 1;
    }
}

public record TelemetryHangingStream : IStreamRequest<int>;

public class TelemetryHangingStreamHandler(TimeProvider time) : IStreamRequestHandler<TelemetryHangingStream, int>
{
    public async IAsyncEnumerable<int> HandleAsync(TelemetryHangingStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Delay(TimeSpan.FromHours(1), time, cancellationToken);
        yield return 1;
    }
}

// ---- Notifications ----

public record TelemetryEvent : INotification;

public class TelemetryEventFirstHandler(CallLog log) : INotificationHandler<TelemetryEvent>
{
    public Task HandleAsync(TelemetryEvent notification, CancellationToken cancellationToken = default)
    {
        SpanLog.Add(log, "first");
        return Task.CompletedTask;
    }
}

public class TelemetryEventSecondHandler : INotificationHandler<TelemetryEvent>
{
    public Task HandleAsync(TelemetryEvent notification, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public record TelemetryFailingEvent : INotification;

public class TelemetryFailingEventHandler : INotificationHandler<TelemetryFailingEvent>
{
    public Task HandleAsync(TelemetryFailingEvent notification, CancellationToken cancellationToken = default)
        => Task.FromException(new InvalidOperationException("handler failed"));
}

/// <summary>No handler is registered for this notification.</summary>
public record TelemetryUnhandledEvent : INotification;

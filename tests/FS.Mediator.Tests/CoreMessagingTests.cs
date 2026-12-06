using System.Runtime.CompilerServices;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Exceptions;
using FS.Mediator.Features.StreamHandling.Core;

namespace FS.Mediator.Tests;

public record Ping(string Message) : IRequest<string>;

public class PingHandler : IRequestHandler<Ping, string>
{
    public Task<string> HandleAsync(Ping request, CancellationToken cancellationToken = default)
        => Task.FromResult($"Pong: {request.Message}");
}

public record VoidCommand(int Value) : IRequest<Unit>;

public class VoidCommandHandler(CallLog log) : IRequestHandler<VoidCommand, Unit>
{
    public Task<Unit> HandleAsync(VoidCommand request, CancellationToken cancellationToken = default)
    {
        log.Add($"void:{request.Value}");
        return Task.FromResult(Unit.Value);
    }
}

public record CountTo(int Count) : IStreamRequest<int>;

public class CountToHandler : IStreamRequestHandler<CountTo, int>
{
    public async IAsyncEnumerable<int> HandleAsync(CountTo request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 1; i <= request.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return i;
        }
    }
}

public record SomethingHappened(string What) : INotification;

public class FirstNotificationHandler(CallLog log) : INotificationHandler<SomethingHappened>
{
    public Task HandleAsync(SomethingHappened notification, CancellationToken cancellationToken = default)
    {
        log.Add($"first:{notification.What}");
        return Task.CompletedTask;
    }
}

public class SecondNotificationHandler(CallLog log) : INotificationHandler<SomethingHappened>
{
    public Task HandleAsync(SomethingHappened notification, CancellationToken cancellationToken = default)
    {
        log.Add($"second:{notification.What}");
        return Task.CompletedTask;
    }
}

public record Unhandled : IRequest<int>;

public class CoreMessagingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SendAsync_returns_handler_response()
    {
        var (mediator, _, _) = TestHost.Build();

        var response = await mediator.SendAsync(new Ping("hi"), Ct);

        Assert.Equal("Pong: hi", response);
    }

    [Fact]
    public async Task SendAsync_without_response_invokes_handler()
    {
        var (mediator, log, _) = TestHost.Build();

        await mediator.SendAsync(new VoidCommand(7), Ct);

        Assert.Equal(["void:7"], log.Entries);
    }

    [Fact]
    public async Task SendAsync_without_registered_handler_throws()
    {
        var (mediator, _, _) = TestHost.Build();

        var ex = await Assert.ThrowsAsync<HandlerNotFoundException>(() => mediator.SendAsync(new Unhandled(), Ct));
        Assert.Equal(typeof(IRequestHandler<Unhandled, int>), ex.HandlerType);
    }

    [Fact]
    public async Task CreateStream_yields_all_items()
    {
        var (mediator, _, _) = TestHost.Build();

        var items = new List<int>();
        await foreach (var item in mediator.CreateStream(new CountTo(5), Ct))
            items.Add(item);

        Assert.Equal([1, 2, 3, 4, 5], items);
    }

    [Fact]
    public async Task CreateStream_untyped_overload_yields_all_items()
    {
        var (mediator, _, _) = TestHost.Build();

        var items = new List<object?>();
        await foreach (var item in mediator.CreateStream((object)new CountTo(3), Ct))
            items.Add(item);

        Assert.Equal([1, 2, 3], items.Cast<int>());
    }

    [Fact]
    public async Task CreateStream_honours_cancellation()
    {
        var (mediator, _, _) = TestHost.Build();
        using var cts = new CancellationTokenSource();

        var items = new List<int>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var item in mediator.CreateStream(new CountTo(1000), cts.Token))
            {
                items.Add(item);
                if (item == 3) await cts.CancelAsync();
            }
        });

        Assert.Equal([1, 2, 3], items);
    }

    [Fact]
    public async Task PublishAsync_invokes_every_handler()
    {
        var (mediator, log, _) = TestHost.Build();

        await mediator.PublishAsync(new SomethingHappened("x"), Ct);

        Assert.Equal(["first:x", "second:x"], log.Entries.Order());
    }

    [Fact]
    public async Task PublishAsync_object_overload_invokes_every_handler()
    {
        var (mediator, log, _) = TestHost.Build();

        await mediator.PublishAsync((object)new SomethingHappened("y"), Ct);

        Assert.Equal(["first:y", "second:y"], log.Entries.Order());
    }
}

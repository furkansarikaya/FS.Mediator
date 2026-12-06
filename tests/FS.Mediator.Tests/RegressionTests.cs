using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.StreamHandling.Core;

namespace FS.Mediator.Tests;

public record FailingNotification : INotification;

public class SyncThrowingNotificationHandler : INotificationHandler<FailingNotification>
{
    public Task HandleAsync(FailingNotification notification, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("notification failed");
}

public record Words(params string[] Values) : IStreamRequest<string>;

public class WordsHandler : IStreamRequestHandler<Words, string>
{
    public async IAsyncEnumerable<string> HandleAsync(Words request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var value in request.Values)
        {
            await Task.Yield();
            yield return value;
        }
    }
}

public class StreamTracingBehavior<TRequest, TResponse>(CallLog log) : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    public async IAsyncEnumerable<TResponse> HandleAsync(TRequest request, StreamRequestHandlerDelegate<TResponse> next,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        log.Add("stream-behavior");
        await foreach (var item in next(cancellationToken).WithCancellation(cancellationToken))
            yield return item;
    }
}

/// <summary>Regression tests for bugs found while upgrading to .NET 11.</summary>
public class RegressionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Synchronous_handler_exception_is_not_wrapped_in_TargetInvocationException()
    {
        var (mediator, _, _) = TestHost.Build();

        await Assert.ThrowsAsync<DivideByZeroException>(() => mediator.SendAsync(new Divide(1, 0), Ct));
    }

    [Fact]
    public async Task Synchronous_notification_handler_exception_is_not_wrapped()
    {
        var (mediator, _, _) = TestHost.Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => mediator.PublishAsync(new FailingNotification(), Ct));
        Assert.Equal("notification failed", ex.Message);
    }

    [Fact]
    public async Task Untyped_CreateStream_supports_reference_type_responses()
    {
        var (mediator, _, _) = TestHost.Build();

        var items = new List<object?>();
        await foreach (var item in mediator.CreateStream((object)new Words("a", "b"), Ct))
            items.Add(item);

        Assert.Equal(["a", "b"], items);
    }

    [Fact]
    public async Task Untyped_CreateStream_runs_streaming_behaviors()
    {
        var (mediator, log, _) = TestHost.Build(s => s.AddStreamingPipelineBehavior(typeof(StreamTracingBehavior<,>)));

        await foreach (var _ in mediator.CreateStream((object)new CountTo(2), Ct)) { }

        Assert.Equal(["stream-behavior"], log.Entries);
    }

    [Fact]
    public void Untyped_CreateStream_rejects_non_stream_requests()
    {
        var (mediator, _, _) = TestHost.Build();

        Assert.Throws<ArgumentException>(() => mediator.CreateStream(new Ping("not a stream"), Ct));
    }
}

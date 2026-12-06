using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Exceptions;
using MediatorImpl = FS.Mediator.Features.RequestHandling.Implementation.Mediator;
using FS.Mediator.Features.RequestHandling.Interceptors;
using FS.Mediator.Features.StreamHandling.Core;
using Microsoft.Extensions.DependencyInjection;

namespace FS.Mediator.Tests.Pipeline;

// ---- Interceptors ----
// Interceptors are picked up by AddFSMediator's assembly scan, so they only touch the request types declared here
// and take no dependencies: every TestHost in the assembly resolves them.
public sealed record InterceptedRequest(string Value) : IRequest<string>;

public sealed class InterceptedRequestHandler : IRequestHandler<InterceptedRequest, string>
{
    public Task<string> HandleAsync(InterceptedRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult($"handled:{request.Value}");
}

public sealed class InterceptedRequestTypedInterceptor : IRequestInterceptor<InterceptedRequest, string>
{
    public Task<InterceptedRequest> InterceptRequestAsync(InterceptedRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(request with { Value = request.Value + "+typed" });
}

public sealed class InterceptedRequestGlobalInterceptor : IGlobalRequestInterceptor
{
    public Task<object> InterceptRequestAsync(object request, CancellationToken cancellationToken = default)
        => Task.FromResult<object>(((InterceptedRequest)request) with { Value = ((InterceptedRequest)request).Value + "+global" });

    public bool ShouldIntercept(Type requestType) => requestType == typeof(InterceptedRequest);
}

public sealed class InterceptedResponseTypedInterceptor : IResponseInterceptor<InterceptedRequest, string>
{
    public Task<string> InterceptResponseAsync(InterceptedRequest request, string response, CancellationToken cancellationToken = default)
        => Task.FromResult($"{response}|typed-response");
}

public sealed class InterceptedResponseGlobalInterceptor : IGlobalResponseInterceptor
{
    public Task<object?> InterceptResponseAsync(object request, object? response, CancellationToken cancellationToken = default)
        => Task.FromResult<object?>($"{response}|global-response");

    public bool ShouldIntercept(Type requestType, Type responseType)
        => requestType == typeof(InterceptedRequest) && responseType == typeof(string);
}

// Not picked up by the assembly scan (it only registers classes), so these use the default ShouldIntercept
// and are registered explicitly by the one test that needs them.
public sealed record DefaultFilterRequest(string Value) : IRequest<string>;

public sealed class DefaultFilterRequestHandler : IRequestHandler<DefaultFilterRequest, string>
{
    public Task<string> HandleAsync(DefaultFilterRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(request.Value);
}

public readonly struct UnfilteredRequestInterceptor : IGlobalRequestInterceptor
{
    public Task<object> InterceptRequestAsync(object request, CancellationToken cancellationToken = default)
        => Task.FromResult<object>(request is DefaultFilterRequest r ? r with { Value = r.Value + "+request" } : request);
}

public readonly struct UnfilteredResponseInterceptor : IGlobalResponseInterceptor
{
    public Task<object?> InterceptResponseAsync(object request, object? response, CancellationToken cancellationToken = default)
        => Task.FromResult(request is DefaultFilterRequest ? (object?)$"{response}+response" : response);
}

// ---- Behaviors implemented explicitly ----
public sealed record ExplicitBehaviorRequest : IRequest<int>;

public sealed class ExplicitBehaviorRequestHandler(CallLog log) : IRequestHandler<ExplicitBehaviorRequest, int>
{
    public Task<int> HandleAsync(ExplicitBehaviorRequest request, CancellationToken cancellationToken = default)
    {
        log.Add("handler");
        return Task.FromResult(42);
    }
}

public sealed class ExplicitPipelineBehavior<TRequest, TResponse>(CallLog log) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    Task<TResponse> IPipelineBehavior<TRequest, TResponse>.HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        log.Add("explicit-behavior");
        return next(cancellationToken);
    }
}

public sealed record ExplicitStreamRequest(int Count) : IStreamRequest<int>;

public sealed class ExplicitStreamRequestHandler : IStreamRequestHandler<ExplicitStreamRequest, int>
{
    public async IAsyncEnumerable<int> HandleAsync(ExplicitStreamRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 1; i <= request.Count; i++)
        {
            await Task.Yield();
            yield return i;
        }
    }
}

public sealed class ExplicitStreamBehavior<TRequest, TResponse>(CallLog log) : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    IAsyncEnumerable<TResponse> IStreamPipelineBehavior<TRequest, TResponse>.HandleAsync(TRequest request,
        StreamRequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        log.Add("explicit-stream-behavior");
        return next(cancellationToken);
    }
}

public sealed class DoublingStreamBehavior<TRequest, TResponse>(CallLog log) : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    public async IAsyncEnumerable<TResponse> HandleAsync(TRequest request, StreamRequestHandlerDelegate<TResponse> next,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        log.Add("doubling-stream-behavior");
        await foreach (var item in next(cancellationToken).WithCancellation(cancellationToken))
        {
            yield return item;
            yield return item;
        }
    }
}

// ---- Notifications ----
public sealed record NobodyListens : INotification;

public sealed record AsyncFailingNotification(string Message) : INotification;

public sealed class AsyncFailingNotificationHandler : INotificationHandler<AsyncFailingNotification>
{
    public async Task HandleAsync(AsyncFailingNotification notification, CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        throw new InvalidOperationException(notification.Message);
    }
}

public sealed class AsyncFailingNotificationObserver(CallLog log) : INotificationHandler<AsyncFailingNotification>
{
    public Task HandleAsync(AsyncFailingNotification notification, CancellationToken cancellationToken = default)
    {
        log.Add("observer");
        return Task.CompletedTask;
    }
}

public sealed record ExplicitlyHandledNotification(string What) : INotification;

public sealed class ExplicitNotificationHandler(CallLog log) : INotificationHandler<ExplicitlyHandledNotification>
{
    Task INotificationHandler<ExplicitlyHandledNotification>.HandleAsync(ExplicitlyHandledNotification notification,
        CancellationToken cancellationToken)
    {
        log.Add($"explicit:{notification.What}");
        return Task.CompletedTask;
    }
}

public sealed record NoHandlerRequest : IRequest<int>;
public sealed record NoHandlerStreamRequest : IStreamRequest<int>;

public sealed record NoHandlerStream : IStreamRequest<int>;

public class MediatorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A mediator whose service factory, like a container without the handler, returns null.</summary>
    private static MediatorImpl EmptyMediator() => new(_ => null!, _ => []);

    [Fact]
    public async Task SendAsync_throws_HandlerNotFoundException_when_factory_has_no_handler()
    {
        var ex = await Assert.ThrowsAsync<HandlerNotFoundException>(() => EmptyMediator().SendAsync(new NoHandlerRequest(), Ct));

        Assert.Equal(typeof(IRequestHandler<NoHandlerRequest, int>), ex.HandlerType);
        Assert.Contains("IRequestHandler`2", ex.Message);
    }

    [Fact]
    public async Task CreateStream_throws_HandlerNotFoundException_on_enumeration_when_factory_has_no_handler()
    {
        var stream = EmptyMediator().CreateStream(new NoHandlerStream(), Ct);

        var ex = await Assert.ThrowsAsync<HandlerNotFoundException>(async () =>
        {
            await foreach (var _ in stream) { }
        });
        Assert.Equal(typeof(IStreamRequestHandler<NoHandlerStream, int>), ex.HandlerType);
    }

    [Fact]
    public async Task PublishAsync_without_handlers_completes_for_both_overloads()
    {
        var mediator = EmptyMediator();

        await mediator.PublishAsync(new NobodyListens(), Ct);
        await mediator.PublishAsync((object)new NobodyListens(), Ct);
    }

    [Fact]
    public async Task SendAsync_through_container_without_handler_throws_HandlerNotFoundException()
    {
        // Regression: the ServiceFactory registered by AddFSMediator used GetRequiredService, so a missing handler
        // surfaced as the container's InvalidOperationException instead of the documented HandlerNotFoundException.
        var host = TestHost.Build();

        var ex = await Assert.ThrowsAsync<HandlerNotFoundException>(() => host.Mediator.SendAsync(new NoHandlerRequest(), Ct));
        Assert.Equal(typeof(IRequestHandler<NoHandlerRequest, int>), ex.HandlerType);
    }

    [Fact]
    public async Task CreateStream_through_container_without_handler_throws_HandlerNotFoundException()
    {
        var host = TestHost.Build();

        await Assert.ThrowsAsync<HandlerNotFoundException>(async () =>
        {
            await foreach (var _ in host.Mediator.CreateStream(new NoHandlerStreamRequest(), Ct)) { }
        });
    }

    [Fact]
    public void HandlerNotFoundException_custom_message_constructor_keeps_message_and_type()
    {
        var ex = new HandlerNotFoundException("custom", typeof(string));

        Assert.Equal("custom", ex.Message);
        Assert.Equal(typeof(string), ex.HandlerType);
    }

    [Fact]
    public async Task Null_arguments_are_rejected()
    {
        var mediator = TestHost.Build().Mediator;

        await Assert.ThrowsAsync<ArgumentNullException>(() => mediator.SendAsync<string>(null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => mediator.SendAsync((IRequest<Unit>)null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => mediator.PublishAsync((object)null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => mediator.PublishAsync<NobodyListens>(null!, Ct));
        Assert.Throws<ArgumentNullException>(() => mediator.CreateStream((object)null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
        {
            await foreach (var _ in mediator.CreateStream<int>(null!, Ct)) { }
        });
    }

    [Fact]
    public async Task Typed_and_global_interceptors_transform_request_and_response_in_order()
    {
        var host = TestHost.Build();

        var response = await host.Mediator.SendAsync(new InterceptedRequest("x"), Ct);

        // Regression: typed interceptors were resolved for IRequest<TResponse> instead of the concrete request
        // type, so they never ran, and global interceptors were asked about IRequest<TResponse>.
        Assert.Equal("handled:x+typed+global|typed-response|global-response", response);
    }

    [Fact]
    public async Task Global_interceptors_skip_requests_they_do_not_target()
    {
        var host = TestHost.Build();

        Assert.Equal("Pong: hi", await host.Mediator.SendAsync(new Ping("hi"), Ct));
    }

    [Fact]
    public async Task Global_interceptors_without_ShouldIntercept_override_intercept_every_request()
    {
        var host = TestHost.Build(s => s
            .AddScoped<IGlobalRequestInterceptor>(_ => new UnfilteredRequestInterceptor())
            .AddScoped<IGlobalResponseInterceptor>(_ => new UnfilteredResponseInterceptor()));

        Assert.Equal("a+request+response", await host.Mediator.SendAsync(new DefaultFilterRequest("a"), Ct));
        Assert.Equal("Pong: b", await host.Mediator.SendAsync(new Ping("b"), Ct));
    }

    [Fact]
    public async Task Streams_can_be_abandoned_early()
    {
        var host = TestHost.Build(s => s.AddStreamingPipelineBehavior(typeof(DoublingStreamBehavior<,>)));

        await foreach (var item in host.Mediator.CreateStream(new ExplicitStreamRequest(10), Ct))
        {
            Assert.Equal(1, item);
            break;
        }

        await foreach (var item in host.Mediator.CreateStream((object)new ExplicitStreamRequest(10), Ct))
        {
            Assert.Equal(1, item);
            break;
        }
    }

    [Fact]
    public async Task Streams_honour_a_cancellation_token_passed_to_the_enumerator()
    {
        var host = TestHost.Build();
        using var typedCts = new CancellationTokenSource();
        using var untypedCts = new CancellationTokenSource();

        var typed = new List<int>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var item in host.Mediator.CreateStream(new CountTo(100), Ct).WithCancellation(typedCts.Token))
            {
                typed.Add(item);
                if (item == 2) await typedCts.CancelAsync();
            }
        });

        var untyped = new List<object?>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var item in host.Mediator.CreateStream((object)new CountTo(100), Ct).WithCancellation(untypedCts.Token))
            {
                untyped.Add(item);
                if (untyped.Count == 2) await untypedCts.CancelAsync();
            }
        });

        Assert.Equal([1, 2], typed);
        Assert.Equal([1, 2], untyped.Cast<int>());
    }

    [Fact]
    public async Task Explicitly_implemented_pipeline_behavior_runs()
    {
        // Regression: HandleAsync was looked up on the implementation type, which misses explicit interface
        // implementations, and the behavior was then silently skipped.
        var host = TestHost.Build(s => s.AddPipelineBehavior(typeof(ExplicitPipelineBehavior<,>)));

        Assert.Equal(42, await host.Mediator.SendAsync(new ExplicitBehaviorRequest(), Ct));
        Assert.Equal(["explicit-behavior", "handler"], host.Log.Entries);
    }

    [Fact]
    public async Task Stream_behaviors_wrap_the_handler_in_registration_order_including_explicit_ones()
    {
        var host = TestHost.Build(s => s
            .AddStreamingPipelineBehavior(typeof(ExplicitStreamBehavior<,>))
            .AddStreamingPipelineBehavior(typeof(DoublingStreamBehavior<,>)));

        var items = new List<int>();
        await foreach (var item in host.Mediator.CreateStream(new ExplicitStreamRequest(2), Ct))
            items.Add(item);

        Assert.Equal([1, 1, 2, 2], items);
        Assert.Equal(["explicit-stream-behavior", "doubling-stream-behavior"], host.Log.Entries);
    }

    [Fact]
    public async Task SendAsync_for_unit_request_returns_after_handler()
    {
        var host = TestHost.Build();

        await host.Mediator.SendAsync(new VoidCommand(3), Ct);

        Assert.Equal(["void:3"], host.Log.Entries);
    }

    [Fact]
    public async Task PublishAsync_propagates_asynchronous_handler_failure_after_all_handlers_ran()
    {
        var host = TestHost.Build();

        var typed = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Mediator.PublishAsync(new AsyncFailingNotification("typed"), Ct));
        var untyped = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Mediator.PublishAsync((object)new AsyncFailingNotification("untyped"), Ct));

        Assert.Equal("typed", typed.Message);
        Assert.Equal("untyped", untyped.Message);
        Assert.Equal(["observer", "observer"], host.Log.Entries);
    }

    [Fact]
    public async Task PublishAsync_object_overload_invokes_explicitly_implemented_handler()
    {
        var host = TestHost.Build();

        await host.Mediator.PublishAsync((object)new ExplicitlyHandledNotification("x"), Ct);
        await host.Mediator.PublishAsync(new ExplicitlyHandledNotification("y"), Ct);

        Assert.Equal(["explicit:x", "explicit:y"], host.Log.Entries);
    }

    [Fact]
    public void Unit_values_are_all_equal()
    {
        var a = Unit.Value;
        var b = new Unit();

        Assert.True(a == b);
        Assert.False(a != b);
        Assert.True(a.Equals(b));
        Assert.True(a.Equals((object)b));
        Assert.False(a.Equals("()"));
        Assert.False(a.Equals(null));
        Assert.Equal(0, a.GetHashCode());
        Assert.Equal("()", a.ToString());
    }
}

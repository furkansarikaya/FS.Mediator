using FS.Mediator.Extensions;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.NotificationHandling.Models.Enums;
using FS.Mediator.Features.NotificationHandling.Publishers;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Implementation;
using Microsoft.Extensions.DependencyInjection;
using MediatorImpl = FS.Mediator.Features.RequestHandling.Implementation.Mediator;

namespace FS.Mediator.Tests.Pipeline;

public sealed record ScriptedNotice : INotification;

public enum StepKind { Ok, ThrowSync, ThrowAsync, Gated }

/// <summary>
/// A notification handler whose behaviour each test scripts. It is a struct so the assembly scan (classes only)
/// skips it; tests register the steps they need, in order, with <see cref="NotificationSteps.Step"/>.
/// </summary>
public readonly struct ScriptedHandler(string name, StepKind kind, Task? gate, CallLog log) : INotificationHandler<ScriptedNotice>
{
    public Task HandleAsync(ScriptedNotice notification, CancellationToken cancellationToken = default)
    {
        switch (kind)
        {
            case StepKind.ThrowSync:
                log.Add(name);
                throw new InvalidOperationException(name);
            case StepKind.ThrowAsync:
                log.Add(name);
                return Task.FromException(new InvalidOperationException(name));
            case StepKind.Gated:
                log.Add($"{name}:start");
                return WaitForGateAsync(name, gate!, log);
            default:
                log.Add(name);
                return Task.CompletedTask;
        }
    }

    private static async Task WaitForGateAsync(string name, Task gate, CallLog log)
    {
        await gate;
        log.Add($"{name}:end");
    }
}

/// <summary>A custom publisher with a dependency, reporting how many handlers it was given.</summary>
public sealed class CountingPublisher(CallLog log) : INotificationPublisher
{
    public async Task PublishAsync<TNotification>(IReadOnlyList<INotificationHandler<TNotification>> handlers,
        TNotification notification, CancellationToken cancellationToken) where TNotification : INotification
    {
        log.Add($"publisher:{typeof(TNotification).Name}:{handlers.Count}");
        foreach (var handler in handlers)
            await handler.HandleAsync(notification, cancellationToken);
    }
}

internal static class NotificationSteps
{
    public static IServiceCollection Step(this IServiceCollection services, string name, StepKind kind = StepKind.Ok, Task? gate = null)
        => services.AddScoped<INotificationHandler<ScriptedNotice>>(sp => new ScriptedHandler(name, kind, gate, sp.GetRequiredService<CallLog>()));
}

public class NotificationPublisherTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<bool> Overloads => new() { true, false };

    private static Task Publish(IMediator mediator, bool typed)
        => typed ? mediator.PublishAsync(new ScriptedNotice(), Ct) : mediator.PublishAsync((object)new ScriptedNotice(), Ct);

    // ---- Default (parallel): pinned semantics ----

    [Fact]
    public void Default_publisher_is_the_parallel_publisher_registered_as_singleton()
    {
        var services = new ServiceCollection().AddFSMediator(typeof(NotificationPublisherTests).Assembly);

        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(INotificationPublisher));
        Assert.Equal(typeof(ParallelNotificationPublisher), descriptor.ImplementationType);
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
    }

    [Theory, MemberData(nameof(Overloads))]
    public async Task Parallel_starts_every_handler_before_any_completes(bool typed)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = TestHost.Build(s => s.Step("a", StepKind.Gated, gate.Task).Step("b"));

        var publish = Publish(host.Mediator, typed);

        Assert.Equal(["a:start", "b"], host.Log.Entries);
        Assert.False(publish.IsCompleted);
        gate.SetResult();
        await publish;
        Assert.Equal(["a:start", "b", "a:end"], host.Log.Entries);
    }

    [Theory, MemberData(nameof(Overloads))]
    public async Task Parallel_runs_all_handlers_and_rethrows_the_first_asynchronous_failure(bool typed)
    {
        var host = TestHost.Build(s => s.Step("a", StepKind.ThrowAsync).Step("b").Step("c", StepKind.ThrowAsync));

        var publish = Publish(host.Mediator, typed);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => publish);

        Assert.Equal("a", ex.Message);
        // Pinned: PublishAsync awaits Task.WhenAll, so its task carries only the first failure; later ones are dropped.
        Assert.Equal("a", Assert.Single(publish.Exception!.InnerExceptions).Message);
        Assert.Equal(["a", "b", "c"], host.Log.Entries);
    }

    [Theory, MemberData(nameof(Overloads))]
    public async Task Parallel_treats_a_synchronous_throw_like_an_asynchronous_failure(bool typed)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = TestHost.Build(s => s.Step("a", StepKind.Gated, gate.Task).Step("b", StepKind.ThrowSync).Step("c"));

        // Regression: a synchronous throw stopped the loop, so "c" never ran and the already started "a" was left
        // unobserved. The throw must not escape PublishAsync itself either.
        var publish = Publish(host.Mediator, typed);
        Assert.False(publish.IsCompleted); // still waiting for "a"
        Assert.Equal(["a:start", "b", "c"], host.Log.Entries);

        gate.SetResult();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => publish);
        Assert.Equal("b", ex.Message);
        Assert.Equal(["a:start", "b", "c", "a:end"], host.Log.Entries);
    }

    [Fact]
    public async Task Publishing_through_an_interface_typed_variable_uses_the_runtime_type()
    {
        var host = TestHost.Build(s => s.Step("a").Step("b"));
        INotification notice = new ScriptedNotice();

        // Regression: PublishAsync<INotification> looked for INotificationHandler<INotification> and silently ran nothing.
        await host.Mediator.PublishAsync(notice, Ct);

        Assert.Equal(["a", "b"], host.Log.Entries);
    }

    // ---- Sequential strategies ----

    [Theory]
    [InlineData(NotificationPublishStrategy.Sequential)]
    [InlineData(NotificationPublishStrategy.SequentialContinueOnException)]
    public async Task Sequential_strategies_wait_for_each_handler_before_starting_the_next(NotificationPublishStrategy strategy)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = TestHost.Build(s => s.AddNotificationPublisher(strategy).Step("a", StepKind.Gated, gate.Task).Step("b"));

        var publish = host.Mediator.PublishAsync(new ScriptedNotice(), Ct);

        Assert.Equal(["a:start"], host.Log.Entries);
        gate.SetResult();
        await publish;
        Assert.Equal(["a:start", "a:end", "b"], host.Log.Entries);
    }

    [Theory]
    [InlineData(StepKind.ThrowSync)]
    [InlineData(StepKind.ThrowAsync)]
    public async Task Sequential_stops_at_the_first_failure_and_rethrows_it_unchanged(StepKind failure)
    {
        var host = TestHost.Build(s => s
            .AddNotificationPublisher(NotificationPublishStrategy.Sequential)
            .Step("a").Step("b", failure).Step("c"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.Mediator.PublishAsync((object)new ScriptedNotice(), Ct));

        Assert.Equal("b", ex.Message);
        Assert.Equal(["a", "b"], host.Log.Entries);
    }

    [Fact]
    public async Task SequentialContinueOnException_runs_every_handler_then_throws_all_failures_in_order()
    {
        var host = TestHost.Build(s => s
            .AddNotificationPublisher(NotificationPublishStrategy.SequentialContinueOnException)
            .Step("a", StepKind.ThrowSync).Step("b").Step("c", StepKind.ThrowAsync));

        var ex = await Assert.ThrowsAsync<AggregateException>(() => host.Mediator.PublishAsync(new ScriptedNotice(), Ct));

        Assert.Equal(["a", "c"], ex.InnerExceptions.Select(e => e.Message));
        Assert.All(ex.InnerExceptions, e => Assert.IsType<InvalidOperationException>(e));
        Assert.Equal(["a", "b", "c"], host.Log.Entries);
    }

    [Fact]
    public async Task SequentialContinueOnException_surfaces_caller_cancellation_as_OperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var publisher = new SequentialContinueOnExceptionNotificationPublisher();
        INotificationHandler<ScriptedNotice>[] handlers = [new CancelledHandler(), new CancelledHandler()];

        // Regression: caller cancellation was wrapped in AggregateException, so `catch (OperationCanceledException)`
        // missed it and telemetry reported an error instead of a cancellation.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publisher.PublishAsync(handlers, new ScriptedNotice(), cts.Token));
    }

    [Fact]
    public async Task SequentialContinueOnException_keeps_cancellations_in_the_aggregate_without_caller_cancellation()
    {
        var publisher = new SequentialContinueOnExceptionNotificationPublisher();
        INotificationHandler<ScriptedNotice>[] handlers = [new CancelledHandler()];

        var ex = await Assert.ThrowsAsync<AggregateException>(() => publisher.PublishAsync(handlers, new ScriptedNotice(), Ct));
        Assert.IsType<OperationCanceledException>(Assert.Single(ex.InnerExceptions), exactMatch: false);
    }

    // A struct, like ScriptedHandler, so the assembly scan (classes only) does not register it for every test.
    private readonly struct CancelledHandler : INotificationHandler<ScriptedNotice>
    {
        public Task HandleAsync(ScriptedNotice notification, CancellationToken cancellationToken = default)
            => Task.FromCanceled(new CancellationToken(true));
    }

    [Fact]
    public async Task SequentialContinueOnException_completes_when_no_handler_fails()
    {
        var host = TestHost.Build(s => s
            .AddNotificationPublisher(NotificationPublishStrategy.SequentialContinueOnException)
            .Step("a").Step("b"));

        await host.Mediator.PublishAsync(new ScriptedNotice(), Ct);

        Assert.Equal(["a", "b"], host.Log.Entries);
    }

    // ---- Registration ----

    [Theory]
    [InlineData(NotificationPublishStrategy.Parallel, typeof(ParallelNotificationPublisher))]
    [InlineData(NotificationPublishStrategy.Sequential, typeof(SequentialNotificationPublisher))]
    [InlineData(NotificationPublishStrategy.SequentialContinueOnException, typeof(SequentialContinueOnExceptionNotificationPublisher))]
    public void Strategy_registration_replaces_the_publisher_before_or_after_AddFSMediator(NotificationPublishStrategy strategy, Type expected)
    {
        var assembly = typeof(NotificationPublisherTests).Assembly;
        var after = new ServiceCollection().AddFSMediator(assembly).AddNotificationPublisher(strategy);
        var before = new ServiceCollection().AddNotificationPublisher(strategy).AddFSMediator(assembly);

        foreach (var services in new[] { after, before })
        {
            var descriptor = Assert.Single(services, d => d.ServiceType == typeof(INotificationPublisher));
            Assert.Equal(expected, descriptor.ImplementationType);
            Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        }
    }

    [Fact]
    public void Last_publisher_registration_wins()
    {
        var services = new ServiceCollection()
            .AddNotificationPublisher(NotificationPublishStrategy.Sequential)
            .AddNotificationPublisher<CountingPublisher>(ServiceLifetime.Scoped);

        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(INotificationPublisher));
        Assert.Equal(typeof(CountingPublisher), descriptor.ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
    }

    [Fact]
    public void Unknown_strategy_is_rejected()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => new ServiceCollection().AddNotificationPublisher((NotificationPublishStrategy)42));

        Assert.Equal("strategy", ex.ParamName);
    }

    [Theory, MemberData(nameof(Overloads))]
    public async Task Custom_publisher_is_resolved_from_the_container_with_its_dependencies(bool typed)
    {
        var host = TestHost.Build(s => s.AddNotificationPublisher<CountingPublisher>(ServiceLifetime.Scoped).Step("a").Step("b"));

        await Publish(host.Mediator, typed);

        Assert.Equal(["publisher:ScriptedNotice:2", "a", "b"], host.Log.Entries);
    }

    [Fact]
    public async Task Publisher_is_not_called_for_a_notification_without_handlers()
    {
        var host = TestHost.Build(s => s.AddNotificationPublisher<CountingPublisher>());

        await host.Mediator.PublishAsync(new NobodyListens(), Ct);
        await host.Mediator.PublishAsync((object)new NobodyListens(), Ct);

        Assert.Empty(host.Log.Entries);
    }

    [Fact]
    public async Task Mediator_constructors_default_to_parallel_and_accept_a_publisher()
    {
        var host = TestHost.Build(s => s.Step("a"));
        var factory = host.Services.GetRequiredService<ServiceFactory>();
        var collection = host.Services.GetRequiredService<ServiceFactoryCollection>();

        await new MediatorImpl(factory, collection).PublishAsync(new ScriptedNotice(), Ct);
        await new MediatorImpl(factory, collection, null).PublishAsync(new ScriptedNotice(), Ct);
        await new MediatorImpl(factory, collection, new CountingPublisher(host.Log)).PublishAsync(new ScriptedNotice(), Ct);

        Assert.Equal(["a", "a", "publisher:ScriptedNotice:1", "a"], host.Log.Entries);
    }

    [Fact]
    public async Task PublishAsync_object_rejects_a_value_that_is_not_a_notification()
    {
        // Pinned: the untyped overload has always failed this way (the handler type cannot be closed over it).
        var host = TestHost.Build();

        await Assert.ThrowsAsync<ArgumentException>(() => host.Mediator.PublishAsync(new object(), Ct));
    }

    [Fact]
    public async Task Built_in_publishers_reject_a_null_handler_list()
    {
        INotificationPublisher[] publishers =
            [new ParallelNotificationPublisher(), new SequentialNotificationPublisher(), new SequentialContinueOnExceptionNotificationPublisher()];

        foreach (var publisher in publishers)
        {
            await Assert.ThrowsAsync<ArgumentNullException>(() => publisher.PublishAsync<ScriptedNotice>(null!, new ScriptedNotice(), Ct));
        }
    }
}

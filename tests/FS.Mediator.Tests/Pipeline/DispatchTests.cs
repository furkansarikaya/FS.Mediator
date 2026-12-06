using System.Collections;
using FS.Mediator.Extensions;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Implementation;
using Microsoft.Extensions.DependencyInjection;
using MediatorImpl = FS.Mediator.Features.RequestHandling.Implementation.Mediator;

namespace FS.Mediator.Tests.Pipeline;

/// <summary>
/// The mediator works with any <see cref="ServiceFactory"/>/<see cref="ServiceFactoryCollection"/> pair, not only the
/// ones AddFSMediator registers: multi-registrations are read from the single-service factory as IEnumerable&lt;T&gt;
/// when it can provide them, and from the collection factory otherwise.
/// </summary>
public class DispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static bool IsEnumerable(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>);

    [Fact]
    public async Task Factory_returning_lists_for_IEnumerable_runs_behaviors_and_interceptors()
    {
        var host = TestHost.Build(s => s.AddPipelineBehavior(typeof(ExplicitPipelineBehavior<,>)));
        var provider = host.Services;

        // A container that hands back List<T> rather than T[] for IEnumerable<T>.
        object? AsList(Type type)
        {
            var array = (IEnumerable)provider.GetService(type)!;
            var listType = typeof(List<>).MakeGenericType(type.GetGenericArguments()[0]);
            return Activator.CreateInstance(listType, array);
        }

        var mediator = new MediatorImpl(
            type => IsEnumerable(type) ? AsList(type)! : provider.GetService(type)!,
            _ => throw new InvalidOperationException("collection factory must not be needed"));

        await AssertPipelineRuns(mediator, host.Log);
    }

    [Fact]
    public async Task Factory_without_IEnumerable_support_falls_back_to_the_collection_factory()
    {
        var host = TestHost.Build(s => s.AddPipelineBehavior(typeof(ExplicitPipelineBehavior<,>)));
        var provider = host.Services;

        // A collection factory returning List<object> rather than a typed array.
        var mediator = new MediatorImpl(
            type => IsEnumerable(type) ? null! : provider.GetService(type)!,
            type => provider.GetServices(type).ToList()!);

        await AssertPipelineRuns(mediator, host.Log);
    }

    [Fact]
    public async Task Requests_run_when_no_global_interceptor_is_registered()
    {
        // The test assembly always registers global interceptors, so scan the library itself (no handlers) instead.
        using var provider = new ServiceCollection()
            .AddFSMediator(typeof(MediatorImpl).Assembly)
            .AddScoped<IRequestHandler<Ping, string>, PingHandler>()
            .AddScoped<IRequestHandler<LegacyVoidRequest, Unit>, LegacyVoidRequestHandler>()
            .AddSingleton<CallLog>()
            .BuildServiceProvider();
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        Assert.Equal("Pong: x", await mediator.SendAsync(new Ping("x"), Ct));
        await mediator.SendAsync(new LegacyVoidRequest(), Ct);
        Assert.Equal(["legacy"], scope.ServiceProvider.GetRequiredService<CallLog>().Entries);
    }

    private static async Task AssertPipelineRuns(MediatorImpl mediator, CallLog log)
    {
        Assert.Equal(42, await mediator.SendAsync(new ExplicitBehaviorRequest(), Ct));
        Assert.Equal(["explicit-behavior", "handler"], log.Entries);
        Assert.Equal("handled:x+typed+global|typed-response|global-response", await mediator.SendAsync(new InterceptedRequest("x"), Ct));
    }
}

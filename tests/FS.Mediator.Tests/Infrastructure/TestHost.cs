using FS.Mediator.Extensions;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.ResourceManagement.Core;
using Microsoft.Extensions.DependencyInjection;

namespace FS.Mediator.Tests.Infrastructure;

/// <summary>Records the order in which pipeline parts run, shared per test via DI.</summary>
public sealed class CallLog
{
    private readonly List<string> _entries = [];

    public IReadOnlyList<string> Entries
    {
        get { lock (_entries) return _entries.ToArray(); }
    }

    public void Add(string entry)
    {
        lock (_entries) _entries.Add(entry);
    }
}

/// <summary>A configured mediator plus the fakes that drive it.</summary>
public sealed record TestHarness(
    IMediator Mediator,
    CallLog Log,
    TestTimeProvider Time,
    FakeGarbageCollector Gc,
    IServiceProvider Services)
{
    public void Deconstruct(out IMediator mediator, out CallLog log, out IServiceProvider services)
        => (mediator, log, services) = (Mediator, Log, Services);
}

internal static class TestHost
{
    /// <summary>
    /// Builds a mediator over the test assembly's handlers. Time and GC are always faked so no test
    /// depends on the real clock or on real memory usage.
    /// </summary>
    public static TestHarness Build(Action<IServiceCollection>? configure = null)
    {
        var time = new TestTimeProvider();
        var gc = new FakeGarbageCollector();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<CallLog>();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton(time);
        services.AddSingleton<IGarbageCollector>(gc);
        services.AddSingleton(gc);
        services.AddFSMediator(typeof(TestHost).Assembly);
        configure?.Invoke(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = false });
        var scope = provider.CreateScope();
        return new TestHarness(
            scope.ServiceProvider.GetRequiredService<IMediator>(),
            scope.ServiceProvider.GetRequiredService<CallLog>(),
            time,
            gc,
            scope.ServiceProvider);
    }
}

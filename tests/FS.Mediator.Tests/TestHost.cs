using FS.Mediator.Extensions;
using FS.Mediator.Features.RequestHandling.Core;
using Microsoft.Extensions.DependencyInjection;

namespace FS.Mediator.Tests;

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

internal static class TestHost
{
    public static (IMediator Mediator, CallLog Log, ServiceProvider Provider) Build(
        Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<CallLog>();
        services.AddFSMediator(typeof(TestHost).Assembly);
        configure?.Invoke(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var scope = provider.CreateScope();
        return (scope.ServiceProvider.GetRequiredService<IMediator>(),
                scope.ServiceProvider.GetRequiredService<CallLog>(),
                provider);
    }
}

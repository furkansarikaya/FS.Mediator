using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using FS.Mediator.Extensions;
using FS.Mediator.Features.CircuitBreaker.Behaviors;
using FS.Mediator.Features.HealthReporting.Core;
using FS.Mediator.Features.RequestHandling.Core;
using Microsoft.Extensions.DependencyInjection;

namespace FS.Mediator.Tests.Unloading;

/// <summary>
/// The unload test forces full blocking GCs; running it alone keeps it from stalling (and being stalled by) tests that
/// run in parallel.
/// </summary>
[CollectionDefinition(nameof(PluginUnloadCollection), DisableParallelization = true)]
public sealed class PluginUnloadCollection;

[Collection(nameof(PluginUnloadCollection))]
public class PluginUnloadTests
{
    private const string PluginAssemblyName = "FS.Mediator.Tests.Plugin";

    /// <summary>Full GCs needed for an unloaded context to be collected are 2-3; the bound only stops a leak spinning.</summary>
    private const int MaxCollections = 20;

    [Fact]
    public async Task Collectible_plugin_can_be_unloaded_after_its_messages_went_through_the_mediator()
    {
        var (context, result, pluginCircuits) = await RunPluginAsync(TestContext.Current.CancellationToken);

        // The streaming circuit breaker produces on a pool thread; the await above can resume inline on that thread,
        // above frames that still reference plugin objects. Collect from a fresh stack instead.
        await Task.Yield();

        Assert.Equal("pong:a|42|handled:plugin failure|void:2|stream:1,2,1|published:2", result);
        Assert.Equal(["PluginCompute", "PluginFailing", "PluginPing", "PluginVoid", "PluginCount"], pluginCircuits);

        for (var i = 0; context.IsAlive && i < MaxCollections; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(context.IsAlive, "The plugin AssemblyLoadContext is still alive: a static cache pins its types.");
        Assert.DoesNotContain(CircuitBreakerRegistry.GetAll(),
            circuit => circuit.RequestType.Assembly.GetName().Name == PluginAssemblyName);
    }

    /// <summary>
    /// Loads the plugin into a collectible context, sends its messages through a mediator built over it (circuit
    /// breakers, exception handling, health reporting), disposes the container and starts unloading. Not inlined, so no
    /// local of the caller references the context, the assembly or the container.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference Context, string Result, string[] PluginCircuits)> RunPluginAsync(
        CancellationToken cancellationToken)
    {
        var context = new PluginLoadContext();
        var plugin = context.LoadFromAssemblyPath(
            Path.Combine(AppContext.BaseDirectory, "plugins", PluginAssemblyName + ".dll"));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFSMediator(plugin)
            .AddCircuitBreakerBehavior()
            .AddExceptionHandlingBehavior()
            .AddStreamingCircuitBreakerBehavior()
            .AddMediatorHealthReporting();

        string result;
        string[] pluginCircuits;
        await using (var provider = services.BuildServiceProvider())
        {
            await using var scope = provider.CreateAsyncScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

            var run = plugin.GetType("FS.Mediator.Tests.Plugin.PluginScenario", throwOnError: true)!
                .GetMethod("RunAsync", BindingFlags.Public | BindingFlags.Static)!;
            result = await (Task<string>)run.Invoke(null, [mediator, cancellationToken])!;

            pluginCircuits = scope.ServiceProvider.GetRequiredService<IMediatorHealthReporter>().GetReport().Circuits
                .Where(circuit => circuit.RequestType.Assembly == plugin)
                .Select(circuit => circuit.RequestType.Name)
                .ToArray();
        }

        context.Unload();
        return (new WeakReference(context), result, pluginCircuits);
    }

    /// <summary>
    /// Collectible context that loads only the plugin itself; every dependency (FS.Mediator, the framework) resolves
    /// from the default context, so the plugin's messages implement the host's FS.Mediator interfaces.
    /// </summary>
    private sealed class PluginLoadContext() : AssemblyLoadContext("plugin", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }
}

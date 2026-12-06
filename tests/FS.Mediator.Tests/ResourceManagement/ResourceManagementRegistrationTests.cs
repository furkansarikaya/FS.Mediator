using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.ResourceManagement.Models.Enums;
using FS.Mediator.Features.ResourceManagement.Models.Options;
using FS.Mediator.Features.StreamHandling.Core;
using Microsoft.Extensions.DependencyInjection;

namespace FS.Mediator.Tests.ResourceManagement;

public sealed record ResourcePing : IRequest<int>;

public sealed record ResourcePressurePing : IRequest<int>;

public sealed record ResourceNumbers : IStreamRequest<int>;

public sealed class ResourcePingHandler : IRequestHandler<ResourcePing, int>
{
    public Task<int> HandleAsync(ResourcePing request, CancellationToken cancellationToken = default) => Task.FromResult(1);
}

public sealed class ResourcePressurePingHandler : IRequestHandler<ResourcePressurePing, int>
{
    public Task<int> HandleAsync(ResourcePressurePing request, CancellationToken cancellationToken = default) => Task.FromResult(2);
}

public sealed class ResourceNumbersHandler : IStreamRequestHandler<ResourceNumbers, int>
{
    public async IAsyncEnumerable<int> HandleAsync(ResourceNumbers request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 1; i <= 3; i++)
        {
            await Task.Yield();
            yield return i;
        }
    }
}

/// <summary>Registration and presets of the request and streaming resource management behaviors.</summary>
public class ResourceManagementRegistrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<ResourceManagementPreset, long, long, bool, bool, int, ResourceCleanupStrategy, bool, bool> Presets => new()
    {
        { ResourceManagementPreset.MemoryConstrained, 256_000_000, 5_000_000, true, true, 15, ResourceCleanupStrategy.Aggressive, true, false },
        { ResourceManagementPreset.HighPerformance, 1_000_000_000, 50_000_000, false, false, 60, ResourceCleanupStrategy.Conservative, false, false },
        { ResourceManagementPreset.Balanced, 512_000_000, 10_000_000, true, false, 30, ResourceCleanupStrategy.Balanced, true, false },
        { ResourceManagementPreset.Development, 2_000_000_000, 100_000_000, false, false, 10, ResourceCleanupStrategy.Conservative, true, true },
        // Unknown values fall back to the defaults
        { (ResourceManagementPreset)99, 512_000_000, 10_000_000, false, false, 30, ResourceCleanupStrategy.Conservative, true, false },
    };

    private static void AssertOptions(ResourceManagementOptions o, long maxMemory, long growthRate, bool autoGc, bool fullGc,
        int interval, ResourceCleanupStrategy strategy, bool tracking, bool detailed)
    {
        Assert.Equal(maxMemory, o.MaxMemoryThresholdBytes);
        Assert.Equal(growthRate, o.MemoryGrowthRateThresholdBytesPerSecond);
        Assert.Equal(autoGc, o.AutoTriggerGarbageCollection);
        Assert.Equal(fullGc, o.ForceFullGarbageCollection);
        Assert.Equal(interval, o.MonitoringIntervalSeconds);
        Assert.Equal(strategy, o.CleanupStrategy);
        Assert.Equal(tracking, o.EnableDisposableResourceTracking);
        Assert.Equal(detailed, o.CollectDetailedMemoryStats);
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public async Task Request_preset_configures_options_and_runs_requests(ResourceManagementPreset preset, long maxMemory, long growthRate,
        bool autoGc, bool fullGc, int interval, ResourceCleanupStrategy strategy, bool tracking, bool detailed)
    {
        var host = TestHost.Build(s => s.AddResourceManagementBehavior(preset));

        AssertOptions(host.Services.GetRequiredService<ResourceManagementOptions>(), maxMemory, growthRate, autoGc, fullGc, interval, strategy, tracking, detailed);
        Assert.Equal(1, await host.Mediator.SendAsync(new ResourcePing(), Ct));
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public async Task Streaming_preset_configures_options_and_runs_streams(ResourceManagementPreset preset, long maxMemory, long growthRate,
        bool autoGc, bool fullGc, int interval, ResourceCleanupStrategy strategy, bool tracking, bool detailed)
    {
        var host = TestHost.Build(s => s.AddStreamingResourceManagementBehavior(preset));

        AssertOptions(host.Services.GetRequiredService<StreamingResourceManagementOptions>(), maxMemory, growthRate, autoGc, fullGc, interval, strategy, tracking, detailed);
        Assert.Equal([1, 2, 3], await host.Mediator.CreateStream(new ResourceNumbers(), Ct).ToListAsync(Ct));
    }

    [Fact]
    public async Task Custom_configuration_is_registered_as_given()
    {
        var host = TestHost.Build(s => s.AddResourceManagementBehavior(o => o.MaxMemoryThresholdBytes = 123));

        Assert.Equal(123, host.Services.GetRequiredService<ResourceManagementOptions>().MaxMemoryThresholdBytes);
        Assert.Equal(1, await host.Mediator.SendAsync(new ResourcePing(), Ct));
    }

    [Fact]
    public async Task Container_resolved_behavior_uses_the_registered_clock_and_garbage_collector()
    {
        var host = TestHost.Build(s => s.AddResourceManagementBehavior(ResourceManagementPreset.MemoryConstrained));
        host.Gc.TotalMemory = 300_000_000; // above the 256MB preset threshold

        var response = await host.Time.RunAsync(host.Mediator.SendAsync(new ResourcePressurePing(), Ct), TimeSpan.FromSeconds(1));

        Assert.Equal(2, response);
        // Aggressive strategy at both checkpoints: gen 0 + gen 1 and two full collections each
        Assert.Equal([0, 1, 0, 1], host.Gc.GenerationCollects.Select(c => c.Generation));
        Assert.Equal(8, host.Gc.CollectCalls);
    }
}

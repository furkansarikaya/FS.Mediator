using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.HealthChecking.Models.Enums;
using FS.Mediator.Features.HealthChecking.Models.Options;
using FS.Mediator.Features.HealthChecking.Services;
using FS.Mediator.Features.StreamHandling.Core;
using Microsoft.Extensions.DependencyInjection;

namespace FS.Mediator.Tests.HealthChecking;

public sealed record HealthNumbers : IStreamRequest<int>;

public sealed class HealthNumbersHandler : IStreamRequestHandler<HealthNumbers, int>
{
    public async IAsyncEnumerable<int> HandleAsync(HealthNumbers request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 1; i <= 3; i++)
        {
            await Task.Yield();
            yield return i;
        }
    }
}

/// <summary>Registration overloads and presets of the streaming health check behavior.</summary>
public class HealthCheckRegistrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<HealthCheckPreset, int, int, double, long, double, bool, bool> Presets => new()
    {
        { HealthCheckPreset.HighPerformance, 5, 10, 1000, 50_000_000, 0.01, true, false },
        { HealthCheckPreset.DataProcessing, 30, 120, 50, 200_000_000, 0.05, false, true },
        { HealthCheckPreset.LongRunning, 60, 300, 10, 500_000_000, 0.1, false, true },
        { HealthCheckPreset.RealTime, 2, 5, 100, 25_000_000, 0.001, true, false },
        { HealthCheckPreset.Development, 10, 30, 1, 100_000_000, 0.2, false, true },
        // Unknown values fall back to the defaults
        { (HealthCheckPreset)99, 10, 30, 1.0, 100_000_000, 0.1, false, false },
    };

    [Theory]
    [MemberData(nameof(Presets))]
    public async Task Preset_configures_options_and_uses_the_logging_reporter(HealthCheckPreset preset, int interval, int stall,
        double minThroughput, long memoryGrowth, double maxErrorRate, bool autoGc, bool detailed)
    {
        var host = TestHost.Build(s => s.AddStreamingHealthCheckBehavior(preset));

        var o = host.Services.GetRequiredService<HealthCheckBehaviorOptions>();
        Assert.Equal(interval, o.HealthCheckIntervalSeconds);
        Assert.Equal(stall, o.StallDetectionThresholdSeconds);
        Assert.Equal(minThroughput, o.MinimumThroughputItemsPerSecond);
        Assert.Equal(memoryGrowth, o.MemoryGrowthThresholdBytes);
        Assert.Equal(maxErrorRate, o.MaximumErrorRate);
        Assert.Equal(autoGc, o.AutoTriggerGarbageCollection);
        Assert.Equal(detailed, o.IncludeDetailedMemoryStats);
        Assert.IsType<LoggingHealthReporter>(host.Services.GetRequiredService<IStreamHealthReporter>());

        Assert.Equal([1, 2, 3], await host.Mediator.CreateStream(new HealthNumbers(), Ct).ToListAsync(Ct));
    }

    [Fact]
    public async Task Typed_reporter_overload_registers_the_reporter_with_the_given_lifetime()
    {
        var host = TestHost.Build(s => s.AddStreamingHealthCheckBehavior<RecordingHealthReporter>(
            o => o.HealthCheckIntervalSeconds = 7, ServiceLifetime.Singleton));

        var reporter = Assert.IsType<RecordingHealthReporter>(host.Services.GetRequiredService<IStreamHealthReporter>());
        Assert.Equal(7, host.Services.GetRequiredService<HealthCheckBehaviorOptions>().HealthCheckIntervalSeconds);

        Assert.Equal([1, 2, 3], await host.Mediator.CreateStream(new HealthNumbers(), Ct).ToListAsync(Ct));
        Assert.Equal([(StreamHealthStatus.Healthy, 3L)], reporter.Reports);
    }

    [Fact]
    public async Task Factory_overload_uses_the_reporter_built_by_the_factory()
    {
        var reporter = new RecordingHealthReporter();
        var host = TestHost.Build(s => s.AddStreamingHealthCheckBehavior(_ => reporter));

        Assert.Equal([1, 2, 3], await host.Mediator.CreateStream(new HealthNumbers(), Ct).ToListAsync(Ct));

        Assert.Equal([(StreamHealthStatus.Healthy, 3L)], reporter.Reports);
        Assert.Equal(new HealthCheckBehaviorOptions().HealthCheckIntervalSeconds,
            host.Services.GetRequiredService<HealthCheckBehaviorOptions>().HealthCheckIntervalSeconds);
    }
}

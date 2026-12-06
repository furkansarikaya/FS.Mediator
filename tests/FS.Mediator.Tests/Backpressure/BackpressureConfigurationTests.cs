using FS.Mediator.Extensions;
using FS.Mediator.Features.Backpressure.Behaviors.Streaming;
using FS.Mediator.Features.Backpressure.Models;
using FS.Mediator.Features.Backpressure.Models.Enums;
using FS.Mediator.Features.Backpressure.Models.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Backpressure;

/// <summary>Registration, presets, constructor guards and model defaults.</summary>
public class BackpressureConfigurationTests : IClassFixture<BackpressureWarmUp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<int>> ToListAsync(IAsyncEnumerable<int> stream)
    {
        var items = new List<int>();
        await foreach (var item in stream) items.Add(item);
        return items;
    }

    [Fact]
    public void Constructor_rejects_missing_dependencies()
    {
        var logger = NullLogger<StreamingBackpressureBehavior<BackpressureNumbers, int>>.Instance;

        Assert.Throws<ArgumentNullException>("logger",
            () => new StreamingBackpressureBehavior<BackpressureNumbers, int>(null!, new BackpressureOptions()));
        Assert.Throws<ArgumentNullException>("options",
            () => new StreamingBackpressureBehavior<BackpressureNumbers, int>(logger, null!));
    }

    public static TheoryData<string, Action<BackpressureOptions>> InvalidOptions => new()
    {
        { nameof(BackpressureOptions.MaxBufferSize), o => o.MaxBufferSize = 0 },
        { nameof(BackpressureOptions.MaxBufferSize), o => o.MaxBufferSize = -1 },
        { nameof(BackpressureOptions.SampleRate), o => o.SampleRate = 0 },
        { nameof(BackpressureOptions.SampleRate), o => o.SampleRate = -2 },
        { nameof(BackpressureOptions.HighWaterMarkThreshold), o => o.HighWaterMarkThreshold = -0.1 },
        { nameof(BackpressureOptions.HighWaterMarkThreshold), o => o.HighWaterMarkThreshold = double.NaN },
        { nameof(BackpressureOptions.LowWaterMarkThreshold), o => o.LowWaterMarkThreshold = -0.1 },
        { nameof(BackpressureOptions.LowWaterMarkThreshold), o => o.LowWaterMarkThreshold = double.NaN },
    };

    /// <summary>
    /// Regression: SampleRate 0 crashed the producer with DivideByZeroException under pressure and MaxBufferSize 0
    /// failed only when a stream started; a negative low watermark made Block wait 30s for every item.
    /// </summary>
    [Theory]
    [MemberData(nameof(InvalidOptions))]
    public void Constructor_rejects_invalid_options(string paramName, Action<BackpressureOptions> configure)
    {
        var options = new BackpressureOptions();
        configure(options);

        var ex = Assert.Throws<ArgumentOutOfRangeException>(paramName, () =>
            new StreamingBackpressureBehavior<BackpressureNumbers, int>(
                NullLogger<StreamingBackpressureBehavior<BackpressureNumbers, int>>.Instance, options));
        Assert.Contains("Backpressure " + paramName, ex.Message);
    }

    [Theory]
    [MemberData(nameof(InvalidOptions))]
    public void Registration_rejects_invalid_options(string paramName, Action<BackpressureOptions> configure)
    {
        var services = new ServiceCollection();

        Assert.Throws<ArgumentOutOfRangeException>(paramName, () => services.AddStreamingBackpressureBehavior(configure));
        Assert.Empty(services);
    }

    [Fact]
    public async Task Smallest_valid_values_are_accepted()
    {
        var host = TestHost.Build(s => s.AddStreamingBackpressureBehavior(o =>
        {
            o.MaxBufferSize = 1;
            o.SampleRate = 1;
            o.HighWaterMarkThreshold = 0;
            o.LowWaterMarkThreshold = 0;
            o.Strategy = BackpressureStrategy.Sample;
        }));

        Assert.Equal([1, 2, 3], await ToListAsync(host.Mediator.CreateStream(new BackpressureNumbers(3), Ct)));
    }

    [Fact]
    public async Task Behavior_works_with_default_clock_and_garbage_collector()
    {
        // No backpressure is reached, so the system clock is only read, never waited on.
        var behavior = new StreamingBackpressureBehavior<BackpressureNumbers, int>(
            NullLogger<StreamingBackpressureBehavior<BackpressureNumbers, int>>.Instance, new BackpressureOptions());
        var handler = new BackpressureNumbersHandler();
        var request = new BackpressureNumbers(3);

        var items = await ToListAsync(behavior.HandleAsync(request, ct => handler.HandleAsync(request, ct), Ct));

        Assert.Equal([1, 2, 3], items);
    }

    [Fact]
    public async Task Registered_behavior_passes_stream_through_mediator()
    {
        var host = TestHost.Build(s => s.AddStreamingBackpressureBehavior(o => o.MaxBufferSize = 3));

        Assert.Equal([1, 2, 3, 4, 5], await ToListAsync(host.Mediator.CreateStream(new BackpressureNumbers(5), Ct)));
        Assert.Equal(3, host.Services.GetRequiredService<BackpressureOptions>().MaxBufferSize);
    }

    [Fact]
    public void Registration_without_configuration_uses_default_options()
    {
        var host = TestHost.Build(s => s.AddStreamingBackpressureBehavior());

        var options = host.Services.GetRequiredService<BackpressureOptions>();
        Assert.Equal(BackpressureStrategy.Buffer, options.Strategy);
        Assert.Equal(10_000, options.MaxBufferSize);
    }

    [Theory]
    [InlineData(BackpressurePreset.NoDataLoss, BackpressureStrategy.Throttle, 50_000)]
    [InlineData(BackpressurePreset.HighThroughput, BackpressureStrategy.Drop, 10_000)]
    [InlineData(BackpressurePreset.MemoryConstrained, BackpressureStrategy.Sample, 1_000)]
    [InlineData(BackpressurePreset.RealTime, BackpressureStrategy.Drop, 5_000)]
    [InlineData(BackpressurePreset.Analytics, BackpressureStrategy.Sample, 25_000)]
    [InlineData(BackpressurePreset.Balanced, BackpressureStrategy.Buffer, 10_000)]
    [InlineData((BackpressurePreset)99, BackpressureStrategy.Buffer, 10_000)]
    public async Task Presets_configure_strategy_and_stream_still_flows(BackpressurePreset preset, BackpressureStrategy strategy, int maxBuffer)
    {
        var host = TestHost.Build(s => s.AddStreamingBackpressureBehavior(preset));

        var options = host.Services.GetRequiredService<BackpressureOptions>();
        Assert.Equal(strategy, options.Strategy);
        Assert.Equal(maxBuffer, options.MaxBufferSize);
        Assert.Equal([1, 2, 3], await ToListAsync(host.Mediator.CreateStream(new BackpressureNumbers(3), Ct)));
    }

    [Fact]
    public void Options_have_documented_defaults()
    {
        var options = new BackpressureOptions();

        Assert.Equal(BackpressureStrategy.Buffer, options.Strategy);
        Assert.Equal(10_000, options.MaxBufferSize);
        Assert.Equal(0.8, options.HighWaterMarkThreshold);
        Assert.Equal(0.5, options.LowWaterMarkThreshold);
        Assert.Equal(1000, options.MaxThrottleDelayMs);
        Assert.Equal(2, options.SampleRate);
        Assert.Equal(30, options.MeasurementWindowSeconds);
        Assert.True(options.PreferNewerItems);
        Assert.False(options.EnableAdaptiveBackpressure);
        Assert.Null(options.CustomBackpressureTrigger);
        Assert.Null(options.CustomBackpressureHandler);
        Assert.True(options.CollectDetailedMetrics);
    }

    [Fact]
    public void Context_and_metrics_have_empty_defaults()
    {
        var context = new BackpressureContext();
        var metrics = new BackpressureMetrics();

        Assert.Equal(BackpressureStrategy.Buffer, context.Strategy);
        Assert.NotNull(context.Metrics);
        Assert.Null(context.RequestType);
        Assert.Empty(context.Properties);
        Assert.NotEqual(default, context.TriggeredAt);
        Assert.Equal(0, metrics.CurrentBufferSize);
        Assert.Null(metrics.BackpressureDuration);
        Assert.Empty(metrics.CustomMetrics);
    }
}

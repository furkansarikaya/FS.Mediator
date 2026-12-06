using FS.Mediator.Features.HealthChecking.Models;
using FS.Mediator.Features.HealthChecking.Models.Enums;
using FS.Mediator.Features.HealthChecking.Models.Options;

namespace FS.Mediator.Tests.HealthChecking;

public class StreamHealthMetricsTests
{
    private const long Mb = 1_000_000;

    private readonly TestTimeProvider _time = new();
    private readonly FakeGarbageCollector _gc = new();

    private StreamHealthMetrics Create(HealthCheckBehaviorOptions? thresholds = null) => new(_time, _gc, thresholds);

    private void Advance(double seconds) => _time.Advance(TimeSpan.FromSeconds(seconds));

    private static void Record(StreamHealthMetrics metrics, int count)
    {
        for (var i = 0; i < count; i++) metrics.RecordItemProcessed();
    }

    [Fact]
    public void Default_constructor_starts_healthy_and_empty()
    {
        var metrics = new StreamHealthMetrics();

        Assert.Equal(StreamHealthStatus.Healthy, metrics.HealthStatus);
        Assert.Equal(0, metrics.TotalItems);
        Assert.Null(metrics.FirstItemTime);
        Assert.Equal(0.0, metrics.CurrentThroughput);
        Assert.Equal(8, metrics.CorrelationId.Length);
        Assert.Empty(metrics.HealthWarnings);
        Assert.Empty(metrics.CustomProperties);
    }

    [Fact]
    public void Construction_reads_start_time_and_memory_from_the_providers()
    {
        _gc.TotalMemory = 100 * Mb;

        var metrics = Create();
        _gc.TotalMemory = 130 * Mb;
        Advance(5);

        Assert.Equal(_time.Start.UtcDateTime, metrics.StreamStartTime);
        Assert.Equal(_time.Start.UtcDateTime, metrics.LastItemTime);
        Assert.Equal(100 * Mb, metrics.StartMemoryUsage);
        Assert.Equal(130 * Mb, metrics.CurrentMemoryUsage);
        Assert.Equal(TimeSpan.FromSeconds(5), metrics.TimeSinceLastItem);
    }

    [Fact]
    public void Recording_items_tracks_times_peaks_and_gc_counts()
    {
        _gc.TotalMemory = 100 * Mb;
        _gc.SetCollectionCount(0, 1);
        _gc.SetCollectionCount(1, 2);
        _gc.SetCollectionCount(2, 3);
        var metrics = Create();
        var start = _time.Start.UtcDateTime;

        metrics.RecordItemProcessed();
        Assert.Equal(1, metrics.TotalItems);
        Assert.Equal(start, metrics.FirstItemTime);
        Assert.Equal(100 * Mb, metrics.PeakMemoryUsage);
        Assert.Equal(6, metrics.GarbageCollectionCount);
        Assert.Equal(0.0, metrics.PeakThroughput); // not measurable within the first second

        Advance(2);
        _gc.TotalMemory = 50 * Mb;
        metrics.RecordItemProcessed();
        Assert.Equal(start, metrics.FirstItemTime);
        Assert.Equal(start.AddSeconds(2), metrics.LastItemTime);
        Assert.Equal(100 * Mb, metrics.PeakMemoryUsage);
        Assert.Equal(1.0, metrics.PeakThroughput); // 2 items / 2s

        Advance(2);
        metrics.RecordItemProcessed();
        Assert.Equal(0.75, metrics.CurrentThroughput); // 3 items / 4s
        Assert.Equal(1.0, metrics.PeakThroughput);
    }

    [Fact]
    public void Assessment_without_issues_is_healthy()
    {
        var metrics = Create();
        Record(metrics, 5);

        metrics.AssessHealthStatus();

        Assert.Equal(StreamHealthStatus.Healthy, metrics.HealthStatus);
        Assert.Empty(metrics.HealthWarnings);
    }

    [Fact]
    public void Assessment_with_two_issues_is_a_warning()
    {
        var metrics = Create();
        metrics.RecordItemProcessed();
        Advance(31);
        _gc.TotalMemory = 101 * Mb;

        metrics.AssessHealthStatus();

        Assert.Equal(StreamHealthStatus.Warning, metrics.HealthStatus);
        Assert.Equal(
            [HealthWarningType.HighMemoryUsage, HealthWarningType.StreamStalled],
            metrics.HealthWarnings.Select(w => w.Type).Order());
        Assert.All(metrics.HealthWarnings, w => Assert.Equal(_time.Start.UtcDateTime.AddSeconds(31), w.Timestamp));
    }

    [Fact]
    public void Assessment_with_more_than_two_issues_is_unhealthy()
    {
        var metrics = Create();
        Record(metrics, 101);
        Advance(202); // stalled, and 101 items / 202s = 0.5 items/s
        _gc.TotalMemory = 200 * Mb;
        metrics.ErrorCount = 20;

        metrics.AssessHealthStatus();

        Assert.Equal(StreamHealthStatus.Unhealthy, metrics.HealthStatus);
        Assert.Equal(
            [HealthWarningType.LowThroughput, HealthWarningType.HighMemoryUsage, HealthWarningType.StreamStalled, HealthWarningType.HighErrorRate],
            metrics.HealthWarnings.Select(w => w.Type).Order());
    }

    [Fact]
    public void Assessment_uses_the_supplied_thresholds()
    {
        var thresholds = new HealthCheckBehaviorOptions
        {
            StallDetectionThresholdSeconds = 300,
            MemoryGrowthThresholdBytes = 500 * Mb,
            MinimumThroughputItemsPerSecond = 0.1,
            MaximumErrorRate = 0.5
        };
        var metrics = Create(thresholds);
        Record(metrics, 101);
        Advance(202);
        _gc.TotalMemory = 200 * Mb;
        metrics.ErrorCount = 20;

        metrics.AssessHealthStatus();

        Assert.Equal(StreamHealthStatus.Healthy, metrics.HealthStatus);
    }

    [Fact]
    public void Recording_an_error_adds_a_warning_and_reassesses()
    {
        var metrics = Create();

        metrics.RecordError(new InvalidOperationException("bad item"));

        Assert.Equal(1, metrics.ErrorCount);
        var warning = Assert.Single(metrics.HealthWarnings);
        Assert.Equal(HealthWarningType.ErrorOccurred, warning.Type);
        Assert.Equal("Error during stream processing: InvalidOperationException", warning.Message);
        Assert.Equal("bad item", warning.Details);
        Assert.Equal(StreamHealthStatus.Healthy, metrics.HealthStatus); // no items yet, so no error rate
    }

    [Theory]
    [InlineData(0.1, StreamHealthStatus.Warning)]
    [InlineData(0.5, StreamHealthStatus.Healthy)]
    public void Error_rate_is_compared_with_the_maximum(double maximumErrorRate, StreamHealthStatus expected)
    {
        var metrics = Create(new HealthCheckBehaviorOptions { MaximumErrorRate = maximumErrorRate });
        Record(metrics, 5);

        metrics.RecordError(new InvalidOperationException("bad item")); // 1 / 5 = 20%

        Assert.Equal(expected, metrics.HealthStatus);
        Assert.Equal(expected == StreamHealthStatus.Warning, metrics.HealthWarnings.Any(w => w.Type == HealthWarningType.HighErrorRate));
    }
}

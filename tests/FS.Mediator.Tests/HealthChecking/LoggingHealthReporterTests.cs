using FS.Mediator.Features.HealthChecking.Models;
using FS.Mediator.Features.HealthChecking.Models.Enums;
using FS.Mediator.Features.HealthChecking.Services;
using FS.Mediator.Tests.ResourceManagement;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Tests.HealthChecking;

public class LoggingHealthReporterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly LogCapture _log = new();
    private readonly LoggingHealthReporter _reporter;
    private readonly StreamHealthMetrics _metrics;

    public LoggingHealthReporterTests()
    {
        _reporter = new LoggingHealthReporter(_log.For<LoggingHealthReporter>());
        _metrics = new StreamHealthMetrics(new TestTimeProvider(), new FakeGarbageCollector())
        {
            CorrelationId = "corr0001",
            RequestTypeName = "SomeStream",
            TotalItems = 12
        };
    }

    [Theory]
    [InlineData(StreamHealthStatus.Healthy, LogLevel.Debug, "Stream health report")]
    [InlineData(StreamHealthStatus.Warning, LogLevel.Warning, "Stream health warning")]
    [InlineData(StreamHealthStatus.Unhealthy, LogLevel.Error, "Stream unhealthy")]
    [InlineData(StreamHealthStatus.Failed, LogLevel.Critical, "Stream failed")]
    public async Task Health_report_is_logged_at_a_level_matching_the_status(StreamHealthStatus status, LogLevel level, string text)
    {
        _metrics.HealthStatus = status;

        await _reporter.ReportHealthAsync(_metrics, Ct);

        var entry = Assert.Single(_log.Entries);
        Assert.Equal(level, entry.Level);
        Assert.StartsWith(text, entry.Message);
        Assert.Contains("CorrelationId = corr0001", entry.Message);
        Assert.Contains("RequestType = SomeStream", entry.Message);
        Assert.Contains("TotalItems = 12", entry.Message);
    }

    [Fact]
    public async Task Health_report_with_an_unknown_status_is_not_logged()
    {
        _metrics.HealthStatus = (StreamHealthStatus)42;

        await _reporter.ReportHealthAsync(_metrics, Ct);

        Assert.Empty(_log.Entries);
    }

    [Fact]
    public async Task Critical_issue_is_logged_as_critical()
    {
        var warning = new HealthWarning
        {
            Type = HealthWarningType.StreamStalled,
            Message = "no items",
            Details = "waited 40s"
        };

        await _reporter.ReportCriticalIssueAsync(_metrics, warning, Ct);

        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Critical, entry.Level);
        Assert.Equal(
            "Critical stream issue detected - Type: StreamStalled, Message: no items, Stream: corr0001, Details: waited 40s",
            entry.Message);
    }
}

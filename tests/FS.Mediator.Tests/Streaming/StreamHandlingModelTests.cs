using FS.Mediator.Features.StreamHandling.Exceptions;
using FS.Mediator.Features.StreamHandling.Models;

namespace FS.Mediator.Tests.Streaming;

public class StreamHandlingModelTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void OperationMetrics_duration_is_null_until_the_stream_ends()
    {
        var metrics = new StreamingOperationMetrics { StartTime = Start, ItemCount = 10 };

        Assert.Null(metrics.Duration);
        Assert.Null(metrics.ItemsPerSecond);

        metrics.EndTime = Start.AddSeconds(4);

        Assert.Equal(TimeSpan.FromSeconds(4), metrics.Duration);
        Assert.Equal(2.5, metrics.ItemsPerSecond);
    }

    [Fact]
    public void OperationMetrics_items_per_second_is_null_for_zero_duration_or_no_items()
    {
        Assert.Null(new StreamingOperationMetrics { StartTime = Start, EndTime = Start, ItemCount = 5 }.ItemsPerSecond);
        Assert.Null(new StreamingOperationMetrics { StartTime = Start, EndTime = Start.AddSeconds(1), ItemCount = 0 }.ItemsPerSecond);
    }

    [Fact]
    public void OperationMetrics_holds_error_details()
    {
        var error = new InvalidOperationException();
        var metrics = new StreamingOperationMetrics { ErrorCount = 2, CompletedSuccessfully = false, LastError = error };

        Assert.Equal(2, metrics.ErrorCount);
        Assert.False(metrics.CompletedSuccessfully);
        Assert.Same(error, metrics.LastError);
        Assert.Equal(DateTimeKind.Utc, metrics.StartTime.Kind);
    }

    [Fact]
    public void ProcessingMetrics_duration_spans_start_to_end()
    {
        var metrics = new StreamProcessingMetrics
        {
            StartTime = Start,
            RequestName = "Report",
            CorrelationId = "abc",
            ItemCount = 3,
            CompletedSuccessfully = true,
            LastError = null
        };
        Assert.Null(metrics.Duration);

        metrics.EndTime = Start.AddMilliseconds(1500);

        Assert.Equal(TimeSpan.FromMilliseconds(1500), metrics.Duration);
        Assert.Equal(("Report", "abc", 3L, true), (metrics.RequestName, metrics.CorrelationId, metrics.ItemCount, metrics.CompletedSuccessfully));
        Assert.Null(metrics.LastError);
        Assert.Equal(string.Empty, new StreamProcessingMetrics().RequestName);
    }

    [Fact]
    public void StreamingOperationException_carries_position_and_counts()
    {
        var inner = new InvalidOperationException();
        var failureTime = new DateTime(2026, 2, 3, 4, 5, 6, DateTimeKind.Utc);

        var withDefaults = new StreamingOperationException("failed");
        var detailed = new StreamingOperationException("failed at 7", 7, inner) { FailureTime = failureTime, SuccessfulItemCount = 6 };

        Assert.Equal(-1, withDefaults.StreamPosition);
        Assert.Null(withDefaults.InnerException);
        Assert.Equal(DateTimeKind.Utc, withDefaults.FailureTime.Kind);
        Assert.Equal(0, withDefaults.SuccessfulItemCount);

        Assert.Equal("failed at 7", detailed.Message);
        Assert.Equal(7, detailed.StreamPosition);
        Assert.Same(inner, detailed.InnerException);
        Assert.Equal(failureTime, detailed.FailureTime);
        Assert.Equal(6, detailed.SuccessfulItemCount);
    }
}

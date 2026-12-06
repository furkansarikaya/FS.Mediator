namespace FS.Mediator.Features.StreamHandling.Models;

/// <summary>
/// Metrics tracking class for streaming operations.
/// This class encapsulates all the performance and health metrics we track during streaming.
/// </summary>
public class StreamProcessingMetrics
{
    /// <summary>Gets or sets when the stream started. Defaults to the current UTC time.</summary>
    public DateTime StartTime { get; set; } = DateTime.UtcNow;

    /// <summary>Gets or sets when the stream finished, or <c>null</c> while it is still running.</summary>
    public DateTime? EndTime { get; set; }

    /// <summary>Gets or sets the number of items the stream has produced.</summary>
    public long ItemCount { get; set; }

    /// <summary>Gets or sets whether the stream reached its end without an error.</summary>
    public bool CompletedSuccessfully { get; set; }

    /// <summary>Gets or sets the error that ended the stream, if any.</summary>
    public Exception? LastError { get; set; }

    /// <summary>Gets or sets the name of the streaming request type.</summary>
    public string RequestName { get; set; } = string.Empty;

    /// <summary>Gets or sets the correlation ID used to tie log entries of one stream together.</summary>
    public string CorrelationId { get; set; } = string.Empty;

    /// <summary>Gets the time between <see cref="StartTime"/> and <see cref="EndTime"/>, or <c>null</c> if the stream has not finished.</summary>
    public TimeSpan? Duration => EndTime.HasValue ? EndTime.Value - StartTime : null;
}

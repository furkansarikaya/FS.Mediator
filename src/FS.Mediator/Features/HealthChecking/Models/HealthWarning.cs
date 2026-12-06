using FS.Mediator.Features.HealthChecking.Models.Enums;

namespace FS.Mediator.Features.HealthChecking.Models;

/// <summary>
/// Represents a specific health warning detected during stream processing.
/// This provides detailed information about what issue was detected and when.
/// </summary>
public class HealthWarning
{
    /// <summary>When the condition was detected (UTC).</summary>
    public DateTime Timestamp { get; set; }

    /// <summary>The category of the detected condition.</summary>
    public HealthWarningType Type { get; set; }

    /// <summary>Human-readable description of the condition.</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>Optional diagnostic details, such as exception text.</summary>
    public string? Details { get; set; }

    /// <summary>Optional suggestion for resolving the condition.</summary>
    public string? Recommendation { get; set; }
}

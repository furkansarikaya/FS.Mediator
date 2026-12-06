using FS.Mediator.Internal;
namespace FS.Mediator.Features.Performance.Models.Options;

/// <summary>
/// Configuration options for the PerformanceBehavior.
/// </summary>
public class PerformanceBehaviorOptions
{
    /// <summary>
    /// Gets or sets the warning threshold in milliseconds for logging performance warnings.
    /// Default is 500ms.
    /// </summary>
    public int WarningThresholdMs { get; set; } = 500;

    /// <summary>
    /// Throws when <see cref="WarningThresholdMs"/> is negative (every request would be reported as slow).
    /// </summary>
    internal void Validate()
    {
        OptionGuard.AtLeast(WarningThresholdMs, 0, nameof(WarningThresholdMs),
            "Performance WarningThresholdMs must be zero or greater.");
    }
}

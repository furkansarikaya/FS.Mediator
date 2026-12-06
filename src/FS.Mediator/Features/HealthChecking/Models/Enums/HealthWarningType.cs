namespace FS.Mediator.Features.HealthChecking.Models.Enums;

/// <summary>
/// Types of health warnings that can be detected during streaming operations.
/// Each type represents a different category of potential issue.
/// </summary>
public enum HealthWarningType
{
    /// <summary>Throughput fell below the configured minimum.</summary>
    LowThroughput,

    /// <summary>Memory grew beyond the configured threshold since the stream started.</summary>
    HighMemoryUsage,

    /// <summary>No item was produced for longer than the stall threshold.</summary>
    StreamStalled,

    /// <summary>The error rate exceeded the configured maximum.</summary>
    HighErrorRate,

    /// <summary>An error occurred while processing the stream.</summary>
    ErrorOccurred,

    /// <summary>
    /// A resource needed by the stream is exhausted. Not raised by the built-in checks; for warnings a custom
    /// <see cref="Services.IStreamHealthReporter"/> adds to <see cref="StreamHealthMetrics.HealthWarnings"/>, which the
    /// behavior escalates as critical.
    /// </summary>
    ResourceExhaustion,

    /// <summary>
    /// Performance degraded noticeably compared to earlier processing. Not raised by the built-in checks; for warnings
    /// a custom <see cref="Services.IStreamHealthReporter"/> adds to <see cref="StreamHealthMetrics.HealthWarnings"/>
    /// (not escalated as critical).
    /// </summary>
    PerformanceDegradation
}
namespace FS.Mediator.Features.HealthReporting.Models;

/// <summary>Overall health of the mediator, ordered from best to worst.</summary>
public enum MediatorHealthStatus
{
    /// <summary>Every reported circuit is closed (or there is none).</summary>
    Healthy,

    /// <summary>At least one circuit maps to degraded (by default: half-open) and none to unhealthy.</summary>
    Degraded,

    /// <summary>At least one circuit maps to unhealthy (by default: open).</summary>
    Unhealthy
}

/// <summary>A snapshot of the mediator's circuit breakers and the overall status derived from them.</summary>
/// <remarks>Init-only properties rather than a positional record, so properties can be added later without breaking callers.</remarks>
public sealed record MediatorHealthReport
{
    /// <summary>The worst status any reported circuit maps to; <see cref="MediatorHealthStatus.Healthy"/> when there is none.</summary>
    public required MediatorHealthStatus Status { get; init; }

    /// <summary>The reported circuits, request circuits first, each group ordered by request type name.</summary>
    public required IReadOnlyList<CircuitBreakerHealth> Circuits { get; init; }
}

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
/// <param name="Status">The worst status any reported circuit maps to; <see cref="MediatorHealthStatus.Healthy"/> when there is none.</param>
/// <param name="Circuits">The reported circuits, request circuits first, each group ordered by request type name.</param>
public sealed record MediatorHealthReport(MediatorHealthStatus Status, IReadOnlyList<CircuitBreakerHealth> Circuits);

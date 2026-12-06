using FS.Mediator.Features.HealthReporting.Models;

namespace FS.Mediator.Features.HealthReporting.Models.Options;

/// <summary>
/// Status policy of <see cref="Core.IMediatorHealthReporter"/>: each circuit maps to a status (closed is always
/// <see cref="MediatorHealthStatus.Healthy"/>) and the overall status is the worst of them.
/// </summary>
public sealed class MediatorHealthOptions
{
    /// <summary>Status of an open circuit. Default <see cref="MediatorHealthStatus.Unhealthy"/>.</summary>
    public MediatorHealthStatus OpenCircuitStatus { get; set; } = MediatorHealthStatus.Unhealthy;

    /// <summary>Status of a half-open circuit. Default <see cref="MediatorHealthStatus.Degraded"/>.</summary>
    public MediatorHealthStatus HalfOpenCircuitStatus { get; set; } = MediatorHealthStatus.Degraded;

    /// <summary>
    /// Selects the circuits to report; the others are left out of both <see cref="MediatorHealthReport.Circuits"/>
    /// and the overall status. Null (default) reports every circuit.
    /// </summary>
    public Func<CircuitBreakerHealth, bool>? CircuitFilter { get; set; }

    /// <summary>Checks that both statuses are defined <see cref="MediatorHealthStatus"/> values.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A status is not a defined value.</exception>
    internal void Validate()
    {
        if (!Enum.IsDefined(OpenCircuitStatus))
            throw new ArgumentOutOfRangeException(nameof(OpenCircuitStatus), OpenCircuitStatus, "Must be a defined MediatorHealthStatus.");
        if (!Enum.IsDefined(HalfOpenCircuitStatus))
            throw new ArgumentOutOfRangeException(nameof(HalfOpenCircuitStatus), HalfOpenCircuitStatus, "Must be a defined MediatorHealthStatus.");
    }
}

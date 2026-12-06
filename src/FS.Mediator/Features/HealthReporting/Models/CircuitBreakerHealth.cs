using FS.Mediator.Features.CircuitBreaker.Models.Enums;

namespace FS.Mediator.Features.HealthReporting.Models;

/// <summary>Which circuit breaker behavior owns a circuit.</summary>
public enum CircuitBreakerKind
{
    /// <summary>A circuit of the request circuit breaker behavior (<c>AddCircuitBreakerBehavior</c>).</summary>
    Request,

    /// <summary>A circuit of the streaming circuit breaker behavior (<c>AddStreamingCircuitBreakerBehavior</c>).</summary>
    Stream
}

/// <summary>A point-in-time view of one circuit breaker circuit (one per request type and kind).</summary>
/// <param name="RequestType">The request type the circuit protects.</param>
/// <param name="Kind">Whether the circuit belongs to the request or the streaming circuit breaker.</param>
/// <param name="State">
/// The state the next call meets. An open circuit whose break duration has elapsed is reported
/// <see cref="CircuitState.HalfOpen"/>, because the next call is admitted as a trial (the circuit itself only moves to
/// half-open when that call arrives).
/// </param>
/// <param name="FailureCount">Failures recorded inside the sampling window.</param>
/// <param name="TotalCount">Outcomes (successes and failures) recorded inside the sampling window.</param>
/// <param name="LastStateChange">When the circuit last changed state (or was created), in UTC.</param>
/// <param name="OpenUntil">For an open circuit, when its break ends and the next call is admitted as a trial; otherwise null.</param>
public sealed record CircuitBreakerHealth(
    Type RequestType,
    CircuitBreakerKind Kind,
    CircuitState State,
    int FailureCount,
    int TotalCount,
    DateTimeOffset LastStateChange,
    DateTimeOffset? OpenUntil);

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
/// <remarks>
/// Init-only properties rather than a positional record, so properties can be added in later versions without
/// breaking callers.
/// </remarks>
public sealed record CircuitBreakerHealth
{
    /// <summary>The request type the circuit protects.</summary>
    public required Type RequestType { get; init; }

    /// <summary>Whether the circuit belongs to the request or the streaming circuit breaker.</summary>
    public required CircuitBreakerKind Kind { get; init; }

    /// <summary>
    /// The state the next call meets. An open circuit whose break duration has elapsed is reported
    /// <see cref="CircuitState.HalfOpen"/>, because the next call is admitted as a trial (the circuit itself only moves
    /// to half-open when that call arrives).
    /// </summary>
    public required CircuitState State { get; init; }

    /// <summary>Failures recorded inside the sampling window.</summary>
    public int FailureCount { get; init; }

    /// <summary>Outcomes (successes and failures) recorded inside the sampling window.</summary>
    public int TotalCount { get; init; }

    /// <summary>When the circuit last changed state (or was created), in UTC.</summary>
    public DateTimeOffset LastStateChange { get; init; }

    /// <summary>For an open circuit, when its break ends and the next call is admitted as a trial; otherwise null.</summary>
    public DateTimeOffset? OpenUntil { get; init; }
}

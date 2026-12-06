using System.Collections.Concurrent;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.HealthReporting.Models;

namespace FS.Mediator.Features.CircuitBreaker.Behaviors;

/// <summary>
/// Lets health reporting enumerate every circuit. Each closed circuit breaker behavior type keeps its circuits in its
/// own static dictionary (created through <see cref="Track{TState}"/>); the registry only remembers those
/// dictionaries, so the request path is unchanged.
/// </summary>
internal static class CircuitBreakerRegistry
{
    private static readonly Lock Gate = new();
    private static readonly List<Func<IEnumerable<CircuitBreakerHealth>>> Sources = [];

    /// <summary>Creates the circuit dictionary of one behavior type and registers it for <see cref="GetAll"/>.</summary>
    public static ConcurrentDictionary<Type, TState> Track<TState>(CircuitBreakerKind kind, Func<TState, CircuitBreakerSnapshot> snapshot)
        where TState : class
    {
        var circuits = new ConcurrentDictionary<Type, TState>();
        lock (Gate)
        {
            Sources.Add(() => circuits.Select(entry => snapshot(entry.Value).ToHealth(entry.Key, kind)));
        }

        return circuits;
    }

    /// <summary>A snapshot of every circuit created so far, ordered by kind and request type name.</summary>
    public static List<CircuitBreakerHealth> GetAll()
    {
        Func<IEnumerable<CircuitBreakerHealth>>[] sources;
        lock (Gate)
        {
            sources = Sources.ToArray();
        }

        // ConcurrentDictionary enumeration is thread-safe; each state snapshots itself under its own lock.
        return sources.SelectMany(source => source())
            .OrderBy(circuit => circuit.Kind)
            .ThenBy(circuit => circuit.RequestType.FullName, StringComparer.Ordinal)
            .ToList();
    }
}

/// <summary>A consistent read of one circuit's state and sampling window, taken under the circuit's lock.</summary>
internal readonly record struct CircuitBreakerSnapshot(
    CircuitState State, int FailureCount, int TotalCount, DateTimeOffset LastStateChange, DateTimeOffset? OpenUntil)
{
    /// <summary>
    /// Counts the outcomes inside the sampling window without removing expired ones, and reports an open circuit whose
    /// break has elapsed as half-open: that is how the circuit treats the next call.
    /// </summary>
    public static CircuitBreakerSnapshot Create(CircuitState state, IEnumerable<(bool Success, DateTime Timestamp)> history,
        DateTime now, TimeSpan samplingDuration, TimeSpan durationOfBreak, DateTime lastStateChange)
    {
        var cutoff = now - samplingDuration;
        int total = 0, failures = 0;
        foreach (var (success, timestamp) in history)
        {
            if (timestamp < cutoff) continue;
            total++;
            if (!success) failures++;
        }

        DateTimeOffset? openUntil = null;
        if (state == CircuitState.Open)
        {
            if (now - lastStateChange >= durationOfBreak)
                state = CircuitState.HalfOpen;
            else
                openUntil = new DateTimeOffset(lastStateChange + durationOfBreak, TimeSpan.Zero);
        }

        return new CircuitBreakerSnapshot(state, failures, total, new DateTimeOffset(lastStateChange, TimeSpan.Zero), openUntil);
    }

    public CircuitBreakerHealth ToHealth(Type requestType, CircuitBreakerKind kind)
        => new(requestType, kind, State, FailureCount, TotalCount, LastStateChange, OpenUntil);
}

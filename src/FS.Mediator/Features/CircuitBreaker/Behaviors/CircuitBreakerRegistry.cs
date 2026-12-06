using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.HealthReporting.Models;

namespace FS.Mediator.Features.CircuitBreaker.Behaviors;

/// <summary>
/// Lets health reporting enumerate every circuit. Each closed circuit breaker behavior type keeps its circuits in its
/// own static dictionary (created through <see cref="Track{TState}"/>); the registry only remembers those
/// dictionaries, so the request path is unchanged.
/// </summary>
/// <remarks>
/// The dictionaries are held weakly, keyed by the closed behavior type that owns them: a behavior closed over a type
/// from a collectible <see cref="System.Runtime.Loader.AssemblyLoadContext"/> must not keep that context loaded, and
/// once the context is unloaded its circuits drop out of <see cref="GetAll"/>. Behaviors over types that are never
/// unloaded stay registered for the life of the process, as their static dictionaries do.
/// </remarks>
internal static class CircuitBreakerRegistry
{
    private static readonly ConditionalWeakTable<Type, Func<IEnumerable<CircuitBreakerHealth>>> Sources = new();

    /// <summary>
    /// Creates the circuit dictionary of the behavior type <paramref name="owner"/> and registers it for
    /// <see cref="GetAll"/> for as long as <paramref name="owner"/> is loaded.
    /// </summary>
    public static ConcurrentDictionary<Type, TState> Track<TState>(Type owner, CircuitBreakerKind kind,
        Func<TState, CircuitBreakerSnapshot> snapshot)
        where TState : class
    {
        var circuits = new ConcurrentDictionary<Type, TState>();
        Sources.AddOrUpdate(owner, () => circuits.Select(entry => snapshot(entry.Value).ToHealth(entry.Key, kind)));
        return circuits;
    }

    /// <summary>A snapshot of every circuit created so far, ordered by kind and request type name.</summary>
    public static List<CircuitBreakerHealth> GetAll()
    {
        // Enumerating the table is thread-safe and skips entries whose owner type has been collected.
        var sources = ((IEnumerable<KeyValuePair<Type, Func<IEnumerable<CircuitBreakerHealth>>>>)Sources)
            .Select(entry => entry.Value)
            .ToArray();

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
    /// Takes the window counts kept by the circuit (expired outcomes already dropped by the caller) and reports an open
    /// circuit whose break has elapsed as half-open: that is how the circuit treats the next call.
    /// </summary>
    public static CircuitBreakerSnapshot Create(CircuitState state, int failures, int total,
        DateTime now, TimeSpan durationOfBreak, DateTime lastStateChange)
    {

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
        => new()
        {
            RequestType = requestType, Kind = kind, State = State, FailureCount = FailureCount, TotalCount = TotalCount,
            LastStateChange = LastStateChange, OpenUntil = OpenUntil
        };
}

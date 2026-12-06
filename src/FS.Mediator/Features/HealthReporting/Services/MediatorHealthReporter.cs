using FS.Mediator.Features.CircuitBreaker.Behaviors;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.HealthReporting.Core;
using FS.Mediator.Features.HealthReporting.Models;
using FS.Mediator.Features.HealthReporting.Models.Options;
using FS.Mediator.Internal;

namespace FS.Mediator.Features.HealthReporting.Services;

/// <summary>Reads the circuit breaker registry and applies the <see cref="MediatorHealthOptions"/> status policy.</summary>
internal sealed class MediatorHealthReporter(MediatorHealthOptions options) : IMediatorHealthReporter
{
    private readonly MediatorHealthOptions _options = OptionGuard.Validated(options, static o => o.Validate());

    public MediatorHealthReport GetReport()
    {
        var circuits = CircuitBreakerRegistry.GetAll();
        if (_options.CircuitFilter is { } filter)
            circuits.RemoveAll(circuit => !filter(circuit));

        var status = MediatorHealthStatus.Healthy;
        foreach (var circuit in circuits)
        {
            var circuitStatus = circuit.State switch
            {
                CircuitState.Open => _options.OpenCircuitStatus,
                CircuitState.HalfOpen => _options.HalfOpenCircuitStatus,
                _ => MediatorHealthStatus.Healthy
            };
            if (circuitStatus > status)
                status = circuitStatus;
        }

        return new MediatorHealthReport { Status = status, Circuits = circuits };
    }
}

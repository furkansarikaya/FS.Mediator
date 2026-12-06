# Health Reporting

FS.Mediator has two health features:

1. **`IMediatorHealthReporter`**: a snapshot of every circuit breaker circuit, for readiness probes and dashboards.
2. **Streaming health check behavior** (`AddStreamingHealthCheckBehavior`): watches individual streams for stalls,
   low throughput, memory growth and error rate. See [Stream health checks](stream-health.md).

This page covers the first.

## IMediatorHealthReporter

`AddFSMediator` registers it; no extra call is needed.

```csharp
using FS.Mediator.Features.HealthReporting.Core;

var report = serviceProvider.GetRequiredService<IMediatorHealthReporter>().GetReport();

Console.WriteLine(report.Status);                 // Healthy, Degraded or Unhealthy
foreach (var circuit in report.Circuits)
{
    // RequestType, Kind (Request/Stream), State, FailureCount, TotalCount, LastStateChange, OpenUntil
    Console.WriteLine($"{circuit.Kind} {circuit.RequestType.Name}: {circuit.State}");
}
```

The overall status is the worst status of the reported circuits:

| Circuit state | Default status | Option |
|---|---|---|
| Closed | Healthy | — |
| Half-open | Degraded | `HalfOpenCircuitStatus` |
| Open | Unhealthy | `OpenCircuitStatus` |

An open circuit whose break duration has elapsed is reported as half-open: the next call will be the trial call. A pod
taken out of rotation therefore does not stay unhealthy only because no traffic reaches it.

Circuit state is process-wide (kept per request type), so the report covers every circuit created in the process;
a circuit appears after its behavior handled a first call.

### Changing the policy

```csharp
using FS.Mediator.Features.HealthReporting.Models;

services.AddMediatorHealthReporting(o =>
{
    o.OpenCircuitStatus = MediatorHealthStatus.Degraded;                  // an open circuit only degrades
    o.CircuitFilter = c => c.RequestType.Namespace!.StartsWith("Orders"); // report these circuits only
});
```

`AddMediatorHealthReporting` may be called before or after `AddFSMediator`; the last call wins.

## Kubernetes readiness probe with ASP.NET Core

FS.Mediator does not depend on ASP.NET Core. In a web application, adapt the reporter to
`Microsoft.Extensions.Diagnostics.HealthChecks`:

```csharp
using FS.Mediator.Features.HealthReporting.Core;
using FS.Mediator.Features.HealthReporting.Models;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

public sealed class MediatorHealthCheck(IMediatorHealthReporter reporter) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var report = reporter.GetReport();
        var data = report.Circuits.ToDictionary(c => $"{c.Kind}:{c.RequestType.Name}", c => (object)c.State.ToString());
        return Task.FromResult(report.Status switch
        {
            MediatorHealthStatus.Healthy => HealthCheckResult.Healthy(data: data),
            MediatorHealthStatus.Degraded => HealthCheckResult.Degraded(data: data),
            _ => new HealthCheckResult(context.Registration.FailureStatus, data: data)
        });
    }
}

builder.Services.AddHealthChecks().AddCheck<MediatorHealthCheck>("mediator", tags: ["ready"]);
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });
```

```yaml
readinessProbe:
  httpGet:
    path: /health/ready
    port: 8080
  periodSeconds: 10
```

Use a **readiness** probe, not a liveness probe: an open circuit means a dependency is failing, and restarting the
pod does not fix that.

## Next Steps

- [Tracing and metrics](metrics.md)
- [Stream health checks](stream-health.md)
- [Circuit breaker](../resilience/circuit-breaker.md)

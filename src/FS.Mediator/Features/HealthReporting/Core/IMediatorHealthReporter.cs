using FS.Mediator.Features.HealthReporting.Models;
using FS.Mediator.Features.HealthReporting.Models.Options;

namespace FS.Mediator.Features.HealthReporting.Core;

/// <summary>
/// Reports the state of every circuit breaker circuit (request and streaming) and an overall status, for readiness
/// probes and dashboards. Registered by <c>AddFSMediator</c> with the default <see cref="MediatorHealthOptions"/>;
/// <c>AddMediatorHealthReporting</c> changes the policy.
/// </summary>
/// <remarks>
/// <para>
/// Circuit state is process-wide (it is kept per request type, not per container), so the report covers every circuit
/// created in the process so far; circuits appear once their behavior has handled a first call.
/// </para>
/// <para>
/// Prefer a readiness probe over a liveness probe: an open circuit means a dependency is failing, which a restart does
/// not fix. An open circuit whose break has elapsed is reported half-open (degraded by default), so a pod taken out of
/// rotation does not stay unhealthy just because no traffic reaches it to run the trial call.
/// </para>
/// <para>
/// Adapting it to ASP.NET Core health checks (in the application, which already references
/// <c>Microsoft.Extensions.Diagnostics.HealthChecks</c>; FS.Mediator does not depend on it):
/// </para>
/// <code>
/// public sealed class MediatorHealthCheck(IMediatorHealthReporter reporter) : IHealthCheck
/// {
///     public Task&lt;HealthCheckResult&gt; CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
///     {
///         var report = reporter.GetReport();
///         var data = report.Circuits.ToDictionary(
///             c =&gt; $"{c.Kind}:{c.RequestType.Name}", c =&gt; (object)c.State.ToString());
///         return Task.FromResult(report.Status switch
///         {
///             MediatorHealthStatus.Healthy =&gt; HealthCheckResult.Healthy(data: data),
///             MediatorHealthStatus.Degraded =&gt; HealthCheckResult.Degraded(data: data),
///             _ =&gt; new HealthCheckResult(context.Registration.FailureStatus, data: data)
///         });
///     }
/// }
///
/// builder.Services.AddHealthChecks().AddCheck&lt;MediatorHealthCheck&gt;("mediator", tags: ["ready"]);
/// app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c =&gt; c.Tags.Contains("ready") });
/// </code>
/// </remarks>
public interface IMediatorHealthReporter
{
    /// <summary>Takes a snapshot of the circuits selected by the options and derives the overall status.</summary>
    MediatorHealthReport GetReport();
}

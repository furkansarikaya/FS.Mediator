# FS.Mediator Version Upgrade Guide

```mermaid
flowchart TD
    A[Current Version] --> B{Upgrade Path}
    B -->|v1.x to v2.x| C[Breaking Changes]
    B -->|v2.x to v3.x| D[New Features]
    C --> E[Migration Steps]
    D --> E
    E --> F[Testing]
```

## Version Compatibility

Since 9.0 the major version of FS.Mediator matches the .NET version it targets.

| FS.Mediator | Target framework | Highlights |
|-------------|------------------|------------|
| 11.x        | `net11.0`        | .NET 11, no external package dependencies |
| 10.x        | `net10.0`        | Validation, exception handling, timeout, pre/post processors |
| 9.x         | `net9.0`         | Streaming, resilience behaviors, health checks |

## Upgrading from 10.x to 11.0

1. **Move your project to .NET 11** (`<TargetFramework>net11.0</TargetFramework>`). FS.Mediator 11.x targets `net11.0` only;
   if you stay on .NET 10, keep using FS.Mediator 10.x (`Version="10.*"`).
2. **Update the package**: `dotnet add package FS.Mediator --version 11.0.0`.
3. **Dependencies**: `Microsoft.Extensions.DependencyInjection.Abstractions` and
   `Microsoft.Extensions.Logging.Abstractions` are part of the .NET 11 shared framework, so FS.Mediator no longer
   brings them in as package dependencies. If your own project references these packages explicitly, the .NET 11 SDK
   reports NU1510 and you can remove those references.
4. **Breaking changes** (most applications need no code change):
   - Behavior options are validated at registration: invalid values (negative retry counts or delays, a failure
     threshold outside 0–100, a zero sampling window, …) now throw `ArgumentOutOfRangeException` from `AddXxxBehavior`
     instead of misbehaving at runtime.
   - Streaming timeout, resource management and exception handling behaviors have their own options types
     (`StreamingTimeoutOptions`, …). Configure lambdas compile unchanged; only code that constructs these behaviors
     directly must pass the new type.
   - `IRequest` now derives from `IRequest<Unit>` and is sent with `SendAsync<TRequest>(TRequest)`; `IMediator` gained
     that method, so hand-written `IMediator` implementations or fakes must add it.
   - A missing handler throws `HandlerNotFoundException`; handler exceptions are no longer wrapped in
     `TargetInvocationException`.
   - A stream cancelled by its caller no longer counts as a circuit breaker failure.
   - `PublishAsync` behavior is unchanged (parallel), but now goes through `INotificationPublisher`.
5. **New in 11.0**: void requests (`IRequest` + `IRequestHandler<TRequest>`), notification publish strategies,
   stream operators (`BatchByCountOrTime`, `SelectParallel`, `RateLimit`), OpenTelemetry tracing/metrics
   ([docs](../monitoring/metrics.md)), `IMediatorHealthReporter` ([docs](../monitoring/health-checks.md)) and
   `StreamingRetryStrategy.ResumeFromLastPosition`. See the package release notes for the full list of fixes.

### Version 3.x and earlier

| Version | .NET Core | .NET 5+ | Features |
|---------|-----------|---------|----------|
| v1.x    | 3.1+   |      | Basic Mediator |
| v2.x    |         | 5+   | Streaming Support |
| v3.x    |         | 6+   | Advanced Pipeline |

## Breaking Changes

### v1.x to v2.x
1. **Handler Interface Changes**:
```csharp
// Before (v1.x)
public Task<TResponse> Handle(TRequest request, CancellationToken ct);

// After (v2.x)
public async Task<TResponse> HandleAsync(TRequest request, CancellationToken ct);
```

2. **DI Registration**:
```csharp
// Updated registration pattern
services.AddFSMediator(cfg => cfg.RegisterHandlersFromAssemblyContaining<Startup>());
```

## New Features

### v2.x Highlights
- [Streaming Support](../streaming/overview.md)
- [Backpressure Management](../resilience/backpressure.md)

### v3.x Highlights
- [Custom Pipeline Ordering](../configuration/behaviors.md)
- [Enhanced Monitoring](../monitoring/metrics.md)

## Step-by-Step Upgrade

1. **Update Dependencies**:
```bash
dotnet list package
dotnet update package FS.Mediator
```

2. **Test Critical Paths**:
- Command handlers
- Query handlers
- Streaming endpoints

3. **Verify Behaviors**:
```mermaid
flowchart LR
    A[Request] --> B[Logging]
    B --> C[Validation]
    C --> D[Handler]
    D --> E[Metrics]
```

## Troubleshooting

1. **Missing Handlers**:
   - Verify `AddFSMediator()` registration
   - Check handler signature uses `HandleAsync`

2. **Streaming Issues**:
   - Review [Streaming Migration Guide](../streaming/advanced-streaming.md)
   - Check [Backpressure Settings](../resilience/backpressure.md)

## Next Steps

- [Review Release Notes](https://github.com/furkansarikaya/FS.Mediator/releases)
- [Explore New Features](../api-reference/core-interfaces.md)
- [Test Performance](../streaming/performance-tips.md)
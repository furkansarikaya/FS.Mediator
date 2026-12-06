# FS.Mediator

[![NuGet](https://img.shields.io/nuget/v/FS.Mediator.svg)](https://www.nuget.org/packages/FS.Mediator)
[![Downloads](https://img.shields.io/nuget/dt/FS.Mediator.svg)](https://www.nuget.org/packages/FS.Mediator)
[![Build](https://github.com/furkansarikaya/FS.Mediator/actions/workflows/build.yml/badge.svg)](https://github.com/furkansarikaya/FS.Mediator/actions/workflows/build.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/furkansarikaya/FS.Mediator/blob/main/LICENSE)
[![.NET 11](https://img.shields.io/badge/.NET-11-512BD4.svg)](https://dotnet.microsoft.com/)

A mediator for .NET with retry, circuit breaker, timeout, validation, streaming and OpenTelemetry built in, and no
package dependencies.

```bash
dotnet add package FS.Mediator
```

## Why FS.Mediator

- **Resilience is part of the library.** Retry, circuit breaker and timeout are one line each, for requests and for
  `IAsyncEnumerable` streams. No second library to wire into your pipeline.
- **Zero package dependencies.** Everything it needs is in the .NET shared framework. Nothing is added to your
  dependency graph.
- **Streaming is a first-class citizen.** Streaming behaviors read the source only as fast as you consume it, with
  backpressure, resumable retry, health checks and operators for batching, parallel mapping and rate limiting.
- **Observable by default.** Traces and metrics through `ActivitySource` and `Meter` named `FS.Mediator`, which
  OpenTelemetry picks up without an extra package, plus a circuit breaker health report for readiness probes.
- **A familiar API.** Requests, handlers, notifications and pipeline behaviors look the way MediatR users expect.
- **Fast, and measured.** About 130 ns and 144 bytes per request. Numbers and method are [below](#performance).
- **Testable time.** Every delay and timeout goes through `TimeProvider`, so a test of a 30 second timeout runs in
  milliseconds.

## Quick start

A complete ASP.NET Core application (`dotnet new web`, then add the package):

```csharp
using FS.Mediator.Extensions;
using FS.Mediator.Features.RequestHandling.Core;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddFSMediator(typeof(Program).Assembly);

var app = builder.Build();
app.MapGet("/hello/{name}", (string name, IMediator mediator, CancellationToken ct)
    => mediator.SendAsync(new Hello(name), ct));
app.Run();

public record Hello(string Name) : IRequest<string>;

public class HelloHandler : IRequestHandler<Hello, string>
{
    public Task<string> HandleAsync(Hello request, CancellationToken cancellationToken = default)
        => Task.FromResult($"Hello, {request.Name}!");
}
```

`AddFSMediator` scans the assembly for handlers, validators, interceptors, processors and exception handlers.
Behaviors are opt-in. Next: [Getting started](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/getting-started.md).

## Feature tour

### Resilience

```csharp
services
    .AddFSMediator(typeof(Program).Assembly)
    .AddLoggingBehavior()                                      // outermost
    .AddValidationBehavior()
    .AddCircuitBreakerBehavior(CircuitBreakerPreset.Balanced)
    .AddRetryBehavior(RetryPreset.Conservative)
    .AddTimeoutBehavior(TimeoutPreset.Standard);               // innermost: 30 s per attempt
```

Registration order is pipeline order: the first behavior registered is the outermost. Options are validated when
you register them, so a bad value fails at startup, not under load.

### Notifications

```csharp
public record OrderPlaced(int OrderId) : INotification;

public class SendConfirmation : INotificationHandler<OrderPlaced>
{
    public Task HandleAsync(OrderPlaced notification, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

await mediator.PublishAsync(new OrderPlaced(42), ct);
```

Handlers run concurrently by default; sequential strategies and custom publishers are available.

### Streams

```csharp
await foreach (var batch in mediator.CreateStream(new ReadOrders(), ct)
                   .BatchByCountOrTime(maxSize: 100, maxWait: TimeSpan.FromSeconds(1)))
{
    // batch: an array of up to 100 items, emitted when full or after 1 second
}
```

### Everything else

| Area | What is included |
|---|---|
| Messages | Requests with and without a response, notifications, `IAsyncEnumerable` streams |
| Pipeline | Custom behaviors, typed and global interceptors, pre- and post-processors |
| Validation and errors | `IValidator<T>` with `ValidationException`; `IExceptionHandler<,,>` with recovery responses |
| Resilience | Retry (fixed, exponential, jitter), circuit breaker, timeout, with presets |
| Streaming | Retry with resume, circuit breaker, timeout, backpressure (5 strategies), resource management, health checks |
| Stream operators | `BatchByCountOrTime`, `SelectParallel`, `RateLimit` |
| Observability | Logging and performance behaviors, tracing, metrics, `IMediatorHealthReporter` |
| Testing | `TimeProvider` and `IGarbageCollector` seams |

## Performance

| Scenario | Time | Allocated |
|---|---|---|
| `SendAsync`, no behaviors | ~130 ns | 144 B |
| `PublishAsync`, 2 handlers | ~85 ns | 112 B |
| `SendAsync` with retry + timeout + circuit breaker | ~0.8 µs | ~1.1 KB |
| `SendAsync` with a `MeterListener` attached | ~185 ns | 144 B |
| `SendAsync` with `MeterListener` + `ActivityListener` | ~390 ns | 760 B |

How these were measured: trivial handlers that return a completed task, Release build, Apple M-series, `Stopwatch`
over one million calls, best of five runs. They show the mediator's own overhead; your handlers will dominate. The
measurement harness is not part of this repository, so treat the figures as indicative and measure your own
workload.

## Coming from MediatR

The concepts map one to one: `IRequest<T>`, `IRequestHandler<,>`, `INotification`, `IStreamRequest<T>` and
`IPipelineBehavior<,>` exist under the same names. Methods carry the `Async` suffix (`SendAsync`, `PublishAsync`,
`HandleAsync`), `next` takes the cancellation token, and registration is `services.AddFSMediator(assembly)`.

Two differences to know before you switch: notification handlers run concurrently by default, and handlers are
matched on the exact notification type. MediatR is distributed under a commercial license from version 13
(Lucky Penny Software); FS.Mediator is MIT licensed. The
[migration guide](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/migration/from-mediatr.md) has the
full mapping, including what FS.Mediator does not have.

## Supported frameworks

The package major version matches the .NET version it targets.

| FS.Mediator | Target framework | Branch |
|---|---|---|
| 11.x | `net11.0` | `main` |
| 10.x | `net10.0` | `release/10.x` |
| 9.x | `net9.0` | |

Upgrading from 10.x: [upgrade guide](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/migration/upgrading.md).

## Documentation

- [Documentation index](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/README.md)
- [Getting started](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/getting-started.md) and [core concepts](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/basic-concepts.md)
- [Behaviors and ordering](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/configuration/behaviors.md)
- [Resilience](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/resilience/overview.md): retry, circuit breaker, timeout
- [Streaming](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/streaming/overview.md): behaviors, backpressure, operators
- [Tracing and metrics](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/monitoring/metrics.md) and [health reporting](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/monitoring/health-checks.md)
- [Testing](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/testing.md)
- [Options reference](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/api-reference/configuration.md)
- Examples: [Web API](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/examples/web-api/README.md), [data processing](https://github.com/furkansarikaya/FS.Mediator/blob/main/docs/examples/data-processing/README.md)

## Contributing, security, license

Contributions are welcome; see [CONTRIBUTING.md](https://github.com/furkansarikaya/FS.Mediator/blob/main/CONTRIBUTING.md).
Report vulnerabilities as described in [SECURITY.md](https://github.com/furkansarikaya/FS.Mediator/blob/main/SECURITY.md).
Released under the [MIT license](https://github.com/furkansarikaya/FS.Mediator/blob/main/LICENSE).

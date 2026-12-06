# Tracing and Metrics (OpenTelemetry)

FS.Mediator publishes traces and metrics through `System.Diagnostics.ActivitySource` and
`System.Diagnostics.Metrics.Meter`, which are part of .NET itself. There is no OpenTelemetry package dependency and
nothing to register: instrumentation is always on and costs next to nothing until something listens.

```mermaid
flowchart LR
    A[SendAsync / CreateStream / PublishAsync] --> B["ActivitySource 'FS.Mediator'"]
    A --> C["Meter 'FS.Mediator'"]
    B --> D[OpenTelemetry SDK / dotnet-trace / any ActivityListener]
    C --> E[OpenTelemetry SDK / dotnet-counters / any MeterListener]
```

## Subscribing with OpenTelemetry

```csharp
using FS.Mediator.Features.Telemetry;

builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(MediatorTelemetry.ActivitySourceName))   // "FS.Mediator"
    .WithMetrics(m => m.AddMeter(MediatorTelemetry.MeterName));            // "FS.Mediator"
```

Without OpenTelemetry you can watch the metrics live with
`dotnet-counters monitor --counters FS.Mediator -p <pid>`.

## Spans

One span (kind `Internal`) per operation. It wraps interceptors, pipeline behaviors and the handler, so handler
spans (HTTP, database, …) become its children.

| Operation | Span name | Covers |
|---|---|---|
| `SendAsync` | `send {RequestType}` | the whole request pipeline |
| `CreateStream` | `stream {RequestType}` | from the first `MoveNextAsync` until the stream completes, fails or is disposed early |
| `PublishAsync` | `publish {NotificationType}` | all notification handlers |

Tags:

| Tag | Value |
|---|---|
| `fs.mediator.operation` | `send`, `stream` or `publish` |
| `fs.mediator.request.type` / `fs.mediator.notification.type` | namespace-qualified type name |
| `fs.mediator.response.type` | response type (send and stream) |
| `fs.mediator.notification.handler_count` | number of handlers (publish) |
| `fs.mediator.stream.item_count` | items delivered (stream) |
| `fs.mediator.outcome` | `success`, `error`, `canceled` or `abandoned` (stream disposed before its end) |
| `error.type` | exception type, on failure; the span status is `Error` and an `exception` event is recorded |

Cancellation by the caller (`canceled`) and early disposal of a stream (`abandoned`) are not errors.

## Metrics

Tags hold type names only, never request values, so cardinality stays bounded.

| Instrument | Type | Unit | Tags |
|---|---|---|---|
| `fs.mediator.request.duration` | histogram | `s` | request type, outcome, error.type |
| `fs.mediator.stream.duration` | histogram | `s` | request type, outcome, error.type |
| `fs.mediator.stream.items` | counter | `{item}` | request type |
| `fs.mediator.notification.duration` | histogram | `s` | notification type, outcome, error.type |
| `fs.mediator.retry.attempts` | counter | `{attempt}` | request type, operation (retries only, not the first attempt) |
| `fs.mediator.circuit_breaker.transitions` | counter | `{transition}` | request type, operation, `fs.mediator.circuit_breaker.state` (state entered) |
| `fs.mediator.circuit_breaker.rejections` | counter | `{call}` | request type, operation |
| `fs.mediator.timeouts` | counter | `{timeout}` | request type, operation |

Durations use the `TimeProvider` registered in the container (the system clock when none is registered), so tests
with a fake clock get exact values.

## Cost

Measured with a trivial handler (`SendAsync`, no behaviors, Release, Apple M-series):

| Listener | ns/op | bytes/op |
|---|---|---|
| none | ~130 | 144 |
| `MeterListener` only | ~185 | 144 |
| `MeterListener` + `ActivityListener` (all data) | ~390 | 760 |

## Next Steps

- [Health reporting](health-checks.md) for readiness probes
- [Logging](logging.md)

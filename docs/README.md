# FS.Mediator documentation

Everything on these pages describes FS.Mediator 11.x (`net11.0`). Code samples use the real API; if a sample and the
library disagree, that is a documentation bug — please [open an issue](https://github.com/furkansarikaya/FS.Mediator/issues).

## Start here

| Page | What it covers |
|---|---|
| [Getting started](getting-started.md) | Install, register, send a request in a few minutes |
| [Core concepts](basic-concepts.md) | Requests, void requests, notifications, streams, the pipeline, assembly scanning, lifetimes |
| [Behaviors](configuration/behaviors.md) | Every built-in behavior at a glance and how ordering works |

## Request pipeline

| Page | What it covers |
|---|---|
| [Validation](configuration/validation.md) | `IValidator<T>`, severities, `ValidationException` |
| [Exception handling](configuration/exception-handling.md) | `IExceptionHandler<,,>`, recovery responses, request and streaming variants |
| [Timeouts](configuration/timeout.md) | Request and stream timeouts, `MediatorTimeoutException` |
| [Pre/post processors](configuration/processors.md) | `IRequestPreProcessor<T>`, `IRequestPostProcessor<T, TResponse>` |
| [Interceptors](configuration/interceptors.md) | Typed and global request/response interceptors |
| [Notifications](configuration/notifications.md) | `PublishAsync`, publish strategies, custom `INotificationPublisher` |
| [Custom behaviors](configuration/custom-behaviors.md) | Writing `IPipelineBehavior<,>` and `IStreamPipelineBehavior<,>` |
| [Presets](configuration/presets.md) | The exact values behind every preset |

## Resilience

| Page | What it covers |
|---|---|
| [Overview](resilience/overview.md) | Which behavior solves which problem, recommended ordering |
| [Retry](resilience/retry-patterns.md) | Request and streaming retry, backoff, resume strategies |
| [Circuit breaker](resilience/circuit-breaker.md) | Request and streaming circuit breakers, state machine |
| [Backpressure](resilience/backpressure.md) | Bounded buffering for streams, the five strategies |
| [Resource management](resilience/resource-management.md) | Memory monitoring and cleanup for requests and streams |

## Streaming

| Page | What it covers |
|---|---|
| [Overview](streaming/overview.md) | `IStreamRequest<T>`, `CreateStream`, cancellation, pull-driven behaviors |
| [Streaming behaviors](streaming/behaviors.md) | Logging, performance, validation, timeout, retry, circuit breaker, packages |
| [Stream operators](streaming/operators.md) | `BatchByCountOrTime`, `SelectParallel`, `RateLimit` |

## Observability

| Page | What it covers |
|---|---|
| [Tracing and metrics](monitoring/metrics.md) | OpenTelemetry-compatible spans and metrics, measured overhead |
| [Health reporting](monitoring/health-checks.md) | `IMediatorHealthReporter`, readiness probes |
| [Stream health checks](monitoring/stream-health.md) | Per-stream stall, throughput, memory and error-rate monitoring |
| [Logging](monitoring/logging.md) | What each behavior logs and at which level |
| [Troubleshooting](monitoring/troubleshooting.md) | Exceptions the library throws and what they mean |

## Testing

| Page | What it covers |
|---|---|
| [Testing](testing.md) | `TimeProvider` and `IGarbageCollector` seams, deterministic tests without real waiting |

## Reference

| Page | What it covers |
|---|---|
| [Core interfaces](api-reference/core-interfaces.md) | Every public interface and its signature |
| [Registration methods](api-reference/behaviors.md) | Every `AddXxx` extension method |
| [Options](api-reference/configuration.md) | Every option, its default and its validation rule |

## Migration and examples

| Page | What it covers |
|---|---|
| [Upgrading](migration/upgrading.md) | Version/framework table, 10.x → 11.0 |
| [Coming from MediatR](migration/from-mediatr.md) | API mapping and the differences to watch for |
| [Web API example](examples/web-api/README.md) | Minimal API with validation, resilience, a streamed endpoint and a readiness probe |
| [Data processing example](examples/data-processing/README.md) | Streaming export with resumable retry, timeout and operators |

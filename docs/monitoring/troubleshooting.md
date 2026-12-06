# Troubleshooting

## Exceptions thrown by FS.Mediator

| Exception | Namespace (`FS.Mediator.Features.…`) | Thrown when |
|---|---|---|
| `HandlerNotFoundException` | `RequestHandling.Exceptions` | No handler is registered for a request or stream request. `HandlerType` names the missing handler interface. |
| `ValidationException` | `Validation.Exceptions` | A validator returned an error-level failure. `Failures`, `FailuresByProperty`. |
| `MediatorTimeoutException` | `Timeout.Exceptions` | A request or stream exceeded its timeout. Derives from `TimeoutException`. `RequestType`, `ConfiguredTimeout`. |
| `CircuitBreakerOpenException` | `CircuitBreaker.Exceptions` | A request was rejected by an open circuit. `RequestType`. |
| `StreamingOperationException` | `StreamHandling.Exceptions` | A stream was rejected by an open circuit, failed behind the streaming circuit breaker, or exhausted its retries or retry time budget. `StreamPosition`, `FailureTime`, `InnerException`. |
| `ArgumentOutOfRangeException`, `ArgumentNullException` | `System` | Invalid option values, at registration ([rules](../api-reference/configuration.md)); invalid operator arguments. |
| `ArgumentException` | `System` | `PublishAsync(object)` with an object that is not an `INotification`, or `CreateStream(object)` with an object that is not an `IStreamRequest<T>`. |

Exceptions thrown by your handlers, behaviors and interceptors reach the caller as thrown. They are not wrapped in
`TargetInvocationException` or `AggregateException` (the `SequentialContinueOnException` notification publisher is
the one place that deliberately throws an `AggregateException`).

## HandlerNotFoundException

- The handler's assembly was not passed to `AddFSMediator`. Called without arguments, it scans only the assembly that
  calls it.
- The handler class is abstract or an open generic type (`class Handler<T> : IRequestHandler<…>`); the scan skips
  both. Register closed types yourself.
- The request and handler type arguments do not match: the handler for `GetUser : IRequest<User>` must implement
  `IRequestHandler<GetUser, User>` exactly.
- For a void request (`IRequest`), implement `IRequestHandler<TRequest>` (or `IRequestHandler<TRequest, Unit>`).

## "Cannot resolve scoped service … from root provider"

`IMediator` and handlers are scoped. Resolve `IMediator` inside a scope: a web request, or
`using var scope = provider.CreateScope()` in a console application or background service.

## "Unable to resolve service for type ILogger…"

The built-in behaviors need logging. Add `services.AddLogging()`.

## My validator / exception handler / processor never runs

The assembly scan registers them, but each needs its behavior in the pipeline: `AddValidationBehavior()`,
`AddExceptionHandlingBehavior()`, `AddRequestPreProcessorBehavior()`, `AddRequestPostProcessorBehavior()`, and the
`AddStreaming…` variants for streams.

An exception handler must match the request type, the response type and the exception type (or a base type of it),
and must call `context.SetResponse(...)` to count as handling the exception.

## A behavior runs twice

Each `AddXxxBehavior` call adds an instance to the pipeline. Look for a behavior registered twice, or registered
individually and again through `AddStreamingResiliencePackage` / `AddStreamingPlatinumPackage`. The same applies to
an interceptor that is both found by the scan and registered explicitly.

## Retry does not retry

- The exception does not match `ShouldRetryPredicate`. The default retries network exceptions, cancellations and
  anything with "Timeout" or "Connection" in its type name; `RetryPreset.HttpApi` and `RetryPreset.Database` use
  narrower rules ([table](../configuration/presets.md#retrypreset)).
- `MaxTotalRetryTime` was already used up by the first attempt.
- An exception handling behavior registered *inside* retry turned the failure into a response.
- For streams: retry is registered outside the streaming circuit breaker and sees its
  `StreamingOperationException` wrapper
  ([details](../resilience/retry-patterns.md#combining-with-the-streaming-circuit-breaker)). Both streaming packages
  register them in that order.

## The consumer received items twice

Streaming retry with the default `RestartFromBeginning` strategy re-delivers the items sent before the failure. See
[the duplicate caveat](../resilience/retry-patterns.md#the-duplicate-caveat).

## A timeout fires but the handler keeps running

Timeouts cancel a token. A handler that does not pass its `CancellationToken` on keeps running, and the call returns
only when it finishes.

## A circuit stays open, or opens "for no reason"

- Circuits are per request type and process-wide; unrelated callers of the same request type share one.
- By default every exception counts as a failure, including validation errors and caller cancellations. Narrow
  `ShouldCountAsFailure`, or move validation outside the circuit breaker.
- A circuit leaves the open state only when a call arrives after `DurationOfBreak`; without traffic it stays as it
  is (the health reporter reports such a circuit as half-open).
- In tests, circuit state survives between tests; use a distinct request type per scenario.

## A stream delivers fewer items than the source produced

A backpressure behavior with the `Drop` or `Sample` strategy (directly, or through a preset such as
`HighThroughput`, `RealTime`, `MemoryConstrained` or `Analytics`) discards items under pressure; `Buffer` drops an
item when the buffer stays full for a second. Check the final backpressure statistics in the log.

## Options seem to be ignored

- Request and streaming behaviors have separate options. Configuring `AddTimeoutBehavior` does not affect
  `AddStreamingTimeoutBehavior`.
- When a behavior is registered more than once, every instance uses the options of the last registration.
- A circuit keeps the options it was created with for the lifetime of the process.
- A few options are not read by the current implementation; they are marked in the
  [options reference](../api-reference/configuration.md).

## Seeing what happens

- Set the log level of the `FS.Mediator` category to `Debug` ([Logging](logging.md)).
- Watch metrics live: `dotnet-counters monitor --counters FS.Mediator -p <pid>` ([Tracing and metrics](metrics.md)).
- Inspect circuits: `IMediatorHealthReporter.GetReport()` ([Health reporting](health-checks.md)).

Still stuck? [Open an issue](https://github.com/furkansarikaya/FS.Mediator/issues) with the registration code, the
request and handler types and the exception.

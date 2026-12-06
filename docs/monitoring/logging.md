# Logging

FS.Mediator logs through `Microsoft.Extensions.Logging` (`ILogger<T>`). It has no logging configuration of its own:
providers, sinks, formats and minimum levels are whatever your host configures. Every built-in behavior takes an
`ILogger<TBehavior>`, so the container must have logging registered (`services.AddLogging()`; ASP.NET Core and the
generic host do this).

The mediator core (dispatch, interceptors, publishing) does not log. Log entries come from the behaviors you register.

## Logging behavior

```csharp
services.AddLoggingBehavior();
```

| Event | Level | Message template |
|---|---|---|
| Before the inner pipeline | Information | `Handling request {RequestName}` |
| Success | Information | `Request {RequestName} handled successfully in {ElapsedMilliseconds}ms` |
| Failure | Error (with the exception) | `Request {RequestName} failed after {ElapsedMilliseconds}ms` |

`{RequestName}` is the request's type name. Request and response **contents are never logged**, so no payload data
ends up in your logs through this behavior. The exception is rethrown after it is logged.

The behavior has no options. Register it early (outermost) to log the final outcome and total duration once;
registered inside retry it logs every attempt.

## Performance behavior

```csharp
services.AddPerformanceBehavior(warningThresholdMs: 500);   // 500 is the default
```

Logs a warning, `Long running request detected: {RequestName} took {ElapsedMilliseconds}ms`, when a request that
completed successfully took longer than the threshold. Failed requests are not measured. The threshold must be zero
or greater.

## Streaming

`AddStreamingLoggingBehavior` and `AddStreamingPerformanceBehavior` are described in
[Streaming behaviors](../streaming/behaviors.md#logging).

## What the other behaviors log

Category names are the behavior types (for example
`FS.Mediator.Features.Retry.Behaviors.RetryBehavior`), so levels can be tuned per behavior.

| Behavior | Information | Warning | Error | Debug |
|---|---|---|---|---|
| Retry | a retry starts; success after retries | an attempt failed and will be retried; attempts or time budget exhausted | — | first attempt; non-retryable exception |
| Circuit breaker | half-open trial, trial succeeded | call rejected; state changed | — | — |
| Timeout | — | request timed out | — | timeout in effect |
| Validation | — | validation failed; each `Warning` failure | — | validator count; each `Info` failure |
| Exception handling | — | exception handled with a recovery response | unhandled exception | — |
| Pre/post processors | — | — | a post-processor threw | each processor run |
| Resource management | cleanup applied and result | resource pressure detected | custom cleanup action failed | per-request monitoring details |
| Backpressure | start, relief, final statistics | backpressure triggered | custom handler failed | drops, skips, delays |
| Stream health checks | start, completion, final report | stall detected, high memory | stream failure | detailed memory statistics |

Streaming retry logs the final failure at error level; the other streaming variants follow their request
counterparts.

## Tuning levels

Standard `Microsoft.Extensions.Logging` configuration applies. For example, in `appsettings.json`:

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "FS.Mediator": "Warning",
      "FS.Mediator.Features.Retry": "Information"
    }
  }
}
```

## Correlating with traces

FS.Mediator creates one span per `SendAsync`, `CreateStream` and `PublishAsync` when a tracing listener is attached
([Tracing and metrics](metrics.md)). Log entries written inside that span carry its trace and span ids if your
logging setup records `Activity.Current` (the OpenTelemetry logging provider does; so does
`LoggerFactoryOptions.ActivityTrackingOptions` for providers that write scopes).

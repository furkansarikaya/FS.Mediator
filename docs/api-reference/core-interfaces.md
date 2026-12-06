# Core interfaces

All namespaces start with `FS.Mediator.Features.`. Signatures are shown as declared.

## IMediator

`RequestHandling.Core`

```csharp
public interface IMediator
{
    Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default);
    Task SendAsync(IRequest<Unit> request, CancellationToken cancellationToken = default);
    Task SendAsync<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest;

    IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default);
    IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default);

    Task PublishAsync<TNotification>(TNotification notification, CancellationToken cancellationToken = default) where TNotification : INotification;
    Task PublishAsync(object notification, CancellationToken cancellationToken = default);
}
```

Registered as a scoped service by `AddFSMediator`.

## Requests

`RequestHandling.Core`

```csharp
public interface IBaseRequest { }
public interface IRequest<out TResponse> : IBaseRequest { }
public interface IRequest : IRequest<Unit> { }

public interface IRequestHandler<in TRequest, TResponse> where TRequest : IRequest<TResponse>
{
    Task<TResponse> HandleAsync(TRequest request, CancellationToken cancellationToken = default);
}

public interface IRequestHandler<in TRequest> where TRequest : IRequest
{
    Task HandleAsync(TRequest request, CancellationToken cancellationToken = default);
}

public readonly struct Unit : IEquatable<Unit>
{
    public static readonly Unit Value;
}
```

## Notifications

`NotificationHandling.Core`

```csharp
public interface INotification { }

public interface INotificationHandler<in TNotification> where TNotification : INotification
{
    Task HandleAsync(TNotification notification, CancellationToken cancellationToken = default);
}

public interface INotificationPublisher
{
    Task PublishAsync<TNotification>(
        IReadOnlyList<INotificationHandler<TNotification>> handlers,
        TNotification notification,
        CancellationToken cancellationToken)
        where TNotification : INotification;
}
```

Built-in publishers (`NotificationHandling.Publishers`): `ParallelNotificationPublisher`,
`SequentialNotificationPublisher`, `SequentialContinueOnExceptionNotificationPublisher`.
See [Notifications](../configuration/notifications.md).

## Streams

`StreamHandling.Core`

```csharp
public interface IStreamRequest<out TResponse> { }

public interface IStreamRequestHandler<in TRequest, out TResponse> where TRequest : IStreamRequest<TResponse>
{
    IAsyncEnumerable<TResponse> HandleAsync(TRequest request, CancellationToken cancellationToken = default);
}
```

## Pipeline behaviors

```csharp
// RequestHandling.Core
public delegate Task<TResponse> RequestHandlerDelegate<TResponse>(CancellationToken cancellationToken = default);

public interface IPipelineBehavior<in TRequest, TResponse> where TRequest : notnull
{
    Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default);
}

// StreamHandling.Core
public delegate IAsyncEnumerable<TResponse> StreamRequestHandlerDelegate<TResponse>(CancellationToken cancellationToken = default);

public interface IStreamPipelineBehavior<in TRequest, TResponse> where TRequest : IStreamRequest<TResponse>
{
    IAsyncEnumerable<TResponse> HandleAsync(TRequest request, StreamRequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default);
}
```

See [Custom behaviors](../configuration/custom-behaviors.md).

## Interceptors

`RequestHandling.Interceptors`

```csharp
public interface IRequestInterceptor<TRequest, TResponse> where TRequest : IRequest<TResponse>
{
    Task<TRequest> InterceptRequestAsync(TRequest request, CancellationToken cancellationToken = default);
}

public interface IResponseInterceptor<in TRequest, TResponse> where TRequest : IRequest<TResponse>
{
    Task<TResponse> InterceptResponseAsync(TRequest request, TResponse response, CancellationToken cancellationToken = default);
}

public interface IGlobalRequestInterceptor
{
    Task<object> InterceptRequestAsync(object request, CancellationToken cancellationToken = default);
    bool ShouldIntercept(Type requestType) => true;
}

public interface IGlobalResponseInterceptor
{
    Task<object?> InterceptResponseAsync(object request, object? response, CancellationToken cancellationToken = default);
    bool ShouldIntercept(Type requestType, Type responseType) => true;
}
```

See [Interceptors](../configuration/interceptors.md).

## Validation

```csharp
// Validation.Core
public interface IValidator<in TRequest>
{
    Task<IEnumerable<ValidationFailure>> ValidateAsync(TRequest request, CancellationToken cancellationToken = default);
}
```

`ValidationFailure` (`Validation.Models`), `ValidationSeverity` (`Validation.Models.Enums`), `ValidationException`
(`Validation.Exceptions`). See [Validation](../configuration/validation.md).

## Exception handling

```csharp
// ExceptionHandling.Core
public interface IExceptionHandler<TRequest, TResponse, in TException> where TException : Exception
{
    Task HandleAsync(ExceptionHandlingContext<TRequest, TResponse> context, TException exception, CancellationToken cancellationToken = default);
}

// ExceptionHandling.Models
public class ExceptionHandlingContext<TRequest, TResponse>
{
    public TRequest Request { get; }
    public Exception Exception { get; }
    public TResponse? Response { get; }
    public bool IsHandled { get; }
    public void SetResponse(TResponse response);
}
```

See [Exception handling](../configuration/exception-handling.md).

## Processors

`Processing.Core`

```csharp
public interface IRequestPreProcessor<in TRequest>
{
    Task ProcessAsync(TRequest request, CancellationToken cancellationToken = default);
}

public interface IRequestPostProcessor<in TRequest, in TResponse>
{
    Task ProcessAsync(TRequest request, TResponse response, CancellationToken cancellationToken = default);
}
```

See [Processors](../configuration/processors.md).

## Health

```csharp
// HealthReporting.Core
public interface IMediatorHealthReporter
{
    MediatorHealthReport GetReport();
}

// HealthChecking.Services
public interface IStreamHealthReporter
{
    Task ReportHealthAsync(StreamHealthMetrics metrics, CancellationToken cancellationToken = default);
    Task ReportCriticalIssueAsync(StreamHealthMetrics metrics, HealthWarning warning, CancellationToken cancellationToken = default);
}
```

`MediatorHealthReport { Status, Circuits }`, `CircuitBreakerHealth { RequestType, Kind, State, FailureCount,
TotalCount, LastStateChange, OpenUntil }`, `MediatorHealthStatus { Healthy, Degraded, Unhealthy }` and
`CircuitBreakerKind { Request, Stream }` live in `HealthReporting.Models`. See
[Health reporting](../monitoring/health-checks.md) and [Stream health checks](../monitoring/stream-health.md).

## Testing seams

```csharp
// ResourceManagement.Core
public interface IGarbageCollector
{
    int MaxGeneration { get; }
    long GetTotalMemory(bool forceFullCollection);
    int CollectionCount(int generation);
    void Collect();
    void Collect(int generation, GCCollectionMode mode = GCCollectionMode.Default, bool blocking = true);
    void WaitForPendingFinalizers();
}
```

`SystemGarbageCollector.Instance` is the default implementation. Time comes from `System.TimeProvider`. See
[Testing](../testing.md).

## Telemetry names

```csharp
// Telemetry
public static class MediatorTelemetry
{
    public const string ActivitySourceName = "FS.Mediator";
    public const string MeterName = "FS.Mediator";
}
```

See [Tracing and metrics](../monitoring/metrics.md).

## Stream operators

`StreamProcessing.Operators`: `BatchByCountOrTime`, `SelectParallel`, `RateLimit`. See
[Stream operators](../streaming/operators.md).

## Other public types

- **Behavior classes.** Every built-in behavior is a public class (`RetryBehavior<,>`, `TimeoutBehavior<,>`,
  `StreamingRetryBehavior<,>`, …) in its feature's `Behaviors` or `Behaviors.Streaming` namespace. They are normally
  registered through the `AddXxx` methods, but can be constructed directly, for example in a unit test.
- **`Mediator`** (`RequestHandling.Implementation`) with the delegates `ServiceFactory` and
  `ServiceFactoryCollection`: the `IMediator` implementation. `AddFSMediator` wires it to the container.
- **`CircuitBreakerState`** and **`StreamingCircuitBreakerState`**: the state machines behind the circuit breakers.
  Public, but an implementation detail; read circuit state through `IMediatorHealthReporter`.
- **`StreamProcessingMetrics`**, **`StreamingOperationMetrics`** (`StreamHandling.Models`): data holders used by the
  streaming logging and circuit breaker behaviors.
- `StreamingOperationException.SuccessfulItemCount`: items the throwing behavior passed to the consumer before the
  failure. Equal to `StreamPosition` for the circuit breaker and logging behaviors; for streaming retry it counts the
  items delivered over all attempts, while `StreamPosition` is the position reached by the last attempt.

## Exceptions

| Exception | Namespace | Members |
|---|---|---|
| `HandlerNotFoundException` | `RequestHandling.Exceptions` | `HandlerType` |
| `ValidationException` | `Validation.Exceptions` | `Failures`, `FailuresByProperty` |
| `MediatorTimeoutException : TimeoutException` | `Timeout.Exceptions` | `RequestType`, `ConfiguredTimeout` |
| `CircuitBreakerOpenException` | `CircuitBreaker.Exceptions` | `RequestType` |
| `StreamingOperationException` | `StreamHandling.Exceptions` | `StreamPosition`, `FailureTime`, `SuccessfulItemCount` |

When each is thrown: [Troubleshooting](../monitoring/troubleshooting.md#exceptions-thrown-by-fsmediator).

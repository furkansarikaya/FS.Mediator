# Exception handling

The exception handling behavior catches whatever the inner pipeline throws and offers it to an
`IExceptionHandler<TRequest, TResponse, TException>`. The handler can supply a recovery response; otherwise the
exception continues to the caller.

## Write a handler

```csharp
using FS.Mediator.Features.ExceptionHandling.Core;
using FS.Mediator.Features.ExceptionHandling.Models;

public class UserNotFoundHandler : IExceptionHandler<GetUser, User, UserNotFoundException>
{
    public Task HandleAsync(ExceptionHandlingContext<GetUser, User> context, UserNotFoundException exception,
        CancellationToken cancellationToken = default)
    {
        context.SetResponse(new User(exception.Id, "(unknown)", ""));   // SendAsync returns this instead of throwing
        return Task.CompletedTask;
    }
}
```

`ExceptionHandlingContext<TRequest, TResponse>` exposes `Request`, `Exception`, `Response`, `IsHandled` and
`SetResponse(response)`. Calling `SetResponse` is what marks the exception as handled. A handler that returns without
calling it (for example one that only records the failure) leaves the exception unhandled, and it is rethrown.

## Register

```csharp
services
    .AddFSMediator(typeof(Program).Assembly)   // finds every IExceptionHandler<,,> in the assembly (scoped)
    .AddExceptionHandlingBehavior(o =>
    {
        o.RethrowUnhandledExceptions = true;   // default
        o.LogHandledExceptions = true;         // default
        o.LogUnhandledExceptions = true;       // default
    });
```

| Option | Default | Effect |
|---|---|---|
| `RethrowUnhandledExceptions` | `true` | When `false`, an unhandled exception is swallowed and `SendAsync` returns `default(TResponse)` (`null` for reference types). Leave it `true` unless every caller copes with that. |
| `LogHandledExceptions` | `true` | Logs a warning when a handler supplied a response |
| `LogUnhandledExceptions` | `true` | Logs an error when no handler supplied a response |

## How a handler is chosen

The behavior walks the exception's type hierarchy from the thrown type up to `Exception` and asks the container for
`IExceptionHandler<TRequest, TResponse, T>` at each level. The **first** level that has a handler wins and only that
one handler is invoked; the walk does not continue to base types, even if the handler did not call `SetResponse`.

- A handler for `IOException` handles a thrown `FileNotFoundException` unless a `FileNotFoundException` handler
  exists.
- A handler for `Exception` is a catch-all for that request type.
- Handlers are matched on the exact `TRequest` and `TResponse`. There is no handler "for all requests"; for that,
  write a [custom behavior](custom-behaviors.md).
- If several handlers are registered for the same request, response and exception type, the one registered last is
  used.

Exceptions thrown by handlers, behaviors and interceptors reach the exception handlers as thrown; they are not
wrapped in `TargetInvocationException`.

## Where to place it

Register it first (outermost) to handle everything the pipeline can throw, including `ValidationException`,
`MediatorTimeoutException` and `CircuitBreakerOpenException`. Registered inside retry, a recovery response makes the
attempt look successful and nothing is retried.

## Streaming

```csharp
services.AddStreamingExceptionHandlingBehavior(o => o.RethrowUnhandledExceptions = true);
```

`StreamingExceptionHandlingOptions` derives from `ExceptionHandlingOptions` and has the same three options; request
and streaming variants are configured independently.

A stream cannot be replaced by a single recovery value, so the streaming variant works differently:

- Items produced before the failure are delivered to the consumer first.
- The handler interface is `IExceptionHandler<TRequest, object, TException>`: the response type argument is
  `object`, whatever the stream's item type.
- If the handler calls `SetResponse`, the exception is considered handled and **the stream ends normally** after the
  delivered items. The value passed to `SetResponse` is ignored.
- If no handler handles it, the exception is rethrown after the delivered items, unless
  `RethrowUnhandledExceptions` is `false`, in which case the stream also ends normally.

```csharp
public class ExportFailedHandler : IExceptionHandler<ExportUsers, object, IOException>
{
    public Task HandleAsync(ExceptionHandlingContext<ExportUsers, object> context, IOException exception,
        CancellationToken cancellationToken = default)
    {
        context.SetResponse(Unit.Value);   // handled: the stream ends without throwing
        return Task.CompletedTask;
    }
}
```

A consumer cannot tell a handled failure from a complete stream. Use this only where a partial result is acceptable.

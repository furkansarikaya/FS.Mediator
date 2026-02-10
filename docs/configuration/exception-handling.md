# Exception Handling Guide

## Overview

```mermaid
flowchart TD
    A[Request] --> B[Handler]
    B -->|Exception| C[ExceptionHandlingBehavior]
    C --> D{Matching Handler?}
    D -->|Yes| E[IExceptionHandler]
    D -->|No| F{RethrowUnhandled?}
    E --> G[SetResponse / Rethrow]
    F -->|Yes| H[Rethrow Original]
    F -->|No| I[Default Response]
```

FS.Mediator provides structured exception handling through `IExceptionHandler<TRequest, TResponse, TException>`. Instead of scattering try/catch blocks across your handlers, you define centralized exception handlers that the pipeline invokes automatically when a matching exception type is thrown.

## The IExceptionHandler Interface

```csharp
public interface IExceptionHandler<in TRequest, TResponse, in TException>
    where TRequest : notnull
    where TException : Exception
{
    Task HandleAsync(
        TRequest request,
        TException exception,
        ExceptionHandlingContext<TResponse> context,
        CancellationToken ct);
}
```

**Key Features**:
- Strongly typed to a specific request, response, and exception type
- Receives the original request for contextual handling
- Uses `ExceptionHandlingContext<TResponse>` to control the outcome

## ExceptionHandlingContext and SetResponse()

The `ExceptionHandlingContext<TResponse>` object is how you tell the pipeline what to do after catching an exception:

```csharp
public class ExceptionHandlingContext<TResponse>
{
    public bool IsHandled { get; }
    public TResponse? Response { get; }

    public void SetResponse(TResponse response);
    public void SetHandled();
}
```

| Method | Behavior |
|--------|----------|
| `SetResponse(response)` | Marks the exception as handled and returns the given response to the caller |
| `SetHandled()` | Marks the exception as handled with a `default(TResponse)` response |
| *(neither called)* | The exception is treated as unhandled and follows `RethrowUnhandled` rules |

### Example: Returning a Fallback Response

```csharp
public class NotFoundExceptionHandler
    : IExceptionHandler<GetUserQuery, UserDto, UserNotFoundException>
{
    private readonly ILogger<NotFoundExceptionHandler> _logger;

    public NotFoundExceptionHandler(ILogger<NotFoundExceptionHandler> logger)
    {
        _logger = logger;
    }

    public Task HandleAsync(
        GetUserQuery request,
        UserNotFoundException exception,
        ExceptionHandlingContext<UserDto> context,
        CancellationToken ct)
    {
        _logger.LogWarning("User {UserId} not found, returning empty result", request.UserId);

        context.SetResponse(UserDto.Empty);
        return Task.CompletedTask;
    }
}
```

### Example: Wrapping Into a Result Object

```csharp
public class GenericErrorHandler<TRequest>
    : IExceptionHandler<TRequest, OperationResult, Exception>
    where TRequest : notnull
{
    public Task HandleAsync(
        TRequest request,
        Exception exception,
        ExceptionHandlingContext<OperationResult> context,
        CancellationToken ct)
    {
        context.SetResponse(OperationResult.Failure(exception.Message));
        return Task.CompletedTask;
    }
}
```

## ExceptionHandlingOptions

Configure global exception handling behavior when adding the behavior to the pipeline:

```csharp
builder.Services
    .AddFSMediator()
    .AddExceptionHandlingBehavior(options =>
    {
        options.RethrowUnhandled = true;
        options.LogHandled = true;
        options.LogLevel = LogLevel.Warning;
        options.IncludeRequestInLog = false;
    });
```

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| `RethrowUnhandled` | `bool` | `true` | When `true`, exceptions without a matching handler are rethrown. When `false`, a `default(TResponse)` is returned. |
| `LogHandled` | `bool` | `true` | Logs handled exceptions at the configured level |
| `LogLevel` | `LogLevel` | `Warning` | The log level used when `LogHandled` is enabled |
| `IncludeRequestInLog` | `bool` | `false` | Includes the serialized request object in log messages (useful for debugging, disable in production for PII concerns) |

## Registration and Type Hierarchy Resolution

### Auto-Scan Registration

```csharp
builder.Services.AddFSMediator(typeof(Program).Assembly);
builder.Services
    .AddFSMediator()
    .AddExceptionHandlingBehavior();
```

All classes implementing `IExceptionHandler<,,>` in the scanned assemblies are registered automatically.

### Manual Registration

```csharp
builder.Services.AddScoped<
    IExceptionHandler<GetUserQuery, UserDto, UserNotFoundException>,
    NotFoundExceptionHandler>();
```

### Type Hierarchy Resolution

When an exception is thrown, the pipeline resolves handlers by walking up the exception type hierarchy. The most specific handler wins:

```mermaid
flowchart TD
    A[SqlTimeoutException thrown] --> B{Handler for SqlTimeoutException?}
    B -->|Yes| C[Use it]
    B -->|No| D{Handler for SqlException?}
    D -->|Yes| E[Use it]
    D -->|No| F{Handler for Exception?}
    F -->|Yes| G[Use it]
    F -->|No| H[Unhandled path]
```

```csharp
// Most specific - handles only SqlTimeoutException
public class SqlTimeoutHandler
    : IExceptionHandler<SaveOrderCommand, OrderResult, SqlTimeoutException> { ... }

// Less specific - handles any SqlException not caught above
public class SqlErrorHandler
    : IExceptionHandler<SaveOrderCommand, OrderResult, SqlException> { ... }

// Least specific - catches anything remaining
public class FallbackHandler
    : IExceptionHandler<SaveOrderCommand, OrderResult, Exception> { ... }
```

## Streaming Exception Handling

For streaming requests, exception handling wraps the entire stream enumeration. Exceptions thrown while yielding items are caught and routed through the same handler resolution:

```mermaid
flowchart LR
    A[Stream Item] --> B{Exception?}
    B -->|No| C[Yield Item]
    B -->|Yes| D[ExceptionHandler]
    D -->|Handled| E[Stream Ends Gracefully]
    D -->|Unhandled| F[Stream Faults]
```

```csharp
public class StreamTimeoutHandler
    : IExceptionHandler<SearchProductsQuery, IAsyncEnumerable<ProductDto>, TimeoutException>
{
    public Task HandleAsync(
        SearchProductsQuery request,
        TimeoutException exception,
        ExceptionHandlingContext<IAsyncEnumerable<ProductDto>> context,
        CancellationToken ct)
    {
        // Return an empty stream instead of faulting
        context.SetResponse(AsyncEnumerable.Empty<ProductDto>());
        return Task.CompletedTask;
    }
}
```

## Best Practices

1. **Prefer specific exception types** over catching `Exception` -- keep fallback handlers minimal
2. **Use SetResponse()** when you can provide a meaningful fallback to the caller
3. **Enable LogHandled** in production so handled exceptions remain visible in observability tools
4. **Disable IncludeRequestInLog** in production to avoid leaking PII into logs
5. **Combine with validation** -- validation failures should be caught by validation, not exception handlers

## Related Documentation
- [Core Interfaces](../api-reference/core-interfaces.md)
- [Validation Guide](validation.md)
- [Behavior Configuration](behaviors.md)
- [Streaming Guide](../streaming/overview.md)

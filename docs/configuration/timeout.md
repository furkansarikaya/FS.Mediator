# Timeout Configuration Guide

## Overview

```mermaid
flowchart TD
    A[Request] --> B[TimeoutBehavior]
    B --> C{Linked CTS}
    C -->|Completes in time| D[Handler]
    C -->|Exceeds timeout| E[MediatorTimeoutException]
    D --> F[Response]
```

The timeout behavior wraps each request with a linked `CancellationTokenSource` that automatically cancels after the configured duration. This ensures that no single request can block your pipeline indefinitely, protecting both server resources and caller experience.

## How It Works

When the timeout behavior is active:

1. A new `CancellationTokenSource` is created and linked to the caller's original `CancellationToken`
2. The linked token is set to cancel after the configured timeout duration
3. The linked token is passed down to the handler and all inner behaviors
4. If the handler completes before the deadline, the response is returned normally
5. If the deadline is reached first, the linked token fires cancellation and a `MediatorTimeoutException` is thrown

Because the token is *linked*, cancellation from either the original token or the timeout will propagate correctly.

## Enabling the Timeout Behavior

```csharp
builder.Services
    .AddFSMediator()
    .AddTimeoutBehavior();  // Uses default options
```

## TimeoutOptions

```csharp
builder.Services
    .AddFSMediator()
    .AddTimeoutBehavior(options =>
    {
        options.DefaultTimeout = TimeSpan.FromSeconds(30);
    });
```

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| `DefaultTimeout` | `TimeSpan` | 30 seconds | The timeout applied to all requests unless overridden by a preset or per-request attribute |

### Per-Request Timeout Attribute

You can override the default on individual requests:

```csharp
[Timeout(seconds: 120)]
public record GenerateReportQuery(int ReportId) : IRequest<ReportResult>;
```

## TimeoutPreset Enum

For common scenarios, FS.Mediator provides a set of named presets:

```csharp
builder.Services
    .AddFSMediator()
    .AddTimeoutBehavior(TimeoutPreset.Standard);
```

| Preset | Duration | Use Case |
|--------|----------|----------|
| `QuickResponse` | 5 seconds | Fast lookups, cache hits, health checks |
| `ExternalApi` | 15 seconds | Outbound HTTP calls, third-party integrations |
| `Standard` | 30 seconds | General-purpose requests (default) |
| `LongRunning` | 2 minutes | Report generation, complex aggregations |
| `Batch` | 10 minutes | Bulk imports, batch processing jobs |

### Preset Examples

```csharp
// Quick API endpoints
builder.Services
    .AddFSMediator()
    .AddTimeoutBehavior(TimeoutPreset.QuickResponse);
```

```csharp
// Background worker processing large batches
builder.Services
    .AddFSMediator()
    .AddTimeoutBehavior(TimeoutPreset.Batch);
```

```csharp
// Microservice calling external APIs
builder.Services
    .AddFSMediator()
    .AddTimeoutBehavior(TimeoutPreset.ExternalApi);
```

## MediatorTimeoutException

When a timeout occurs, a `MediatorTimeoutException` is thrown. It contains contextual information about what timed out:

```csharp
public class MediatorTimeoutException : OperationCanceledException
{
    public Type RequestType { get; }
    public TimeSpan ConfiguredTimeout { get; }
    public TimeSpan ElapsedTime { get; }
}
```

### Handling the Exception

```csharp
try
{
    var result = await mediator.SendAsync(new GenerateReportQuery(42), ct);
    return Ok(result);
}
catch (MediatorTimeoutException ex)
{
    _logger.LogWarning(
        "Request {RequestType} timed out after {Elapsed} (limit: {Timeout})",
        ex.RequestType.Name, ex.ElapsedTime, ex.ConfiguredTimeout);

    return StatusCode(504, "The operation timed out. Please try again later.");
}
```

### Combining with Exception Handling Behavior

You can also handle timeouts through the exception handling pipeline:

```csharp
public class TimeoutExceptionHandler<TRequest>
    : IExceptionHandler<TRequest, OperationResult, MediatorTimeoutException>
    where TRequest : notnull
{
    public Task HandleAsync(
        TRequest request,
        MediatorTimeoutException exception,
        ExceptionHandlingContext<OperationResult> context,
        CancellationToken ct)
    {
        context.SetResponse(OperationResult.Timeout(
            $"Operation timed out after {exception.ConfiguredTimeout.TotalSeconds}s"));

        return Task.CompletedTask;
    }
}
```

## Streaming Timeout Behavior

For streaming requests, the timeout applies to the **entire stream lifetime**, not to individual items. The linked `CancellationToken` is active from the moment the stream opens until the last item is yielded or the stream is disposed:

```mermaid
flowchart LR
    A[Stream Opens] --> B[Item 1]
    B --> C[Item 2]
    C --> D[...]
    D --> E[Item N]
    E --> F[Stream Closes]
    A -.->|Timeout spans entire stream| F
```

```csharp
// A streaming request with a generous timeout for large result sets
builder.Services
    .AddFSMediator()
    .AddTimeoutBehavior(TimeoutPreset.LongRunning);

// In your handler, check the token between items
public async IAsyncEnumerable<ProductDto> HandleAsync(
    SearchProductsQuery query,
    [EnumeratorCancellation] CancellationToken ct)
{
    await foreach (var product in _repository.SearchAsync(query.Term, ct))
    {
        ct.ThrowIfCancellationRequested();
        yield return new ProductDto(product);
    }
}
```

If the timeout fires mid-stream, the consumer receives an `OperationCanceledException` on the next `MoveNextAsync` call.

## Recommended Pipeline Order

Place the timeout behavior **outside** retry and circuit breaker behaviors so that the overall timeout caps the total time including retries:

```csharp
builder.Services
    .AddFSMediator()
    .AddLoggingBehavior()
    .AddTimeoutBehavior(TimeoutPreset.Standard)   // Caps total time
    .AddRetryBehavior(RetryPreset.Database)        // Retries within the timeout window
    .AddCircuitBreakerBehavior(CircuitBreakerPreset.Balanced);
```

## Related Documentation
- [Configuration Presets](presets.md)
- [Exception Handling](exception-handling.md)
- [Behavior Configuration](behaviors.md)
- [Streaming Guide](../streaming/overview.md)

# Custom behaviors

## Request behavior

Implement `IPipelineBehavior<TRequest, TResponse>` and call `next` to continue the pipeline.

```csharp
using FS.Mediator.Features.RequestHandling.Core;

public class AuditBehavior<TRequest, TResponse>(ILogger<AuditBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken = default)
    {
        logger.LogInformation("-> {Request}", typeof(TRequest).Name);
        var response = await next(cancellationToken);
        logger.LogInformation("<- {Request}", typeof(TRequest).Name);
        return response;
    }
}
```

Register the open generic type; it becomes part of the pipeline at the position of this call:

```csharp
services.AddPipelineBehavior(typeof(AuditBehavior<,>));
```

`AddPipelineBehavior` registers the behavior as transient. Its constructor parameters are resolved from the container.

### Rules

- **Pass a token to `next`.** `RequestHandlerDelegate<TResponse>` takes a `CancellationToken`; the token you pass is
  the one the rest of the pipeline and the handler receive. Pass the one you were given unless you intend to replace
  it (as the timeout behavior does).
- Not calling `next` short-circuits the pipeline: return a response yourself (a cached value, for example).
- Calling `next` more than once re-runs the inner pipeline (that is how retry works).
- Exceptions thrown by the handler arrive at your `await next(...)` as thrown; they are not wrapped.

### Limiting a behavior to some requests

A behavior registered as an open generic applies to every request type that satisfies its generic constraints. Use a
constraint to narrow it:

```csharp
public interface ITransactional;

public class TransactionBehavior<TRequest, TResponse>(IUnitOfWork unitOfWork)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : ITransactional
{
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken = default)
    {
        var response = await next(cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return response;
    }
}

services.AddPipelineBehavior(typeof(TransactionBehavior<,>));   // runs only for requests marked ITransactional
```

(`IUnitOfWork` stands for your own service.) To target a single request type, register a closed implementation
directly:

```csharp
services.AddTransient<IPipelineBehavior<GetUser, User>, GetUserCachingBehavior>();
```

## Streaming behavior

Implement `IStreamPipelineBehavior<TRequest, TResponse>`; `next` returns the inner stream.

```csharp
using FS.Mediator.Features.StreamHandling.Core;

public class CountingStreamBehavior<TRequest, TResponse>(ILogger<CountingStreamBehavior<TRequest, TResponse>> logger)
    : IStreamPipelineBehavior<TRequest, TResponse> where TRequest : IStreamRequest<TResponse>
{
    public async IAsyncEnumerable<TResponse> HandleAsync(TRequest request, StreamRequestHandlerDelegate<TResponse> next,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var count = 0;
        await foreach (var item in next(cancellationToken))
        {
            count++;
            yield return item;
        }
        logger.LogInformation("{Request} produced {Count} items", typeof(TRequest).Name, count);
    }
}

services.AddStreamingPipelineBehavior(typeof(CountingStreamBehavior<,>));
```

### Rules for streaming behaviors

- **Stay pull-driven.** The simple `await foreach … yield return` shape above reads the inner stream only when the
  consumer asks for the next item. If you need a background producer (C# does not allow `yield return` inside a
  `try` block that has a `catch`), hand items over through a bounded channel of capacity 1, not an unbounded one;
  otherwise a slow consumer makes your behavior buffer the whole stream in memory. All built-in behaviors work this
  way.
- **Stop when the consumer stops.** A consumer may `break` out of its loop. With the simple shape the compiler
  disposes the inner stream for you; with a background producer, cancel it and await it in a `finally` block.
- Code after the loop runs only when the stream was read to its end.

## Time and testing

Take an optional `TimeProvider` instead of calling `DateTime.UtcNow`, `Stopwatch` or `Task.Delay(TimeSpan)`
directly, as the built-in behaviors do; tests can then drive time with a fake clock. See [Testing](../testing.md).

```csharp
public class SlowRequestBehavior<TRequest, TResponse>(TimeProvider? timeProvider = null)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken = default)
    {
        var started = _time.GetTimestamp();
        var response = await next(cancellationToken);
        Console.WriteLine($"{typeof(TRequest).Name}: {_time.GetElapsedTime(started).TotalMilliseconds} ms");
        return response;
    }
}
```

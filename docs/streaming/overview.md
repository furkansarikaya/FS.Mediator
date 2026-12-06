# Streaming

A stream request returns an `IAsyncEnumerable<T>`: the handler yields items one at a time and the caller consumes
them with `await foreach`. Nothing is loaded into memory as a whole.

## Define and consume a stream

```csharp
using System.Runtime.CompilerServices;
using FS.Mediator.Features.StreamHandling.Core;

public record ExportUsers(string Country) : IStreamRequest<User>;

public class ExportUsersHandler(IUserRepository users) : IStreamRequestHandler<ExportUsers, User>
{
    public async IAsyncEnumerable<User> HandleAsync(ExportUsers request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var user in users.QueryByCountryAsync(request.Country, cancellationToken))
            yield return user;
    }
}
```

(`IUserRepository` stands for your own data access.)

```csharp
await foreach (var user in mediator.CreateStream(new ExportUsers("TR"), ct))
    Console.WriteLine(user.Name);
```

Stream handlers are found by the `AddFSMediator` assembly scan, like request handlers. A stream request has exactly
one handler; without one, enumeration throws `HandlerNotFoundException`.

## Things to know

- **Nothing runs until you enumerate.** `CreateStream` returns immediately; the handler, the behaviors and any
  failure (missing handler, validation, open circuit) happen on the first `MoveNextAsync`.
- **Mark the token `[EnumeratorCancellation]`** in the handler. That is how the token passed to `CreateStream`
  (or to `WithCancellation`) reaches your code.
- **Stopping early is fine.** `break` out of the `await foreach` and the stream is disposed: the handler's `finally`
  blocks run and every built-in behavior stops its work.
- **Each enumeration is a new run.** Enumerating the returned sequence twice runs the handler twice.

### Untyped requests

When the request type is only known at runtime, pass it as `object`. The stream goes through the same handler and
behaviors and yields boxed items:

```csharp
object request = new ExportUsers("TR");
await foreach (object? item in mediator.CreateStream(request, ct))
    Console.WriteLine(item);
```

The object must implement `IStreamRequest<T>` for some `T`; otherwise an `ArgumentException` is thrown.

## Pull-driven by design

A plain `IAsyncEnumerable` is pull-driven: the handler runs up to its next `yield return` only when the consumer asks
for the next item. FS.Mediator's streaming behaviors preserve that. Each built-in behavior passes items along one at
a time and reads the next one from its source only after the consumer took the previous one.

```mermaid
flowchart LR
    C[Consumer] -- "asks for next item" --> B[Behaviors]
    B -- "asks for next item" --> H[Handler]
    H -- one item --> B
    B -- one item --> C
```

What this means in practice:

- **A slow consumer slows the source down; it does not fill memory.** A consumer that takes 1 second per item reads
  the database at one row per second, whatever behaviors are registered.
- **Time limits measure the source, not the consumer.** The streaming timeout, the retry time budget, stall
  detection and the performance and logging figures all leave out the time an item spent waiting for the consumer.
  A slow consumer cannot make a healthy source time out or look slow.
- **The exception is the backpressure behavior**, whose purpose is to read ahead into a bounded buffer. See
  [Backpressure](../resilience/backpressure.md).

Custom behaviors should keep this property; see
[Custom behaviors](../configuration/custom-behaviors.md#rules-for-streaming-behaviors).

## Failures in the middle of a stream

A stream can fail after it already delivered items. Items delivered before the failure stay delivered; the exception
arrives on the `MoveNextAsync` after the last one. What happens next depends on the behaviors you registered:

| Behavior | Effect on a mid-stream failure |
|---|---|
| none | The handler's exception reaches the consumer |
| [Streaming retry](../resilience/retry-patterns.md#streaming-retry) | The handler is run again; the consumer may see items twice unless `ResumeFromLastPosition` is used |
| [Streaming exception handling](../configuration/exception-handling.md#streaming) | A handler may mark the failure as handled, ending the stream normally |
| [Streaming circuit breaker](../resilience/circuit-breaker.md#streaming-circuit-breaker) | Records the failure and reports it as `StreamingOperationException` |

## Next steps

- [Streaming behaviors](behaviors.md): logging, performance, validation, timeout, retry, circuit breaker, packages
- [Stream operators](operators.md): batching, bounded parallelism, rate limiting
- [Stream health checks](../monitoring/stream-health.md)

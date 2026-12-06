# Stream operators

Three extension methods for `IAsyncEnumerable<T>` in `FS.Mediator.Features.StreamProcessing.Operators`. They are not
tied to the mediator: they work on any async stream, including the result of `CreateStream`, and need no
registration.

```csharp
using FS.Mediator.Features.StreamProcessing.Operators;

var batches = mediator.CreateStream(new ExportUsers("TR"), ct)
    .RateLimit(maxItems: 100, window: TimeSpan.FromSeconds(1))            // at most 100 items per second
    .SelectParallel(async (user, token) => await EnrichAsync(user, token), // 8 calls at a time, order kept
        maxDegreeOfParallelism: 8)
    .BatchByCountOrTime(maxSize: 500, maxWait: TimeSpan.FromSeconds(2));  // arrays of up to 500, at most 2 s old

await foreach (User[] batch in batches.WithCancellation(ct))
    await bulkWriter.WriteAsync(batch, ct);
```

(`EnrichAsync` and `bulkWriter` stand for your own code.)

All three are lazy and pull-driven, pass the enumeration's cancellation token to their source, and dispose the source
when the consumer stops early.

## BatchByCountOrTime

```csharp
IAsyncEnumerable<T[]> BatchByCountOrTime<T>(this IAsyncEnumerable<T> source,
    int maxSize, TimeSpan maxWait, TimeProvider? timeProvider = null)
```

Groups items into arrays. A batch is emitted as soon as it holds `maxSize` items, or once `maxWait` has passed since
its **first** item arrived, whichever comes first. Unlike `Chunk`, a slow source cannot hold a partial batch back
indefinitely.

- Batches are never empty, keep source order, and contain every item exactly once.
- When the source completes, the remaining items are emitted as a final batch.
- When the source throws, the items buffered so far are emitted as a last batch and the exception is thrown on the
  next `MoveNextAsync`: the consumer sees exactly what the source produced before failing. If the failure is the
  consumer's own cancellation, the partial batch is dropped and `OperationCanceledException` propagates.
- `maxSize` must be at least 1; `maxWait` must be greater than zero and at most `uint.MaxValue - 1` milliseconds.
  Otherwise `ArgumentOutOfRangeException` is thrown immediately, not on enumeration.

Typical use: bulk inserts, batched calls to a model or an API.

## SelectParallel

```csharp
IAsyncEnumerable<TResult> SelectParallel<TSource, TResult>(this IAsyncEnumerable<TSource> source,
    Func<TSource, CancellationToken, ValueTask<TResult>> selector,
    int maxDegreeOfParallelism, bool preserveOrder = true)
```

Transforms each item with `selector`, running at most `maxDegreeOfParallelism` calls at the same time.

- **Order.** With `preserveOrder: true` (default) results come out in source order. With `false` they come out as
  they complete.
- **Bounded memory.** An item is read from the source only while fewer than `maxDegreeOfParallelism` items are being
  processed or waiting to be emitted. With `preserveOrder`, one slow item therefore holds back reading once the
  window is full. A consumer that stops pulling stops the source.
- **Threading.** Each selector call runs on the thread pool, so CPU-bound and synchronous selectors run in parallel
  too.
- **Failures are fail-fast.** The first failure, from a selector call or from the source, cancels the calls still
  running (through the token each call receives), waits for them, and is then rethrown. Results not yet emitted are
  discarded.
- **Stopping early.** When the consumer breaks, disposes or cancels, running calls are cancelled and awaited before
  disposal completes; no work outlives the enumeration. A selector that ignores its token delays this.
- `maxDegreeOfParallelism` must be at least 1.

```csharp
// order does not matter: emit ids as soon as each lookup finishes
var ids = source.SelectParallel((user, token) => LookupIdAsync(user, token), 4, preserveOrder: false);
```

## RateLimit

```csharp
IAsyncEnumerable<T> RateLimit<T>(this IAsyncEnumerable<T> source,
    int maxItems, TimeSpan window, TimeProvider? timeProvider = null)
```

Passes items through unchanged, delaying them so that at most `maxItems` items are emitted within **any** interval
of length `window`.

- The limit is strict (a sliding window log, not a token bucket): there is no doubling at window boundaries. Bursts
  of up to `maxItems` are still possible after a quiet period.
- For evenly spaced items use `maxItems: 1` with the desired spacing as the window.
- Items are never dropped; order is kept; source exceptions propagate unchanged.
- Memory: at most `maxItems` timestamps.
- `maxItems` must be at least 1; `window` must be greater than zero and at most `uint.MaxValue - 1` milliseconds.

Typical use: staying within the quota of a downstream API.

## Testing

`BatchByCountOrTime` and `RateLimit` take an optional `TimeProvider`; pass a fake one to test waits without waiting.
See [Testing](../testing.md).

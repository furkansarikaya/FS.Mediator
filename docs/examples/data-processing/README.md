# Example: Data processing

A console application that exports a stream of orders, enriches them in parallel and writes them in batches, while
the source fails once in the middle. It shows streaming retry with `ResumeFromLastPosition`, a streaming timeout
and the stream operators. The program compiles and runs as shown against FS.Mediator 11.x.

```bash
dotnet new console -n OrderExport
cd OrderExport
dotnet add package FS.Mediator
dotnet add package Microsoft.Extensions.Logging.Console
# replace Program.cs with the code below
dotnet run
```

## Program.cs

```csharp
using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.StreamProcessing.Operators;
using FS.Mediator.Features.Timeout.Models.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var services = new ServiceCollection();
services.AddLogging(logging => logging.AddSimpleConsole(o => o.SingleLine = true));

services
    .AddFSMediator(typeof(Program).Assembly)
    .AddStreamingLoggingBehavior(o => o.LogProgressEveryNItems = 500)   // outermost: one log line per stream
    .AddStreamingRetryBehavior(o =>
    {
        o.MaxRetryAttempts = 3;
        o.InitialDelay = TimeSpan.FromMilliseconds(100);
        o.RetryStrategy = RetryStrategy.ExponentialBackoff;
        o.ResumeStrategy = StreamingRetryStrategy.ResumeFromLastPosition; // the source is deterministic: no duplicates
    })
    .AddStreamingTimeoutBehavior(TimeoutPreset.LongRunning);            // innermost: 2 min of source time per attempt

await using var provider = services.BuildServiceProvider();
using var scope = provider.CreateScope();
var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

var written = 0;

var batches = mediator.CreateStream(new ExportOrders(Count: 2_000))
    .SelectParallel(async (order, ct) =>                                // enrich 8 orders at a time, order preserved
    {
        await Task.Delay(1, ct);                                        // stands for a lookup call
        return order with { Total = order.Total * 1.2m };
    }, maxDegreeOfParallelism: 8)
    .BatchByCountOrTime(maxSize: 250, maxWait: TimeSpan.FromSeconds(1)); // write in batches of up to 250

await foreach (var batch in batches)
{
    written += batch.Length;                                            // stands for a bulk insert
    Console.WriteLine($"wrote {batch.Length} orders ({written} total)");
}

Console.WriteLine($"done: {written} orders, source was read {ExportOrdersHandler.Runs} time(s)");

public record Order(int Id, decimal Total);

public record ExportOrders(int Count) : IStreamRequest<Order>;

public class ExportOrdersHandler : IStreamRequestHandler<ExportOrders, Order>
{
    public static int Runs;

    public async IAsyncEnumerable<Order> HandleAsync(ExportOrders request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var run = Interlocked.Increment(ref Runs);

        for (var id = 1; id <= request.Count; id++)
        {
            if (id % 100 == 0) await Task.Yield();

            // Simulate a connection that drops once, in the middle of the first run.
            if (run == 1 && id == 1_200) throw new TimeoutException("connection lost");

            yield return new Order(id, id * 10m);
        }
    }
}
```

## Output

Abridged; log lines are shortened.

```text
info: StreamingLoggingBehavior  Starting stream processing for ExportOrders with correlation 7c97043b
wrote 250 orders (250 total)
wrote 250 orders (500 total)
wrote 250 orders (750 total)
wrote 250 orders (1000 total)
warn: StreamingRetryBehavior    Stream ExportOrders attempt 1 failed with TimeoutException: connection lost. Will retry...
info: StreamingRetryBehavior    Retrying stream ExportOrders (attempt 2/4)
wrote 250 orders (1250 total)
wrote 250 orders (1500 total)
wrote 250 orders (1750 total)
info: StreamingRetryBehavior    Stream ExportOrders succeeded after 2 attempts, processed 2000 items
info: StreamingLoggingBehavior  Stream ExportOrders completed successfully: 2000 items in 221ms (9040.7 items/sec), consumer wait 330ms
wrote 250 orders (2000 total)
done: 2000 orders, source was read 2 time(s)
```

## What to notice

- **The failure is invisible to the consumer.** The handler threw after 1,199 orders. The retry behavior ran the
  handler again and, because of `ResumeFromLastPosition`, skipped the items it had already delivered. The consumer
  received each of the 2,000 orders exactly once.
- **Resuming is only correct for a deterministic source.** The skip is by position: the second run must produce the
  same items in the same order. With the default `RestartFromBeginning` the consumer would have received orders
  1 to 1,199 twice. See [the duplicate caveat](../../resilience/retry-patterns.md#the-duplicate-caveat).
- **The source is still read twice.** Resuming skips delivery, not production; the handler regenerates the first
  1,199 items. To avoid that, put the position in the request and query from there yourself.
- **Consumer time is reported separately.** The log line distinguishes the 221 ms the source took from the 330 ms
  the pipeline spent waiting for the consumer. Timeouts and retry budgets count only the first; see
  [pull-driven by design](../../streaming/overview.md#pull-driven-by-design).
- **Operators are plain `IAsyncEnumerable` extensions** applied to the mediator's stream; they are not behaviors and
  need no registration. See [Stream operators](../../streaming/operators.md).
- **Order of registration** follows the same rule as for requests: logging outermost, timeout innermost so each retry
  attempt gets its own budget. See [Streaming behaviors](../../streaming/behaviors.md).

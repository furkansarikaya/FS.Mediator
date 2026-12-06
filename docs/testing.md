# Testing

Retry delays, timeouts, circuit breaker windows and stall detection are all about time. FS.Mediator never reads the
system clock or the garbage collector directly; it goes through two seams you can replace in tests:

| Seam | Used for | Default |
|---|---|---|
| `System.TimeProvider` | Every delay, timeout, timestamp and duration in the library | `TimeProvider.System` |
| `IGarbageCollector` (`FS.Mediator.Features.ResourceManagement.Core`) | Memory readings and collections in resource management, stream health checks and backpressure | `SystemGarbageCollector.Instance` |

Both are optional constructor parameters of the behaviors. Register your own in the container and every behavior,
and the mediator itself (for telemetry durations), picks it up; register nothing and the real ones are used.

With a fake clock, a test of a 30 second timeout runs in milliseconds and takes the same time on every run.

## Controlling time: TimeProvider

Use `FakeTimeProvider` from the `Microsoft.Extensions.TimeProvider.Testing` package (a Microsoft package; FS.Mediator
does not depend on it).

```csharp
using FS.Mediator.Extensions;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.Timeout.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

public record NeverCompletes : IRequest<string>;

public class NeverCompletesHandler : IRequestHandler<NeverCompletes, string>
{
    public async Task<string> HandleAsync(NeverCompletes request, CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return "never";
    }
}

[Fact]
public async Task Request_times_out_after_30_seconds()
{
    var time = new FakeTimeProvider();

    var services = new ServiceCollection();
    services.AddLogging();
    services.AddSingleton<TimeProvider>(time);                       // the seam
    services.AddFSMediator(typeof(NeverCompletesHandler).Assembly)
        .AddTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromSeconds(30));

    await using var provider = services.BuildServiceProvider();
    using var scope = provider.CreateScope();
    var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

    var call = mediator.SendAsync(new NeverCompletes());

    time.Advance(TimeSpan.FromSeconds(29));
    Assert.False(call.IsCompleted);                                  // not yet

    time.Advance(TimeSpan.FromSeconds(1));
    var ex = await Assert.ThrowsAsync<MediatorTimeoutException>(() => call);
    Assert.Equal(TimeSpan.FromSeconds(30), ex.ConfiguredTimeout);
}
```

(The assertions are xunit's; any test framework works.)

### Advance only when the code is waiting

`FakeTimeProvider.Advance` fires the timers that exist at that moment. If the code under test has not reached its
`Task.Delay` yet, for example because a continuation is still queued on the thread pool, advancing does nothing for
it and the test hangs or becomes flaky.

- In the example above the timeout is armed before `SendAsync` returns, so advancing right away is safe.
- When several waits follow each other (retry delays, for instance), wait until the next timer has been created
  before advancing again. FS.Mediator's own test suite does this with a small `FakeTimeProvider` subclass that
  counts armed timers
  ([`TestTimeProvider.cs`](https://github.com/furkansarikaya/FS.Mediator/blob/main/tests/FS.Mediator.Tests/Infrastructure/TestTimeProvider.cs));
  copy the idea if you need it.
- Test handlers that need to "take time" should inject `TimeProvider` and call
  `Task.Delay(duration, timeProvider, cancellationToken)`, never the overload without a provider.

### Stream operators

`BatchByCountOrTime` and `RateLimit` take the provider as an argument:

```csharp
var time = new FakeTimeProvider();
var batches = source.BatchByCountOrTime(maxSize: 10, maxWait: TimeSpan.FromSeconds(5), time);
// ... start reading, then:
time.Advance(TimeSpan.FromSeconds(5));   // the partial batch is emitted
```

## Controlling memory: IGarbageCollector

Resource management and stream health checks decide on memory readings. A scripted `IGarbageCollector` lets a test
simulate pressure without allocating anything, and records whether a collection was requested without running one.

```csharp
using FS.Mediator.Features.ResourceManagement.Core;

public sealed class FakeGc : IGarbageCollector
{
    public long TotalMemory { get; set; }
    public int Collections { get; private set; }

    public int MaxGeneration => 2;
    public long GetTotalMemory(bool forceFullCollection) => TotalMemory;
    public int CollectionCount(int generation) => Collections;
    public void Collect() => Collections++;
    public void Collect(int generation, GCCollectionMode mode = GCCollectionMode.Default, bool blocking = true) => Collections++;
    public void WaitForPendingFinalizers() { }
    public void RequestLargeObjectHeapCompaction() { }
}

[Fact]
public async Task Cleanup_runs_when_memory_is_above_the_threshold()
{
    var gc = new FakeGc { TotalMemory = 900_000_000 };
    var cleanups = 0;

    var services = new ServiceCollection();
    services.AddLogging();
    services.AddSingleton<IGarbageCollector>(gc);                    // the seam
    services.AddFSMediator(typeof(QuickHandler).Assembly)
        .AddResourceManagementBehavior(o =>
        {
            o.MaxMemoryThresholdBytes = 500_000_000;
            o.CustomCleanupAction = _ => cleanups++;
        });

    await using var provider = services.BuildServiceProvider();
    using var scope = provider.CreateScope();
    await scope.ServiceProvider.GetRequiredService<IMediator>().SendAsync(new Quick());

    Assert.Equal(2, cleanups);          // checked before and after the handler
    Assert.Equal(0, gc.Collections);    // AutoTriggerGarbageCollection is off by default
}
```

(`Quick` is any request with a trivial handler.)

## Things that are process-wide

- **Circuit breaker state** is static and keyed by request type. It survives across containers and therefore across
  tests. Give every circuit breaker test its own request type.
- **Dispatch caches** are static too, but they hold no state that affects results.

## Faking the mediator

`IMediator` is an interface; code that depends on it can be tested with any mocking library or a hand-written fake.
A hand-written fake must implement all members, including `SendAsync<TRequest>(TRequest)` for void requests
(added in 11.0).

## Writing testable behaviors

Follow the same convention in your own behaviors: take `TimeProvider? timeProvider = null` as the last constructor
parameter, fall back to `TimeProvider.System`, and use `GetTimestamp()` / `GetElapsedTime()`,
`Task.Delay(delay, timeProvider, token)` and `new CancellationTokenSource(delay, timeProvider)`. See
[Custom behaviors](configuration/custom-behaviors.md#time-and-testing).

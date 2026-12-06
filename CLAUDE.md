# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project

FS.Mediator is a single NuGet library (`src/FS.Mediator`) implementing the mediator pattern (request/response,
notifications, `IAsyncEnumerable` streaming) with built-in pipeline behaviors: logging, performance, retry,
circuit breaker, timeout, validation, exception handling, pre/post processors, and streaming-only behaviors
(backpressure, resource management, health checks).

The package major version tracks the target framework: 11.x targets `net11.0` only (this branch line), 10.x
(`net10.0`) lives on `release/10.x`, 9.x targeted `net9.0`. Do not add other target frameworks.
`Microsoft.Extensions.DependencyInjection.Abstractions` / `Logging.Abstractions` come from the .NET 11 shared
framework; do not add them back as `PackageReference` (SDK reports NU1510).

## Commands

SDK is pinned by `global.json` (11.0.100, `rollForward: latestFeature`), which also opts `dotnet test` into
Microsoft.Testing.Platform (required by xunit v3).

```bash
dotnet build -c Release                      # build library + tests
dotnet test                                  # run all tests
dotnet test --project tests/FS.Mediator.Tests -- --filter-class "FS.Mediator.Tests.RegressionTests"
dotnet test --project tests/FS.Mediator.Tests -- --filter-method "*Retry_recovers*"

# coverage (line + branch, FS.Mediator.dll only)
rm -rf TestResults && dotnet test -c Release -- --coverage --coverage-output-format cobertura \
  --coverage-output coverage.cobertura.xml --coverage-settings $PWD/tests/coverage.runsettings
python3 tests/coverage_report.py TestResults/coverage.cobertura.xml --files            # per file, worst first
python3 tests/coverage_report.py TestResults/coverage.cobertura.xml --min-line 90 --min-branch 85 \
  --diff-base main --min-diff-line 90                                                     # CI gates locally

# packaging
dotnet pack src/FS.Mediator -c Release -o artifacts
```

CI (`.github/workflows/build.yml`) runs restore → build → test with coverage → coverage gates → vulnerable-package
check → pack. Gates: project line ≥ 90%, branch ≥ 85% (async state machines add unreachable compiler branches), and on
PRs ≥ 90% of changed coverable lines covered (patch coverage, which lists uncovered changed lines).

## Architecture

**Dispatch (`Features/RequestHandling/Implementation/Mediator.cs` + `Implementation/Dispatch/`).** Each request,
stream and notification type gets a strongly typed dispatcher, built once via `MakeGenericType` and cached in a
static `ConcurrentDictionary`; after that the call path is plain generic code (no `MethodInfo.Invoke`, so exceptions
are never wrapped in `TargetInvocationException`). Keep it that way: no reflection on the per-call path. Service lists
are requested as `IEnumerable<T>` through `ServiceFactory` (DI's `GetServices(Type)` would call `MakeGenericType`
per call), falling back to `ServiceFactoryCollection`.

`SendAsync` order: request interceptors (typed `IRequestInterceptor<,>` then global) → pipeline behaviors →
handler → response interceptors. Behaviors are resolved as `IPipelineBehavior<TRequest,TResponse>` /
`IStreamPipelineBehavior<,>` and wrapped in reverse, so **the first registered behavior is the outermost**.
Void requests (`IRequest`, which derives from `IRequest<Unit>`) are sent with `SendAsync<TRequest>(TRequest)` and run
the same pipeline as `<TRequest, Unit>`; their handler is `IRequestHandler<TRequest>` (falling back to
`IRequestHandler<TRequest, Unit>`). `PublishAsync` delegates to `INotificationPublisher` (default parallel
`Task.WhenAll`; sequential variants via `AddNotificationPublisher`). `CreateStream(object)` finds `T` from the
request's `IStreamRequest<T>` and routes through the typed `CreateStream<T>`.

**Registration (`Extensions/ServiceCollectionExtensions.cs`).** `AddFSMediator(assemblies)` registers `IMediator`
(scoped) and scans assemblies for handlers, interceptors, validators, exception handlers and processors (all
scoped), including `IRequestHandler<TRequest>` for void requests. Each `AddXxxBehavior` registers the behavior as an open generic plus its options object
as a singleton; preset overloads (`RetryPreset`, `TimeoutPreset`, …) are switch expressions over the same
`Action<TOptions>` overload. Behaviors are not added by `AddFSMediator`; callers opt in, and order matters.
Options are validated by an internal `Validate()` (throws `ArgumentOutOfRangeException` naming the option) both in
`AddXxxBehavior` after the configure lambda and in the behavior constructor; add rules there for new options.
Every public settable option must be read by library code outside its options type (`OptionsUsageGuardTests` scans
the IL); implement an option or don't add it.

**Feature layout.** Each folder under `Features/` is one concern with `Behaviors/` (request) and
`Behaviors/Streaming/` (stream variant), plus `Models/{Options,Enums}` and `Exceptions/`. Request and streaming
variants are separate implementations, not shared code — a fix in one usually needs checking in the other.

**Process-wide state.** `CircuitBreakerBehavior` and `StreamingCircuitBreakerBehavior` keep circuit state in a
static dictionary keyed by request type (behaviors are transient). State therefore survives across DI containers;
tests must use a distinct request type per circuit-breaker scenario. The sampling window keeps a running failure
count; never re-scan the window per call (it was O(window) under the lock).

**Collectible types (plugins).** Static caches keyed by `Type` use `ConditionalWeakTable`, never `ConcurrentDictionary`
or lists of closures: a strong reference pins a plugin's collectible `AssemblyLoadContext` and it can never unload.
`Unloading/PluginUnloadTests` (with the `tests/FS.Mediator.Tests.Plugin` asset project) guards this.

**Time and GC are injected.** Behaviors take an optional trailing `TimeProvider? timeProvider = null`
(default `TimeProvider.System`) and, where they read memory, `IGarbageCollector? garbageCollector = null`
(`Features/ResourceManagement/Core`, default `SystemGarbageCollector`). Never call `DateTime.UtcNow`, `Stopwatch`,
`Task.Delay(TimeSpan)`, `CancelAfter` or `GC.*` directly in library code — use `_timeProvider.GetUtcNow()`,
`GetTimestamp()/GetElapsedTime()`, `Task.Delay(d, _timeProvider, ct)`, `new CancellationTokenSource(t, _timeProvider)`
and the `IGarbageCollector`. New constructor parameters must be optional so existing DI registrations keep working.

## Tests (`tests/FS.Mediator.Tests`, xunit v3)

Rules from the maintainer:
- Tests must be fast and their duration must not vary between runs. **No real waiting**: no real `Task.Delay`,
  `Thread.Sleep`, or real-time CTS timeouts. Drive time with the fake provider.
- A flaky test is a bug: stop and fix the root cause; never re-run CI hoping it passes.
- Keep coverage above the CI gates; new or changed code should be fully covered (patch gate ≥ 90%).

Infrastructure (`Infrastructure/`):
- `TestHost.Build(s => s.AddXxxBehavior(...))` returns a `TestHarness` (`Mediator`, `Log`, `Time`, `Gc`,
  `Services`) over the test assembly's handlers, with `TimeProvider` and `IGarbageCollector` replaced by fakes.
- `TestTimeProvider` (a `FakeTimeProvider`) counts timers that are armed but not yet fired. Advance time only once
  the code is actually waiting: `await host.Time.WaitForTimersAsync(n); host.Time.Advance(x);`, or
  `await host.Time.RunAsync(task, step)` to keep stepping until a task completes. Test handlers that need to "take
  time" should inject `TimeProvider` and use `Task.Delay(d, time, ct)`.
- `FakeGarbageCollector` scripts memory (`TotalMemory`, `MemoryAfterCollect`, `OnMemoryRead`) and records collects.
- `CallLog` (singleton) records execution order for pipeline-ordering assertions.
- `TestTimeProvider.WaitUntilAsync` polls with `Task.Yield`; when the awaited state is reached by thread-pool work
  (e.g. `Task.Run`), the poller competes with it for pool threads and the test turns slow and variable. Prefer a
  signal (a `TaskCompletionSource` completed by the code under test, like `GatedSelector.WhenStarted`).
- `AssemblyWarmUp` (assembly fixture) pushes success and failure paths, with `string` and `int` responses, through every
  behavior once before tests start, so JIT/type-loading cost is not charged to whichever test runs first. If a new
  feature makes its first test noticeably slower than the rest, warm it here.
- Use `TestContext.Current.CancellationToken` for test cancellation tokens.

## Conventions

- Commit messages: gitmoji + conventional type (`⬆️ chore: …`, `🐛 fix: …`, `✅ test: …`), body as bullets.
- Public API members need XML docs (`GenerateDocumentationFile` is on; CS1591 warnings exist in older streaming
  types — don't add new ones).
- Record behavior or public API changes in `CHANGELOG.md` and `docs/` (the csproj `PackageReleaseNotes` is a short summary linking to the changelog);
  `docs/migration/upgrading.md` holds the version/framework table.

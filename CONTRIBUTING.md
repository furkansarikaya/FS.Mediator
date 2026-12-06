# Contributing to FS.Mediator

Thanks for helping! Bug reports, documentation fixes and pull requests are all welcome.

## Before you start

- **Bugs:** open an issue with the bug report template; a minimal reproduction makes a fix much faster.
- **Features:** open an issue first so we can agree on the design before you write code. FS.Mediator has no package
  dependencies and we want to keep it that way.
- **Security problems:** do not open an issue — follow [SECURITY.md](SECURITY.md).

## Development setup

You need the .NET 11 SDK (the exact version is pinned in [`global.json`](global.json)) and, for the coverage report,
Python 3.

```bash
git clone https://github.com/furkansarikaya/FS.Mediator.git
cd FS.Mediator
dotnet build -c Release
dotnet test -c Release
```

Useful commands:

```bash
# one test class / test method (xunit v3 on Microsoft.Testing.Platform)
dotnet test --project tests/FS.Mediator.Tests -- --filter-class "FS.Mediator.Tests.RegressionTests"
dotnet test --project tests/FS.Mediator.Tests -- --filter-method "*Retry_recovers*"

# coverage with the same gates as CI
rm -rf TestResults && dotnet test -c Release -- --coverage --coverage-output-format cobertura \
  --coverage-output coverage.cobertura.xml --coverage-settings $PWD/tests/coverage.runsettings
python3 tests/coverage_report.py TestResults/coverage.cobertura.xml --min-line 90 --min-branch 85 \
  --diff-base main --min-diff-line 90

# package
dotnet pack src/FS.Mediator -c Release -o artifacts
```

## Branches and versions

- `main` holds the current major version (11.x, `net11.0` only).
- `release/10.x` holds the previous major version. It is not maintained any more.
- The package's major version follows the .NET version it targets. Please do not add other target frameworks.

Create your branch from `main` and open the pull request against `main`.

## Code guidelines

- **No reflection on the per-call path.** Types are resolved once and cached; keep new dispatch code generic.
- **Time and memory are injected.** In library code never call `DateTime.UtcNow`, `Stopwatch`, `Task.Delay(TimeSpan)`,
  `CancelAfter` or `GC.*` directly. Take an optional trailing `TimeProvider? timeProvider = null` (and
  `IGarbageCollector? garbageCollector = null` where memory is read) and use those.
- **New constructor parameters are optional**, so existing registrations keep working.
- **Validate options** in their internal `Validate()` method, which runs at registration and in the behavior constructor.
- **Request and streaming behaviors are separate implementations.** A fix in one usually needs checking in the other.
- **Public API needs XML documentation** (the build generates the documentation file).
- **No new package dependencies** in `src/FS.Mediator`.

## Tests

Every change needs tests, and every bug fix needs a regression test that fails without the fix.

The test rules are strict because the suite has to stay fast and stable:

- **No real waiting.** No `Task.Delay`, `Thread.Sleep` or real-time timeouts. Drive time with the fake clock
  (`TestTimeProvider`): `await host.Time.WaitForTimersAsync(n); host.Time.Advance(x);` or
  `await host.Time.RunAsync(task, step)`.
- **Prefer signals over polling.** When the state you wait for is reached by thread-pool work, complete a
  `TaskCompletionSource` from the code under test instead of polling in a loop.
- **A test's duration must not vary between runs**, and no test should take more than ~100 ms.
- **A flaky test is a bug.** Find the root cause; do not re-run CI hoping it passes.
- Circuit breaker state is process-wide per request type, so use a distinct request type per circuit breaker test.

`tests/FS.Mediator.Tests/Infrastructure` has the helpers: `TestHost.Build(...)` gives you a mediator wired to a fake
clock and a fake garbage collector, and `CallLog` records execution order.

CI fails a pull request when project line coverage is below 90%, branch coverage below 85%, or less than 90% of the
changed lines are covered.

## Commits and pull requests

- Commit messages use a gitmoji and a conventional type: `🐛 fix: …`, `✨ feat: …`, `✅ test: …`, `📝 docs: …`,
  `⚡ perf: …`, `♻️ refactor: …`. Explain the *why* in the body.
- Update the documentation under `docs/` and the README when behavior or public API changes, and add an entry to
  [CHANGELOG.md](CHANGELOG.md).
- Keep pull requests focused: one change per pull request is easier to review.

By contributing you agree that your contributions are licensed under the [MIT License](LICENSE).

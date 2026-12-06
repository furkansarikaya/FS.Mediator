using FS.Mediator.Extensions;
using FS.Mediator.Features.CircuitBreaker.Exceptions;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.Retry.Models.Enums;

namespace FS.Mediator.Tests;

// ---- Retry ----
public record FlakyRequest(string Key, int FailuresBeforeSuccess) : IRequest<string>;

public class FlakyRequestHandler(CallLog log) : IRequestHandler<FlakyRequest, string>
{
    public Task<string> HandleAsync(FlakyRequest request, CancellationToken cancellationToken = default)
    {
        log.Add(request.Key);
        var attempts = log.Entries.Count(e => e == request.Key);
        if (attempts <= request.FailuresBeforeSuccess)
            throw new TransientTestException();
        return Task.FromResult($"ok after {attempts}");
    }
}

public class TransientTestException : Exception;

// ---- Circuit breaker (state is static per request type, so this type is used by one test only) ----
public record AlwaysFailsForBreaker : IRequest<int>;

public class AlwaysFailsForBreakerHandler(CallLog log) : IRequestHandler<AlwaysFailsForBreaker, int>
{
    public Task<int> HandleAsync(AlwaysFailsForBreaker request, CancellationToken cancellationToken = default)
    {
        log.Add("called");
        throw new TransientTestException();
    }
}

public class ResilienceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Retry_recovers_from_transient_failures()
    {
        var host = TestHost.Build(s => s.AddRetryBehavior(o =>
        {
            o.MaxRetryAttempts = 3;
            o.InitialDelay = TimeSpan.FromMilliseconds(1);
            o.Strategy = RetryStrategy.FixedDelay;
            o.ShouldRetryPredicate = ex => ex is TransientTestException;
        }));

        var result = await host.Time.RunAsync(
            host.Mediator.SendAsync(new FlakyRequest("a", FailuresBeforeSuccess: 2), Ct), TimeSpan.FromMilliseconds(1));

        Assert.Equal("ok after 3", result);
        Assert.Equal(3, host.Log.Entries.Count);
    }

    [Fact]
    public async Task Retry_gives_up_after_max_attempts()
    {
        var host = TestHost.Build(s => s.AddRetryBehavior(o =>
        {
            o.MaxRetryAttempts = 2;
            o.InitialDelay = TimeSpan.FromMilliseconds(1);
            o.Strategy = RetryStrategy.FixedDelay;
            o.ShouldRetryPredicate = ex => ex is TransientTestException;
        }));

        await Assert.ThrowsAsync<TransientTestException>(() => host.Time.RunAsync(
            host.Mediator.SendAsync(new FlakyRequest("b", FailuresBeforeSuccess: 100), Ct), TimeSpan.FromMilliseconds(1)));

        Assert.Equal(3, host.Log.Entries.Count); // first attempt + 2 retries
    }

    [Fact]
    public async Task Retry_does_not_retry_non_matching_exceptions()
    {
        var (mediator, log, _) = TestHost.Build(s => s.AddRetryBehavior(o =>
        {
            o.MaxRetryAttempts = 5;
            o.InitialDelay = TimeSpan.FromMilliseconds(1);
            o.ShouldRetryPredicate = _ => false;
        }));

        await Assert.ThrowsAsync<TransientTestException>(
            () => mediator.SendAsync(new FlakyRequest("c", FailuresBeforeSuccess: 1), Ct));

        Assert.Single(log.Entries);
    }

    [Fact]
    public async Task CircuitBreaker_opens_after_failure_threshold_and_rejects_calls()
    {
        var (mediator, log, _) = TestHost.Build(s => s.AddCircuitBreakerBehavior(o =>
        {
            o.MinimumThroughput = 3;
            o.FailureThresholdPercentage = 50;
            o.DurationOfBreak = TimeSpan.FromMinutes(5);
        }));

        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<TransientTestException>(() => mediator.SendAsync(new AlwaysFailsForBreaker(), Ct));

        var ex = await Assert.ThrowsAsync<CircuitBreakerOpenException>(
            () => mediator.SendAsync(new AlwaysFailsForBreaker(), Ct));

        Assert.Equal(typeof(AlwaysFailsForBreaker), ex.RequestType);
        Assert.Equal(3, log.Entries.Count); // the open circuit short-circuits the 4th call
    }
}

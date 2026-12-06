using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.CircuitBreaker.Exceptions;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.HealthReporting.Core;
using FS.Mediator.Features.HealthReporting.Models;
using FS.Mediator.Features.HealthReporting.Models.Options;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.StreamHandling.Exceptions;
using Microsoft.Extensions.DependencyInjection;

namespace FS.Mediator.Tests.HealthReporting;

// Circuit state is process-wide and static per request type: every test owns its request types and filters the report
// down to them, so circuits of tests running in parallel never change the asserted status.

/// <summary>Succeeds or fails on request; <typeparamref name="TTag"/> gives each test its own circuit.</summary>
public record HealthProbe<TTag>(bool Fail) : IRequest<string>;

public class HealthProbeHandler<TTag> : IRequestHandler<HealthProbe<TTag>, string>
{
    public Task<string> HandleAsync(HealthProbe<TTag> request, CancellationToken cancellationToken = default)
        => request.Fail ? Task.FromException<string>(new TransientTestException()) : Task.FromResult("ok");
}

public record HealthStreamProbe(bool Fail) : IStreamRequest<int>;

public class HealthStreamProbeHandler : IStreamRequestHandler<HealthStreamProbe, int>
{
    public async IAsyncEnumerable<int> HandleAsync(HealthStreamProbe request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        if (request.Fail) throw new InvalidOperationException("stream down");
        yield return 1;
    }
}

public sealed class LifecycleTag;
public sealed class PolicyTag;
public sealed class WorstOpenTag;
public sealed class WorstHalfOpenTag;
public sealed class WindowTag;
public sealed class UnfilteredTag;

public class MediatorHealthReporterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Break = TimeSpan.FromSeconds(30);

    /// <summary>Generic handlers are not scanned: registers the closed handler of each <see cref="HealthProbe{TTag}"/>.</summary>
    private static IServiceCollection AddProbeHandlers(IServiceCollection services, IEnumerable<Type> requestTypes)
    {
        foreach (var type in requestTypes.Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(HealthProbe<>)))
        {
            services.AddScoped(typeof(IRequestHandler<,>).MakeGenericType(type, typeof(string)),
                typeof(HealthProbeHandler<>).MakeGenericType(type.GetGenericArguments()));
        }

        return services;
    }

    private static TestHarness Build(Action<MediatorHealthOptions> configureHealth, params Type[] ownTypes) =>
        TestHost.Build(s => AddProbeHandlers(s, ownTypes)
            .AddCircuitBreakerBehavior(o =>
            {
                o.MinimumThroughput = 2;
                o.FailureThresholdPercentage = 50;
                o.SamplingDuration = TimeSpan.FromMinutes(1);
                o.DurationOfBreak = Break;
                o.TrialRequestCount = 1;
            })
            .AddStreamingCircuitBreakerBehavior(o =>
            {
                o.MinimumThroughput = 2;
                o.FailureThresholdPercentage = 50;
                o.DurationOfBreak = Break;
                o.TrialRequestCount = 1;
            })
            .AddMediatorHealthReporting(o =>
            {
                o.CircuitFilter = c => ownTypes.Contains(c.RequestType);
                configureHealth(o);
            }));

    private static IMediatorHealthReporter Reporter(TestHarness host) => host.Services.GetRequiredService<IMediatorHealthReporter>();

    private static async Task FailAsync<TTag>(TestHarness host)
        => await Assert.ThrowsAsync<TransientTestException>(() => host.Mediator.SendAsync(new HealthProbe<TTag>(Fail: true), Ct));

    [Fact]
    public async Task Request_circuit_is_reported_through_closed_open_half_open_and_closed_again()
    {
        var host = Build(_ => { }, typeof(HealthProbe<LifecycleTag>));
        var reporter = Reporter(host);
        var created = host.Time.GetUtcNow();

        // No call yet: the circuit does not exist.
        var empty = reporter.GetReport();
        Assert.Equal(MediatorHealthStatus.Healthy, empty.Status);
        Assert.Empty(empty.Circuits);

        Assert.Equal("ok", await host.Mediator.SendAsync(new HealthProbe<LifecycleTag>(Fail: false), Ct));
        var closed = Assert.Single(reporter.GetReport().Circuits);
        Assert.Equal(new CircuitBreakerHealth
        {
            RequestType = typeof(HealthProbe<LifecycleTag>), Kind = CircuitBreakerKind.Request, State = CircuitState.Closed,
            FailureCount = 0, TotalCount = 1, LastStateChange = created, OpenUntil = null
        }, closed);
        Assert.Equal(MediatorHealthStatus.Healthy, reporter.GetReport().Status);

        // 1 of 2 failed = 50%: the circuit opens.
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await FailAsync<LifecycleTag>(host);
        var openedAt = host.Time.GetUtcNow();
        var report = reporter.GetReport();
        Assert.Equal(MediatorHealthStatus.Unhealthy, report.Status);
        Assert.Equal(new CircuitBreakerHealth
        {
            RequestType = typeof(HealthProbe<LifecycleTag>), Kind = CircuitBreakerKind.Request, State = CircuitState.Open,
            FailureCount = 1, TotalCount = 2, LastStateChange = openedAt, OpenUntil = openedAt + Break
        }, Assert.Single(report.Circuits));

        // Still open one tick before the break ends.
        host.Time.Advance(Break - TimeSpan.FromTicks(1));
        Assert.Equal(CircuitState.Open, Assert.Single(reporter.GetReport().Circuits).State);

        // Break over: the next request is a trial, so the circuit reads half-open (degraded) without any call.
        host.Time.Advance(TimeSpan.FromTicks(1));
        report = reporter.GetReport();
        Assert.Equal(MediatorHealthStatus.Degraded, report.Status);
        var halfOpen = Assert.Single(report.Circuits);
        Assert.Equal(CircuitState.HalfOpen, halfOpen.State);
        Assert.Null(halfOpen.OpenUntil);

        // Reading the report changed nothing: the trial request is admitted and closes the circuit.
        Assert.Equal("ok", await host.Mediator.SendAsync(new HealthProbe<LifecycleTag>(Fail: false), Ct));
        report = reporter.GetReport();
        Assert.Equal(MediatorHealthStatus.Healthy, report.Status);
        Assert.Equal(new CircuitBreakerHealth
        {
            RequestType = typeof(HealthProbe<LifecycleTag>), Kind = CircuitBreakerKind.Request, State = CircuitState.Closed,
            FailureCount = 0, TotalCount = 0, LastStateChange = host.Time.GetUtcNow(), OpenUntil = null
        }, Assert.Single(report.Circuits));
    }

    [Fact]
    public async Task Stream_circuit_is_reported_with_the_stream_kind()
    {
        var host = Build(_ => { }, typeof(HealthStreamProbe));
        var reporter = Reporter(host);

        for (var i = 0; i < 2; i++)
            await Assert.ThrowsAsync<StreamingOperationException>(async () =>
            {
                await foreach (var _ in host.Mediator.CreateStream(new HealthStreamProbe(Fail: true), Ct)) { }
            });

        var report = reporter.GetReport();
        Assert.Equal(MediatorHealthStatus.Unhealthy, report.Status);
        var circuit = Assert.Single(report.Circuits);
        Assert.Equal(CircuitBreakerKind.Stream, circuit.Kind);
        Assert.Equal(CircuitState.Open, circuit.State);
        Assert.Equal(2, circuit.FailureCount);
        Assert.Equal(2, circuit.TotalCount);
        Assert.Equal(host.Time.GetUtcNow() + Break, circuit.OpenUntil!.Value);

        host.Time.Advance(Break);
        Assert.Equal(MediatorHealthStatus.Degraded, reporter.GetReport().Status);
        await foreach (var _ in host.Mediator.CreateStream(new HealthStreamProbe(Fail: false), Ct)) { }
        Assert.Equal(CircuitState.Closed, Assert.Single(reporter.GetReport().Circuits).State);
        Assert.Equal(MediatorHealthStatus.Healthy, reporter.GetReport().Status);
    }

    [Fact]
    public async Task Status_of_open_and_half_open_circuits_is_configurable()
    {
        var host = Build(o =>
        {
            o.OpenCircuitStatus = MediatorHealthStatus.Degraded;
            o.HalfOpenCircuitStatus = MediatorHealthStatus.Healthy;
        }, typeof(HealthProbe<PolicyTag>));
        var reporter = Reporter(host);

        await FailAsync<PolicyTag>(host);
        await FailAsync<PolicyTag>(host);
        Assert.Equal(MediatorHealthStatus.Degraded, reporter.GetReport().Status);

        host.Time.Advance(Break);
        Assert.Equal(CircuitState.HalfOpen, Assert.Single(reporter.GetReport().Circuits).State);
        Assert.Equal(MediatorHealthStatus.Healthy, reporter.GetReport().Status);
    }

    [Fact]
    public async Task Overall_status_is_the_worst_circuit_status()
    {
        var host = Build(_ => { }, typeof(HealthProbe<WorstOpenTag>), typeof(HealthProbe<WorstHalfOpenTag>));
        var reporter = Reporter(host);

        await FailAsync<WorstHalfOpenTag>(host);
        await FailAsync<WorstHalfOpenTag>(host);
        host.Time.Advance(Break); // WorstHalfOpen: half-open
        await FailAsync<WorstOpenTag>(host);
        await FailAsync<WorstOpenTag>(host); // WorstOpen: open

        var report = reporter.GetReport();
        Assert.Equal(MediatorHealthStatus.Unhealthy, report.Status);
        Assert.Equal([CircuitState.HalfOpen, CircuitState.Open], report.Circuits.Select(c => c.State)); // ordered by type name
        Assert.Equal([typeof(HealthProbe<WorstHalfOpenTag>), typeof(HealthProbe<WorstOpenTag>)], report.Circuits.Select(c => c.RequestType));
    }

    [Fact]
    public async Task Outcomes_leave_the_counts_once_they_fall_out_of_the_sampling_window()
    {
        var host = Build(_ => { }, typeof(HealthProbe<WindowTag>));
        var reporter = Reporter(host);

        await FailAsync<WindowTag>(host); // below the minimum throughput: stays closed
        var counted = Assert.Single(reporter.GetReport().Circuits);
        Assert.Equal(1, counted.FailureCount);
        Assert.Equal(1, counted.TotalCount);

        host.Time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromTicks(1));
        var circuit = Assert.Single(reporter.GetReport().Circuits);
        Assert.Equal(CircuitState.Closed, circuit.State);
        Assert.Equal(0, circuit.FailureCount);
        Assert.Equal(0, circuit.TotalCount);
    }

    [Fact]
    public async Task Without_a_filter_every_circuit_in_the_process_is_reported()
    {
        var host = TestHost.Build(s => AddProbeHandlers(s, [typeof(HealthProbe<UnfilteredTag>)]).AddCircuitBreakerBehavior());
        await host.Mediator.SendAsync(new HealthProbe<UnfilteredTag>(Fail: false), Ct);

        var report = Reporter(host).GetReport();

        Assert.Contains(report.Circuits, c => c.RequestType == typeof(HealthProbe<UnfilteredTag>) && c.State == CircuitState.Closed);
        Assert.Equal(report.Circuits.OrderBy(c => c.Kind).ThenBy(c => c.RequestType.FullName, StringComparer.Ordinal), report.Circuits);
    }

    [Fact]
    public void AddFSMediator_registers_the_reporter_with_the_default_policy()
    {
        var services = new ServiceCollection().AddFSMediator(typeof(TestHost).Assembly);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<MediatorHealthOptions>();
        Assert.Equal(MediatorHealthStatus.Unhealthy, options.OpenCircuitStatus);
        Assert.Equal(MediatorHealthStatus.Degraded, options.HalfOpenCircuitStatus);
        Assert.Null(options.CircuitFilter);
        Assert.Same(provider.GetRequiredService<IMediatorHealthReporter>(), provider.GetRequiredService<IMediatorHealthReporter>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddMediatorHealthReporting_sets_the_policy_before_or_after_AddFSMediator(bool before)
    {
        var services = new ServiceCollection();
        if (before) services.AddMediatorHealthReporting(o => o.OpenCircuitStatus = MediatorHealthStatus.Degraded);
        services.AddFSMediator(typeof(TestHost).Assembly);
        if (!before) services.AddMediatorHealthReporting(o => o.OpenCircuitStatus = MediatorHealthStatus.Degraded);

        Assert.Single(services, d => d.ServiceType == typeof(MediatorHealthOptions));
        Assert.Single(services, d => d.ServiceType == typeof(IMediatorHealthReporter));
        using var provider = services.BuildServiceProvider();
        Assert.Equal(MediatorHealthStatus.Degraded, provider.GetRequiredService<MediatorHealthOptions>().OpenCircuitStatus);
        Assert.NotNull(provider.GetRequiredService<IMediatorHealthReporter>());
    }

    [Fact]
    public void AddMediatorHealthReporting_without_configuration_keeps_the_defaults()
    {
        var services = new ServiceCollection().AddMediatorHealthReporting();

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<MediatorHealthOptions>();
        Assert.Equal(MediatorHealthStatus.Unhealthy, options.OpenCircuitStatus);
        Assert.Equal(MediatorHealthStatus.Degraded, options.HalfOpenCircuitStatus);
        Assert.NotNull(provider.GetRequiredService<IMediatorHealthReporter>());
    }

    [Fact]
    public void Undefined_statuses_are_rejected()
    {
        var open = Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection()
            .AddMediatorHealthReporting(o => o.OpenCircuitStatus = (MediatorHealthStatus)42));
        Assert.Equal(nameof(MediatorHealthOptions.OpenCircuitStatus), open.ParamName);

        var halfOpen = Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection()
            .AddMediatorHealthReporting(o => o.HalfOpenCircuitStatus = (MediatorHealthStatus)(-1)));
        Assert.Equal(nameof(MediatorHealthOptions.HalfOpenCircuitStatus), halfOpen.ParamName);
    }
}

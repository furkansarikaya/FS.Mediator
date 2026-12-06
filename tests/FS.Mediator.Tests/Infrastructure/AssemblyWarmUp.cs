using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.HealthReporting.Core;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Telemetry;
using Microsoft.Extensions.DependencyInjection;

[assembly: AssemblyFixture(typeof(FS.Mediator.Tests.Infrastructure.AssemblyWarmUp))]

namespace FS.Mediator.Tests.Infrastructure;

/// <summary>
/// Runs one request, one stream and one notification through every built-in behavior before any test starts.
/// The first use of the DI container, the reflection-based dispatch, channels and logging costs tens of
/// milliseconds of JIT and type loading; without this fixture that cost lands on whichever test happens to run
/// first, so its duration changes from run to run.
/// </summary>
public sealed class AssemblyWarmUp : IAsyncLifetime
{
    public async ValueTask InitializeAsync()
    {
        var host = TestHost.Build(s => s
            .AddLoggingBehavior()
            .AddPerformanceBehavior()
            .AddRetryBehavior()
            .AddCircuitBreakerBehavior()
            .AddTimeoutBehavior()
            .AddValidationBehavior()
            .AddExceptionHandlingBehavior()
            .AddRequestPreProcessorBehavior()
            .AddRequestPostProcessorBehavior()
            .AddResourceManagementBehavior()
            .AddStreamingLoggingBehavior()
            .AddStreamingPerformanceBehavior()
            .AddStreamingRetryBehavior()
            .AddStreamingCircuitBreakerBehavior()
            .AddStreamingTimeoutBehavior()
            .AddStreamingValidationBehavior()
            .AddStreamingExceptionHandlingBehavior()
            .AddStreamingResourceManagementBehavior()
            .AddStreamingBackpressureBehavior()
            .AddStreamingHealthCheckBehavior());

        // Generic code is shared across reference types but compiled separately per value type, so warm both a
        // reference-type (string) and a value-type (int) response; most tests use one of the two.
        await host.Mediator.SendAsync(new WarmUpRequest(), CancellationToken.None);
        await host.Mediator.SendAsync(new WarmUpIntRequest(), CancellationToken.None);
        await foreach (var _ in host.Mediator.CreateStream(new WarmUpStream(), CancellationToken.None)) { }
        await foreach (var _ in host.Mediator.CreateStream(new WarmUpIntStream(), CancellationToken.None)) { }
        await foreach (var _ in host.Mediator.CreateStream((object)new WarmUpStream(), CancellationToken.None)) { }
        await host.Mediator.SendAsync(new WarmUpVoidRequest(), CancellationToken.None);
        await host.Mediator.PublishAsync(new WarmUpNotification(), CancellationToken.None);
        await host.Mediator.PublishAsync((object)new WarmUpNotification(), CancellationToken.None);

        // The first exception thrown and caught across async/iterator frames pays a one-off cost (stack trace
        // capture, exception dispatch); warm the failure paths too.
        try { await host.Mediator.SendAsync(new WarmUpFailingRequest(), CancellationToken.None); }
        catch (InvalidOperationException) { }

        try { await foreach (var _ in host.Mediator.CreateStream(new WarmUpFailingStream(), CancellationToken.None)) { } }
        catch (Exception) { }

        try { await foreach (var _ in host.Mediator.CreateStream(new WarmUpFailingIntStream(), CancellationToken.None)) { } }
        catch (Exception) { }

        await WarmUpTelemetryAsync(host);
        host.Services.GetRequiredService<IMediatorHealthReporter>().GetReport();
    }

    /// <summary>
    /// Runs the instrumented dispatch paths (spans, metrics) once. They are only taken while something listens, so a
    /// listener that samples the warm-up spans alone is attached for the duration.
    /// </summary>
    private static async Task WarmUpTelemetryAsync(TestHarness host)
    {
        using var activities = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MediatorTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => options.Name.Contains("WarmUp")
                ? ActivitySamplingResult.AllDataAndRecorded
                : ActivitySamplingResult.None
        };
        ActivitySource.AddActivityListener(activities);
        using var meters = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == MediatorTelemetry.MeterName) listener.EnableMeasurementEvents(instrument);
            }
        };
        meters.SetMeasurementEventCallback<double>((_, _, _, _) => { });
        meters.SetMeasurementEventCallback<long>((_, _, _, _) => { });
        meters.Start();

        await host.Mediator.SendAsync(new WarmUpRequest(), CancellationToken.None);
        await host.Mediator.SendAsync(new WarmUpIntRequest(), CancellationToken.None);
        await host.Mediator.SendAsync(new WarmUpVoidRequest(), CancellationToken.None);
        await foreach (var _ in host.Mediator.CreateStream(new WarmUpStream(), CancellationToken.None)) { }
        await foreach (var _ in host.Mediator.CreateStream(new WarmUpIntStream(), CancellationToken.None)) { }
        await host.Mediator.PublishAsync(new WarmUpNotification(), CancellationToken.None);

        try { await host.Mediator.SendAsync(new WarmUpFailingRequest(), CancellationToken.None); }
        catch (InvalidOperationException) { }

        try { await foreach (var _ in host.Mediator.CreateStream(new WarmUpFailingStream(), CancellationToken.None)) { } }
        catch (Exception) { }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

// Dedicated types so the warm-up never touches state (e.g. per-request-type circuit breakers) used by tests.
public sealed record WarmUpRequest : IRequest<string>;

public sealed class WarmUpRequestHandler : IRequestHandler<WarmUpRequest, string>
{
    public Task<string> HandleAsync(WarmUpRequest request, CancellationToken cancellationToken = default) => Task.FromResult("warm");
}

public sealed record WarmUpVoidRequest : IRequest;

public sealed class WarmUpVoidRequestHandler : IRequestHandler<WarmUpVoidRequest>
{
    public Task HandleAsync(WarmUpVoidRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed record WarmUpStream : IStreamRequest<string>;

public sealed class WarmUpStreamHandler : IStreamRequestHandler<WarmUpStream, string>
{
    public async IAsyncEnumerable<string> HandleAsync(WarmUpStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        yield return "warm";
    }
}

public sealed record WarmUpNotification : INotification;

public sealed class WarmUpNotificationHandler : INotificationHandler<WarmUpNotification>
{
    public Task HandleAsync(WarmUpNotification notification, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed record WarmUpFailingRequest : IRequest<string>;

public sealed class WarmUpFailingRequestHandler : IRequestHandler<WarmUpFailingRequest, string>
{
    public async Task<string> HandleAsync(WarmUpFailingRequest request, CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        throw new InvalidOperationException("warm-up failure");
    }
}

public sealed record WarmUpFailingStream : IStreamRequest<string>;

public sealed class WarmUpFailingStreamHandler : IStreamRequestHandler<WarmUpFailingStream, string>
{
    public async IAsyncEnumerable<string> HandleAsync(WarmUpFailingStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        yield return "warm";
        throw new InvalidOperationException("warm-up failure");
    }
}

public sealed record WarmUpIntRequest : IRequest<int>;

public sealed class WarmUpIntRequestHandler : IRequestHandler<WarmUpIntRequest, int>
{
    public Task<int> HandleAsync(WarmUpIntRequest request, CancellationToken cancellationToken = default) => Task.FromResult(1);
}

public sealed record WarmUpFailingIntStream : IStreamRequest<int>;

public sealed class WarmUpFailingIntStreamHandler : IStreamRequestHandler<WarmUpFailingIntStream, int>
{
    public async IAsyncEnumerable<int> HandleAsync(WarmUpFailingIntStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        yield return 1;
        throw new InvalidOperationException("warm-up failure");
    }
}

public sealed record WarmUpIntStream : IStreamRequest<int>;

public sealed class WarmUpIntStreamHandler : IStreamRequestHandler<WarmUpIntStream, int>
{
    public async IAsyncEnumerable<int> HandleAsync(WarmUpIntStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        yield return 1;
    }
}

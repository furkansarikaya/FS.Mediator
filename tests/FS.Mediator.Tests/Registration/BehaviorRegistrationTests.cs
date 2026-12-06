using FS.Mediator.Extensions;
using FS.Mediator.Features.Backpressure.Behaviors.Streaming;
using FS.Mediator.Features.Backpressure.Models.Enums;
using FS.Mediator.Features.Backpressure.Models.Options;
using FS.Mediator.Features.CircuitBreaker.Behaviors;
using FS.Mediator.Features.CircuitBreaker.Behaviors.Streaming;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.ExceptionHandling.Behaviors;
using FS.Mediator.Features.ExceptionHandling.Behaviors.Streaming;
using FS.Mediator.Features.ExceptionHandling.Models.Options;
using FS.Mediator.Features.HealthChecking.Behaviors.Streaming.Diagnostics;
using FS.Mediator.Features.HealthChecking.Models;
using FS.Mediator.Features.HealthChecking.Models.Options;
using FS.Mediator.Features.HealthChecking.Services;
using FS.Mediator.Features.Logging.Behaviors;
using FS.Mediator.Features.Logging.Behaviors.Streaming;
using FS.Mediator.Features.Logging.Models.Options;
using FS.Mediator.Features.Performance.Behaviors;
using FS.Mediator.Features.Performance.Behaviors.Streaming;
using FS.Mediator.Features.Performance.Models.Options;
using FS.Mediator.Features.Processing.Behaviors;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.ResourceManagement.Behaviors;
using FS.Mediator.Features.ResourceManagement.Behaviors.Streaming;
using FS.Mediator.Features.ResourceManagement.Models.Enums;
using FS.Mediator.Features.ResourceManagement.Models.Options;
using FS.Mediator.Features.Retry.Behaviors;
using FS.Mediator.Features.Retry.Behaviors.Streaming;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.Retry.Models.Options;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Timeout.Behaviors;
using FS.Mediator.Features.Timeout.Behaviors.Streaming;
using FS.Mediator.Features.Timeout.Models.Options;
using FS.Mediator.Features.Validation.Behaviors;
using FS.Mediator.Features.Validation.Behaviors.Streaming;
using Microsoft.Extensions.DependencyInjection;
using static FS.Mediator.Tests.Registration.RegistrationAssert;

namespace FS.Mediator.Tests.Registration;

public sealed class RegTestHealthReporter : IStreamHealthReporter
{
    public Task ReportHealthAsync(StreamHealthMetrics metrics, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ReportCriticalIssueAsync(StreamHealthMetrics metrics, HealthWarning warning, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

public class BehaviorRegistrationTests
{
    // ---- Plain behaviors ----

    [Fact]
    public void AddPipelineBehavior_registers_open_generic_transient()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddPipelineBehavior(typeof(OuterBehavior<,>)));
        PipelineBehavior(services, typeof(OuterBehavior<,>));
    }

    [Fact]
    public void AddStreamingPipelineBehavior_registers_open_generic_transient()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddStreamingPipelineBehavior(typeof(StreamTracingBehavior<,>)));
        StreamBehavior(services, typeof(StreamTracingBehavior<,>));
    }

    [Fact]
    public void Option_less_behaviors_register_only_the_behavior()
    {
        var services = new ServiceCollection()
            .AddLoggingBehavior()
            .AddValidationBehavior()
            .AddStreamingValidationBehavior()
            .AddRequestPreProcessorBehavior()
            .AddRequestPostProcessorBehavior();

        PipelineBehavior(services, typeof(LoggingBehavior<,>));
        PipelineBehavior(services, typeof(ValidationBehavior<,>));
        PipelineBehavior(services, typeof(RequestPreProcessorBehavior<,>));
        PipelineBehavior(services, typeof(RequestPostProcessorBehavior<,>));
        StreamBehavior(services, typeof(StreamingValidationBehavior<,>));
        Assert.Equal(5, services.Count);
    }

    [Fact]
    public void Behaviors_are_appended_in_call_order()
    {
        var services = new ServiceCollection()
            .AddValidationBehavior()
            .AddLoggingBehavior()
            .AddRetryBehavior();

        Assert.Equal(
            [typeof(ValidationBehavior<,>), typeof(LoggingBehavior<,>), typeof(RetryBehavior<,>)],
            services.Where(d => d.ServiceType == typeof(IPipelineBehavior<,>)).Select(d => d.ImplementationType));
    }

    // ---- Behaviors with options: defaults and configure delegate ----

    [Fact]
    public void AddRetryBehavior_without_configure_uses_defaults()
    {
        var services = new ServiceCollection().AddRetryBehavior();

        var options = SingleOptions<RetryPolicyOptions>(services);
        Assert.Equal(3, options.MaxRetryAttempts);
        Assert.Equal(TimeSpan.FromSeconds(1), options.InitialDelay);
        Assert.Equal(RetryStrategy.ExponentialBackoff, options.Strategy);
        Assert.Equal(TimeSpan.FromSeconds(30), options.MaxTotalRetryTime);
        PipelineBehavior(services, typeof(RetryBehavior<,>));
    }

    [Fact]
    public void AddRetryBehavior_applies_configure_once()
    {
        var calls = 0;
        var services = new ServiceCollection().AddRetryBehavior(o => { calls++; o.MaxRetryAttempts = 9; });

        Assert.Equal(1, calls);
        Assert.Equal(9, SingleOptions<RetryPolicyOptions>(services).MaxRetryAttempts);
    }

    [Fact]
    public void AddCircuitBreakerBehavior_defaults_and_configure()
    {
        var defaults = SingleOptions<CircuitBreakerOptions>(new ServiceCollection().AddCircuitBreakerBehavior());
        Assert.Equal(50.0, defaults.FailureThresholdPercentage);
        Assert.Equal(5, defaults.MinimumThroughput);

        var services = new ServiceCollection().AddCircuitBreakerBehavior(o => o.TrialRequestCount = 7);
        Assert.Equal(7, SingleOptions<CircuitBreakerOptions>(services).TrialRequestCount);
        PipelineBehavior(services, typeof(CircuitBreakerBehavior<,>));
    }

    [Fact]
    public void AddPerformanceBehavior_defaults_to_500ms_and_accepts_threshold()
    {
        Assert.Equal(500, SingleOptions<PerformanceBehaviorOptions>(new ServiceCollection().AddPerformanceBehavior()).WarningThresholdMs);

        var services = new ServiceCollection().AddPerformanceBehavior(42);
        Assert.Equal(42, SingleOptions<PerformanceBehaviorOptions>(services).WarningThresholdMs);
        PipelineBehavior(services, typeof(PerformanceBehavior<,>));
    }

    [Fact]
    public void AddResourceManagementBehavior_defaults_and_configure()
    {
        var defaults = SingleOptions<ResourceManagementOptions>(new ServiceCollection().AddResourceManagementBehavior());
        Assert.Equal(512_000_000, defaults.MaxMemoryThresholdBytes);

        var services = new ServiceCollection().AddResourceManagementBehavior(o => o.MonitoringIntervalSeconds = 3);
        Assert.Equal(3, SingleOptions<ResourceManagementOptions>(services).MonitoringIntervalSeconds);
        PipelineBehavior(services, typeof(ResourceManagementBehavior<,>));
    }

    [Fact]
    public void AddExceptionHandlingBehavior_defaults_and_configure()
    {
        var defaults = SingleOptions<ExceptionHandlingOptions>(new ServiceCollection().AddExceptionHandlingBehavior());
        Assert.True(defaults.RethrowUnhandledExceptions);

        var services = new ServiceCollection().AddExceptionHandlingBehavior(o => o.RethrowUnhandledExceptions = false);
        Assert.False(SingleOptions<ExceptionHandlingOptions>(services).RethrowUnhandledExceptions);
        PipelineBehavior(services, typeof(ExceptionHandlingBehavior<,>));
    }

    [Fact]
    public void AddTimeoutBehavior_defaults_and_configure()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), SingleOptions<TimeoutOptions>(new ServiceCollection().AddTimeoutBehavior()).DefaultTimeout);

        var services = new ServiceCollection().AddTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromSeconds(3));
        Assert.Equal(TimeSpan.FromSeconds(3), SingleOptions<TimeoutOptions>(services).DefaultTimeout);
        PipelineBehavior(services, typeof(TimeoutBehavior<,>));
    }

    [Fact]
    public void AddStreamingLoggingBehavior_defaults_and_configure()
    {
        Assert.Equal(1000, SingleOptions<StreamingLoggingOptions>(new ServiceCollection().AddStreamingLoggingBehavior()).LogProgressEveryNItems);

        var services = new ServiceCollection().AddStreamingLoggingBehavior(o => o.LogProgressEveryNItems = 5);
        Assert.Equal(5, SingleOptions<StreamingLoggingOptions>(services).LogProgressEveryNItems);
        StreamBehavior(services, typeof(StreamingLoggingBehavior<,>));
    }

    [Fact]
    public void AddStreamingRetryBehavior_defaults_and_configure()
    {
        Assert.Equal(2, SingleOptions<StreamingRetryOptions>(new ServiceCollection().AddStreamingRetryBehavior()).MaxRetryAttempts);

        var services = new ServiceCollection().AddStreamingRetryBehavior(o => o.MaxRetryAttempts = 6);
        Assert.Equal(6, SingleOptions<StreamingRetryOptions>(services).MaxRetryAttempts);
        StreamBehavior(services, typeof(StreamingRetryBehavior<,>));
    }

    [Fact]
    public void AddStreamingCircuitBreakerBehavior_defaults_and_configure()
    {
        Assert.Equal(60.0, SingleOptions<StreamingCircuitBreakerOptions>(new ServiceCollection().AddStreamingCircuitBreakerBehavior()).FailureThresholdPercentage);

        var services = new ServiceCollection().AddStreamingCircuitBreakerBehavior(o => o.MinimumThroughput = 11);
        Assert.Equal(11, SingleOptions<StreamingCircuitBreakerOptions>(services).MinimumThroughput);
        StreamBehavior(services, typeof(StreamingCircuitBreakerBehavior<,>));
    }

    [Fact]
    public void AddStreamingPerformanceBehavior_defaults_and_configure()
    {
        Assert.Equal(5000, SingleOptions<StreamingPerformanceOptions>(new ServiceCollection().AddStreamingPerformanceBehavior()).TimeToFirstItemWarningMs);

        var services = new ServiceCollection().AddStreamingPerformanceBehavior(o => o.TimeToFirstItemWarningMs = 1);
        Assert.Equal(1, SingleOptions<StreamingPerformanceOptions>(services).TimeToFirstItemWarningMs);
        StreamBehavior(services, typeof(StreamingPerformanceBehavior<,>));
    }

    [Fact]
    public void AddStreamingResourceManagementBehavior_defaults_and_configure()
    {
        Assert.Equal(30, SingleOptions<StreamingResourceManagementOptions>(new ServiceCollection().AddStreamingResourceManagementBehavior()).MonitoringIntervalSeconds);

        var services = new ServiceCollection().AddStreamingResourceManagementBehavior(o => o.MonitoringIntervalSeconds = 4);
        Assert.Equal(4, SingleOptions<StreamingResourceManagementOptions>(services).MonitoringIntervalSeconds);
        StreamBehavior(services, typeof(StreamingResourceManagementBehavior<,>));
    }

    [Fact]
    public void AddStreamingBackpressureBehavior_defaults_and_configure()
    {
        Assert.Equal(BackpressureStrategy.Buffer, SingleOptions<BackpressureOptions>(new ServiceCollection().AddStreamingBackpressureBehavior()).Strategy);

        var services = new ServiceCollection().AddStreamingBackpressureBehavior(o => o.Strategy = BackpressureStrategy.Block);
        Assert.Equal(BackpressureStrategy.Block, SingleOptions<BackpressureOptions>(services).Strategy);
        StreamBehavior(services, typeof(StreamingBackpressureBehavior<,>));
    }

    [Fact]
    public void AddStreamingExceptionHandlingBehavior_defaults_and_configure()
    {
        Assert.True(SingleOptions<StreamingExceptionHandlingOptions>(new ServiceCollection().AddStreamingExceptionHandlingBehavior()).LogHandledExceptions);

        var services = new ServiceCollection().AddStreamingExceptionHandlingBehavior(o => o.LogHandledExceptions = false);
        Assert.False(SingleOptions<StreamingExceptionHandlingOptions>(services).LogHandledExceptions);
        StreamBehavior(services, typeof(StreamingExceptionHandlingBehavior<,>));
    }

    [Fact]
    public void AddStreamingTimeoutBehavior_defaults_and_configure()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), SingleOptions<StreamingTimeoutOptions>(new ServiceCollection().AddStreamingTimeoutBehavior()).DefaultTimeout);

        var services = new ServiceCollection().AddStreamingTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromSeconds(8));
        Assert.Equal(TimeSpan.FromSeconds(8), SingleOptions<StreamingTimeoutOptions>(services).DefaultTimeout);
        StreamBehavior(services, typeof(StreamingTimeoutBehavior<,>));
    }

    // ---- Health check overloads ----

    [Fact]
    public void AddStreamingHealthCheckBehavior_registers_default_logging_reporter()
    {
        var services = new ServiceCollection().AddStreamingHealthCheckBehavior();

        var defaults = SingleOptions<HealthCheckBehaviorOptions>(services);
        Assert.Equal(10, defaults.HealthCheckIntervalSeconds);
        var reporter = Assert.Single(services, d => d.ServiceType == typeof(IStreamHealthReporter));
        Assert.Equal(typeof(LoggingHealthReporter), reporter.ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, reporter.Lifetime);
        StreamBehavior(services, typeof(HealthCheckBehavior<,>));
    }

    [Fact]
    public void AddStreamingHealthCheckBehavior_keeps_a_reporter_registered_earlier()
    {
        var services = new ServiceCollection()
            .AddSingleton<IStreamHealthReporter, RegTestHealthReporter>()
            .AddStreamingHealthCheckBehavior(o => o.HealthCheckIntervalSeconds = 1);

        var reporter = Assert.Single(services, d => d.ServiceType == typeof(IStreamHealthReporter));
        Assert.Equal(typeof(RegTestHealthReporter), reporter.ImplementationType);
        Assert.Equal(1, SingleOptions<HealthCheckBehaviorOptions>(services).HealthCheckIntervalSeconds);
    }

    [Fact]
    public void AddStreamingHealthCheckBehavior_generic_registers_custom_reporter_with_default_scoped_lifetime()
    {
        var services = new ServiceCollection().AddStreamingHealthCheckBehavior<RegTestHealthReporter>();

        var reporter = Assert.Single(services, d => d.ServiceType == typeof(IStreamHealthReporter));
        Assert.Equal(typeof(RegTestHealthReporter), reporter.ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, reporter.Lifetime);
        Assert.Equal(10, SingleOptions<HealthCheckBehaviorOptions>(services).HealthCheckIntervalSeconds);
        StreamBehavior(services, typeof(HealthCheckBehavior<,>));
    }

    [Fact]
    public void AddStreamingHealthCheckBehavior_generic_honours_configure_and_lifetime()
    {
        var services = new ServiceCollection().AddStreamingHealthCheckBehavior<RegTestHealthReporter>(
            o => o.MaximumErrorRate = 0.5, ServiceLifetime.Singleton);

        var reporter = Assert.Single(services, d => d.ServiceType == typeof(IStreamHealthReporter));
        Assert.Equal(ServiceLifetime.Singleton, reporter.Lifetime);
        Assert.Equal(0.5, SingleOptions<HealthCheckBehaviorOptions>(services).MaximumErrorRate);
    }

    [Fact]
    public void AddStreamingHealthCheckBehavior_factory_registers_the_factory()
    {
        Func<IServiceProvider, IStreamHealthReporter> factory = _ => new RegTestHealthReporter();

        var services = new ServiceCollection().AddStreamingHealthCheckBehavior(factory);

        var reporter = Assert.Single(services, d => d.ServiceType == typeof(IStreamHealthReporter));
        Assert.Same(factory, reporter.ImplementationFactory);
        Assert.Equal(ServiceLifetime.Scoped, reporter.Lifetime);
        Assert.Equal(10, SingleOptions<HealthCheckBehaviorOptions>(services).HealthCheckIntervalSeconds);
        StreamBehavior(services, typeof(HealthCheckBehavior<,>));
    }

    [Fact]
    public void AddStreamingHealthCheckBehavior_factory_honours_configure_and_lifetime()
    {
        var services = new ServiceCollection().AddStreamingHealthCheckBehavior(
            _ => new RegTestHealthReporter(), o => o.StallDetectionThresholdSeconds = 2, ServiceLifetime.Transient);

        var reporter = Assert.Single(services, d => d.ServiceType == typeof(IStreamHealthReporter));
        Assert.Equal(ServiceLifetime.Transient, reporter.Lifetime);
        Assert.Equal(2, SingleOptions<HealthCheckBehaviorOptions>(services).StallDetectionThresholdSeconds);

        using var provider = services.BuildServiceProvider();
        Assert.IsType<RegTestHealthReporter>(provider.GetRequiredService<IStreamHealthReporter>());
    }

    // ---- Every registered behavior can actually be constructed by the container ----

    [Fact]
    public void All_behaviors_resolve_for_a_concrete_request()
    {
        var host = Infrastructure.TestHost.Build(s => s
            .AddLoggingBehavior()
            .AddValidationBehavior()
            .AddRetryBehavior()
            .AddCircuitBreakerBehavior()
            .AddPerformanceBehavior()
            .AddResourceManagementBehavior()
            .AddExceptionHandlingBehavior()
            .AddTimeoutBehavior()
            .AddRequestPreProcessorBehavior()
            .AddRequestPostProcessorBehavior()
            .AddStreamingValidationBehavior()
            .AddStreamingExceptionHandlingBehavior()
            .AddStreamingTimeoutBehavior()
            .AddStreamingPlatinumPackage());

        Assert.Equal(10, host.Services.GetServices<IPipelineBehavior<RegScanRequest, string>>().Count());
        Assert.Equal(10, host.Services.GetServices<IStreamPipelineBehavior<RegScanStream, int>>().Count());
    }
}

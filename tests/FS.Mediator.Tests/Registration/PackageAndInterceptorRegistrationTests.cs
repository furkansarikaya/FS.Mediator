using FS.Mediator.Extensions;
using FS.Mediator.Features.Backpressure.Behaviors.Streaming;
using FS.Mediator.Features.Backpressure.Models.Enums;
using FS.Mediator.Features.Backpressure.Models.Options;
using FS.Mediator.Features.CircuitBreaker.Behaviors.Streaming;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.HealthChecking.Behaviors.Streaming.Diagnostics;
using FS.Mediator.Features.HealthChecking.Models.Options;
using FS.Mediator.Features.Logging.Behaviors.Streaming;
using FS.Mediator.Features.Logging.Models.Options;
using FS.Mediator.Features.Performance.Behaviors.Streaming;
using FS.Mediator.Features.Performance.Models.Options;
using FS.Mediator.Features.RequestHandling.Interceptors;
using FS.Mediator.Features.ResourceManagement.Behaviors.Streaming;
using FS.Mediator.Features.ResourceManagement.Models.Enums;
using FS.Mediator.Features.ResourceManagement.Models.Options;
using FS.Mediator.Features.Retry.Behaviors.Streaming;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.Retry.Models.Options;
using Microsoft.Extensions.DependencyInjection;
using static FS.Mediator.Tests.Registration.RegistrationAssert;

namespace FS.Mediator.Tests.Registration;

public class PackageRegistrationTests
{
    [Fact]
    public void Resilience_package_registers_logging_retry_breaker_performance_in_order()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddStreamingResiliencePackage());

        Assert.Equal(
            [typeof(StreamingLoggingBehavior<,>), typeof(StreamingRetryBehavior<,>), typeof(StreamingCircuitBreakerBehavior<,>), typeof(StreamingPerformanceBehavior<,>)],
            StreamBehaviors(services));
        Assert.All(services.Where(d => d.ServiceType.Name.StartsWith("IStreamPipelineBehavior")), d => Assert.Equal(ServiceLifetime.Transient, d.Lifetime));

        var logging = SingleOptions<StreamingLoggingOptions>(services);
        Assert.Equal((1000, 30, true), (logging.LogProgressEveryNItems, logging.LogProgressEveryNSeconds, logging.LogDetailedMetrics));

        var retry = SingleOptions<StreamingRetryOptions>(services);
        Assert.Equal(2, retry.MaxRetryAttempts);
        Assert.Equal(TimeSpan.FromSeconds(2), retry.InitialDelay);
        Assert.Equal(RetryStrategy.ExponentialBackoff, retry.RetryStrategy);
        Assert.Equal(TimeSpan.FromMinutes(5), retry.MaxTotalRetryTime);

        var breaker = SingleOptions<StreamingCircuitBreakerOptions>(services);
        Assert.Equal(60.0, breaker.FailureThresholdPercentage);
        Assert.Equal(3, breaker.MinimumThroughput);
        Assert.Equal(TimeSpan.FromMinutes(5), breaker.SamplingDuration);
        Assert.Equal(TimeSpan.FromMinutes(2), breaker.DurationOfBreak);

        var performance = SingleOptions<StreamingPerformanceOptions>(services);
        Assert.Equal((5000, 10.0, 30), (performance.TimeToFirstItemWarningMs, performance.MinimumThroughputItemsPerSecond, performance.ThroughputCheckIntervalSeconds));
    }

    [Fact]
    public void Platinum_package_registers_all_seven_streaming_behaviors_in_order()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddStreamingPlatinumPackage());

        Assert.Equal(
            [
                typeof(StreamingResourceManagementBehavior<,>),
                typeof(StreamingBackpressureBehavior<,>),
                typeof(HealthCheckBehavior<,>),
                typeof(StreamingPerformanceBehavior<,>),
                typeof(StreamingRetryBehavior<,>),
                typeof(StreamingCircuitBreakerBehavior<,>),
                typeof(StreamingLoggingBehavior<,>),
            ],
            StreamBehaviors(services));

        var performance = SingleOptions<StreamingPerformanceOptions>(services);
        Assert.Equal((3000, 50.0, 20, true),
            (performance.TimeToFirstItemWarningMs, performance.MinimumThroughputItemsPerSecond, performance.ThroughputCheckIntervalSeconds, performance.CollectMemoryMetrics));

        var retry = SingleOptions<StreamingRetryOptions>(services);
        Assert.Equal(2, retry.MaxRetryAttempts);
        Assert.Equal(TimeSpan.FromSeconds(1), retry.InitialDelay);
        Assert.Equal(RetryStrategy.ExponentialBackoff, retry.RetryStrategy);
        Assert.Equal(TimeSpan.FromMinutes(3), retry.MaxTotalRetryTime);

        var breaker = SingleOptions<StreamingCircuitBreakerOptions>(services);
        Assert.Equal(50.0, breaker.FailureThresholdPercentage);
        Assert.Equal(3, breaker.MinimumThroughput);
        Assert.Equal(TimeSpan.FromMinutes(3), breaker.SamplingDuration);
        Assert.Equal(TimeSpan.FromMinutes(1), breaker.DurationOfBreak);

        var logging = SingleOptions<StreamingLoggingOptions>(services);
        Assert.Equal((2500, 45, true), (logging.LogProgressEveryNItems, logging.LogProgressEveryNSeconds, logging.LogDetailedMetrics));

        // Health check uses the DataProcessing preset.
        var health = SingleOptions<HealthCheckBehaviorOptions>(services);
        Assert.Equal((30, 120, true), (health.HealthCheckIntervalSeconds, health.StallDetectionThresholdSeconds, health.IncludeDetailedMemoryStats));
    }

    [Fact]
    public void Platinum_package_defaults_to_balanced_resource_and_backpressure_presets()
    {
        var services = new ServiceCollection().AddStreamingPlatinumPackage();

        var resource = SingleOptions<StreamingResourceManagementOptions>(services);
        Assert.Equal(ResourceCleanupStrategy.Balanced, resource.CleanupStrategy);
        Assert.True(resource.AutoTriggerGarbageCollection);

        var backpressure = SingleOptions<BackpressureOptions>(services);
        Assert.Equal(BackpressureStrategy.Buffer, backpressure.Strategy);
        Assert.Equal(0.5, backpressure.LowWaterMarkThreshold);
    }

    [Fact]
    public void Platinum_package_passes_custom_presets_through()
    {
        var services = new ServiceCollection().AddStreamingPlatinumPackage(ResourceManagementPreset.MemoryConstrained, BackpressurePreset.RealTime);

        var resource = SingleOptions<StreamingResourceManagementOptions>(services);
        Assert.Equal(ResourceCleanupStrategy.Aggressive, resource.CleanupStrategy);
        Assert.Equal(256_000_000, resource.MaxMemoryThresholdBytes);

        var backpressure = SingleOptions<BackpressureOptions>(services);
        Assert.Equal(BackpressureStrategy.Drop, backpressure.Strategy);
        Assert.Equal(10, backpressure.MeasurementWindowSeconds);
    }
}

public class InterceptorRegistrationTests
{
    [Fact]
    public void AddRequestInterceptor_registers_scoped_by_default()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddRequestInterceptor<RegScanRequest, string, RegScanInterceptor>());

        var descriptor = Assert.Single(services);
        Assert.Equal(typeof(IRequestInterceptor<RegScanRequest, string>), descriptor.ServiceType);
        Assert.Equal(typeof(RegScanInterceptor), descriptor.ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
    }

    [Fact]
    public void AddRequestInterceptor_honours_lifetime()
    {
        var services = new ServiceCollection().AddRequestInterceptor<RegScanRequest, string, RegScanInterceptor>(ServiceLifetime.Singleton);

        Assert.Equal(ServiceLifetime.Singleton, Assert.Single(services).Lifetime);
    }

    [Fact]
    public void AddRequestInterceptor_factory_registers_the_factory()
    {
        var instance = new RegScanInterceptor();
        var services = new ServiceCollection();

        Assert.Same(services, services.AddRequestInterceptor<RegScanRequest, string, RegScanInterceptor>(_ => instance));

        var descriptor = Assert.Single(services);
        Assert.Equal(typeof(IRequestInterceptor<RegScanRequest, string>), descriptor.ServiceType);
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Same(instance, scope.ServiceProvider.GetRequiredService<IRequestInterceptor<RegScanRequest, string>>());
    }

    [Fact]
    public void AddRequestInterceptor_factory_honours_lifetime()
    {
        var services = new ServiceCollection()
            .AddRequestInterceptor<RegScanRequest, string, RegScanInterceptor>(_ => new RegScanInterceptor(), ServiceLifetime.Transient);

        Assert.Equal(ServiceLifetime.Transient, Assert.Single(services).Lifetime);
    }

    [Fact]
    public void AddResponseInterceptor_registers_scoped_by_default()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddResponseInterceptor<RegScanRequest, string, RegScanInterceptor>());

        var descriptor = Assert.Single(services);
        Assert.Equal(typeof(IResponseInterceptor<RegScanRequest, string>), descriptor.ServiceType);
        Assert.Equal(typeof(RegScanInterceptor), descriptor.ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
    }

    [Fact]
    public void AddResponseInterceptor_honours_lifetime()
    {
        var services = new ServiceCollection().AddResponseInterceptor<RegScanRequest, string, RegScanInterceptor>(ServiceLifetime.Transient);

        Assert.Equal(ServiceLifetime.Transient, Assert.Single(services).Lifetime);
    }

    [Fact]
    public void AddResponseInterceptor_factory_registers_the_factory()
    {
        var instance = new RegScanInterceptor();
        var services = new ServiceCollection();

        Assert.Same(services, services.AddResponseInterceptor<RegScanRequest, string, RegScanInterceptor>(_ => instance, ServiceLifetime.Singleton));

        var descriptor = Assert.Single(services);
        Assert.Equal(typeof(IResponseInterceptor<RegScanRequest, string>), descriptor.ServiceType);
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        using var provider = services.BuildServiceProvider();
        Assert.Same(instance, provider.GetRequiredService<IResponseInterceptor<RegScanRequest, string>>());
    }

    [Fact]
    public void AddResponseInterceptor_factory_defaults_to_scoped()
    {
        var services = new ServiceCollection().AddResponseInterceptor<RegScanRequest, string, RegScanInterceptor>(_ => new RegScanInterceptor());

        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(services).Lifetime);
    }

    [Fact]
    public void AddGlobalRequestInterceptor_registers_with_given_lifetime()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddGlobalRequestInterceptor<RegAbstractGlobalInterceptor>());
        services.AddGlobalRequestInterceptor<RegAbstractGlobalInterceptor>(ServiceLifetime.Singleton);

        Assert.All(services, d =>
        {
            Assert.Equal(typeof(IGlobalRequestInterceptor), d.ServiceType);
            Assert.Equal(typeof(RegAbstractGlobalInterceptor), d.ImplementationType);
        });
        Assert.Equal([ServiceLifetime.Scoped, ServiceLifetime.Singleton], services.Select(d => d.Lifetime));
    }

    [Fact]
    public void AddGlobalResponseInterceptor_registers_with_given_lifetime()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddGlobalResponseInterceptor<RegAbstractGlobalInterceptor>());
        services.AddGlobalResponseInterceptor<RegAbstractGlobalInterceptor>(ServiceLifetime.Transient);

        Assert.All(services, d =>
        {
            Assert.Equal(typeof(IGlobalResponseInterceptor), d.ServiceType);
            Assert.Equal(typeof(RegAbstractGlobalInterceptor), d.ImplementationType);
        });
        Assert.Equal([ServiceLifetime.Scoped, ServiceLifetime.Transient], services.Select(d => d.Lifetime));
    }
}

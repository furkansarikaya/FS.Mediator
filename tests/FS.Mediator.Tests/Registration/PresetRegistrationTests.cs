using System.Net.Http;
using System.Net.Sockets;
using FS.Mediator.Extensions;
using FS.Mediator.Features.Backpressure.Behaviors.Streaming;
using FS.Mediator.Features.Backpressure.Models.Enums;
using FS.Mediator.Features.Backpressure.Models.Options;
using FS.Mediator.Features.CircuitBreaker.Behaviors;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.HealthChecking.Behaviors.Streaming.Diagnostics;
using FS.Mediator.Features.HealthChecking.Models.Enums;
using FS.Mediator.Features.HealthChecking.Models.Options;
using FS.Mediator.Features.HealthChecking.Services;
using FS.Mediator.Features.ResourceManagement.Behaviors;
using FS.Mediator.Features.ResourceManagement.Behaviors.Streaming;
using FS.Mediator.Features.ResourceManagement.Models.Enums;
using FS.Mediator.Features.ResourceManagement.Models.Options;
using FS.Mediator.Features.Retry.Behaviors;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.Retry.Models.Options;
using FS.Mediator.Features.Timeout.Behaviors;
using FS.Mediator.Features.Timeout.Exceptions;
using FS.Mediator.Features.Timeout.Behaviors.Streaming;
using FS.Mediator.Features.Timeout.Models.Enums;
using FS.Mediator.Features.Timeout.Models.Options;
using Microsoft.Extensions.DependencyInjection;
using static FS.Mediator.Tests.Registration.RegistrationAssert;

namespace FS.Mediator.Tests.Registration;

// Exception types whose names drive the name-based preset predicates.
public class FakeConnectionLostException : Exception;
public class FakeDeadLockDetectedException : Exception;
public class FakeDeadlockVictimException : Exception;
public class FakeDEADLOCKException : Exception;
public class FakeBusinessRuleException : Exception;
public class FakeValidationFailedException : Exception;

/// <summary>
/// Every preset arm (and the fallback arm reached by an undefined enum value) must write exactly the options
/// the preset documents. Undefined values fall back to the plain defaults; none of them throws.
/// </summary>
public class PresetRegistrationTests
{
    private const int Undefined = 999;

    // ---- Retry ----

    [Theory]
    [InlineData(RetryPreset.Conservative, 2, 500, RetryStrategy.FixedDelay, 10_000)]
    [InlineData(RetryPreset.Aggressive, 5, 200, RetryStrategy.ExponentialBackoffWithJitter, 120_000)]
    [InlineData(RetryPreset.Database, 3, 1_000, RetryStrategy.ExponentialBackoff, 30_000)]
    [InlineData(RetryPreset.HttpApi, 4, 750, RetryStrategy.ExponentialBackoffWithJitter, 45_000)]
    [InlineData((RetryPreset)Undefined, 3, 1_000, RetryStrategy.ExponentialBackoff, 30_000)]
    public void Retry_preset_writes_expected_options(RetryPreset preset, int attempts, int initialDelayMs, RetryStrategy strategy, int maxTotalMs)
    {
        var services = new ServiceCollection().AddRetryBehavior(preset);

        var options = SingleOptions<RetryPolicyOptions>(services);
        Assert.Equal(attempts, options.MaxRetryAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(initialDelayMs), options.InitialDelay);
        Assert.Equal(strategy, options.Strategy);
        Assert.Equal(TimeSpan.FromMilliseconds(maxTotalMs), options.MaxTotalRetryTime);
        PipelineBehavior(services, typeof(RetryBehavior<,>));
    }

    [Theory]
    [InlineData(RetryPreset.Conservative)]
    [InlineData(RetryPreset.Aggressive)]
    [InlineData((RetryPreset)Undefined)]
    public void Retry_presets_without_predicate_keep_the_default_predicate(RetryPreset preset)
    {
        var options = SingleOptions<RetryPolicyOptions>(new ServiceCollection().AddRetryBehavior(preset));

        Assert.Equal(new RetryPolicyOptions().ShouldRetryPredicate, options.ShouldRetryPredicate);
    }

    public static TheoryData<Exception, bool> DatabaseRetryCases => new()
    {
        { new TimeoutException(), true },                         // type name contains "Timeout"
        { new FakeConnectionLostException(), true },              // type name contains "Connection"
        { new FakeDeadLockDetectedException(), true },            // type name contains "DeadLock"
        { new FakeDeadlockVictimException(), true },              // type name match is case-insensitive
        { new FakeDEADLOCKException(), true },
        { new InvalidOperationException("Deadlock found when trying to get lock"), true }, // message, case-insensitive
        { new InvalidOperationException("query TIMEOUT"), true }, // message, case-insensitive
        { new InvalidOperationException("constraint"), false },
    };

    [Theory]
    [MemberData(nameof(DatabaseRetryCases))]
    public void Retry_database_predicate_retries_transient_database_errors(Exception exception, bool expected)
    {
        var options = SingleOptions<RetryPolicyOptions>(new ServiceCollection().AddRetryBehavior(RetryPreset.Database));

        Assert.Equal(expected, options.ShouldRetryPredicate(exception));
    }

    public static TheoryData<Exception, bool> HttpApiRetryCases => new()
    {
        { new HttpRequestException(), true },
        { new TaskCanceledException(), true },
        { new SocketException(), true },
        { new TimeoutException("timed out"), true },
        // The timeout behavior's exception: a timed-out HTTP call is the canonical transient failure
        { new MediatorTimeoutException(typeof(string), TimeSpan.FromSeconds(15)), true },
        { new InvalidOperationException("Gateway Timeout"), true },
        { new InvalidOperationException("status 503"), true },
        { new InvalidOperationException("status 502"), true },
        { new InvalidOperationException("status 500"), false },
    };

    [Theory]
    [MemberData(nameof(HttpApiRetryCases))]
    public void Retry_http_predicate_retries_transient_http_errors(Exception exception, bool expected)
    {
        var options = SingleOptions<RetryPolicyOptions>(new ServiceCollection().AddRetryBehavior(RetryPreset.HttpApi));

        Assert.Equal(expected, options.ShouldRetryPredicate(exception));
    }

    // ---- Circuit breaker ----

    [Theory]
    [InlineData(CircuitBreakerPreset.Sensitive, 30.0, 3, 30, 15, 2)]
    [InlineData(CircuitBreakerPreset.Balanced, 50.0, 5, 60, 30, 3)]
    [InlineData(CircuitBreakerPreset.Resilient, 70.0, 10, 120, 60, 5)]
    [InlineData(CircuitBreakerPreset.Database, 40.0, 5, 60, 45, 2)]
    [InlineData(CircuitBreakerPreset.ExternalApi, 60.0, 8, 180, 60, 3)]
    [InlineData((CircuitBreakerPreset)Undefined, 50.0, 5, 60, 30, 3)]
    public void CircuitBreaker_preset_writes_expected_options(CircuitBreakerPreset preset, double failurePct, int minThroughput,
        int samplingSeconds, int breakSeconds, int trialCount)
    {
        var services = new ServiceCollection().AddCircuitBreakerBehavior(preset);

        var options = SingleOptions<CircuitBreakerOptions>(services);
        Assert.Equal(failurePct, options.FailureThresholdPercentage);
        Assert.Equal(minThroughput, options.MinimumThroughput);
        Assert.Equal(TimeSpan.FromSeconds(samplingSeconds), options.SamplingDuration);
        Assert.Equal(TimeSpan.FromSeconds(breakSeconds), options.DurationOfBreak);
        Assert.Equal(trialCount, options.TrialRequestCount);
        PipelineBehavior(services, typeof(CircuitBreakerBehavior<,>));
    }

    [Theory]
    [InlineData(CircuitBreakerPreset.Sensitive)]
    [InlineData(CircuitBreakerPreset.Balanced)]
    [InlineData(CircuitBreakerPreset.Resilient)]
    [InlineData((CircuitBreakerPreset)Undefined)]
    public void CircuitBreaker_presets_without_predicate_count_every_exception(CircuitBreakerPreset preset)
    {
        var options = SingleOptions<CircuitBreakerOptions>(new ServiceCollection().AddCircuitBreakerBehavior(preset));

        Assert.True(options.ShouldCountAsFailure(new ArgumentException()));
        Assert.True(options.ShouldCountAsFailure(new FakeBusinessRuleException()));
    }

    public static TheoryData<Exception, bool> DatabaseBreakerCases => new()
    {
        { new FakeBusinessRuleException(), false },
        { new FakeValidationFailedException(), false },
        { new ArgumentNullException(), false },  // ArgumentException hierarchy
        { new TimeoutException(), true },
    };

    [Theory]
    [MemberData(nameof(DatabaseBreakerCases))]
    public void CircuitBreaker_database_predicate_ignores_business_and_argument_errors(Exception exception, bool expected)
    {
        var options = SingleOptions<CircuitBreakerOptions>(new ServiceCollection().AddCircuitBreakerBehavior(CircuitBreakerPreset.Database));

        Assert.Equal(expected, options.ShouldCountAsFailure(exception));
    }

    [Theory]
    [InlineData("HTTP 400 Bad Request", false)]
    [InlineData("HTTP 401 Unauthorized", false)]
    [InlineData("HTTP 403 Forbidden", false)]
    [InlineData("HTTP 404 Not Found", false)]
    [InlineData("HTTP 500 Internal Server Error", true)]
    public void CircuitBreaker_external_api_predicate_ignores_client_errors(string message, bool expected)
    {
        var options = SingleOptions<CircuitBreakerOptions>(new ServiceCollection().AddCircuitBreakerBehavior(CircuitBreakerPreset.ExternalApi));

        Assert.Equal(expected, options.ShouldCountAsFailure(new HttpRequestException(message)));
    }

    // ---- Timeout (regular and streaming share presets) ----

    [Theory]
    [InlineData(TimeoutPreset.QuickResponse, 5)]
    [InlineData(TimeoutPreset.Standard, 30)]
    [InlineData(TimeoutPreset.LongRunning, 120)]
    [InlineData(TimeoutPreset.Batch, 600)]
    [InlineData(TimeoutPreset.ExternalApi, 15)]
    [InlineData((TimeoutPreset)Undefined, 30)]
    public void Timeout_preset_writes_expected_timeout(TimeoutPreset preset, int seconds)
    {
        var services = new ServiceCollection().AddTimeoutBehavior(preset);

        Assert.Equal(TimeSpan.FromSeconds(seconds), SingleOptions<TimeoutOptions>(services).DefaultTimeout);
        PipelineBehavior(services, typeof(TimeoutBehavior<,>));
    }

    [Theory]
    [InlineData(TimeoutPreset.QuickResponse, 5)]
    [InlineData(TimeoutPreset.Standard, 30)]
    [InlineData(TimeoutPreset.LongRunning, 120)]
    [InlineData(TimeoutPreset.Batch, 600)]
    [InlineData(TimeoutPreset.ExternalApi, 15)]
    [InlineData((TimeoutPreset)Undefined, 30)]
    public void Streaming_timeout_preset_writes_expected_timeout(TimeoutPreset preset, int seconds)
    {
        var services = new ServiceCollection().AddStreamingTimeoutBehavior(preset);

        Assert.Equal(TimeSpan.FromSeconds(seconds), SingleOptions<StreamingTimeoutOptions>(services).DefaultTimeout);
        StreamBehavior(services, typeof(StreamingTimeoutBehavior<,>));
    }

    // ---- Health check ----

    [Theory]
    [InlineData(HealthCheckPreset.HighPerformance, 5, 10, 1000.0, 50_000_000L, 0.01, true, false)]
    [InlineData(HealthCheckPreset.DataProcessing, 30, 120, 50.0, 200_000_000L, 0.05, false, true)]
    [InlineData(HealthCheckPreset.LongRunning, 60, 300, 10.0, 500_000_000L, 0.1, false, true)]
    [InlineData(HealthCheckPreset.RealTime, 2, 5, 100.0, 25_000_000L, 0.001, true, false)]
    [InlineData(HealthCheckPreset.Development, 10, 30, 1.0, 100_000_000L, 0.2, false, true)]
    [InlineData((HealthCheckPreset)Undefined, 10, 30, 1.0, 100_000_000L, 0.1, false, false)]
    public void HealthCheck_preset_writes_expected_options(HealthCheckPreset preset, int intervalSeconds, int stallSeconds,
        double minThroughput, long memoryGrowth, double maxErrorRate, bool autoGc, bool detailedMemory)
    {
        var services = new ServiceCollection().AddStreamingHealthCheckBehavior(preset);

        var options = SingleOptions<HealthCheckBehaviorOptions>(services);
        Assert.Equal(intervalSeconds, options.HealthCheckIntervalSeconds);
        Assert.Equal(stallSeconds, options.StallDetectionThresholdSeconds);
        Assert.Equal(minThroughput, options.MinimumThroughputItemsPerSecond);
        Assert.Equal(memoryGrowth, options.MemoryGrowthThresholdBytes);
        Assert.Equal(maxErrorRate, options.MaximumErrorRate);
        Assert.Equal(autoGc, options.AutoTriggerGarbageCollection);
        Assert.Equal(detailedMemory, options.IncludeDetailedMemoryStats);
        Assert.Equal(typeof(LoggingHealthReporter), Assert.Single(services, d => d.ServiceType == typeof(IStreamHealthReporter)).ImplementationType);
        StreamBehavior(services, typeof(HealthCheckBehavior<,>));
    }

    // ---- Resource management (regular and streaming share presets) ----

    public static TheoryData<ResourceManagementPreset, ResourceManagementOptions> ResourcePresets => new()
    {
        {
            ResourceManagementPreset.MemoryConstrained, new ResourceManagementOptions
            {
                MaxMemoryThresholdBytes = 256_000_000, MemoryGrowthRateThresholdBytesPerSecond = 5_000_000,
                AutoTriggerGarbageCollection = true, ForceFullGarbageCollection = true, MonitoringIntervalSeconds = 15,
                CleanupStrategy = ResourceCleanupStrategy.Aggressive, CollectDetailedMemoryStats = false,
            }
        },
        {
            ResourceManagementPreset.HighPerformance, new ResourceManagementOptions
            {
                MaxMemoryThresholdBytes = 1_000_000_000, MemoryGrowthRateThresholdBytesPerSecond = 50_000_000,
                AutoTriggerGarbageCollection = false, ForceFullGarbageCollection = false, MonitoringIntervalSeconds = 60,
                CleanupStrategy = ResourceCleanupStrategy.Conservative, CollectDetailedMemoryStats = false,
            }
        },
        {
            ResourceManagementPreset.Balanced, new ResourceManagementOptions
            {
                MaxMemoryThresholdBytes = 512_000_000, MemoryGrowthRateThresholdBytesPerSecond = 10_000_000,
                AutoTriggerGarbageCollection = true, ForceFullGarbageCollection = false, MonitoringIntervalSeconds = 30,
                CleanupStrategy = ResourceCleanupStrategy.Balanced, CollectDetailedMemoryStats = false,
            }
        },
        {
            ResourceManagementPreset.Development, new ResourceManagementOptions
            {
                MaxMemoryThresholdBytes = 2_000_000_000, MemoryGrowthRateThresholdBytesPerSecond = 100_000_000,
                AutoTriggerGarbageCollection = false, ForceFullGarbageCollection = false, MonitoringIntervalSeconds = 10,
                CleanupStrategy = ResourceCleanupStrategy.Conservative, CollectDetailedMemoryStats = true,
            }
        },
        { (ResourceManagementPreset)Undefined, new ResourceManagementOptions() },
    };

    [Theory]
    [MemberData(nameof(ResourcePresets))]
    public void ResourceManagement_preset_writes_expected_options(ResourceManagementPreset preset, ResourceManagementOptions expected)
    {
        var services = new ServiceCollection().AddResourceManagementBehavior(preset);

        AssertResourceOptions(expected, SingleOptions<ResourceManagementOptions>(services));
        PipelineBehavior(services, typeof(ResourceManagementBehavior<,>));
    }

    [Theory]
    [MemberData(nameof(ResourcePresets))]
    public void Streaming_resource_management_preset_writes_expected_options(ResourceManagementPreset preset, ResourceManagementOptions expected)
    {
        var services = new ServiceCollection().AddStreamingResourceManagementBehavior(preset);

        AssertResourceOptions(expected, SingleOptions<StreamingResourceManagementOptions>(services));
        StreamBehavior(services, typeof(StreamingResourceManagementBehavior<,>));
    }

    private static void AssertResourceOptions(ResourceManagementOptions expected, ResourceManagementOptions actual)
    {
        Assert.Equal(expected.MaxMemoryThresholdBytes, actual.MaxMemoryThresholdBytes);
        Assert.Equal(expected.MemoryGrowthRateThresholdBytesPerSecond, actual.MemoryGrowthRateThresholdBytesPerSecond);
        Assert.Equal(expected.AutoTriggerGarbageCollection, actual.AutoTriggerGarbageCollection);
        Assert.Equal(expected.ForceFullGarbageCollection, actual.ForceFullGarbageCollection);
        Assert.Equal(expected.MonitoringIntervalSeconds, actual.MonitoringIntervalSeconds);
        Assert.Equal(expected.CleanupStrategy, actual.CleanupStrategy);
        Assert.Equal(expected.CollectDetailedMemoryStats, actual.CollectDetailedMemoryStats);
    }

    // ---- Backpressure ----

    public static TheoryData<BackpressurePreset, BackpressureOptions> BackpressurePresets => new()
    {
        {
            BackpressurePreset.NoDataLoss, new BackpressureOptions
            {
                Strategy = BackpressureStrategy.Throttle, MaxBufferSize = 50_000, HighWaterMarkThreshold = 0.9,
                LowWaterMarkThreshold = 0.3, MaxThrottleDelayMs = 5000, CollectDetailedMetrics = true,
            }
        },
        {
            BackpressurePreset.HighThroughput, new BackpressureOptions
            {
                Strategy = BackpressureStrategy.Drop, MaxBufferSize = 10_000, HighWaterMarkThreshold = 0.7,
                LowWaterMarkThreshold = 0.3, PreferNewerItems = true, CollectDetailedMetrics = true,
            }
        },
        {
            BackpressurePreset.MemoryConstrained, new BackpressureOptions
            {
                Strategy = BackpressureStrategy.Sample, MaxBufferSize = 1_000, HighWaterMarkThreshold = 0.5,
                LowWaterMarkThreshold = 0.2, SampleRate = 2, CollectDetailedMetrics = false,
            }
        },
        {
            BackpressurePreset.RealTime, new BackpressureOptions
            {
                Strategy = BackpressureStrategy.Drop, MaxBufferSize = 5_000, HighWaterMarkThreshold = 0.6,
                LowWaterMarkThreshold = 0.2, PreferNewerItems = true, CollectDetailedMetrics = true,
            }
        },
        {
            BackpressurePreset.Analytics, new BackpressureOptions
            {
                Strategy = BackpressureStrategy.Sample, MaxBufferSize = 25_000, HighWaterMarkThreshold = 0.8,
                LowWaterMarkThreshold = 0.4, SampleRate = 10, CollectDetailedMetrics = true,
            }
        },
        {
            BackpressurePreset.Balanced, new BackpressureOptions
            {
                Strategy = BackpressureStrategy.Buffer, MaxBufferSize = 10_000, HighWaterMarkThreshold = 0.8,
                LowWaterMarkThreshold = 0.5, CollectDetailedMetrics = true,
            }
        },
        { (BackpressurePreset)Undefined, new BackpressureOptions() },
    };

    [Theory]
    [MemberData(nameof(BackpressurePresets))]
    public void Backpressure_preset_writes_expected_options(BackpressurePreset preset, BackpressureOptions expected)
    {
        var services = new ServiceCollection().AddStreamingBackpressureBehavior(preset);

        var actual = SingleOptions<BackpressureOptions>(services);
        Assert.Equal(expected.Strategy, actual.Strategy);
        Assert.Equal(expected.MaxBufferSize, actual.MaxBufferSize);
        Assert.Equal(expected.HighWaterMarkThreshold, actual.HighWaterMarkThreshold);
        Assert.Equal(expected.LowWaterMarkThreshold, actual.LowWaterMarkThreshold);
        Assert.Equal(expected.MaxThrottleDelayMs, actual.MaxThrottleDelayMs);
        Assert.Equal(expected.SampleRate, actual.SampleRate);
        Assert.Equal(expected.PreferNewerItems, actual.PreferNewerItems);
        Assert.Equal(expected.CollectDetailedMetrics, actual.CollectDetailedMetrics);
        Assert.Null(actual.CustomBackpressureTrigger);
        Assert.Null(actual.CustomBackpressureHandler);
        StreamBehavior(services, typeof(StreamingBackpressureBehavior<,>));
    }
}

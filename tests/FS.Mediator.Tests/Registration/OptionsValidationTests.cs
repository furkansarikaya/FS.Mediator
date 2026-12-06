using FS.Mediator.Extensions;
using FS.Mediator.Features.CircuitBreaker.Behaviors;
using FS.Mediator.Features.CircuitBreaker.Behaviors.Streaming;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.HealthChecking.Behaviors.Streaming.Diagnostics;
using FS.Mediator.Features.HealthChecking.Models.Options;
using FS.Mediator.Features.HealthChecking.Services;
using FS.Mediator.Features.Logging.Behaviors.Streaming;
using FS.Mediator.Features.Logging.Models.Options;
using FS.Mediator.Features.Performance.Behaviors;
using FS.Mediator.Features.Performance.Behaviors.Streaming;
using FS.Mediator.Features.Performance.Models.Options;
using FS.Mediator.Features.ResourceManagement.Behaviors;
using FS.Mediator.Features.ResourceManagement.Behaviors.Streaming;
using FS.Mediator.Features.ResourceManagement.Models.Options;
using FS.Mediator.Features.Retry.Behaviors;
using FS.Mediator.Features.Retry.Behaviors.Streaming;
using FS.Mediator.Features.Retry.Models.Options;
using FS.Mediator.Features.Timeout.Behaviors;
using FS.Mediator.Features.Timeout.Behaviors.Streaming;
using FS.Mediator.Features.Timeout.Models.Options;
using FS.Mediator.Tests.Pipeline;
using FS.Mediator.Tests.Streaming;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Registration;

/// <summary>
/// Every behavior's options are validated when the behavior is registered (after the configure lambda ran) and again
/// when the behavior is constructed, so a misconfiguration fails at startup instead of crashing, hanging or silently
/// doing nothing on the first request.
/// </summary>
public class OptionsValidationTests
{
    private static readonly TimeSpan Negative = TimeSpan.FromSeconds(-1);
    private static readonly TimeSpan TooLongForATimer = TimeSpan.FromDays(50);

    private static ServiceCollection Services() => new();

    /// <summary>One invalid setting per row: how to register it and the option the exception must name.</summary>
    public static TheoryData<string, Action<IServiceCollection>, string> InvalidRegistrations => new()
    {
        // Request retry
        { "retry: negative attempts", s => s.AddRetryBehavior(o => o.MaxRetryAttempts = -1), nameof(RetryPolicyOptions.MaxRetryAttempts) },
        { "retry: negative delay", s => s.AddRetryBehavior(o => o.InitialDelay = TimeSpan.FromMilliseconds(-1)), nameof(RetryPolicyOptions.InitialDelay) },
        { "retry: zero budget", s => s.AddRetryBehavior(o => o.MaxTotalRetryTime = TimeSpan.Zero), nameof(RetryPolicyOptions.MaxTotalRetryTime) },
        { "retry: null predicate", s => s.AddRetryBehavior(o => o.ShouldRetryPredicate = null!), nameof(RetryPolicyOptions.ShouldRetryPredicate) },

        // Streaming retry
        { "stream retry: negative attempts", s => s.AddStreamingRetryBehavior(o => o.MaxRetryAttempts = -1), nameof(StreamingRetryOptions.MaxRetryAttempts) },
        { "stream retry: negative delay", s => s.AddStreamingRetryBehavior(o => o.InitialDelay = Negative), nameof(StreamingRetryOptions.InitialDelay) },
        { "stream retry: negative budget", s => s.AddStreamingRetryBehavior(o => o.MaxTotalRetryTime = Negative), nameof(StreamingRetryOptions.MaxTotalRetryTime) },
        { "stream retry: null predicate", s => s.AddStreamingRetryBehavior(o => o.ShouldRetryPredicate = null!), nameof(StreamingRetryOptions.ShouldRetryPredicate) },

        // Request circuit breaker
        { "cb: zero threshold", s => s.AddCircuitBreakerBehavior(o => o.FailureThresholdPercentage = 0), nameof(CircuitBreakerOptions.FailureThresholdPercentage) },
        { "cb: threshold above 100", s => s.AddCircuitBreakerBehavior(o => o.FailureThresholdPercentage = 100.1), nameof(CircuitBreakerOptions.FailureThresholdPercentage) },
        { "cb: NaN threshold", s => s.AddCircuitBreakerBehavior(o => o.FailureThresholdPercentage = double.NaN), nameof(CircuitBreakerOptions.FailureThresholdPercentage) },
        { "cb: negative throughput", s => s.AddCircuitBreakerBehavior(o => o.MinimumThroughput = -1), nameof(CircuitBreakerOptions.MinimumThroughput) },
        { "cb: zero sampling", s => s.AddCircuitBreakerBehavior(o => o.SamplingDuration = TimeSpan.Zero), nameof(CircuitBreakerOptions.SamplingDuration) },
        { "cb: negative break", s => s.AddCircuitBreakerBehavior(o => o.DurationOfBreak = Negative), nameof(CircuitBreakerOptions.DurationOfBreak) },
        { "cb: zero trials", s => s.AddCircuitBreakerBehavior(o => o.TrialRequestCount = 0), nameof(CircuitBreakerOptions.TrialRequestCount) },
        { "cb: null predicate", s => s.AddCircuitBreakerBehavior(o => o.ShouldCountAsFailure = null!), nameof(CircuitBreakerOptions.ShouldCountAsFailure) },

        // Streaming circuit breaker
        { "stream cb: negative threshold", s => s.AddStreamingCircuitBreakerBehavior(o => o.FailureThresholdPercentage = -5), nameof(StreamingCircuitBreakerOptions.FailureThresholdPercentage) },
        { "stream cb: threshold above 100", s => s.AddStreamingCircuitBreakerBehavior(o => o.FailureThresholdPercentage = 101), nameof(StreamingCircuitBreakerOptions.FailureThresholdPercentage) },
        { "stream cb: negative throughput", s => s.AddStreamingCircuitBreakerBehavior(o => o.MinimumThroughput = -1), nameof(StreamingCircuitBreakerOptions.MinimumThroughput) },
        { "stream cb: negative sampling", s => s.AddStreamingCircuitBreakerBehavior(o => o.SamplingDuration = Negative), nameof(StreamingCircuitBreakerOptions.SamplingDuration) },
        { "stream cb: negative break", s => s.AddStreamingCircuitBreakerBehavior(o => o.DurationOfBreak = Negative), nameof(StreamingCircuitBreakerOptions.DurationOfBreak) },
        { "stream cb: zero trials", s => s.AddStreamingCircuitBreakerBehavior(o => o.TrialRequestCount = 0), nameof(StreamingCircuitBreakerOptions.TrialRequestCount) },
        { "stream cb: negative partial success", s => s.AddStreamingCircuitBreakerBehavior(o => o.PartialSuccessThreshold = -1), nameof(StreamingCircuitBreakerOptions.PartialSuccessThreshold) },
        { "stream cb: null predicate", s => s.AddStreamingCircuitBreakerBehavior(o => o.ShouldCountAsFailure = null!), nameof(StreamingCircuitBreakerOptions.ShouldCountAsFailure) },

        // Timeouts
        { "timeout: negative", s => s.AddTimeoutBehavior(o => o.DefaultTimeout = Negative), nameof(TimeoutOptions.DefaultTimeout) },
        { "timeout: too long for a timer", s => s.AddTimeoutBehavior(o => o.DefaultTimeout = TooLongForATimer), nameof(TimeoutOptions.DefaultTimeout) },
        { "stream timeout: negative", s => s.AddStreamingTimeoutBehavior(o => o.DefaultTimeout = Negative), nameof(StreamingTimeoutOptions.DefaultTimeout) },
        { "stream timeout: too long for a timer", s => s.AddStreamingTimeoutBehavior(o => o.DefaultTimeout = TooLongForATimer), nameof(StreamingTimeoutOptions.DefaultTimeout) },

        // Health checks (all three registration overloads)
        { "health: negative interval", s => s.AddStreamingHealthCheckBehavior(o => o.HealthCheckIntervalSeconds = -1), nameof(HealthCheckBehaviorOptions.HealthCheckIntervalSeconds) },
        { "health: zero stall threshold", s => s.AddStreamingHealthCheckBehavior(o => o.StallDetectionThresholdSeconds = 0), nameof(HealthCheckBehaviorOptions.StallDetectionThresholdSeconds) },
        { "health: negative memory growth", s => s.AddStreamingHealthCheckBehavior(o => o.MemoryGrowthThresholdBytes = -1), nameof(HealthCheckBehaviorOptions.MemoryGrowthThresholdBytes) },
        { "health: negative throughput", s => s.AddStreamingHealthCheckBehavior(o => o.MinimumThroughputItemsPerSecond = -1), nameof(HealthCheckBehaviorOptions.MinimumThroughputItemsPerSecond) },
        { "health: NaN throughput", s => s.AddStreamingHealthCheckBehavior(o => o.MinimumThroughputItemsPerSecond = double.NaN), nameof(HealthCheckBehaviorOptions.MinimumThroughputItemsPerSecond) },
        { "health: negative error rate", s => s.AddStreamingHealthCheckBehavior(o => o.MaximumErrorRate = -0.1), nameof(HealthCheckBehaviorOptions.MaximumErrorRate) },
        { "health: error rate above 1", s => s.AddStreamingHealthCheckBehavior<LoggingHealthReporter>(o => o.MaximumErrorRate = 1.5), nameof(HealthCheckBehaviorOptions.MaximumErrorRate) },
        { "health: NaN error rate", s => s.AddStreamingHealthCheckBehavior(_ => null!, o => o.MaximumErrorRate = double.NaN), nameof(HealthCheckBehaviorOptions.MaximumErrorRate) },

        // Streaming logging
        { "logging: negative item interval", s => s.AddStreamingLoggingBehavior(o => o.LogProgressEveryNItems = -1), nameof(StreamingLoggingOptions.LogProgressEveryNItems) },
        { "logging: negative time interval", s => s.AddStreamingLoggingBehavior(o => o.LogProgressEveryNSeconds = -1), nameof(StreamingLoggingOptions.LogProgressEveryNSeconds) },

        // Resource management
        { "resources: negative memory", s => s.AddResourceManagementBehavior(o => o.MaxMemoryThresholdBytes = -1), nameof(ResourceManagementOptions.MaxMemoryThresholdBytes) },
        { "resources: negative growth rate", s => s.AddResourceManagementBehavior(o => o.MemoryGrowthRateThresholdBytesPerSecond = -1), nameof(ResourceManagementOptions.MemoryGrowthRateThresholdBytesPerSecond) },
        { "resources: negative interval", s => s.AddResourceManagementBehavior(o => o.MonitoringIntervalSeconds = -1), nameof(ResourceManagementOptions.MonitoringIntervalSeconds) },
        { "stream resources: negative memory", s => s.AddStreamingResourceManagementBehavior(o => o.MaxMemoryThresholdBytes = -1), nameof(StreamingResourceManagementOptions.MaxMemoryThresholdBytes) },

        // Performance
        { "performance: negative threshold", s => s.AddPerformanceBehavior(-1), nameof(PerformanceBehaviorOptions.WarningThresholdMs) },
        { "stream performance: negative first item", s => s.AddStreamingPerformanceBehavior(o => o.TimeToFirstItemWarningMs = -1), nameof(StreamingPerformanceOptions.TimeToFirstItemWarningMs) },
        { "stream performance: negative throughput", s => s.AddStreamingPerformanceBehavior(o => o.MinimumThroughputItemsPerSecond = -1), nameof(StreamingPerformanceOptions.MinimumThroughputItemsPerSecond) },
        { "stream performance: NaN throughput", s => s.AddStreamingPerformanceBehavior(o => o.MinimumThroughputItemsPerSecond = double.NaN), nameof(StreamingPerformanceOptions.MinimumThroughputItemsPerSecond) },
        { "stream performance: negative check interval", s => s.AddStreamingPerformanceBehavior(o => o.ThroughputCheckIntervalSeconds = -1), nameof(StreamingPerformanceOptions.ThroughputCheckIntervalSeconds) },
        { "stream performance: negative total duration", s => s.AddStreamingPerformanceBehavior(o => o.TotalDurationWarningMs = -1), nameof(StreamingPerformanceOptions.TotalDurationWarningMs) },
    };

    [Theory]
    [MemberData(nameof(InvalidRegistrations))]
    public void Registration_rejects_an_invalid_option(string scenario, Action<IServiceCollection> register, string option)
    {
        var services = Services();

        var ex = Assert.ThrowsAny<ArgumentException>(() => register(services));

        Assert.True(ex is ArgumentOutOfRangeException or ArgumentNullException, scenario);
        Assert.Equal(option, ex.ParamName);
        Assert.Contains(option, ex.Message);
        Assert.Empty(services); // nothing is registered for a rejected configuration
    }

    /// <summary>Edge values that keep a meaning (zero = "check on every item", "disabled", "no limit", ...).</summary>
    public static TheoryData<string, Action<IServiceCollection>> BoundaryRegistrations => new()
    {
        { "retry: no retries, no delay", s => s.AddRetryBehavior(o => { o.MaxRetryAttempts = 0; o.InitialDelay = TimeSpan.Zero; }) },
        { "stream retry: no retries, no delay", s => s.AddStreamingRetryBehavior(o => { o.MaxRetryAttempts = 0; o.InitialDelay = TimeSpan.Zero; }) },
        { "cb: 100%, no minimum, no break", s => s.AddCircuitBreakerBehavior(o => { o.FailureThresholdPercentage = 100; o.MinimumThroughput = 0; o.DurationOfBreak = TimeSpan.Zero; o.TrialRequestCount = 1; }) },
        { "stream cb: tiny threshold, partial success off", s => s.AddStreamingCircuitBreakerBehavior(o => { o.FailureThresholdPercentage = 0.01; o.PartialSuccessThreshold = 0; }) },
        { "timeout: infinite", s => s.AddTimeoutBehavior(o => o.DefaultTimeout = Timeout.InfiniteTimeSpan) },
        { "timeout: zero", s => s.AddTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.Zero) },
        { "timeout: longest timer", s => s.AddStreamingTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromMilliseconds(uint.MaxValue - 1)) },
        { "health: zero interval, error rate 0", s => s.AddStreamingHealthCheckBehavior(o => { o.HealthCheckIntervalSeconds = 0; o.StallDetectionThresholdSeconds = 1; o.MaximumErrorRate = 0; o.MinimumThroughputItemsPerSecond = 0; o.MemoryGrowthThresholdBytes = 0; }) },
        { "health: error rate 1", s => s.AddStreamingHealthCheckBehavior(o => o.MaximumErrorRate = 1) },
        { "logging: both disabled", s => s.AddStreamingLoggingBehavior(o => { o.LogProgressEveryNItems = 0; o.LogProgressEveryNSeconds = 0; }) },
        { "resources: zeros", s => s.AddStreamingResourceManagementBehavior(o => { o.MaxMemoryThresholdBytes = 0; o.MemoryGrowthRateThresholdBytesPerSecond = 0; o.MonitoringIntervalSeconds = 0; }) },
        { "performance: zero", s => s.AddPerformanceBehavior(0) },
        { "stream performance: zeros", s => s.AddStreamingPerformanceBehavior(o => { o.TimeToFirstItemWarningMs = 0; o.MinimumThroughputItemsPerSecond = 0; o.ThroughputCheckIntervalSeconds = 0; o.TotalDurationWarningMs = 0; }) },
    };

    [Theory]
    [MemberData(nameof(BoundaryRegistrations))]
    public void Registration_accepts_boundary_values(string scenario, Action<IServiceCollection> register)
    {
        var services = Services();

        register(services);

        Assert.NotEmpty(services);
        Assert.False(string.IsNullOrEmpty(scenario));
    }

    /// <summary>Behaviors built by hand (or from options registered without the AddXxx methods) validate too.</summary>
    public static TheoryData<string, Func<object>, string> InvalidConstructions => new()
    {
        { "retry", () => new RetryBehavior<RetryProbe, string>(NullLogger<RetryBehavior<RetryProbe, string>>.Instance,
            new RetryPolicyOptions { MaxRetryAttempts = -1 }), nameof(RetryPolicyOptions.MaxRetryAttempts) },
        { "stream retry", () => new StreamingRetryBehavior<FlakyStream, int>(NullLogger<StreamingRetryBehavior<FlakyStream, int>>.Instance,
            new StreamingRetryOptions { InitialDelay = Negative }), nameof(StreamingRetryOptions.InitialDelay) },
        { "cb", () => new CircuitBreakerBehavior<RetryProbe, string>(NullLogger<CircuitBreakerBehavior<RetryProbe, string>>.Instance,
            new CircuitBreakerOptions { TrialRequestCount = 0 }), nameof(CircuitBreakerOptions.TrialRequestCount) },
        { "stream cb", () => new StreamingCircuitBreakerBehavior<FlakyStream, int>(NullLogger<StreamingCircuitBreakerBehavior<FlakyStream, int>>.Instance,
            new StreamingCircuitBreakerOptions { SamplingDuration = TimeSpan.Zero }), nameof(StreamingCircuitBreakerOptions.SamplingDuration) },
        { "timeout", () => new TimeoutBehavior<RetryProbe, string>(NullLogger<TimeoutBehavior<RetryProbe, string>>.Instance,
            new TimeoutOptions { DefaultTimeout = Negative }), nameof(TimeoutOptions.DefaultTimeout) },
        { "stream timeout", () => new StreamingTimeoutBehavior<FlakyStream, int>(NullLogger<StreamingTimeoutBehavior<FlakyStream, int>>.Instance,
            new StreamingTimeoutOptions { DefaultTimeout = TooLongForATimer }), nameof(StreamingTimeoutOptions.DefaultTimeout) },
        { "health", () => new HealthCheckBehavior<FlakyStream, int>(NullLogger<HealthCheckBehavior<FlakyStream, int>>.Instance,
            new HealthCheckBehaviorOptions { StallDetectionThresholdSeconds = 0 }, null!), nameof(HealthCheckBehaviorOptions.StallDetectionThresholdSeconds) },
        { "logging", () => new StreamingLoggingBehavior<FlakyStream, int>(NullLogger<StreamingLoggingBehavior<FlakyStream, int>>.Instance,
            new StreamingLoggingOptions { LogProgressEveryNItems = -1 }), nameof(StreamingLoggingOptions.LogProgressEveryNItems) },
        { "resources", () => new ResourceManagementBehavior<RetryProbe, string>(NullLogger<ResourceManagementBehavior<RetryProbe, string>>.Instance,
            new ResourceManagementOptions { MonitoringIntervalSeconds = -1 }), nameof(ResourceManagementOptions.MonitoringIntervalSeconds) },
        { "stream resources", () => new StreamingResourceManagementBehavior<FlakyStream, int>(NullLogger<StreamingResourceManagementBehavior<FlakyStream, int>>.Instance,
            new StreamingResourceManagementOptions { MaxMemoryThresholdBytes = -1 }), nameof(StreamingResourceManagementOptions.MaxMemoryThresholdBytes) },
        { "performance", () => new PerformanceBehavior<RetryProbe, string>(NullLogger<PerformanceBehavior<RetryProbe, string>>.Instance,
            new PerformanceBehaviorOptions { WarningThresholdMs = -1 }), nameof(PerformanceBehaviorOptions.WarningThresholdMs) },
        { "stream performance", () => new StreamingPerformanceBehavior<FlakyStream, int>(NullLogger<StreamingPerformanceBehavior<FlakyStream, int>>.Instance,
            new StreamingPerformanceOptions { TotalDurationWarningMs = -1 }), nameof(StreamingPerformanceOptions.TotalDurationWarningMs) },
    };

    [Theory]
    [MemberData(nameof(InvalidConstructions))]
    public void Behavior_constructor_rejects_invalid_options(string behavior, Func<object> construct, string option)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(construct);

        Assert.Equal(option, ex.ParamName);
        Assert.False(string.IsNullOrEmpty(behavior));
    }

    [Fact]
    public void Streaming_behaviors_reject_null_options()
    {
        Assert.Throws<ArgumentNullException>(() => new StreamingRetryBehavior<FlakyStream, int>(
            NullLogger<StreamingRetryBehavior<FlakyStream, int>>.Instance, null!));
        Assert.Throws<ArgumentNullException>(() => new StreamingCircuitBreakerBehavior<FlakyStream, int>(
            NullLogger<StreamingCircuitBreakerBehavior<FlakyStream, int>>.Instance, null!));
        Assert.Throws<ArgumentNullException>(() => new StreamingPerformanceBehavior<FlakyStream, int>(
            NullLogger<StreamingPerformanceBehavior<FlakyStream, int>>.Instance, null!));
        Assert.Throws<ArgumentNullException>(() => new HealthCheckBehavior<FlakyStream, int>(
            NullLogger<HealthCheckBehavior<FlakyStream, int>>.Instance, null!, null!));
    }
}

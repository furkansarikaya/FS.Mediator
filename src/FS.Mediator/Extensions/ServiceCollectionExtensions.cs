using System.Reflection;
using FS.Mediator.Features.Backpressure.Behaviors.Streaming;
using FS.Mediator.Features.Backpressure.Models.Enums;
using FS.Mediator.Features.Backpressure.Models.Options;
using FS.Mediator.Features.CircuitBreaker.Behaviors;
using FS.Mediator.Features.CircuitBreaker.Behaviors.Streaming;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.HealthChecking.Behaviors.Streaming.Diagnostics;
using FS.Mediator.Features.HealthChecking.Models.Enums;
using FS.Mediator.Features.HealthChecking.Models.Options;
using FS.Mediator.Features.HealthChecking.Services;
using FS.Mediator.Features.HealthReporting.Core;
using FS.Mediator.Features.HealthReporting.Models.Options;
using FS.Mediator.Features.HealthReporting.Services;
using FS.Mediator.Features.Logging.Behaviors;
using FS.Mediator.Features.Logging.Behaviors.Streaming;
using FS.Mediator.Features.Logging.Models.Options;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.NotificationHandling.Models.Enums;
using FS.Mediator.Features.NotificationHandling.Publishers;
using FS.Mediator.Features.Performance.Behaviors;
using FS.Mediator.Features.Performance.Behaviors.Streaming;
using FS.Mediator.Features.Performance.Models.Options;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Implementation;
using FS.Mediator.Features.RequestHandling.Interceptors;
using FS.Mediator.Features.ResourceManagement.Behaviors;
using FS.Mediator.Features.ResourceManagement.Behaviors.Streaming;
using FS.Mediator.Features.ResourceManagement.Models.Enums;
using FS.Mediator.Features.ResourceManagement.Models.Options;
using FS.Mediator.Features.Retry.Behaviors;
using FS.Mediator.Features.Retry.Behaviors.Streaming;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.Retry.Models.Options;
using FS.Mediator.Features.ExceptionHandling.Behaviors;
using FS.Mediator.Features.ExceptionHandling.Behaviors.Streaming;
using FS.Mediator.Features.ExceptionHandling.Core;
using FS.Mediator.Features.ExceptionHandling.Models.Options;
using FS.Mediator.Features.Processing.Behaviors;
using FS.Mediator.Features.Processing.Core;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Timeout.Behaviors;
using FS.Mediator.Features.Timeout.Behaviors.Streaming;
using FS.Mediator.Features.Timeout.Models.Enums;
using FS.Mediator.Features.Timeout.Models.Options;
using FS.Mediator.Features.Validation.Behaviors;
using FS.Mediator.Features.Validation.Behaviors.Streaming;
using FS.Mediator.Features.Validation.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FS.Mediator.Extensions;

/// <summary>
/// Extension methods for configuring FS.Mediator services in the dependency injection container.
/// These extensions provide a fluent API for registering handlers, behaviors, and interceptors
/// with sensible defaults and powerful customization options.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds FS.Mediator services to the specified service collection.
    /// This is the foundation method that sets up the core mediator infrastructure.
    /// </summary>
    /// <param name="services">The service collection to add services to.</param>
    /// <param name="assemblies">The assemblies to scan for handlers. If none provided, scans the calling assembly.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddFSMediator(this IServiceCollection services, params Assembly[] assemblies)
    {
        if (assemblies.Length == 0)
        {
            assemblies = [Assembly.GetCallingAssembly()];
        }

        // Register core services
        services.TryAddScoped<IMediator, Features.RequestHandling.Implementation.Mediator>();
        // GetService (not GetRequiredService): a missing handler must surface as HandlerNotFoundException.
        services.TryAddScoped<ServiceFactory>(provider => serviceType => provider.GetService(serviceType)!);
        services.TryAddScoped<ServiceFactoryCollection>(provider => 
            serviceType => provider.GetServices(serviceType)!);
        // Parallel publishing is the default; AddNotificationPublisher replaces it, before or after this call.
        services.TryAddSingleton<INotificationPublisher, ParallelNotificationPublisher>();
        // Circuit breaker health with the default policy; AddMediatorHealthReporting replaces the policy, before or after.
        services.TryAddSingleton(new MediatorHealthOptions());
        services.TryAddSingleton<IMediatorHealthReporter, MediatorHealthReporter>();

        // Register handlers, interceptors, and cross-cutting concern implementations
        RegisterHandlers(services, assemblies);
        RegisterInterceptors(services, assemblies);
        RegisterValidators(services, assemblies);
        RegisterExceptionHandlers(services, assemblies);
        RegisterProcessors(services, assemblies);

        return services;
    }

    /// <summary>
    /// Registers <see cref="IMediatorHealthReporter"/> (already registered by <see cref="AddFSMediator"/> with the
    /// default policy) and sets its status policy. Can be called before or after <see cref="AddFSMediator"/>; the last
    /// call wins.
    /// </summary>
    /// <param name="services">The service collection to add the reporter to.</param>
    /// <param name="configureOptions">Optional policy: the status of open and half-open circuits (defaults: unhealthy and
    /// degraded) and which circuits to report.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddMediatorHealthReporting(this IServiceCollection services,
        Action<MediatorHealthOptions>? configureOptions = null)
    {
        var options = new MediatorHealthOptions();
        configureOptions?.Invoke(options);
        options.Validate();

        services.Replace(ServiceDescriptor.Singleton(options));
        services.TryAddSingleton<IMediatorHealthReporter, MediatorHealthReporter>();
        return services;
    }

    #region Pipeline Behaviors

    /// <summary>
    /// Adds a pipeline behavior to the service collection.
    /// Pipeline behaviors are executed in the order they are registered and provide
    /// cross-cutting concerns like logging, retry logic, and circuit breaking.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="behaviorType">The type of behavior to add.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddPipelineBehavior(this IServiceCollection services, Type behaviorType)
    {
        services.AddTransient(typeof(IPipelineBehavior<,>), behaviorType);
        return services;
    }

    /// <summary>
    /// Adds logging behavior to the pipeline.
    /// This behavior logs request processing information including execution time and errors.
    /// Think of this as your application's "flight recorder" for debugging and monitoring.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddLoggingBehavior(this IServiceCollection services)
    {
        return services.AddPipelineBehavior(typeof(LoggingBehavior<,>));
    }
    
    /// <summary>
    /// Adds retry policy behavior to the pipeline.
    /// This behavior automatically retries failed requests based on configurable strategies,
    /// significantly improving your application's resilience to transient failures.
    /// 
    /// Retry policies are particularly valuable in distributed systems where temporary
    /// network issues, database timeouts, or service overloads can cause requests to fail
    /// even though the underlying operation could succeed if attempted again.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration action to customize retry behavior.
    /// If not provided, sensible defaults are used (3 retries with exponential backoff).</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddRetryBehavior(this IServiceCollection services, 
        Action<RetryPolicyOptions>? configureOptions = null)
    {
        var options = new RetryPolicyOptions();
        configureOptions?.Invoke(options);
        options.Validate();
        
        services.AddSingleton(options);
        return services.AddPipelineBehavior(typeof(RetryBehavior<,>));
    }
    
    /// <summary>
    /// Adds retry policy behavior with predefined configuration for common scenarios.
    /// This method provides several preset configurations that work well for typical use cases,
    /// saving you from having to understand all the retry theory upfront.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="preset">The preset configuration to use</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddRetryBehavior(this IServiceCollection services, RetryPreset preset)
    {
        return preset switch
        {
            RetryPreset.Conservative => services.AddRetryBehavior(options =>
            {
                options.MaxRetryAttempts = 2;
                options.InitialDelay = TimeSpan.FromMilliseconds(500);
                options.Strategy = RetryStrategy.FixedDelay;
                options.MaxTotalRetryTime = TimeSpan.FromSeconds(10);
            }),
            
            RetryPreset.Aggressive => services.AddRetryBehavior(options =>
            {
                options.MaxRetryAttempts = 5;
                options.InitialDelay = TimeSpan.FromMilliseconds(200);
                options.Strategy = RetryStrategy.ExponentialBackoffWithJitter;
                options.MaxTotalRetryTime = TimeSpan.FromMinutes(2);
            }),
            
            RetryPreset.Database => services.AddRetryBehavior(options =>
            {
                options.MaxRetryAttempts = 3;
                options.InitialDelay = TimeSpan.FromSeconds(1);
                options.Strategy = RetryStrategy.ExponentialBackoff;
                options.MaxTotalRetryTime = TimeSpan.FromSeconds(30);
                options.ShouldRetryPredicate = ex => 
                    ex.GetType().Name.Contains("Timeout") ||
                    ex.GetType().Name.Contains("Connection") ||
                    ex.GetType().Name.Contains("deadlock", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("deadlock", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("timeout", StringComparison.OrdinalIgnoreCase);
            }),
            
            RetryPreset.HttpApi => services.AddRetryBehavior(options =>
            {
                options.MaxRetryAttempts = 4;
                options.InitialDelay = TimeSpan.FromMilliseconds(750);
                options.Strategy = RetryStrategy.ExponentialBackoffWithJitter;
                options.MaxTotalRetryTime = TimeSpan.FromSeconds(45);
                options.ShouldRetryPredicate = ex =>
                    ex is System.Net.Http.HttpRequestException ||
                    ex is TimeoutException || // includes MediatorTimeoutException from the timeout behavior
                    ex is TaskCanceledException ||
                    ex is System.Net.Sockets.SocketException ||
                    (ex.Message.Contains("timeout", StringComparison.OrdinalIgnoreCase)) ||
                    (ex.Message.Contains("503", StringComparison.OrdinalIgnoreCase)) ||
                    (ex.Message.Contains("502", StringComparison.OrdinalIgnoreCase));
            }),
            
            _ => services.AddRetryBehavior()
        };
    }
    
    /// <summary>
    /// Adds circuit breaker behavior to the pipeline.
    /// Circuit breaker protects your system from cascade failures by monitoring service health
    /// and temporarily stopping requests to failing services, giving them time to recover.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration action to customize circuit breaker behavior.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddCircuitBreakerBehavior(this IServiceCollection services, 
        Action<CircuitBreakerOptions>? configureOptions = null)
    {
        var options = new CircuitBreakerOptions();
        configureOptions?.Invoke(options);
        options.Validate();
        
        services.AddSingleton(options);
        return services.AddPipelineBehavior(typeof(CircuitBreakerBehavior<,>));
    }

    /// <summary>
    /// Adds circuit breaker behavior with predefined configuration for common scenarios.
    /// These presets represent battle-tested configurations optimized for different types of services.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="preset">The preset configuration to use</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddCircuitBreakerBehavior(this IServiceCollection services, CircuitBreakerPreset preset)
    {
        return preset switch
        {
            CircuitBreakerPreset.Sensitive => services.AddCircuitBreakerBehavior(options =>
            {
                options.FailureThresholdPercentage = 30.0;
                options.MinimumThroughput = 3;
                options.SamplingDuration = TimeSpan.FromSeconds(30);
                options.DurationOfBreak = TimeSpan.FromSeconds(15);
                options.TrialRequestCount = 2;
            }),
            
            CircuitBreakerPreset.Balanced => services.AddCircuitBreakerBehavior(options =>
            {
                options.FailureThresholdPercentage = 50.0;
                options.MinimumThroughput = 5;
                options.SamplingDuration = TimeSpan.FromSeconds(60);
                options.DurationOfBreak = TimeSpan.FromSeconds(30);
                options.TrialRequestCount = 3;
            }),
            
            CircuitBreakerPreset.Resilient => services.AddCircuitBreakerBehavior(options =>
            {
                options.FailureThresholdPercentage = 70.0;
                options.MinimumThroughput = 10;
                options.SamplingDuration = TimeSpan.FromMinutes(2);
                options.DurationOfBreak = TimeSpan.FromMinutes(1);
                options.TrialRequestCount = 5;
            }),
            
            CircuitBreakerPreset.Database => services.AddCircuitBreakerBehavior(options =>
            {
                options.FailureThresholdPercentage = 40.0;
                options.MinimumThroughput = 5;
                options.SamplingDuration = TimeSpan.FromMinutes(1);
                options.DurationOfBreak = TimeSpan.FromSeconds(45);
                options.TrialRequestCount = 2;
                options.ShouldCountAsFailure = ex => !ex.GetType().Name.Contains("Business") && 
                                                     !ex.GetType().Name.Contains("Validation") &&
                                                     ex is not ArgumentException;
            }),
            
            CircuitBreakerPreset.ExternalApi => services.AddCircuitBreakerBehavior(options =>
            {
                options.FailureThresholdPercentage = 60.0;
                options.MinimumThroughput = 8;
                options.SamplingDuration = TimeSpan.FromMinutes(3);
                options.DurationOfBreak = TimeSpan.FromSeconds(60);
                options.TrialRequestCount = 3;
                options.ShouldCountAsFailure = ex => !ex.Message.Contains("400", StringComparison.OrdinalIgnoreCase) &&
                                                     !ex.Message.Contains("401", StringComparison.OrdinalIgnoreCase) &&
                                                     !ex.Message.Contains("403", StringComparison.OrdinalIgnoreCase) &&
                                                     !ex.Message.Contains("404", StringComparison.OrdinalIgnoreCase);
            }),
            
            _ => services.AddCircuitBreakerBehavior()
        };
    }

    /// <summary>
    /// Adds performance monitoring behavior to the pipeline.
    /// This behavior logs warnings for requests that take longer than the specified threshold.
    /// Think of this as your "performance watchdog" that alerts you to slow operations.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="warningThresholdMs">The threshold in milliseconds for logging performance warnings. Default is 500ms.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="warningThresholdMs"/> is negative.</exception>
    public static IServiceCollection AddPerformanceBehavior(this IServiceCollection services, int warningThresholdMs = 500)
    {
        var options = new PerformanceBehaviorOptions { WarningThresholdMs = warningThresholdMs };
        options.Validate();
        services.AddSingleton(options);
        return services.AddPipelineBehavior(typeof(PerformanceBehavior<,>));
    }

    #endregion

    #region Diagnostics and Health Check Behaviors

    /// <summary>
    /// Adds comprehensive health check and diagnostics behavior to the streaming pipeline.
    /// 
    /// This behavior implements a sophisticated health monitoring system that provides
    /// real-time insights into streaming operation health and performance. Think of it
    /// as adding a "medical monitoring system" to your streams that continuously
    /// checks vital signs and alerts you to potential issues.
    /// 
    /// Key monitoring capabilities:
    /// - Performance tracking (throughput, latency, resource usage)
    /// - Health status assessment with configurable thresholds
    /// - Memory pressure detection and optional automatic management
    /// - Stall detection for streams that stop producing data
    /// - Integration with monitoring systems through IStreamHealthReporter
    /// 
    /// This is particularly valuable for:
    /// - Long-running data processing operations
    /// - Critical business processes that need reliability monitoring
    /// - Production systems where early problem detection is essential
    /// - Performance optimization and capacity planning
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration action to customize health monitoring behavior.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddStreamingHealthCheckBehavior(this IServiceCollection services,
        Action<HealthCheckBehaviorOptions>? configureOptions = null)
    {
        // Create and configure health check options
        var options = new HealthCheckBehaviorOptions();
        configureOptions?.Invoke(options);
        options.Validate();
        
        // Register the configured options as a singleton so all behavior instances share the same configuration
        services.AddSingleton(options);
        
        // Register the default health reporter if no custom one is already registered
        // This provides out-of-the-box functionality that works with standard .NET logging
        services.TryAddScoped<IStreamHealthReporter, LoggingHealthReporter>();
        
        // Register the health check behavior in the streaming pipeline
        return services.AddStreamingPipelineBehavior(typeof(HealthCheckBehavior<,>));
    }

    /// <summary>
    /// Adds health check behavior with a custom health reporter implementation.
    /// 
    /// This overload allows you to specify exactly which health reporting service to use,
    /// which is valuable when integrating with specific monitoring systems like
    /// Application Insights, Prometheus, Datadog, or custom monitoring solutions.
    /// 
    /// The custom reporter gives you full control over how health metrics are
    /// collected, formatted, and sent to your monitoring infrastructure.
    /// </summary>
    /// <typeparam name="THealthReporter">The type of health reporter to use for monitoring integration.</typeparam>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration action to customize health monitoring behavior.</param>
    /// <param name="reporterLifetime">The service lifetime for the health reporter (default is Scoped).</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddStreamingHealthCheckBehavior<THealthReporter>(
        this IServiceCollection services,
        Action<HealthCheckBehaviorOptions>? configureOptions = null,
        ServiceLifetime reporterLifetime = ServiceLifetime.Scoped)
        where THealthReporter : class, IStreamHealthReporter
    {
        // Configure health check options
        var options = new HealthCheckBehaviorOptions();
        configureOptions?.Invoke(options);
        options.Validate();
        services.AddSingleton(options);
        
        // Register the custom health reporter with specified lifetime
        services.Add(new ServiceDescriptor(typeof(IStreamHealthReporter), typeof(THealthReporter), reporterLifetime));
        
        // Register the health check behavior
        return services.AddStreamingPipelineBehavior(typeof(HealthCheckBehavior<,>));
    }

    /// <summary>
    /// Adds health check behavior with a factory-created health reporter.
    /// 
    /// This overload is perfect for scenarios where your health reporter needs
    /// complex initialization, external configuration, or depends on services
    /// that aren't easily resolved through standard DI patterns.
    /// 
    /// For example, if your health reporter needs API keys, connection strings,
    /// or other configuration that's loaded at runtime, the factory pattern
    /// gives you complete control over the initialization process.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="healthReporterFactory">Factory function to create the health reporter instance.</param>
    /// <param name="configureOptions">Optional configuration action to customize health monitoring behavior.</param>
    /// <param name="reporterLifetime">The service lifetime for the health reporter (default is Scoped).</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddStreamingHealthCheckBehavior(
        this IServiceCollection services,
        Func<IServiceProvider, IStreamHealthReporter> healthReporterFactory,
        Action<HealthCheckBehaviorOptions>? configureOptions = null,
        ServiceLifetime reporterLifetime = ServiceLifetime.Scoped)
    {
        // Configure health check options
        var options = new HealthCheckBehaviorOptions();
        configureOptions?.Invoke(options);
        options.Validate();
        services.AddSingleton(options);
        
        // Register the health reporter using the factory
        services.Add(new ServiceDescriptor(typeof(IStreamHealthReporter), healthReporterFactory, reporterLifetime));
        
        // Register the health check behavior
        return services.AddStreamingPipelineBehavior(typeof(HealthCheckBehavior<,>));
    }

    /// <summary>
    /// Adds health check behavior with predefined configuration optimized for common scenarios.
    /// 
    /// These presets provide battle-tested configurations that work well for typical
    /// streaming scenarios, eliminating the need to understand all the individual
    /// configuration options upfront. Each preset is optimized for different types
    /// of streaming operations and their characteristic performance patterns.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="preset">The preset configuration optimized for specific scenarios.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddStreamingHealthCheckBehavior(this IServiceCollection services, HealthCheckPreset preset)
    {
        return preset switch
        {
            HealthCheckPreset.HighPerformance => services.AddStreamingHealthCheckBehavior(options =>
            {
                // Optimized for high-throughput, low-latency streaming operations
                options.HealthCheckIntervalSeconds = 5;           // Frequent monitoring for quick issue detection
                options.StallDetectionThresholdSeconds = 10;     // Quick stall detection for real-time operations
                options.MinimumThroughputItemsPerSecond = 1000;  // High throughput expectation
                options.MemoryGrowthThresholdBytes = 50_000_000; // 50MB threshold for memory-intensive operations
                options.MaximumErrorRate = 0.01;                 // Very low error tolerance (1%)
                options.AutoTriggerGarbageCollection = true;     // Aggressive memory management
            }),
            
            HealthCheckPreset.DataProcessing => services.AddStreamingHealthCheckBehavior(options =>
            {
                // Optimized for batch data processing operations (ETL, data migration, etc.)
                options.HealthCheckIntervalSeconds = 30;         // Less frequent checks for batch operations
                options.StallDetectionThresholdSeconds = 120;    // Allow longer pauses for complex processing
                options.MinimumThroughputItemsPerSecond = 50;    // Moderate throughput expectation
                options.MemoryGrowthThresholdBytes = 200_000_000; // 200MB threshold for data-heavy operations
                options.MaximumErrorRate = 0.05;                 // Moderate error tolerance (5%)
                options.IncludeDetailedMemoryStats = true;       // Detailed monitoring for optimization
            }),
            
            HealthCheckPreset.LongRunning => services.AddStreamingHealthCheckBehavior(options =>
            {
                // Optimized for long-running, overnight batch jobs
                options.HealthCheckIntervalSeconds = 60;         // Hourly detailed checks
                options.StallDetectionThresholdSeconds = 300;    // 5-minute stall tolerance
                options.MinimumThroughputItemsPerSecond = 10;    // Lower throughput expectation
                options.MemoryGrowthThresholdBytes = 500_000_000; // 500MB threshold for long operations
                options.MaximumErrorRate = 0.1;                  // Higher error tolerance (10%)
                options.AutoTriggerGarbageCollection = false;    // Let GC handle its own timing
                options.IncludeDetailedMemoryStats = true;       // Full diagnostics for analysis
            }),
            
            HealthCheckPreset.RealTime => services.AddStreamingHealthCheckBehavior(options =>
            {
                // Optimized for real-time, user-facing streaming operations
                options.HealthCheckIntervalSeconds = 2;          // Very frequent monitoring
                options.StallDetectionThresholdSeconds = 5;      // Immediate stall detection
                options.MinimumThroughputItemsPerSecond = 100;   // Consistent throughput expectation
                options.MemoryGrowthThresholdBytes = 25_000_000; // 25MB threshold for memory sensitivity
                options.MaximumErrorRate = 0.001;               // Extremely low error tolerance (0.1%)
                options.AutoTriggerGarbageCollection = true;     // Proactive memory management
            }),
            
            HealthCheckPreset.Development => services.AddStreamingHealthCheckBehavior(options =>
            {
                // Optimized for development and testing scenarios
                options.HealthCheckIntervalSeconds = 10;         // Moderate monitoring frequency
                options.StallDetectionThresholdSeconds = 30;     // Reasonable stall detection
                options.MinimumThroughputItemsPerSecond = 1;     // Very low throughput requirement
                options.MemoryGrowthThresholdBytes = 100_000_000; // 100MB threshold
                options.MaximumErrorRate = 0.2;                  // High error tolerance for testing (20%)
                options.IncludeDetailedMemoryStats = true;       // Full diagnostics for debugging
                options.AutoTriggerGarbageCollection = false;    // Predictable behavior for testing
            }),
            
            _ => services.AddStreamingHealthCheckBehavior() // Default configuration
        };
    }

    #endregion

    #region Streaming Pipeline Behaviors

    /// <summary>
    /// Adds a streaming pipeline behavior to the service collection.
    /// Streaming behaviors are executed in the order they are registered and provide
    /// cross-cutting concerns specifically designed for stream operations like logging,
    /// retry logic, and performance monitoring for continuous data flows.
    /// 
    /// The key difference from regular behaviors is that streaming behaviors work with
    /// IAsyncEnumerable flows rather than single request/response pairs.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="behaviorType">The type of streaming behavior to add.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddStreamingPipelineBehavior(this IServiceCollection services, Type behaviorType)
    {
        services.AddTransient(typeof(IStreamPipelineBehavior<,>), behaviorType);
        return services;
    }

    /// <summary>
    /// Adds streaming logging behavior to the pipeline.
    /// This behavior provides specialized logging for stream operations, including:
    /// - Stream initiation and completion logging
    /// - Periodic progress updates (configurable by item count or time intervals)
    /// - Performance metrics (items per second, total duration)
    /// - Error tracking and failure analysis
    /// 
    /// Unlike regular request logging, streaming logging is designed to handle
    /// long-running operations that process thousands or millions of items without
    /// overwhelming your log files.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration action to customize logging behavior.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddStreamingLoggingBehavior(this IServiceCollection services,
        Action<StreamingLoggingOptions>? configureOptions = null)
    {
        var options = new StreamingLoggingOptions();
        configureOptions?.Invoke(options);
        options.Validate();
        
        services.AddSingleton(options);
        return services.AddStreamingPipelineBehavior(typeof(StreamingLoggingBehavior<,>));
    }

    /// <summary>
    /// Adds streaming retry behavior to the pipeline.
    /// This behavior implements intelligent retry logic specifically designed for streaming operations:
    /// 
    /// Key features:
    /// - Handles partial stream failures (stream yields some items then fails)
    /// - Configurable retry strategies (restart from beginning vs resume from failure point)
    /// - Intelligent backoff algorithms to avoid overwhelming failing systems
    /// - Time-based circuit breaking to prevent infinite retry loops
    /// 
    /// Streaming retry is fundamentally different from regular request retry because
    /// streams can partially succeed. A stream that yields 1000 items then fails might
    /// be worth retrying, but reprocessing those 1000 items might be expensive.
    /// This behavior provides strategies to handle these scenarios efficiently.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration action to customize retry behavior.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddStreamingRetryBehavior(this IServiceCollection services,
        Action<StreamingRetryOptions>? configureOptions = null)
    {
        var options = new StreamingRetryOptions();
        configureOptions?.Invoke(options);
        options.Validate();
        
        services.AddSingleton(options);
        return services.AddStreamingPipelineBehavior(typeof(StreamingRetryBehavior<,>));
    }

    /// <summary>
    /// Adds streaming circuit breaker behavior to the pipeline.
    /// This behavior implements circuit breaker pattern specifically for streaming operations:
    /// 
    /// Key features:
    /// - Stream-level failure tracking (tracks failed streams, not individual items)
    /// - Partial success consideration (streams that yield many items before failing)
    /// - Longer time windows (streaming operations typically run longer than regular requests)
    /// - Conservative trial periods (fewer test streams during recovery)
    /// 
    /// Streaming circuit breakers protect your system from cascade failures caused by
    /// problematic stream operations. They're especially valuable when streaming from
    /// external APIs, databases, or file systems that might become unavailable.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration action to customize circuit breaker behavior.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddStreamingCircuitBreakerBehavior(this IServiceCollection services,
        Action<StreamingCircuitBreakerOptions>? configureOptions = null)
    {
        var options = new StreamingCircuitBreakerOptions();
        configureOptions?.Invoke(options);
        options.Validate();
        
        services.AddSingleton(options);
        return services.AddStreamingPipelineBehavior(typeof(StreamingCircuitBreakerBehavior<,>));
    }

    /// <summary>
    /// Adds streaming performance monitoring behavior to the pipeline.
    /// This behavior monitors streaming operations for performance issues:
    /// 
    /// Key metrics tracked:
    /// - Time to first item (how quickly does the stream start producing results?)
    /// - Throughput (items per second - is the stream processing data efficiently?)
    /// - Total duration (is the stream taking longer than expected?)
    /// - Progress tracking (periodic performance checks during long operations)
    /// 
    /// This is invaluable for identifying bottlenecks in streaming operations.
    /// Slow streams can impact user experience and system resources, so monitoring
    /// helps you optimize performance and set appropriate expectations.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration action to customize performance monitoring.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddStreamingPerformanceBehavior(this IServiceCollection services,
        Action<StreamingPerformanceOptions>? configureOptions = null)
    {
        var options = new StreamingPerformanceOptions();
        configureOptions?.Invoke(options);
        options.Validate();
        
        services.AddSingleton(options);
        return services.AddStreamingPipelineBehavior(typeof(StreamingPerformanceBehavior<,>));
    }

    /// <summary>
    /// Adds a complete streaming resilience package with sensible defaults.
    /// This is a convenience method that adds logging, retry, circuit breaker, and
    /// performance monitoring behaviors with configurations optimized for most streaming scenarios.
    /// 
    /// Think of this as your "streaming safety net" - it provides comprehensive
    /// protection and monitoring for streaming operations without requiring you
    /// to understand all the individual configuration options upfront.
    /// 
    /// The included behaviors work together to provide:
    /// - Comprehensive visibility (logging and performance monitoring)
    /// - Fault tolerance (retry and circuit breaker)
    /// - Optimal performance (intelligent retry strategies and performance tracking)
    ///
    /// Registration order (outermost first): logging, circuit breaker, retry, performance. The retry runs inside the
    /// circuit breaker, so it sees the handler's own exceptions (the circuit breaker reports failures as
    /// <see cref="FS.Mediator.Features.StreamHandling.Exceptions.StreamingOperationException"/>, which the retry
    /// predicate does not match), and the circuit breaker counts one result per stream after its retries.
    /// </summary>
    /// <param name="services">The service collection to add behaviors to.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddStreamingResiliencePackage(this IServiceCollection services)
    {
        return services
            .AddStreamingLoggingBehavior(options =>
            {
                options.LogProgressEveryNItems = 1000;      // Log every 1000 items
                options.LogProgressEveryNSeconds = 30;       // Log every 30 seconds
            })
            .AddStreamingCircuitBreakerBehavior(options =>
            {
                options.FailureThresholdPercentage = 60.0;   // Higher tolerance for streams
                options.MinimumThroughput = 3;               // Fewer samples needed
                options.SamplingDuration = TimeSpan.FromMinutes(5);
                options.DurationOfBreak = TimeSpan.FromMinutes(2);
            })
            // Inside the circuit breaker: the circuit breaker wraps failures, which would hide them from the retry
            .AddStreamingRetryBehavior(options =>
            {
                options.MaxRetryAttempts = 2;                // 3 total attempts (1 initial + 2 retries)
                options.InitialDelay = TimeSpan.FromSeconds(2);
                options.RetryStrategy = RetryStrategy.ExponentialBackoff;
                options.MaxTotalRetryTime = TimeSpan.FromMinutes(5);
            })
            .AddStreamingPerformanceBehavior(options =>
            {
                options.TimeToFirstItemWarningMs = 5000;     // Warn if first item takes > 5 seconds
                options.MinimumThroughputItemsPerSecond = 10; // Warn if < 10 items/second
                options.ThroughputCheckIntervalSeconds = 30;  // Check performance every 30 seconds
            });
    }

    #endregion
    
    #region Resource Management Behaviors

    /// <summary>
    /// Adds resource management behavior to the pipeline.
    /// 
    /// Resource management is like having a careful housekeeper for your application -
    /// it continuously monitors memory usage, tracks disposable resources, and takes
    /// corrective action when resource pressure builds up.
    /// 
    /// This behavior is particularly valuable for:
    /// - Long-running applications that process many requests
    /// - Memory-constrained environments (containers, embedded systems)
    /// - Applications with complex object lifecycles
    /// - Systems that need to prevent memory-related crashes
    /// 
    /// Think of this as your application's "resource bodyguard" that ensures
    /// your system stays healthy even under demanding conditions.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration action to customize resource management behavior.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddResourceManagementBehavior(this IServiceCollection services,
        Action<ResourceManagementOptions>? configureOptions = null)
    {
        var options = new ResourceManagementOptions();
        configureOptions?.Invoke(options);
        options.Validate();
        
        services.AddSingleton(options);
        return services.AddPipelineBehavior(typeof(ResourceManagementBehavior<,>));
    }

    /// <summary>
    /// Adds resource management behavior with predefined configuration for common scenarios.
    /// These presets provide battle-tested configurations optimized for different deployment scenarios.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="preset">The preset configuration to use</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddResourceManagementBehavior(this IServiceCollection services, ResourceManagementPreset preset)
    {
        return preset switch
        {
            ResourceManagementPreset.MemoryConstrained => services.AddResourceManagementBehavior(options =>
            {
                // Optimized for containers and memory-limited environments
                options.MaxMemoryThresholdBytes = 256_000_000; // 256MB
                options.MemoryGrowthRateThresholdBytesPerSecond = 5_000_000; // 5MB/s
                options.AutoTriggerGarbageCollection = true;
                options.ForceFullGarbageCollection = true;
                options.MonitoringIntervalSeconds = 15; // Frequent monitoring
                options.CleanupStrategy = ResourceCleanupStrategy.Aggressive;
                options.CollectDetailedMemoryStats = false; // Reduce overhead
            }),
            
            ResourceManagementPreset.HighPerformance => services.AddResourceManagementBehavior(options =>
            {
                // Optimized for performance-critical applications
                options.MaxMemoryThresholdBytes = 1_000_000_000; // 1GB
                options.MemoryGrowthRateThresholdBytesPerSecond = 50_000_000; // 50MB/s
                options.AutoTriggerGarbageCollection = false; // Let GC manage itself
                options.MonitoringIntervalSeconds = 60; // Less frequent monitoring
                options.CleanupStrategy = ResourceCleanupStrategy.Conservative;
                options.CollectDetailedMemoryStats = false;
            }),
            
            ResourceManagementPreset.Balanced => services.AddResourceManagementBehavior(options =>
            {
                // Balanced configuration for most applications
                options.MaxMemoryThresholdBytes = 512_000_000; // 512MB
                options.MemoryGrowthRateThresholdBytesPerSecond = 10_000_000; // 10MB/s
                options.AutoTriggerGarbageCollection = true;
                options.ForceFullGarbageCollection = false;
                options.MonitoringIntervalSeconds = 30;
                options.CleanupStrategy = ResourceCleanupStrategy.Balanced;
                options.CollectDetailedMemoryStats = false;
            }),
            
            ResourceManagementPreset.Development => services.AddResourceManagementBehavior(options =>
            {
                // Optimized for development and debugging
                options.MaxMemoryThresholdBytes = 2_000_000_000; // 2GB - generous for development
                options.MemoryGrowthRateThresholdBytesPerSecond = 100_000_000; // 100MB/s
                options.AutoTriggerGarbageCollection = false; // Predictable behavior for debugging
                options.MonitoringIntervalSeconds = 10; // Frequent monitoring for debugging
                options.CleanupStrategy = ResourceCleanupStrategy.Conservative;
                options.CollectDetailedMemoryStats = true; // Full diagnostics
            }),
            
            _ => services.AddResourceManagementBehavior() // Default configuration
        };
    }

    /// <summary>
    /// Adds streaming resource management behavior to the pipeline.
    /// 
    /// Streaming resource management is even more critical than regular resource management
    /// because streams can run for hours or days, making any resource leak catastrophic.
    /// 
    /// This behavior is like having a dedicated "stream shepherd" that:
    /// - Monitors memory usage as data flows through
    /// - Prevents resource accumulation over time
    /// - Takes corrective action before problems become critical
    /// - Maintains stream health without interrupting data flow
    /// 
    /// Essential for:
    /// - Large data processing operations (ETL, analytics)
    /// - Real-time data streams that run continuously
    /// - Long-running batch operations
    /// - Any stream that processes significant amounts of data
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration action to customize streaming resource management.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddStreamingResourceManagementBehavior(this IServiceCollection services,
        Action<StreamingResourceManagementOptions>? configureOptions = null)
    {
        var options = new StreamingResourceManagementOptions();
        configureOptions?.Invoke(options);
        options.Validate();
        
        services.AddSingleton(options);
        return services.AddStreamingPipelineBehavior(typeof(StreamingResourceManagementBehavior<,>));
    }

    /// <summary>
    /// Adds streaming resource management behavior with predefined configuration for common scenarios.
    /// These presets provide battle-tested configurations optimized for different streaming scenarios.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="preset">The preset configuration to use</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddStreamingResourceManagementBehavior(this IServiceCollection services, ResourceManagementPreset preset)
    {
        return preset switch
        {
            ResourceManagementPreset.MemoryConstrained => services.AddStreamingResourceManagementBehavior(options =>
            {
                // Optimized for containers and memory-limited environments
                options.MaxMemoryThresholdBytes = 256_000_000; // 256MB
                options.MemoryGrowthRateThresholdBytesPerSecond = 5_000_000; // 5MB/s
                options.AutoTriggerGarbageCollection = true;
                options.ForceFullGarbageCollection = true;
                options.MonitoringIntervalSeconds = 15; // Frequent monitoring
                options.CleanupStrategy = ResourceCleanupStrategy.Aggressive;
                options.CollectDetailedMemoryStats = false; // Reduce overhead
            }),
            
            ResourceManagementPreset.HighPerformance => services.AddStreamingResourceManagementBehavior(options =>
            {
                // Optimized for performance-critical streaming applications
                options.MaxMemoryThresholdBytes = 1_000_000_000; // 1GB
                options.MemoryGrowthRateThresholdBytesPerSecond = 50_000_000; // 50MB/s
                options.AutoTriggerGarbageCollection = false; // Let GC manage itself
                options.MonitoringIntervalSeconds = 60; // Less frequent monitoring
                options.CleanupStrategy = ResourceCleanupStrategy.Conservative;
                options.CollectDetailedMemoryStats = false;
            }),
            
            ResourceManagementPreset.Balanced => services.AddStreamingResourceManagementBehavior(options =>
            {
                // Balanced configuration for most streaming applications
                options.MaxMemoryThresholdBytes = 512_000_000; // 512MB
                options.MemoryGrowthRateThresholdBytesPerSecond = 10_000_000; // 10MB/s
                options.AutoTriggerGarbageCollection = true;
                options.ForceFullGarbageCollection = false;
                options.MonitoringIntervalSeconds = 30;
                options.CleanupStrategy = ResourceCleanupStrategy.Balanced;
                options.CollectDetailedMemoryStats = false;
            }),
            
            ResourceManagementPreset.Development => services.AddStreamingResourceManagementBehavior(options =>
            {
                // Optimized for development and debugging streaming operations
                options.MaxMemoryThresholdBytes = 2_000_000_000; // 2GB - generous for development
                options.MemoryGrowthRateThresholdBytesPerSecond = 100_000_000; // 100MB/s
                options.AutoTriggerGarbageCollection = false; // Predictable behavior for debugging
                options.MonitoringIntervalSeconds = 10; // Frequent monitoring for debugging
                options.CleanupStrategy = ResourceCleanupStrategy.Conservative;
                options.CollectDetailedMemoryStats = true; // Full diagnostics
            }),
            
            _ => services.AddStreamingResourceManagementBehavior() // Default configuration
        };
    }

    /// <summary>
    /// Adds streaming backpressure handling behavior to the pipeline.
    /// 
    /// Backpressure handling is like having a skilled traffic manager for your data streams.
    /// When data producers are faster than consumers, this behavior implements sophisticated
    /// strategies to maintain system stability and prevent crashes.
    /// 
    /// Think of backpressure as your "data traffic control system" that:
    /// - Monitors the flow rate of data through your system
    /// - Detects when consumers can't keep up with producers
    /// - Applies appropriate strategies to maintain system stability
    /// - Prevents memory exhaustion and system crashes
    /// 
    /// Critical for:
    /// - High-throughput data processing systems
    /// - Real-time streaming applications
    /// - Systems with variable processing speeds
    /// - Applications that need to handle traffic spikes gracefully
    /// 
    /// The behavior offers multiple strategies (Buffer, Drop, Throttle, Sample, Block)
    /// each optimized for different trade-offs between throughput, latency, and data completeness.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration action to customize backpressure handling.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddStreamingBackpressureBehavior(this IServiceCollection services,
        Action<BackpressureOptions>? configureOptions = null)
    {
        var options = new BackpressureOptions();
        configureOptions?.Invoke(options);
        options.Validate();
        
        services.AddSingleton(options);
        return services.AddStreamingPipelineBehavior(typeof(StreamingBackpressureBehavior<,>));
    }

    /// <summary>
    /// Adds streaming backpressure behavior with predefined configuration for common scenarios.
    /// These presets represent different philosophies for handling producer-consumer speed mismatches.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="preset">The preset configuration to use</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddStreamingBackpressureBehavior(this IServiceCollection services, BackpressurePreset preset)
    {
        return preset switch
        {
            BackpressurePreset.NoDataLoss => services.AddStreamingBackpressureBehavior(options =>
            {
                // Prioritizes data completeness over performance
                options.Strategy = BackpressureStrategy.Throttle;
                options.MaxBufferSize = 50_000; // Large buffer
                options.HighWaterMarkThreshold = 0.9; // Allow high buffer usage
                options.LowWaterMarkThreshold = 0.3; // Conservative relief
                options.MaxThrottleDelayMs = 5000; // Accept significant delays
                options.CollectDetailedMetrics = true;
            }),
            
            BackpressurePreset.HighThroughput => services.AddStreamingBackpressureBehavior(options =>
            {
                // Prioritizes throughput and responsiveness
                options.Strategy = BackpressureStrategy.Drop;
                options.MaxBufferSize = 10_000; // Moderate buffer
                options.HighWaterMarkThreshold = 0.7; // Early intervention
                options.LowWaterMarkThreshold = 0.3;
                options.PreferNewerItems = true; // Keep latest data
                options.CollectDetailedMetrics = true;
            }),
            
            BackpressurePreset.MemoryConstrained => services.AddStreamingBackpressureBehavior(options =>
            {
                // Optimized for low-memory environments
                options.Strategy = BackpressureStrategy.Sample;
                options.MaxBufferSize = 1_000; // Small buffer
                options.HighWaterMarkThreshold = 0.5; // Very early intervention
                options.LowWaterMarkThreshold = 0.2;
                options.SampleRate = 2; // Process every other item under pressure
                options.CollectDetailedMetrics = false; // Reduce overhead
            }),
            
            BackpressurePreset.RealTime => services.AddStreamingBackpressureBehavior(options =>
            {
                // Optimized for real-time applications
                options.Strategy = BackpressureStrategy.Drop;
                options.MaxBufferSize = 5_000; // Small buffer for low latency
                options.HighWaterMarkThreshold = 0.6;
                options.LowWaterMarkThreshold = 0.2;
                options.PreferNewerItems = true; // Always keep latest data
                options.CollectDetailedMetrics = true;
            }),
            
            BackpressurePreset.Analytics => services.AddStreamingBackpressureBehavior(options =>
            {
                // Optimized for analytics where sampling is acceptable
                options.Strategy = BackpressureStrategy.Sample;
                options.MaxBufferSize = 25_000; // Large buffer for batch processing
                options.HighWaterMarkThreshold = 0.8;
                options.LowWaterMarkThreshold = 0.4;
                options.SampleRate = 10; // 10% sampling under pressure
                options.CollectDetailedMetrics = true;
            }),
            
            BackpressurePreset.Balanced => services.AddStreamingBackpressureBehavior(options =>
            {
                // Balanced approach suitable for most scenarios
                options.Strategy = BackpressureStrategy.Buffer;
                options.MaxBufferSize = 10_000;
                options.HighWaterMarkThreshold = 0.8;
                options.LowWaterMarkThreshold = 0.5;
                options.CollectDetailedMetrics = true;
            }),
            
            _ => services.AddStreamingBackpressureBehavior() // Default configuration
        };
    }

    /// <summary>
    /// Adds a complete streaming resilience and efficiency package.
    /// This combines resource management and backpressure handling with the existing
    /// resilience package for comprehensive stream protection.
    /// 
    /// Think of this as the "premium protection plan" for your streaming operations.
    /// It provides:
    /// - **Resource Management**: Prevents memory leaks and resource exhaustion
    /// - **Backpressure Handling**: Manages producer-consumer speed mismatches
    /// - **Retry Logic**: Handles transient failures gracefully
    /// - **Circuit Breaking**: Protects against cascade failures
    /// - **Performance Monitoring**: Tracks stream health and efficiency
    /// - **Comprehensive Logging**: Provides visibility into all operations
    /// 
    /// This package is recommended for production streaming systems where
    /// reliability, efficiency, and observability are all critical requirements.
    ///
    /// Registration order (outermost first): resource management, backpressure, health check, performance, circuit
    /// breaker, retry, logging. As in <see cref="AddStreamingResiliencePackage"/>, the retry runs inside the circuit
    /// breaker so that it sees the handler's own exceptions rather than the circuit breaker's
    /// <see cref="FS.Mediator.Features.StreamHandling.Exceptions.StreamingOperationException"/>.
    /// </summary>
    /// <param name="services">The service collection to add behaviors to.</param>
    /// <param name="resourcePreset">Resource management preset (default: Balanced)</param>
    /// <param name="backpressurePreset">Backpressure preset (default: Balanced)</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddStreamingPlatinumPackage(this IServiceCollection services,
        ResourceManagementPreset resourcePreset = ResourceManagementPreset.Balanced,
        BackpressurePreset backpressurePreset = BackpressurePreset.Balanced)
    {
        return services
            // Resource management comes first to monitor memory usage
            .AddStreamingResourceManagementBehavior(resourcePreset)
            
            // Backpressure handling manages data flow rates
            .AddStreamingBackpressureBehavior(backpressurePreset)
            
            // Health monitoring provides comprehensive diagnostics
            .AddStreamingHealthCheckBehavior(HealthCheckPreset.DataProcessing)
            
            // Performance monitoring tracks efficiency
            .AddStreamingPerformanceBehavior(options =>
            {
                options.TimeToFirstItemWarningMs = 3000;
                options.MinimumThroughputItemsPerSecond = 50;
                options.ThroughputCheckIntervalSeconds = 20;
            })
            
            // Circuit breaker for system protection
            .AddStreamingCircuitBreakerBehavior(options =>
            {
                options.FailureThresholdPercentage = 50.0;
                options.MinimumThroughput = 3;
                options.SamplingDuration = TimeSpan.FromMinutes(3);
                options.DurationOfBreak = TimeSpan.FromMinutes(1);
            })
            
            // Retry logic for resilience, inside the circuit breaker so it sees the handler's own exceptions
            .AddStreamingRetryBehavior(options =>
            {
                options.MaxRetryAttempts = 2;
                options.InitialDelay = TimeSpan.FromSeconds(1);
                options.RetryStrategy = RetryStrategy.ExponentialBackoff;
                options.MaxTotalRetryTime = TimeSpan.FromMinutes(3);
            })
            
            // Comprehensive logging ties everything together
            .AddStreamingLoggingBehavior(options =>
            {
                options.LogProgressEveryNItems = 2500;
                options.LogProgressEveryNSeconds = 45;
            });
    }

    #endregion

    #region Validation Behaviors

    /// <summary>
    /// Adds request validation behavior to the pipeline.
    ///
    /// Validation is like a customs checkpoint for your requests. Before any request
    /// reaches its handler, all registered <see cref="IValidator{TRequest}"/> implementations
    /// are executed to ensure the request meets your application's rules.
    ///
    /// The validation behavior:
    /// - Discovers all validators for the request type via DI
    /// - Executes all validators in parallel for maximum performance
    /// - Collects failures and applies severity-based handling:
    ///   * Error → throws ValidationException (request blocked)
    ///   * Warning → logged at Warning level (request continues)
    ///   * Info → logged at Debug level (request continues)
    /// - Has zero overhead when no validators are registered
    ///
    /// This should be one of the first behaviors in the pipeline to reject
    /// invalid requests before any business logic or external calls execute.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddValidationBehavior(this IServiceCollection services)
    {
        return services.AddPipelineBehavior(typeof(ValidationBehavior<,>));
    }

    /// <summary>
    /// Adds streaming request validation behavior to the pipeline.
    ///
    /// This is the streaming counterpart to <see cref="AddValidationBehavior"/>.
    /// It validates the streaming request once before the stream starts producing data,
    /// ensuring invalid requests never begin streaming (saving resources and providing
    /// immediate error feedback).
    ///
    /// Unlike other streaming behaviors, this does NOT use the Channel-based pattern
    /// because validation is a pure pre-check that completes before any items flow.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddStreamingValidationBehavior(this IServiceCollection services)
    {
        return services.AddStreamingPipelineBehavior(typeof(StreamingValidationBehavior<,>));
    }

    #endregion

    #region Exception Handling Behaviors

    /// <summary>
    /// Adds centralized exception handling behavior to the pipeline.
    ///
    /// Think of this as your application's emergency response system. When a request
    /// handler throws an exception, this behavior:
    /// 1. Identifies the exception type
    /// 2. Resolves the most specific registered handler (walks the type hierarchy)
    /// 3. Gives the handler a chance to provide a recovery response
    /// 4. Returns the recovery response, or rethrows based on configuration
    ///
    /// This is particularly powerful for:
    /// - Returning cached data when a live service fails
    /// - Converting infrastructure exceptions to user-friendly responses
    /// - Implementing graceful degradation strategies
    /// - Centralizing exception logging and monitoring
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration to control rethrow and logging behavior.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddExceptionHandlingBehavior(this IServiceCollection services,
        Action<ExceptionHandlingOptions>? configureOptions = null)
    {
        var options = new ExceptionHandlingOptions();
        configureOptions?.Invoke(options);

        services.AddSingleton(options);
        return services.AddPipelineBehavior(typeof(ExceptionHandlingBehavior<,>));
    }

    /// <summary>
    /// Adds streaming exception handling behavior to the pipeline.
    ///
    /// This is the streaming counterpart to <see cref="AddExceptionHandlingBehavior"/>.
    /// It uses the Channel-based pattern to safely catch exceptions during stream
    /// enumeration and invoke registered exception handlers for side effects
    /// (logging, alerting, cleanup).
    ///
    /// Items already yielded before the exception are preserved and delivered
    /// to the consumer. The exception is evaluated after the channel drains.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration to control rethrow and logging behavior.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddStreamingExceptionHandlingBehavior(this IServiceCollection services,
        Action<StreamingExceptionHandlingOptions>? configureOptions = null)
    {
        var options = new StreamingExceptionHandlingOptions();
        configureOptions?.Invoke(options);

        services.AddSingleton(options);
        return services.AddStreamingPipelineBehavior(typeof(StreamingExceptionHandlingBehavior<,>));
    }

    #endregion

    #region Timeout Behaviors

    /// <summary>
    /// Adds timeout enforcement behavior to the pipeline.
    ///
    /// Think of this as a chess clock for your requests. Each request gets a fixed
    /// amount of time to complete, and when the clock runs out, the request is
    /// cancelled with a <see cref="FS.Mediator.Features.Timeout.Exceptions.MediatorTimeoutException"/>
    /// that includes the request type and configured timeout for diagnostics.
    ///
    /// The behavior uses <see cref="CancellationTokenSource.CreateLinkedTokenSource(CancellationToken, CancellationToken)"/>
    /// to combine the caller's cancellation with the timeout, ensuring both are respected.
    /// Only timeout-caused cancellations are wrapped; caller-initiated cancellations
    /// propagate as normal <see cref="OperationCanceledException"/>.
    ///
    /// This protects against:
    /// - Runaway database queries that hold connections indefinitely
    /// - External API calls that hang due to network issues
    /// - Deadlocked operations that block forever
    /// - Resource exhaustion from accumulated slow operations
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration to set the timeout duration. Default is 30 seconds.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddTimeoutBehavior(this IServiceCollection services,
        Action<TimeoutOptions>? configureOptions = null)
    {
        var options = new TimeoutOptions();
        configureOptions?.Invoke(options);
        options.Validate();

        services.AddSingleton(options);
        return services.AddPipelineBehavior(typeof(TimeoutBehavior<,>));
    }

    /// <summary>
    /// Adds timeout enforcement behavior with a predefined configuration for common scenarios.
    /// These presets provide battle-tested timeout values optimized for different operation types,
    /// saving you from having to research appropriate timeout values for each scenario.
    ///
    /// Available presets:
    /// - QuickResponse (5s): Cache lookups, simple CRUD reads
    /// - Standard (30s): Database queries, typical API calls
    /// - LongRunning (2min): Report generation, file processing
    /// - Batch (10min): Data migrations, bulk operations
    /// - ExternalApi (15s): Third-party API calls, microservice communication
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="preset">The preset configuration to use.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddTimeoutBehavior(this IServiceCollection services, TimeoutPreset preset)
    {
        return preset switch
        {
            TimeoutPreset.QuickResponse => services.AddTimeoutBehavior(options =>
            {
                options.DefaultTimeout = TimeSpan.FromSeconds(5);
            }),

            TimeoutPreset.Standard => services.AddTimeoutBehavior(options =>
            {
                options.DefaultTimeout = TimeSpan.FromSeconds(30);
            }),

            TimeoutPreset.LongRunning => services.AddTimeoutBehavior(options =>
            {
                options.DefaultTimeout = TimeSpan.FromMinutes(2);
            }),

            TimeoutPreset.Batch => services.AddTimeoutBehavior(options =>
            {
                options.DefaultTimeout = TimeSpan.FromMinutes(10);
            }),

            TimeoutPreset.ExternalApi => services.AddTimeoutBehavior(options =>
            {
                options.DefaultTimeout = TimeSpan.FromSeconds(15);
            }),

            _ => services.AddTimeoutBehavior()
        };
    }

    /// <summary>
    /// Adds streaming timeout enforcement behavior to the pipeline.
    ///
    /// This is the streaming counterpart to <see cref="AddTimeoutBehavior(IServiceCollection, Action{TimeoutOptions}?)"/>.
    /// The timeout covers the entire stream duration from the moment enumeration begins
    /// until the last item is yielded. Uses the Channel-based pattern with a linked
    /// <see cref="CancellationTokenSource"/> passed to the background producer task.
    ///
    /// This protects against streams that produce data indefinitely, slow producers
    /// that drip-feed items but never finish, and hung connections to external data sources.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="configureOptions">Optional configuration to set the timeout duration. Default is 30 seconds.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured options contain an invalid value.</exception>
    public static IServiceCollection AddStreamingTimeoutBehavior(this IServiceCollection services,
        Action<StreamingTimeoutOptions>? configureOptions = null)
    {
        var options = new StreamingTimeoutOptions();
        configureOptions?.Invoke(options);
        options.Validate();

        services.AddSingleton(options);
        return services.AddStreamingPipelineBehavior(typeof(StreamingTimeoutBehavior<,>));
    }

    /// <summary>
    /// Adds streaming timeout enforcement behavior with a predefined configuration.
    /// Uses the same presets as the regular timeout behavior.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <param name="preset">The preset configuration to use.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddStreamingTimeoutBehavior(this IServiceCollection services, TimeoutPreset preset)
    {
        return preset switch
        {
            TimeoutPreset.QuickResponse => services.AddStreamingTimeoutBehavior(options =>
            {
                options.DefaultTimeout = TimeSpan.FromSeconds(5);
            }),

            TimeoutPreset.Standard => services.AddStreamingTimeoutBehavior(options =>
            {
                options.DefaultTimeout = TimeSpan.FromSeconds(30);
            }),

            TimeoutPreset.LongRunning => services.AddStreamingTimeoutBehavior(options =>
            {
                options.DefaultTimeout = TimeSpan.FromMinutes(2);
            }),

            TimeoutPreset.Batch => services.AddStreamingTimeoutBehavior(options =>
            {
                options.DefaultTimeout = TimeSpan.FromMinutes(10);
            }),

            TimeoutPreset.ExternalApi => services.AddStreamingTimeoutBehavior(options =>
            {
                options.DefaultTimeout = TimeSpan.FromSeconds(15);
            }),

            _ => services.AddStreamingTimeoutBehavior()
        };
    }

    #endregion

    #region Pre/Post Processing Behaviors

    /// <summary>
    /// Adds request pre-processor behavior to the pipeline.
    ///
    /// Pre-processors are like the preparation steps before a surgery. Before the handler
    /// (surgeon) begins, each pre-processor ensures the environment is ready:
    /// - Authorization checks are performed
    /// - Request enrichment (correlation IDs, timestamps) is applied
    /// - Input sanitization is completed
    /// - Audit logging records the incoming request
    ///
    /// All registered <see cref="IRequestPreProcessor{TRequest}"/> implementations
    /// are executed sequentially before the handler. If any pre-processor throws,
    /// the handler is never reached. Zero overhead when none are registered.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddRequestPreProcessorBehavior(this IServiceCollection services)
    {
        return services.AddPipelineBehavior(typeof(RequestPreProcessorBehavior<,>));
    }

    /// <summary>
    /// Adds request post-processor behavior to the pipeline.
    ///
    /// Post-processors are like the post-game analysis after a match. After the handler
    /// completes successfully, each post-processor observes the request and response:
    /// - Audit logging records the outcome
    /// - Cache population stores the response for future requests
    /// - Notification dispatch triggers events based on the result
    /// - Metrics collection records response characteristics
    ///
    /// Post-processors only run on success (exceptions skip post-processing).
    /// Post-processor failures are logged but don't affect the response already
    /// captured from the handler. Zero overhead when none are registered.
    /// </summary>
    /// <param name="services">The service collection to add the behavior to.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddRequestPostProcessorBehavior(this IServiceCollection services)
    {
        return services.AddPipelineBehavior(typeof(RequestPostProcessorBehavior<,>));
    }

    #endregion

    #region Request/Response Interceptors

    /// <summary>
    /// Registers a typed request interceptor for specific request and response types.
    /// Request interceptors execute before the pipeline and are perfect for request validation,
    /// transformation, and security checks. Think of them as "request guards" that ensure
    /// only properly formatted and authorized requests enter your system.
    /// </summary>
    /// <typeparam name="TRequest">The type of request to intercept</typeparam>
    /// <typeparam name="TResponse">The type of response expected</typeparam>
    /// <typeparam name="TInterceptor">The interceptor implementation type</typeparam>
    /// <param name="services">The service collection to register with</param>
    /// <param name="serviceLifetime">The service lifetime (default is Scoped)</param>
    /// <returns>The service collection for chaining</returns>
    public static IServiceCollection AddRequestInterceptor<TRequest, TResponse, TInterceptor>(
        this IServiceCollection services,
        ServiceLifetime serviceLifetime = ServiceLifetime.Scoped)
        where TRequest : IRequest<TResponse>
        where TInterceptor : class, IRequestInterceptor<TRequest, TResponse>
    {
        services.Add(new ServiceDescriptor(
            typeof(IRequestInterceptor<TRequest, TResponse>),
            typeof(TInterceptor),
            serviceLifetime));
        
        return services;
    }

    /// <summary>
    /// Registers a typed request interceptor using a factory function.
    /// This overload is useful when your interceptor needs complex initialization
    /// or depends on runtime configuration that can't be resolved through DI alone.
    /// </summary>
    /// <typeparam name="TRequest">The type of request to intercept</typeparam>
    /// <typeparam name="TResponse">The type of response expected</typeparam>
    /// <typeparam name="TInterceptor">The interceptor implementation type</typeparam>
    /// <param name="services">The service collection to register with</param>
    /// <param name="factory">Factory function to create the interceptor</param>
    /// <param name="serviceLifetime">The service lifetime (default is Scoped)</param>
    /// <returns>The service collection for chaining</returns>
    public static IServiceCollection AddRequestInterceptor<TRequest, TResponse, TInterceptor>(
        this IServiceCollection services,
        Func<IServiceProvider, TInterceptor> factory,
        ServiceLifetime serviceLifetime = ServiceLifetime.Scoped)
        where TRequest : IRequest<TResponse>
        where TInterceptor : class, IRequestInterceptor<TRequest, TResponse>
    {
        services.Add(new ServiceDescriptor(
            typeof(IRequestInterceptor<TRequest, TResponse>),
            factory,
            serviceLifetime));
        
        return services;
    }

    /// <summary>
    /// Registers a typed response interceptor for specific request and response types.
    /// Response interceptors execute after the pipeline completes successfully and are perfect
    /// for response transformation, caching, and enrichment. Think of them as "response
    /// enhancers" that add value to your outgoing data.
    /// </summary>
    /// <typeparam name="TRequest">The type of request that generates the response</typeparam>
    /// <typeparam name="TResponse">The type of response to intercept</typeparam>
    /// <typeparam name="TInterceptor">The interceptor implementation type</typeparam>
    /// <param name="services">The service collection to register with</param>
    /// <param name="serviceLifetime">The service lifetime (default is Scoped)</param>
    /// <returns>The service collection for chaining</returns>
    public static IServiceCollection AddResponseInterceptor<TRequest, TResponse, TInterceptor>(
        this IServiceCollection services,
        ServiceLifetime serviceLifetime = ServiceLifetime.Scoped)
        where TRequest : IRequest<TResponse>
        where TInterceptor : class, IResponseInterceptor<TRequest, TResponse>
    {
        services.Add(new ServiceDescriptor(
            typeof(IResponseInterceptor<TRequest, TResponse>),
            typeof(TInterceptor),
            serviceLifetime));
        
        return services;
    }

    /// <summary>
    /// Registers a typed response interceptor using a factory function.
    /// This overload provides flexibility for complex interceptor initialization scenarios.
    /// </summary>
    /// <typeparam name="TRequest">The type of request that generates the response</typeparam>
    /// <typeparam name="TResponse">The type of response to intercept</typeparam>
    /// <typeparam name="TInterceptor">The interceptor implementation type</typeparam>
    /// <param name="services">The service collection to register with</param>
    /// <param name="factory">Factory function to create the interceptor</param>
    /// <param name="serviceLifetime">The service lifetime (default is Scoped)</param>
    /// <returns>The service collection for chaining</returns>
    public static IServiceCollection AddResponseInterceptor<TRequest, TResponse, TInterceptor>(
        this IServiceCollection services,
        Func<IServiceProvider, TInterceptor> factory,
        ServiceLifetime serviceLifetime = ServiceLifetime.Scoped)
        where TRequest : IRequest<TResponse>
        where TInterceptor : class, IResponseInterceptor<TRequest, TResponse>
    {
        services.Add(new ServiceDescriptor(
            typeof(IResponseInterceptor<TRequest, TResponse>),
            factory,
            serviceLifetime));
        
        return services;
    }

    /// <summary>
    /// Registers a global request interceptor that can process any request type.
    /// Global interceptors are powerful tools for implementing system-wide concerns
    /// like security, auditing, and correlation tracking that apply to all requests.
    /// </summary>
    /// <typeparam name="TInterceptor">The global interceptor implementation type</typeparam>
    /// <param name="services">The service collection to register with</param>
    /// <param name="serviceLifetime">The service lifetime (default is Scoped)</param>
    /// <returns>The service collection for chaining</returns>
    public static IServiceCollection AddGlobalRequestInterceptor<TInterceptor>(
        this IServiceCollection services,
        ServiceLifetime serviceLifetime = ServiceLifetime.Scoped)
        where TInterceptor : class, IGlobalRequestInterceptor
    {
        services.Add(new ServiceDescriptor(
            typeof(IGlobalRequestInterceptor),
            typeof(TInterceptor),
            serviceLifetime));
        
        return services;
    }

    /// <summary>
    /// Registers a global response interceptor that can process any response type.
    /// Global response interceptors are ideal for cross-cutting concerns that need to
    /// affect all outgoing responses, such as adding security headers or performance metrics.
    /// </summary>
    /// <typeparam name="TInterceptor">The global interceptor implementation type</typeparam>
    /// <param name="services">The service collection to register with</param>
    /// <param name="serviceLifetime">The service lifetime (default is Scoped)</param>
    /// <returns>The service collection for chaining</returns>
    public static IServiceCollection AddGlobalResponseInterceptor<TInterceptor>(
        this IServiceCollection services,
        ServiceLifetime serviceLifetime = ServiceLifetime.Scoped)
        where TInterceptor : class, IGlobalResponseInterceptor
    {
        services.Add(new ServiceDescriptor(
            typeof(IGlobalResponseInterceptor),
            typeof(TInterceptor),
            serviceLifetime));
        
        return services;
    }

    #endregion

    #region Notification Publishing

    /// <summary>
    /// Replaces the notification publisher with <typeparamref name="TPublisher"/>, resolved from the container.
    /// The publisher decides how the handlers of a published notification run (in parallel, one by one, how failures
    /// are reported). Without this call <see cref="ParallelNotificationPublisher"/> is used.
    /// Can be called before or after <see cref="AddFSMediator"/>; the last call wins.
    /// </summary>
    /// <typeparam name="TPublisher">The publisher implementation.</typeparam>
    /// <param name="services">The service collection to register with.</param>
    /// <param name="serviceLifetime">The publisher's lifetime (default is Singleton). Use Scoped when it depends on
    /// scoped services.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddNotificationPublisher<TPublisher>(
        this IServiceCollection services,
        ServiceLifetime serviceLifetime = ServiceLifetime.Singleton)
        where TPublisher : class, INotificationPublisher
    {
        services.RemoveAll<INotificationPublisher>();
        services.Add(new ServiceDescriptor(typeof(INotificationPublisher), typeof(TPublisher), serviceLifetime));
        return services;
    }

    /// <summary>
    /// Replaces the notification publisher with one of the built-in strategies:
    /// <see cref="NotificationPublishStrategy.Parallel"/> (the default),
    /// <see cref="NotificationPublishStrategy.Sequential"/> (in registration order, stops at the first exception) or
    /// <see cref="NotificationPublishStrategy.SequentialContinueOnException"/> (in registration order, runs every
    /// handler, then throws an <see cref="AggregateException"/> with all failures).
    /// Can be called before or after <see cref="AddFSMediator"/>; the last call wins.
    /// </summary>
    /// <param name="services">The service collection to register with.</param>
    /// <param name="strategy">The publish strategy.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="strategy"/> is not a defined value.</exception>
    public static IServiceCollection AddNotificationPublisher(this IServiceCollection services, NotificationPublishStrategy strategy)
    {
        return strategy switch
        {
            NotificationPublishStrategy.Parallel => services.AddNotificationPublisher<ParallelNotificationPublisher>(),
            NotificationPublishStrategy.Sequential => services.AddNotificationPublisher<SequentialNotificationPublisher>(),
            NotificationPublishStrategy.SequentialContinueOnException =>
                services.AddNotificationPublisher<SequentialContinueOnExceptionNotificationPublisher>(),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy), strategy, "Unknown notification publish strategy.")
        };
    }

    #endregion

    #region Private Helper Methods

    /// <summary>
    /// Scans assemblies for request handlers, stream handlers, and notification handlers.
    /// This method uses reflection to automatically discover and register all handler types,
    /// saving you from having to manually register each one.
    /// </summary>
    private static void RegisterHandlers(IServiceCollection services, Assembly[] assemblies)
    {
        var handlerTypes = GetHandlerTypes(assemblies);

        foreach (var handlerType in handlerTypes)
        {
            var interfaces = handlerType.GetInterfaces()
                .Where(i => i.IsGenericType && 
                           (i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>) ||
                            i.GetGenericTypeDefinition() == typeof(IRequestHandler<>) ||
                            i.GetGenericTypeDefinition() == typeof(IStreamRequestHandler<,>) ||
                            i.GetGenericTypeDefinition() == typeof(INotificationHandler<>)))
                .ToList();

            foreach (var interfaceType in interfaces)
            {
                services.TryAddEnumerable(ServiceDescriptor.Scoped(interfaceType, handlerType));
            }
        }
    }

    /// <summary>
    /// Scans assemblies for interceptor implementations and registers them automatically.
    /// This provides a convention-based approach where any class implementing interceptor
    /// interfaces will be automatically discovered and registered.
    /// </summary>
    private static void RegisterInterceptors(IServiceCollection services, Assembly[] assemblies)
    {
        var interceptorTypes = GetInterceptorTypes(assemblies);

        foreach (var interceptorType in interceptorTypes)
        {
            var interfaces = interceptorType.GetInterfaces()
                .Where(i => i.IsGenericType && 
                           (i.GetGenericTypeDefinition() == typeof(IRequestInterceptor<,>) || 
                            i.GetGenericTypeDefinition() == typeof(IResponseInterceptor<,>)))
                .ToList();

            // Also check for global interceptor interfaces
            var globalInterfaces = interceptorType.GetInterfaces()
                .Where(i => i == typeof(IGlobalRequestInterceptor) || i == typeof(IGlobalResponseInterceptor))
                .ToList();

            // Register typed interceptors
            foreach (var interfaceType in interfaces)
            {
                services.TryAddEnumerable(ServiceDescriptor.Scoped(interfaceType, interceptorType));
            }

            // Register global interceptors
            foreach (var interfaceType in globalInterfaces)
            {
                services.TryAddEnumerable(ServiceDescriptor.Scoped(interfaceType, interceptorType));
            }
        }
    }

    /// <summary>
    /// Discovers all handler types in the provided assemblies using reflection.
    /// This method looks for classes that implement the core handler interfaces.
    /// </summary>
    private static IEnumerable<Type> GetHandlerTypes(Assembly[] assemblies)
    {
        return assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false })
            .Where(type => type.GetInterfaces()
                .Any(i => i.IsGenericType && 
                         (i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>) ||
                          i.GetGenericTypeDefinition() == typeof(IRequestHandler<>) ||
                          i.GetGenericTypeDefinition() == typeof(IStreamRequestHandler<,>) ||
                          i.GetGenericTypeDefinition() == typeof(INotificationHandler<>))));
    }

    /// <summary>
    /// Discovers all interceptor types in the provided assemblies using reflection.
    /// This method looks for classes that implement any of the interceptor interfaces.
    /// </summary>
    private static IEnumerable<Type> GetInterceptorTypes(Assembly[] assemblies)
    {
        return assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false })
            .Where(type => type.GetInterfaces()
                .Any(i => (i.IsGenericType &&
                          (i.GetGenericTypeDefinition() == typeof(IRequestInterceptor<,>) ||
                           i.GetGenericTypeDefinition() == typeof(IResponseInterceptor<,>))) ||
                         i == typeof(IGlobalRequestInterceptor) ||
                         i == typeof(IGlobalResponseInterceptor)));
    }

    /// <summary>
    /// Scans assemblies for <see cref="IValidator{TRequest}"/> implementations
    /// and registers them as Scoped services. This enables automatic discovery
    /// of validators without manual registration for each request type.
    /// </summary>
    private static void RegisterValidators(IServiceCollection services, Assembly[] assemblies)
    {
        var validatorTypes = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false })
            .Where(type => type.GetInterfaces()
                .Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IValidator<>)));

        foreach (var validatorType in validatorTypes)
        {
            var interfaces = validatorType.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IValidator<>))
                .ToList();

            foreach (var interfaceType in interfaces)
            {
                services.TryAddEnumerable(ServiceDescriptor.Scoped(interfaceType, validatorType));
            }
        }
    }

    /// <summary>
    /// Scans assemblies for <see cref="IExceptionHandler{TRequest,TResponse,TException}"/>
    /// implementations and registers them as Scoped services. This enables automatic
    /// discovery of exception handlers for the centralized exception handling behavior.
    /// </summary>
    private static void RegisterExceptionHandlers(IServiceCollection services, Assembly[] assemblies)
    {
        var handlerTypes = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false })
            .Where(type => type.GetInterfaces()
                .Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IExceptionHandler<,,>)));

        foreach (var handlerType in handlerTypes)
        {
            var interfaces = handlerType.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IExceptionHandler<,,>))
                .ToList();

            foreach (var interfaceType in interfaces)
            {
                services.TryAddEnumerable(ServiceDescriptor.Scoped(interfaceType, handlerType));
            }
        }
    }

    /// <summary>
    /// Scans assemblies for <see cref="IRequestPreProcessor{TRequest}"/> and
    /// <see cref="IRequestPostProcessor{TRequest,TResponse}"/> implementations
    /// and registers them as Scoped services. This enables automatic discovery
    /// of pre/post processors for the processing behaviors.
    /// </summary>
    private static void RegisterProcessors(IServiceCollection services, Assembly[] assemblies)
    {
        var processorTypes = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false })
            .Where(type => type.GetInterfaces()
                .Any(i => i.IsGenericType &&
                         (i.GetGenericTypeDefinition() == typeof(IRequestPreProcessor<>) ||
                          i.GetGenericTypeDefinition() == typeof(IRequestPostProcessor<,>))));

        foreach (var processorType in processorTypes)
        {
            var interfaces = processorType.GetInterfaces()
                .Where(i => i.IsGenericType &&
                           (i.GetGenericTypeDefinition() == typeof(IRequestPreProcessor<>) ||
                            i.GetGenericTypeDefinition() == typeof(IRequestPostProcessor<,>)))
                .ToList();

            foreach (var interfaceType in interfaces)
            {
                services.TryAddEnumerable(ServiceDescriptor.Scoped(interfaceType, processorType));
            }
        }
    }

    #endregion
}
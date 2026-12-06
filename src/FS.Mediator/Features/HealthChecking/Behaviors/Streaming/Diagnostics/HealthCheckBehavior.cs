using FS.Mediator.Internal;
using System.Globalization;
using System.Runtime.CompilerServices;
using FS.Mediator.Features.HealthChecking.Models;
using FS.Mediator.Features.HealthChecking.Models.Enums;
using FS.Mediator.Features.HealthChecking.Models.Options;
using FS.Mediator.Features.HealthChecking.Services;
using FS.Mediator.Features.ResourceManagement.Core;
using FS.Mediator.Features.StreamHandling.Core;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Features.HealthChecking.Behaviors.Streaming.Diagnostics;

/// <summary>
/// Comprehensive health check and diagnostics behavior for streaming operations.
/// 
/// This behavior implements a sophisticated health monitoring system that tracks
/// multiple aspects of stream performance and health. It's designed to be non-intrusive
/// while providing deep insights into stream behavior.
/// 
/// Key capabilities:
/// - Real-time performance monitoring (throughput, latency)
/// - Resource usage tracking (memory, GC pressure)
/// - Health status assessment with configurable thresholds
/// - Timer-driven stall detection, so a stream that stops producing items is reported while it is stuck
/// - Integration with monitoring systems through IStreamHealthReporter
/// - Detailed diagnostic information collection
/// 
/// The behavior uses the channel-based pattern to ensure all health checking
/// logic is separated from the yielding operations, preventing any interference
/// with the stream's performance.
///
/// The channel holds a single item, so the upstream is read at the consumer's pace and the producer regularly waits
/// for the consumer to take an item. Stall detection is about the upstream only: while the producer waits for the
/// consumer the stream is not considered idle, and the idle time of the next item is counted from the moment the
/// consumer took the previous one (<see cref="StreamHealthMetrics.LastItemTime"/> is moved to that moment). A slow
/// consumer is therefore never reported as a stalled stream. Throughput (<see cref="StreamHealthMetrics.CurrentThroughput"/>)
/// is end-to-end: it is the rate at which items flow through the stream, which a slow consumer does lower.
/// </summary>
/// <typeparam name="TRequest">The type of streaming request</typeparam>
/// <typeparam name="TResponse">The type of each item in the stream</typeparam>
public class HealthCheckBehavior<TRequest, TResponse>(
    ILogger<HealthCheckBehavior<TRequest, TResponse>> logger,
    HealthCheckBehaviorOptions options,
    IStreamHealthReporter healthReporter,
    TimeProvider? timeProvider = null,
    IGarbageCollector? garbageCollector = null)
    : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    private readonly HealthCheckBehaviorOptions _options = OptionGuard.Validated(options, static o => o.Validate());
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly IGarbageCollector _gc = garbageCollector ?? SystemGarbageCollector.Instance;

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    /// <inheritdoc />
    public async IAsyncEnumerable<TResponse> HandleAsync(
        TRequest request, 
        StreamRequestHandlerDelegate<TResponse> next,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Initialize health metrics for this stream instance
        var healthMetrics = new StreamHealthMetrics(_timeProvider, _gc, _options)
        {
            RequestTypeName = typeof(TRequest).Name
        };
        
        logger.LogInformation("Starting health monitoring for stream {RequestType} with correlation {CorrelationId}", 
            healthMetrics.RequestTypeName, healthMetrics.CorrelationId);

        // Create channel for separating health monitoring from yielding
        var channel = HandoffChannel.Create<TResponse>();
        var reader = channel.Reader;
        var writer = channel.Writer;

        // Stops the producer when the consumer stops enumerating early (break / dispose); otherwise the
        // background task would stay blocked on the full channel, holding the upstream stream open.
        using var producerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var producerToken = producerCts.Token;

        // Stall detection runs on a timer for as long as the stream is open: a stalled upstream produces no items, so a
        // check that only ran when an item arrived would never see the stall. Disposed when the stream ends or the
        // consumer leaves early.
        var stallState = new StallState();
        var stallCheckPeriod = TimeSpan.FromSeconds(
            Math.Max(1, Math.Min(_options.HealthCheckIntervalSeconds, _options.StallDetectionThresholdSeconds)));
        using var stallTimer = _timeProvider.CreateTimer(
            _ => CheckForStall(healthMetrics, stallState, producerToken), null, stallCheckPeriod, stallCheckPeriod);

        // Health monitoring task runs in background with full error handling capability
        var monitoringTask = Task.Run(async () =>
        {
            var lastHealthCheck = UtcNow;
            
            try
            {
                // Process the stream while continuously monitoring health
                await foreach (var item in next(producerToken))
                {
                    // Record that we successfully processed an item
                    healthMetrics.RecordItemProcessed();
                    
                    // Perform periodic health assessments
                    var now = UtcNow;
                    if ((now - lastHealthCheck).TotalSeconds >= _options.HealthCheckIntervalSeconds)
                    {
                        await PerformHealthCheckAsync(healthMetrics, producerToken);
                        lastHealthCheck = now;
                    }
                    
                    // Handle memory pressure if configured
                    if (_options.AutoTriggerGarbageCollection)
                    {
                        await HandleMemoryPressureAsync(healthMetrics);
                    }
                    
                    // Write item to channel for consumption. Waiting for the consumer is not an upstream stall: the
                    // stall check skips the wait, and the idle time of the next item starts once the consumer took this one.
                    producerToken.ThrowIfCancellationRequested();
                    if (!writer.TryWrite(item))
                    {
                        lock (stallState.Gate) stallState.WaitingOnConsumer = true;
                        try
                        {
                            await writer.WriteAsync(item, producerToken).ConfigureAwait(false);
                        }
                        finally
                        {
                            lock (stallState.Gate)
                            {
                                stallState.WaitingOnConsumer = false;
                                healthMetrics.LastItemTime = UtcNow;
                            }
                        }
                    }
                }
                
                // Stream completed successfully - perform final health assessment
                healthMetrics.HealthStatus = StreamHealthStatus.Healthy;
                await PerformFinalHealthReportAsync(healthMetrics, producerToken);
                
                logger.LogInformation("Health monitoring completed for stream {CorrelationId}. Final status: {HealthStatus}, Items processed: {ItemCount}",
                    healthMetrics.CorrelationId, healthMetrics.HealthStatus, healthMetrics.TotalItems);
            }
            catch (OperationCanceledException)
            {
                // Stream was cancelled - this is normal, not a health issue
                healthMetrics.HealthStatus = StreamHealthStatus.Healthy;
                logger.LogInformation("Stream {CorrelationId} was cancelled after processing {ItemCount} items",
                    healthMetrics.CorrelationId, healthMetrics.TotalItems);
            }
            catch (Exception ex)
            {
                // Stream failed - record the error and update health status
                healthMetrics.RecordError(ex);
                healthMetrics.HealthStatus = StreamHealthStatus.Failed;
                
                // Report critical issue
                var criticalWarning = new HealthWarning
                {
                    Timestamp = UtcNow,
                    Type = HealthWarningType.ErrorOccurred,
                    Message = "Stream processing failed with unhandled exception",
                    Details = ex.ToString(),
                    Recommendation = "Review error details and consider implementing retry logic or error handling"
                };
                
                await healthReporter.ReportCriticalIssueAsync(healthMetrics, criticalWarning, producerToken);
                
                logger.LogError(ex, "Health monitoring detected stream failure for {CorrelationId} after processing {ItemCount} items",
                    healthMetrics.CorrelationId, healthMetrics.TotalItems);
                
                throw; // Re-throw to maintain error semantics
            }
            finally
            {
                // Always close the channel to signal completion
                writer.Complete();
            }
        }, producerToken);

        try
        {
            // Yield items from channel - this is completely safe and has no error handling
            // The health monitoring happens entirely in the background task
            await foreach (var item in reader.ReadAllAsync(cancellationToken))
            {
                yield return item; // ← Safe yielding with comprehensive health monitoring in background
            }

            // Ensure monitoring task completed and handle any errors
            await monitoringTask;
        }
        finally
        {
            // No-op when the stream completed; stops the producer when the consumer left early
            producerCts.Cancel();
        }
    }
    
    /// <summary>
    /// Performs a comprehensive health assessment of the current stream.
    /// This method evaluates all health metrics and triggers appropriate actions
    /// based on the findings.
    /// </summary>
    private async Task PerformHealthCheckAsync(StreamHealthMetrics metrics, CancellationToken cancellationToken)
    {
        // Update health status based on current metrics
        metrics.AssessHealthStatus();
        
        // Report health status to monitoring system
        await healthReporter.ReportHealthAsync(metrics, cancellationToken);
        
        // Check for critical issues that require immediate attention
        var recentWarnings = metrics.HealthWarnings
            .Where(w => w.Timestamp > UtcNow.AddSeconds(-_options.HealthCheckIntervalSeconds * 2))
            .ToList();
        
        // Report critical warnings
        foreach (var warning in recentWarnings)
        {
            if (IsCriticalWarning(warning))
            {
                await healthReporter.ReportCriticalIssueAsync(metrics, warning, cancellationToken);
            }
        }
        
        // Log detailed health information if configured
        if (_options.IncludeDetailedMemoryStats)
        {
            await LogDetailedMemoryStatsAsync(metrics);
        }
    }
    
    /// <summary>
    /// Timer callback: reports a stall once per stall, i.e. once for each last-item time that is older than
    /// <see cref="HealthCheckBehaviorOptions.StallDetectionThresholdSeconds"/>. A stream that has not produced its
    /// first item yet is not considered stalled (that is startup latency), and neither is one whose producer is
    /// waiting for the consumer to take an item (the upstream is not being asked for anything).
    /// </summary>
    private void CheckForStall(StreamHealthMetrics metrics, StallState state, CancellationToken cancellationToken)
    {
        HealthWarning warning;
        lock (state.Gate)
        {
            var lastItemTime = metrics.LastItemTime;
            var idle = UtcNow - lastItemTime;
            if (metrics.TotalItems == 0
                || state.WaitingOnConsumer
                || idle < TimeSpan.FromSeconds(_options.StallDetectionThresholdSeconds)
                || state.ReportedFor == lastItemTime)
            {
                return;
            }

            state.ReportedFor = lastItemTime;
            warning = new HealthWarning
            {
                Timestamp = UtcNow,
                Type = HealthWarningType.StreamStalled,
                Message = string.Create(CultureInfo.InvariantCulture, $"No items processed for {idle.TotalSeconds:F1} seconds"),
                Recommendation = "Check whether the upstream source is blocked, waiting on a slow dependency or deadlocked"
            };
            metrics.HealthWarnings.Add(warning);
            // A stall is at least a warning; never downgrade a worse status from an earlier assessment
            metrics.HealthStatus = (StreamHealthStatus)Math.Max((int)metrics.HealthStatus, (int)StreamHealthStatus.Warning);

            logger.LogWarning("Stream {CorrelationId} has stalled: no items for {IdleSeconds} seconds (threshold {ThresholdSeconds}s)",
                metrics.CorrelationId, Math.Round(idle.TotalSeconds, 1), _options.StallDetectionThresholdSeconds);
        }

        _ = ReportStallAsync(metrics, warning, cancellationToken);
    }

    private async Task ReportStallAsync(StreamHealthMetrics metrics, HealthWarning warning, CancellationToken cancellationToken)
    {
        try
        {
            await healthReporter.ReportCriticalIssueAsync(metrics, warning, cancellationToken);
        }
        catch (Exception ex)
        {
            // Runs on a timer thread: nobody awaits this task, so a failing reporter must not become an unobserved exception
            logger.LogError(ex, "Failed to report stall for stream {CorrelationId}", metrics.CorrelationId);
        }
    }

    /// <summary>Per-stream state of the stall-detection timer.</summary>
    private sealed class StallState
    {
        /// <summary>Serializes the stall check between overlapping timer callbacks.</summary>
        public Lock Gate { get; } = new();

        /// <summary>Last-item time of the stall that was already reported.</summary>
        public DateTime? ReportedFor { get; set; }

        /// <summary>True while the producer waits for the consumer to take an item (guarded by <see cref="Gate"/>).</summary>
        public bool WaitingOnConsumer { get; set; }
    }

    /// <summary>
    /// Handles memory pressure situations by triggering garbage collection if needed.
    /// This is an optional feature that can help with memory-intensive streaming operations.
    /// </summary>
    private async Task HandleMemoryPressureAsync(StreamHealthMetrics metrics)
    {
        // CurrentMemoryUsage is read live, so keep the pre-collection value to measure what the GC reclaimed
        var memoryBeforeCollection = metrics.CurrentMemoryUsage;
        var memoryGrowth = memoryBeforeCollection - metrics.StartMemoryUsage;
        
        if (memoryGrowth > _options.MemoryGrowthThresholdBytes)
        {
            logger.LogWarning("High memory usage detected for stream {CorrelationId}: {MemoryGrowthMB}MB growth. Triggering garbage collection",
                metrics.CorrelationId, memoryGrowth / 1_000_000);
            
            // Force garbage collection to reclaim memory
            _gc.Collect();
            _gc.WaitForPendingFinalizers();
            _gc.Collect();
            
            // Give the system a moment to complete GC
            await Task.Delay(TimeSpan.FromMilliseconds(100), _timeProvider);
            
            // Log the results
            var newMemoryUsage = _gc.GetTotalMemory(false);
            var memoryReclaimed = memoryBeforeCollection - newMemoryUsage;
            
            logger.LogInformation("Garbage collection completed for stream {CorrelationId}. Memory reclaimed: {MemoryReclaimedMB}MB",
                metrics.CorrelationId, memoryReclaimed / 1_000_000);
        }
    }
    
    /// <summary>
    /// Performs final health reporting when the stream completes.
    /// This provides a comprehensive summary of the stream's health throughout its lifetime.
    /// </summary>
    private async Task PerformFinalHealthReportAsync(StreamHealthMetrics metrics, CancellationToken cancellationToken)
    {
        // Perform final health assessment
        metrics.AssessHealthStatus();
        
        // Calculate final statistics
        var totalDuration = UtcNow - metrics.StreamStartTime;
        var averageThroughput = metrics.TotalItems / totalDuration.TotalSeconds;
        
        // Create comprehensive final report
        var finalReport = new
        {
            CorrelationId = metrics.CorrelationId,
            RequestType = metrics.RequestTypeName,
            FinalHealthStatus = metrics.HealthStatus.ToString(),
            
            // Performance statistics
            TotalItems = metrics.TotalItems,
            TotalDurationSeconds = totalDuration.TotalSeconds,
            AverageThroughput = averageThroughput,
            PeakThroughput = metrics.PeakThroughput,
            
            // Resource usage
            TotalMemoryGrowthMB = (metrics.CurrentMemoryUsage - metrics.StartMemoryUsage) / 1_000_000,
            PeakMemoryUsageMB = metrics.PeakMemoryUsage / 1_000_000,
            GarbageCollectionCount = metrics.GarbageCollectionCount,
            
            // Health indicators
            TotalWarnings = metrics.HealthWarnings.Count,
            TotalErrors = metrics.ErrorCount,
            ErrorRate = metrics.TotalItems > 0 ? (double)metrics.ErrorCount / metrics.TotalItems : 0.0
        };
        
        logger.LogInformation("Final health report for stream {CorrelationId}: {@FinalReport}", 
            metrics.CorrelationId, finalReport);
        
        // Send final health report to monitoring system
        await healthReporter.ReportHealthAsync(metrics, cancellationToken);
    }
    
    /// <summary>
    /// Determines whether a health warning is critical and requires immediate attention.
    /// </summary>
    private bool IsCriticalWarning(HealthWarning warning)
    {
        return warning.Type switch
        {
            HealthWarningType.HighErrorRate => true,
            HealthWarningType.StreamStalled => true,
            HealthWarningType.ResourceExhaustion => true,
            _ => false
        };
    }
    
    /// <summary>
    /// Logs detailed memory statistics for troubleshooting purposes.
    /// This provides deep insights into memory usage patterns.
    /// </summary>
    private Task LogDetailedMemoryStatsAsync(StreamHealthMetrics metrics)
    {
        var memoryInfo = new
        {
            TotalMemoryMB = _gc.GetTotalMemory(false) / 1_000_000,
            Gen0Collections = _gc.CollectionCount(0),
            Gen1Collections = _gc.CollectionCount(1),
            Gen2Collections = _gc.CollectionCount(2),
            TotalAvailableMemoryMB = _gc.GetTotalMemory(false) / 1_000_000,
            WorkingSetMB = Environment.WorkingSet / 1_000_000
        };
        
        logger.LogDebug("Detailed memory statistics for stream {CorrelationId}: {@MemoryInfo}", 
            metrics.CorrelationId, memoryInfo);
        
        return Task.CompletedTask;
    }
}
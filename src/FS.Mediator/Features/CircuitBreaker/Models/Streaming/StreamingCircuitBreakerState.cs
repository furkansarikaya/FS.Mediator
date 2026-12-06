using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.CircuitBreaker.Behaviors;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.StreamHandling.Models;
using FS.Mediator.Features.Telemetry;

namespace FS.Mediator.Features.CircuitBreaker.Models.Streaming;

/// <summary>
/// Manages circuit breaker state specifically for streaming operations.
/// This is similar to the regular CircuitBreakerState but adapted for streaming semantics.
/// </summary>
/// <param name="options">Thresholds and timing for the circuit.</param>
/// <param name="timeProvider">Clock used for the sampling window and break duration. Defaults to <see cref="TimeProvider.System"/>.</param>
public class StreamingCircuitBreakerState(StreamingCircuitBreakerOptions options, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    private readonly Lock _stateLock = new();
    // Outcomes inside the sampling window, oldest first, plus a running failure count: deciding whether to
    // trip is O(1) instead of re-scanning the whole window on every stream (guarded by _stateLock).
    private readonly Queue<(bool Success, DateTime Timestamp)> _streamHistory = new();
    private int _failureCount;
    
    private CircuitState _currentState = CircuitState.Closed;
    private DateTime _lastStateChangeTime = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
    private int _halfOpenStreamCount = 0;

    /// <summary>Request type reported on transition metrics; set by the streaming circuit breaker behavior.</summary>
    internal string? TelemetryRequestType { get; init; }

    /// <summary>
    /// Gets the current state of the circuit (Closed, Open or HalfOpen).
    /// </summary>
    public CircuitState CurrentState
    {
        get
        {
            lock (_stateLock)
            {
                return _currentState;
            }
        }
    }

    /// <summary>
    /// Decides whether a new stream may start. An open circuit moves to half-open once
    /// <see cref="StreamingCircuitBreakerOptions.DurationOfBreak"/> has elapsed; a half-open circuit admits a
    /// limited number of trial streams.
    /// </summary>
    /// <returns><c>true</c> if the stream may run; <c>false</c> if it must be rejected.</returns>
    public bool ShouldAllowStream()
    {
        CircuitState before, after;
        bool allowed;
        lock (_stateLock)
        {
            before = _currentState;
            allowed = ShouldAllowStreamCore();
            after = _currentState;
        }

        // Reported outside the lock: listeners run synchronously.
        if (before != after)
            MediatorInstrumentation.RecordTransition(TelemetryRequestType, MediatorInstrumentation.Stream, after);
        return allowed;
    }

    private bool ShouldAllowStreamCore()
    {
        CleanupOldStreams();
        
        switch (_currentState)
        {
            case CircuitState.Closed:
                return true;
            
            case CircuitState.Open:
                if (UtcNow - _lastStateChangeTime < options.DurationOfBreak) return false;
                TransitionToHalfOpen();
                _halfOpenStreamCount = 1; // this stream is the first trial and counts towards TrialRequestCount
                return true;

            case CircuitState.HalfOpen:
                if (_halfOpenStreamCount >= options.TrialRequestCount) return false;
                _halfOpenStreamCount++;
                return true;

            default:
                return true;
        }
    }

    /// <summary>
    /// Records the outcome of a stream and updates the circuit state.
    /// </summary>
    /// <param name="success">Whether the stream completed without error.</param>
    /// <param name="metrics">Metrics of the finished stream; its item count drives partial-success handling.</param>
    /// <param name="exception">The failure, if any. Failures rejected by
    /// <see cref="StreamingCircuitBreakerOptions.ShouldCountAsFailure"/> are not recorded.</param>
    public void RecordStreamResult(bool success, StreamingOperationMetrics metrics, Exception? exception = null)
    {
        CircuitState before, after;
        lock (_stateLock)
        {
            before = _currentState;
            RecordStreamResultCore(success, metrics, exception);
            after = _currentState;
        }

        if (before != after)
            MediatorInstrumentation.RecordTransition(TelemetryRequestType, MediatorInstrumentation.Stream, after);
    }

    private void RecordStreamResultCore(bool success, StreamingOperationMetrics metrics, Exception? exception)
    {
        var shouldCount = exception == null || options.ShouldCountAsFailure(exception);
        if (!shouldCount)
        {
            // An ignored failure says nothing about recovery: give its half-open trial slot back,
            // otherwise the circuit would stay half-open and reject every stream forever.
            ReleaseTrialSlot();
            return;
        }

        // For streaming, consider partial success
        var effectiveSuccess = success || options.PartialSuccessThreshold > 0 && metrics.ItemCount >= options.PartialSuccessThreshold;

        _streamHistory.Enqueue((effectiveSuccess, UtcNow));
        if (!effectiveSuccess) _failureCount++;
        CleanupOldStreams();

        switch (_currentState)
        {
            case CircuitState.Closed:
                if (ShouldTripCircuit())
                {
                    TransitionToOpen();
                }
                break;
            
            case CircuitState.HalfOpen:
                if (effectiveSuccess)
                {
                    if (_halfOpenStreamCount >= options.TrialRequestCount)
                    {
                        TransitionToClosed();
                    }
                }
                else
                {
                    TransitionToOpen();
                }
                break;
        }
    }

    /// <summary>
    /// Ends an admitted stream without a verdict (it was cancelled before it could succeed or fail): nothing is
    /// recorded and, while half-open, its trial slot is given back so a later stream can run the trial.
    /// </summary>
    internal void ReleaseStream()
    {
        lock (_stateLock)
        {
            ReleaseTrialSlot();
        }
    }

    private void ReleaseTrialSlot()
    {
        if (_currentState == CircuitState.HalfOpen) _halfOpenStreamCount = Math.Max(0, _halfOpenStreamCount - 1);
    }

    private bool ShouldTripCircuit()
    {
        var total = _streamHistory.Count;
        if (total < options.MinimumThroughput)
        {
            return false;
        }

        var failurePercentage = (double)_failureCount / total * 100;

        return failurePercentage >= options.FailureThresholdPercentage;
    }

    private void CleanupOldStreams()
    {
        var cutoff = UtcNow - options.SamplingDuration;
        
        while (_streamHistory.TryPeek(out var result) && result.Timestamp < cutoff)
        {
            _streamHistory.Dequeue();
            if (!result.Success) _failureCount--;
        }
    }

    /// <summary>
    /// View of the circuit for health reporting: only expired outcomes are dropped, the state is not changed, so an open circuit whose break has
    /// elapsed is reported <see cref="CircuitState.HalfOpen"/> (the next stream is admitted as a trial) while it is
    /// still stored as open.
    /// </summary>
    internal CircuitBreakerSnapshot GetSnapshot()
    {
        lock (_stateLock)
        {
            // Dropping expired outcomes is what every recorded call does anyway; it keeps the read O(expired), not O(window).
            CleanupOldStreams();
            return CircuitBreakerSnapshot.Create(_currentState, _failureCount, _streamHistory.Count, UtcNow,
                options.DurationOfBreak, _lastStateChangeTime);
        }
    }

    private void TransitionToOpen()
    {
        _currentState = CircuitState.Open;
        _lastStateChangeTime = UtcNow;
        _halfOpenStreamCount = 0;
    }

    private void TransitionToHalfOpen()
    {
        _currentState = CircuitState.HalfOpen;
        _lastStateChangeTime = UtcNow;
        _halfOpenStreamCount = 0;
    }

    private void TransitionToClosed()
    {
        _currentState = CircuitState.Closed;
        _lastStateChangeTime = UtcNow;
        _halfOpenStreamCount = 0;
        _streamHistory.Clear(); // Start fresh
        _failureCount = 0;
    }

}
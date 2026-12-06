using System.Collections.Concurrent;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.Telemetry;

namespace FS.Mediator.Features.CircuitBreaker.Behaviors;

/// <summary>
/// Manages the state and statistics for a circuit breaker.
/// This class is thread-safe and handles the complex logic of state transitions
/// and failure tracking across concurrent requests.
/// </summary>
public class CircuitBreakerState
{
    private readonly CircuitBreakerOptions _options;
    private readonly Lock _stateLock = new();
    // Outcomes inside the sampling window, oldest first, plus a running failure count: deciding whether to
    // trip is O(1) instead of re-scanning the whole window on every request (guarded by _stateLock).
    private readonly Queue<(bool Success, DateTime Timestamp)> _requestHistory = new();
    private int _failureCount;
    
    private CircuitState _currentState = CircuitState.Closed;
    private readonly TimeProvider _timeProvider;
    private DateTime _lastStateChangeTime;

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;
    private int _halfOpenRequestCount = 0;

    /// <summary>Request type reported on transition metrics; set by <see cref="CircuitBreakerBehavior{TRequest, TResponse}"/>.</summary>
    internal string? TelemetryRequestType { get; init; }

    /// <summary>
    /// Initializes a new circuit breaker state with the specified options.
    /// </summary>
    /// <param name="options">Configuration options for the circuit breaker</param>
    /// <param name="timeProvider">Clock used for the sampling window and break duration. Defaults to <see cref="TimeProvider.System"/>.</param>
    public CircuitBreakerState(CircuitBreakerOptions options, TimeProvider? timeProvider = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _lastStateChangeTime = UtcNow;
    }

    /// <summary>
    /// Gets the current state of the circuit breaker.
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
    /// Determines whether a request should be allowed through the circuit breaker.
    /// This is the main decision point that implements the circuit breaker logic.
    /// </summary>
    /// <returns>True if the request should be allowed, false if it should be rejected immediately</returns>
    public bool ShouldAllowRequest()
    {
        CircuitState before, after;
        bool allowed;
        lock (_stateLock)
        {
            before = _currentState;
            allowed = ShouldAllowRequestCore();
            after = _currentState;
        }

        // Reported outside the lock: listeners run synchronously.
        if (before != after)
            MediatorInstrumentation.RecordTransition(TelemetryRequestType, MediatorInstrumentation.Send, after);
        return allowed;
    }

    private bool ShouldAllowRequestCore()
    {
        CleanupOldRequests();
        
        switch (_currentState)
        {
            case CircuitState.Closed:
                return true; // Allow all requests in closed state
            
            case CircuitState.Open:
                // Check if it's time to try half-open
                if (UtcNow - _lastStateChangeTime >= _options.DurationOfBreak)
                {
                    TransitionToHalfOpen();
                    _halfOpenRequestCount = 1; // The first trial request counts towards TrialRequestCount
                    return true; // Allow the first trial request
                }
                return false; // Reject request while circuit is open
            
            case CircuitState.HalfOpen:
                // Allow limited number of trial requests
                if (_halfOpenRequestCount >= _options.TrialRequestCount) return false; // Too many trial requests already in flight
                _halfOpenRequestCount++;
                return true;

            default:
                return true;
        }
    }

    /// <summary>
    /// Records the result of a request execution.
    /// This method updates the circuit breaker's internal state based on success or failure.
    /// </summary>
    /// <param name="success">Whether the request succeeded</param>
    /// <param name="exception">The exception if the request failed, null if successful</param>
    public void RecordResult(bool success, Exception? exception = null)
    {
        CircuitState before, after;
        lock (_stateLock)
        {
            before = _currentState;
            RecordResultCore(success, exception);
            after = _currentState;
        }

        if (before != after)
            MediatorInstrumentation.RecordTransition(TelemetryRequestType, MediatorInstrumentation.Send, after);
    }

    private void RecordResultCore(bool success, Exception? exception)
    {
        var shouldCount = exception == null || _options.ShouldCountAsFailure(exception);
        if (!shouldCount)
        {
            // Don't record exceptions we're configured to ignore. A trial request that ends this way
            // proves nothing, so give its slot back; otherwise the circuit could stay half-open forever
            // with every trial slot used up and no result left to close or reopen it.
            if (_currentState == CircuitState.HalfOpen && _halfOpenRequestCount > 0)
            {
                _halfOpenRequestCount--;
            }
            return;
        }

        _requestHistory.Enqueue((success, UtcNow));
        if (!success) _failureCount++;
        CleanupOldRequests();

        switch (_currentState)
        {
            case CircuitState.Closed:
                if (ShouldTripCircuit())
                {
                    TransitionToOpen();
                }
                break;
            
            case CircuitState.HalfOpen:
                if (success)
                {
                    // If we've completed all trial requests successfully, close the circuit
                    if (_halfOpenRequestCount >= _options.TrialRequestCount)
                    {
                        TransitionToClosed();
                    }
                }
                else
                {
                    // Any failure in half-open state immediately opens the circuit
                    TransitionToOpen();
                }
                break;
        }
    }

    /// <summary>
    /// Determines if the circuit should trip (open) based on current failure statistics.
    /// This implements the mathematical logic for failure threshold detection.
    /// </summary>
    private bool ShouldTripCircuit()
    {
        var total = _requestHistory.Count;
        if (total < _options.MinimumThroughput)
        {
            return false; // Not enough data to make a decision
        }

        var failurePercentage = (double)_failureCount / total * 100;

        return failurePercentage >= _options.FailureThresholdPercentage;
    }

    /// <summary>
    /// Removes old request records that fall outside the sampling window.
    /// This maintains a rolling window of statistics for decision making.
    /// </summary>
    private void CleanupOldRequests()
    {
        var cutoff = UtcNow - _options.SamplingDuration;
        
        while (_requestHistory.TryPeek(out var result) && result.Timestamp < cutoff)
        {
            _requestHistory.Dequeue();
            if (!result.Success) _failureCount--;
        }
    }

    /// <summary>
    /// View of the circuit for health reporting: only expired outcomes are dropped, the state is not changed, so an open circuit whose break has
    /// elapsed is reported <see cref="CircuitState.HalfOpen"/> (the next request is admitted as a trial) while it is
    /// still stored as open.
    /// </summary>
    internal CircuitBreakerSnapshot GetSnapshot()
    {
        lock (_stateLock)
        {
            // Dropping expired outcomes is what every recorded call does anyway; it keeps the read O(expired), not O(window).
            CleanupOldRequests();
            return CircuitBreakerSnapshot.Create(_currentState, _failureCount, _requestHistory.Count, UtcNow,
                _options.DurationOfBreak, _lastStateChangeTime);
        }
    }

    private void TransitionToOpen()
    {
        _currentState = CircuitState.Open;
        _lastStateChangeTime = UtcNow;
        _halfOpenRequestCount = 0;
    }

    private void TransitionToHalfOpen()
    {
        _currentState = CircuitState.HalfOpen;
        _lastStateChangeTime = UtcNow;
        _halfOpenRequestCount = 0;
    }

    private void TransitionToClosed()
    {
        _currentState = CircuitState.Closed;
        _lastStateChangeTime = UtcNow;
        _halfOpenRequestCount = 0;
        // Clear history on successful recovery to start fresh
        _requestHistory.Clear();
        _failureCount = 0;
    }

}
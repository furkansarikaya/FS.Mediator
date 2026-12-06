using FS.Mediator.Internal;
using System.Collections.Concurrent;
using FS.Mediator.Features.CircuitBreaker.Exceptions;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.HealthReporting.Models;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.Telemetry;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Features.CircuitBreaker.Behaviors;

/// <summary>
/// Pipeline behavior that implements circuit breaker pattern for protecting against cascade failures.
/// 
/// The circuit breaker monitors the failure rate of requests and automatically opens
/// when failures exceed the configured threshold, preventing further requests from
/// hitting the failing service and giving it time to recover.
/// 
/// This behavior is particularly valuable in microservice architectures where
/// one failing service can bring down the entire system if not properly isolated.
/// </summary>
/// <typeparam name="TRequest">The type of request being processed.</typeparam>
/// <typeparam name="TResponse">The type of response returned by the request.</typeparam>
public class CircuitBreakerBehavior<TRequest, TResponse>(
    ILogger<CircuitBreakerBehavior<TRequest, TResponse>> logger,
    CircuitBreakerOptions options,
    TimeProvider? timeProvider = null) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly ILogger<CircuitBreakerBehavior<TRequest, TResponse>> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly CircuitBreakerOptions _options = OptionGuard.Validated(options, static o => o.Validate());
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    
    // Static concurrent dictionary to maintain circuit breaker state per request type
    // This ensures that different request types have independent circuit breakers.
    // Registered so health reporting can read every circuit.
    private static readonly ConcurrentDictionary<Type, CircuitBreakerState> CircuitStates =
        CircuitBreakerRegistry.Track<CircuitBreakerState>(
            typeof(CircuitBreakerBehavior<TRequest, TResponse>), CircuitBreakerKind.Request, static state => state.GetSnapshot());

    /// <inheritdoc />
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default)
    {
        var requestType = typeof(TRequest);
        var requestName = requestType.Name;
        
        // Get or create circuit breaker state for this request type
        var circuitState = CircuitStates.GetOrAdd(requestType, _ => new CircuitBreakerState(_options, _timeProvider)
        {
            TelemetryRequestType = TelemetryNames<TRequest>.TypeName
        });
        
        // Check if the circuit breaker allows this request
        if (!circuitState.ShouldAllowRequest())
        {
            MediatorInstrumentation.RecordRejection(TelemetryNames<TRequest>.TypeName, MediatorInstrumentation.Send);
            _logger.LogWarning("Circuit breaker is open for {RequestName}. Request rejected to prevent cascade failure", requestName);
            throw new CircuitBreakerOpenException(requestType);
        }

        var currentState = circuitState.CurrentState;
        
        try
        {
            // Log when we're in testing mode (half-open state)
            if (currentState == CircuitState.HalfOpen)
            {
                _logger.LogInformation("Circuit breaker for {RequestName} is half-open. Testing service recovery with trial request", requestName);
            }

            // Execute the request
            var result = await next(cancellationToken);
            
            // Record successful execution
            circuitState.RecordResult(true);
            
            // Log successful recovery if we were testing
            if (currentState == CircuitState.HalfOpen)
            {
                _logger.LogInformation("Trial request for {RequestName} succeeded. Circuit breaker may transition to closed state", requestName);
            }
            
            return result;
        }
        catch (Exception ex)
        {
            // Record the failure
            circuitState.RecordResult(false, ex);
            
            // Log circuit state changes
            var newState = circuitState.CurrentState;
            if (currentState != newState)
            {
                _logger.LogWarning("Circuit breaker for {RequestName} transitioned from {OldState} to {NewState} due to exception: {Exception}", 
                    requestName, currentState, newState, ex.Message);
            }
            else if (currentState == CircuitState.HalfOpen)
            {
                // Only reachable when the exception does not count as a failure: the circuit stays half-open.
                _logger.LogWarning("Trial request for {RequestName} failed with an exception that does not count as a failure. Circuit breaker stays half-open: {Exception}",
                    requestName, ex.Message);
            }
            
            // Re-throw the original exception
            throw;
        }
    }
}
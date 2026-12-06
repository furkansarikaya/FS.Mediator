namespace FS.Mediator.Features.Timeout.Exceptions;

/// <summary>
/// Exception thrown when a mediator request exceeds its configured timeout duration.
///
/// Think of this as the "time's up" buzzer in a game show. The contestant (request)
/// had a specific amount of time to answer (complete processing), and when the buzzer
/// sounds, the game is over regardless of how close they were to finishing.
///
/// This exception extends <see cref="TimeoutException"/> and enriches it with
/// mediator-specific context:
/// - <see cref="RequestType"/>: Which request timed out (for targeted debugging)
/// - <see cref="ConfiguredTimeout"/>: What the limit was (for configuration tuning)
///
/// This additional context enables powerful error handling patterns:
/// - Adjusting timeout configuration based on which requests frequently time out
/// - Routing timeout errors to specific monitoring dashboards by request type
/// - Implementing request-type-specific fallback strategies in exception handlers
/// - Building retry policies that increase timeout for known slow operations
///
/// The timeout behavior uses <see cref="System.Threading.CancellationTokenSource.CreateLinkedTokenSource(System.Threading.CancellationToken, System.Threading.CancellationToken)"/>
/// to combine the caller's token with a timeout token. This ensures that both
/// explicit cancellation and timeout are respected, and the resulting
/// <see cref="OperationCanceledException"/> is only wrapped in this exception
/// when the timeout (not the caller) caused the cancellation.
/// </summary>
public class MediatorTimeoutException : TimeoutException
{
    /// <summary>
    /// Initializes a new instance of <see cref="MediatorTimeoutException"/>
    /// with the request type and configured timeout that was exceeded.
    /// </summary>
    /// <param name="requestType">The type of request that timed out.</param>
    /// <param name="configuredTimeout">The timeout duration that was exceeded.</param>
    public MediatorTimeoutException(Type requestType, TimeSpan configuredTimeout)
        : base($"Request '{requestType.Name}' timed out after {configuredTimeout.TotalSeconds:F1} seconds.")
    {
        RequestType = requestType;
        ConfiguredTimeout = configuredTimeout;
    }

    /// <summary>
    /// Initializes a new instance of <see cref="MediatorTimeoutException"/>
    /// with an inner exception that caused the timeout (typically an <see cref="OperationCanceledException"/>).
    /// </summary>
    /// <param name="requestType">The type of request that timed out.</param>
    /// <param name="configuredTimeout">The timeout duration that was exceeded.</param>
    /// <param name="innerException">The inner exception (usually the OperationCanceledException from CTS).</param>
    public MediatorTimeoutException(Type requestType, TimeSpan configuredTimeout, Exception innerException)
        : base($"Request '{requestType.Name}' timed out after {configuredTimeout.TotalSeconds:F1} seconds.", innerException)
    {
        RequestType = requestType;
        ConfiguredTimeout = configuredTimeout;
    }

    /// <summary>
    /// Gets the type of request that timed out.
    /// Use this for targeted monitoring, alerting, and timeout configuration tuning.
    /// </summary>
    public Type RequestType { get; }

    /// <summary>
    /// Gets the configured timeout duration that was exceeded.
    /// Use this to determine if the timeout needs to be increased for this operation
    /// or if the operation itself needs performance optimization.
    /// </summary>
    public TimeSpan ConfiguredTimeout { get; }
}
